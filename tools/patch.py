"""Small helper for patching Sonix SN32F2xx (Cortex-M0) stock firmware with new Thumb code.

    pip install keystone-engine capstone

Example (a 12-hour clock: redirect one call to a routine in free flash):

    from patch import Firmware
    fw = Firmware('stock.bin', expect_sum=0xC112)        # refuses any other file
    cave = fw.slot(0x1B000, 0x40)                         # reserve free flash (must be erased, 0xFF)
    fw.put(cave, fw.asm('''
        cmp r2, #12
        ble A
        subs r2, #12
    A:  ...                                               # your routine
    ''', cave))
    fw.bl(0xFF18, cave, was=0x13282)                     # replace 'bl 0x13282' with 'bl cave'
    fw.fix_checksum(at=fw.slot(0x1B100, 2))               # keep the stock checksum
    fw.save('custom.bin')

Safety checks built in:
  * asm() refuses Thumb-2 '.w' instructions: Cortex-M0 only runs Thumb (plus BL) and would HardFault
  * put()/bl() can check the bytes you expect to replace, so a patch never lands on the wrong firmware
  * slot() refuses areas that aren't erased or that overlap another slot
  * fix_checksum() keeps the 16-bit word sum the ISP reports equal to the stock value
"""
import struct

from capstone import CS_ARCH_ARM, CS_MODE_THUMB, Cs
from keystone import KS_ARCH_ARM, KS_MODE_THUMB, Ks

_ks = Ks(KS_ARCH_ARM, KS_MODE_THUMB)
_cs = Cs(CS_ARCH_ARM, CS_MODE_THUMB)


def word_sum(data) -> int:
    """16-bit sum of all little-endian halfwords (what the Sonix ISP reports as the flash checksum)."""
    return sum(struct.unpack_from('<%dH' % (len(data) // 2), data)) & 0xFFFF


class Firmware:
    def __init__(self, path, expect_sum=None, expect_size=None):
        self.d = bytearray(open(path, 'rb').read())
        self.stock_sum = word_sum(self.d)
        if expect_size is not None and len(self.d) != expect_size:
            raise ValueError('expected %d bytes, got %d' % (expect_size, len(self.d)))
        if expect_sum is not None and self.stock_sum != expect_sum:
            raise ValueError('checksum 0x%04X, expected 0x%04X: not the firmware these patches were made for'
                             % (self.stock_sum, expect_sum))
        self._slots = []

    # -- code ---------------------------------------------------------------------------------------
    def asm(self, src, at):
        """Assemble Thumb code for address `at`. Raises on Thumb-2 '.w' forms (not executable on Cortex-M0)."""
        enc, _ = _ks.asm(src, at)
        code = bytes(enc)
        for i in _cs.disasm(code, at):
            # literal-pool data can decode as odd 32-bit ops, so only the explicit .w forms are flagged
            if i.size == 4 and i.mnemonic.endswith('.w'):
                raise AssertionError('Thumb-2 instruction at 0x%x (%s %s): Cortex-M0 cannot run it. '
                                     'Use a base register with a small offset instead.' % (i.address, i.mnemonic, i.op_str))
        return code

    def put(self, at, code, expect=None):
        """Write bytes at `at`. With `expect`, the current bytes must match first."""
        if expect is not None and bytes(self.d[at:at + len(expect)]) != bytes(expect):
            raise AssertionError('unexpected bytes at 0x%x: %s' % (at, self.d[at:at + len(expect)].hex()))
        self.d[at:at + len(code)] = code

    def bl(self, at, target, was=None):
        """Replace the 4-byte BL at `at` with 'bl target'. With `was`, the old BL must point there."""
        expect = self.asm('bl #%d' % was, at) if was is not None else None
        self.put(at, self.asm('bl #%d' % target, at), expect)

    def slot(self, at, size):
        """Reserve `size` bytes of erased (0xFF) flash at `at` for new code or data; returns `at`."""
        if any(b != 0xFF for b in self.d[at:at + size]):
            raise AssertionError('0x%x..0x%x is not free (not 0xFF)' % (at, at + size))
        for s, n in self._slots:
            if at < s + n and s < at + size:
                raise AssertionError('slot 0x%x+%d overlaps slot 0x%x+%d' % (at, size, s, n))
        self._slots.append((at, size))
        return at

    def dis(self, at, n):
        """Print a disassembly, handy for checking hooks."""
        for i in _cs.disasm(bytes(self.d[at:at + n]), at):
            print('  %05x  %-8s %s' % (i.address, i.mnemonic, i.op_str))

    # -- checksum -----------------------------------------------------------------------------------
    def fix_checksum(self, at, to=None):
        """Set the halfword at `at` so the word sum equals `to` (default: the stock file's sum)."""
        to = self.stock_sum if to is None else to
        struct.pack_into('<H', self.d, at, 0)
        struct.pack_into('<H', self.d, at, (to - word_sum(self.d)) & 0xFFFF)
        assert word_sum(self.d) == to

    def save(self, path):
        open(path, 'wb').write(self.d)
        print('saved %s, checksum 0x%04X' % (path, word_sum(self.d)))
