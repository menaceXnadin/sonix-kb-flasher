# Making your own firmware

`skbflash` flashes firmware; this guide shows how to **make** some by adding features to your keyboard's stock
firmware: patching new code into it while everything else keeps working.

The worked example is the AULA NOVA75 (SN32F290, firmware v1.17). This method added:
- a multi-mode knob
- a 12-hour clock
- a custom main screen
- a boot animation

The addresses below are for that firmware. Yours will differ, but the method and the traps are the same.

> Keep your `skbflash extract` backup. Every experiment is undone with `skbflash isp flash stock.bin --yes`.

## Three levels

| Level | Example | Needs |
|---|---|---|
| **Edit values** | Change a colour, swap which keys the knob sends | Hex editor + `skbflash checksum --fix` |
| **Patch in new code** (this guide) | New knob behaviour, clock format, animations | Ghidra, a little ARM Thumb assembly, `tools/patch.py` |
| **Replace the firmware** | Open-source QMK via [SonixQMK](https://github.com/SonixQMK) | Your keyboard's wiring; screens are usually unsupported |

## 1. Know the chip

| | SN32F29x |
|---|---|
| CPU | ARM **Cortex-M0** (ARMv6-M): 16-bit Thumb only. **No Thumb-2**, except `BL` |
| Flash | 256 KB at `0x00000000`, vector table first; erased flash reads `0xFF` |
| RAM | starts at `0x20000000` |
| Screen graphics | on a **separate SPI flash chip** (16 MB on the NOVA75), not in the firmware |

## 2. Load it into Ghidra

Headless, in one go (Ghidra's `analyzeHeadless` on your PATH):

```sh
tools/ghidra/run-headless.sh stock.bin stock.c
```

This imports the file as raw `ARM:LE:32:Cortex` at base `0`. `SeedVectors.java` switches the image to Thumb and
creates a function at every vector-table entry (reset, SysTick, interrupts). Then `DecompAll.java` writes every
function to `stock.c`, so you can grep it. The NOVA75 firmware gives about 380 functions.

In the Ghidra GUI: import as **Raw Binary** with the same language and base address. Run `SeedVectors.java`
*before* auto-analysis.

## 3. Find what you need

There are no symbols, so search for **behaviour**: constants, HID usages and call patterns.

| Looking for | Clue | NOVA75 v1.17 |
|---|---|---|
| Vendor USB commands | a switch on the second byte of 64-byte packets (`04 18`, `04 02`, `04 F0`…) | `FUN_00004504` |
| Screen renderer | a big switch over "draw item" IDs, calling an image function with SPI addresses | `FUN_0000f6e4` |
| Image blit | takes x, y, width, height + an SPI address, starts a DMA transfer | `FUN_0000f57c` |
| "Redraw this item" queue | tiny function called with small constants from many places | `FUN_00010750` |
| SysTick handler | vector-table entry 15 | `0x8CC0` |
| Key / mouse / media report buffers | writes of HID usages (`0xE9`/`0xEA` volume, `0xE2` mute) followed by a "dirty" flag | struct at `0x20000040` |
| Knob | code writing `0xE9`/`0xEA` (turn) or handling the knob-press keycode | turn at `0x2354` / `0x23AC`, press (keycode `0x98`) at `0x3250` |

Write down every struct offset you work out. NOVA75 report struct (`0x20000040`):

| Offset | Meaning |
|---|---|
| `+0x1E` | release countdown |
| `+0x1F` / `+0x20` / `+0x21` | keyboard / mouse / media report "dirty" flags |
| `+0x3D` | media (consumer) usage |
| `+0x58` | mouse report (id 6), wheel at `+0x5C` |
| `+0x65` | modifier byte (Ctrl, Shift…) |

With these, your own code can send any key, scroll or media command: write the value, then set its dirty flag.

## 4. Add code

1. **Find free space.** The end of flash is usually erased. On the NOVA75 `0x1A344–0x3FFFC` is free.
2. **Write the routine** in Thumb assembly.
3. **Hook it in.** Replace an existing 4-byte `BL` with a `BL` to your routine. Your routine does its work and calls
   the original function or returns.
4. **Keep the checksum** (step 6), flash and test.

`tools/patch.py` does the bookkeeping:

```python
from patch import Firmware
fw = Firmware('stock.bin', expect_sum=0xC112)        # refuses any other firmware
cave = fw.slot(0x1B000, 0x40)                        # reserve erased flash; refuses overlaps
fw.put(cave, fw.asm('''
    cmp r2, #12          @ hour > 12 ?
    ble A
    subs r2, #12
A:  cmp r2, #0           @ 0 -> 12
    bne B
    movs r2, #12
B:  push {r4}            @ jump on to the original "draw number" without touching r0-r3 (its arguments)
    ldr r4, LIT
    mov ip, r4
    pop {r4}
    bx ip
    .align 2
LIT: .word 0x13283       @ 0x13282 with the Thumb bit set
''', cave))
fw.bl(0xFF18, cave, was=0x13282)                     # the hour's draw call now goes through our routine
fw.fix_checksum(at=fw.slot(0x1B100, 2))
fw.save('custom.bin')
```

That is the real 12-hour-clock patch for the NOVA75. Change **one thing at a time** and test it on the keyboard
before the next.

## 5. Traps (each one cost hours)

| Trap | Symptom | Fix |
|---|---|---|
| **Thumb-2 instructions** | Assemblers happily emit `ldrb.w` / `strb.w` (e.g. for offsets > 31). The M0 HardFaults and the keyboard is dead until you reflash | Load a base register and use small offsets. `patch.py` refuses every `.w` instruction |
| **Drawing while the display is busy** | Only the last of several images shows ("8: 9" instead of "08:49") | The blit **silently returns** while the previous DMA transfer runs. Wait for the DMA-done flag before each draw (on the NOVA75 a byte set to 1 by the DMA interrupt, vector 22 at `0x13C60`), with a timeout |
| **Clobbered registers** | Random glitches after your hook | `push` what you use; never assume `r0–r3` survive a call |
| **SPI graphics overlap** | Noise in part of the screen | The firmware has SPI addresses as literals. A new image must not overlap one that is still drawn. Move it and repoint the literal |
| **Blocking the main loop** | Typing freezes during an animation | Never busy-wait. Step animations from a timer (SysTick), one frame per N ticks |
| **Patches overlapping** | Crashes after adding a feature | Give each routine its own slot (`fw.slot` checks) |

## 6. Checksum

The ISP reports a 16-bit sum of all little-endian halfwords. Keeping it equal to the stock value is the safe choice
(vendor tools compare it): reserve one spare halfword and set it so the total matches.

```text
skbflash checksum custom.bin                                   # show it
skbflash checksum custom.bin --fix --to C112 --at 1B100        # set the halfword at 0x1B100 so the sum is 0xC112
```

## 7. Screen graphics

- The firmware draws images from fixed SPI addresses: backgrounds, icons, digits, boot frames.
- Pixels are **RGB565 little-endian**, row by row.
- `skbflash spi flash` always writes from address 0, so build a complete image (stock content + your changes).
  There's no read-back, so start from a known image for your model.
- New sprites can go in unused SPI space; point your code at them.

## 8. Worked example: multi-mode knob (NOVA75)

Goal: turning does Volume / Scroll / Media / Zoom / Brightness; a double press switches mode; it works over USB
and 2.4G.

1. **Turn:** both turn handlers (`0x2354`, `0x23AC`) call `KNOB(direction)` instead of writing volume. `KNOB`
   reads the current mode and writes a media usage (`+0x3D`), a wheel step (`+0x5C`), or Ctrl (`+0x65`) + wheel
   for zoom, then sets the matching dirty flag.
2. **Release:** the release timer at `0x23D8` also calls `REL`, which clears media, wheel and Ctrl.
3. **Press:** the stock press handling at `0x3246` is NOP'd, and `0x3250` calls `PRESS`, which counts clicks. A
   second click within ~500 ms switches mode and queues a screen redraw (`FUN_00010750`).
4. **Single press:** a timeout checked once per main-loop pass sends mute (Volume mode) or play/pause (Media mode).

About 300 bytes of code. Because it lives in the keyboard, it needs no PC software and works on any computer.
