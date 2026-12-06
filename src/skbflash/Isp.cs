using Microsoft.Win32.SafeHandles;

namespace SkbFlash;

/// <summary>A Sonix MCU the ROM ISP can identify. Only chips listed here are flashed without --force.</summary>
public sealed record Chip(byte Family, byte Id, string Name, int FlashBytes, bool Tested);

/// <summary>
/// The Sonix SN32F2xx ROM ISP (in-system programming) protocol, as implemented by SonixFlasherC (SonixQMK, GPL-3.0),
/// spoken over the keyboard's own 65-byte feature interface. Vendor firmware jumps to the ROM ISP when it receives the
/// "reboot" magic; the ISP then takes over the same USB session, so the VID/PID do not change.
/// </summary>
public sealed class Isp : IDisposable
{
    public static readonly byte[] RebootMagic = [0xAA, 0x55, 0xA5, 0x5A, 0xFF, 0x00, 0x33, 0xCC];

    public static readonly Chip[] KnownChips =
    [
        new(32, 5, "SN32F29x", 256 * 1024, Tested: true),
    ];

    private const uint Ack = 0xFAFAFAFA;
    private const byte CmdVersion = 0x01, CmdSecurity = 0x03, CmdErase = 0x04, CmdProgram = 0x05, CmdChecksum = 0x06, CmdUserMode = 0x07;

    private readonly SafeFileHandle _h;
    private readonly Action<string> _log;

    public Isp(HidInterface command, Action<string> log)
    {
        _h = Hid.Open(command.Path);
        _log = log;
    }

    public void Dispose() => _h.Dispose();

    private static byte[] Cmd(byte c)
    {
        var b = new byte[64];
        b[0] = c;
        b[1] = 0xAA;
        b[2] = 0x55;
        return b;
    }

    private bool Send(ReadOnlySpan<byte> d64)
    {
        var b = new byte[65];
        d64.CopyTo(b.AsSpan(1));
        return Hid.HidD_SetFeature(_h, b, 65);
    }

    private byte[]? Recv(byte expect)
    {
        for (int i = 0; i < 5; i++)
        {
            var b = new byte[65];
            if (Hid.HidD_GetFeature(_h, b, 65))
            {
                var d = b[1..];
                uint cmd = BitConverter.ToUInt32(d, 0), st = BitConverter.ToUInt32(d, 4);
                if (cmd != (0x55AA00u | expect)) { _log($"  unexpected reply 0x{cmd:X8} (wanted 0x{0x55AA00u | expect:X8})"); return null; }
                if (st != Ack) { _log($"  error status 0x{st:X8}"); return null; }
                return d;
            }
            Thread.Sleep(100);
        }
        _log("  no reply");
        return null;
    }

    /// <summary>Word sum the ISP reports as the flash checksum.</summary>
    public static ushort Sum(byte[] x)
    {
        ushort s = 0;
        for (int i = 0; i + 1 < x.Length; i += 2) s += (ushort)(x[i] | x[i + 1] << 8);
        return s;
    }

    /// <summary>Sends the vendor-firmware "jump to ROM ISP" magic. The keyboard stops typing until user mode is restored.</summary>
    public bool Reboot()
    {
        var m = new byte[64];
        RebootMagic.CopyTo(m, 0);
        bool ok = Send(m);
        Thread.Sleep(1000);
        return ok;
    }

    public sealed record IspInfo(byte Family, byte ChipId, byte Revision, int SecurityLevel, ushort SecurityRaw, Chip? Chip);

    public IspInfo? Info()
    {
        if (!Send(Cmd(CmdVersion))) return null;
        var v = Recv(CmdVersion);
        if (v is null) return null;
        ushort raw = BitConverter.ToUInt16(v, 14);
        int cs = raw switch { 0x0000 or 0xFFFF => 0, 0x5A5A => 1, 0xA5A5 => 2, 0x55AA => 3, _ => -1 };
        var chip = KnownChips.FirstOrDefault(c => c.Family == v[8] && c.Id == v[9]);
        return new IspInfo(v[8], v[9], v[11], cs, raw, chip);
    }

    public ushort? Checksum()
    {
        if (!Send(Cmd(CmdChecksum))) return null;
        var r = Recv(CmdChecksum);
        return r is null ? null : BitConverter.ToUInt16(r, 8);
    }

    public bool UserMode() => Send(Cmd(CmdUserMode));

    /// <summary>Erases, programs and verifies. Returns true only if the device checksum and last word match the file.</summary>
    public bool Flash(byte[] fw, IspInfo info)
    {
        ushort fsum = Sum(fw);
        int pages1k = fw.Length / 1024, chunks = fw.Length / 64;

        if (info.SecurityLevel != 0)
        {
            _log("[1/5] set code security level CS0");
            var b = Cmd(CmdSecurity);
            BitConverter.GetBytes((ushort)0xFFFF).CopyTo(b, 6);
            if (!Send(b) || Recv(CmdSecurity) is null) { _log("Could not lower code security. Nothing was erased."); return false; }
            Thread.Sleep(1000);
        }

        _log($"[2/5] erase {pages1k} pages");
        var e = Cmd(CmdErase);
        BitConverter.GetBytes((ushort)0).CopyTo(e, 4);
        BitConverter.GetBytes((ushort)pages1k).CopyTo(e, 8);
        if (!Send(e) || Recv(CmdErase) is null) { _log("Erase failed. The keyboard is still in ISP mode: run the flash again."); return false; }
        Thread.Sleep(1000);
        var blank = Checksum();
        _log($"  blank check 0x{blank:X4}");
        if (blank != 0) { _log("Erase verify failed. The keyboard is still in ISP mode: run the flash again."); return false; }

        _log($"[3/5] program {chunks} x 64 bytes");
        var p = Cmd(CmdProgram);
        BitConverter.GetBytes(0u).CopyTo(p, 4);
        BitConverter.GetBytes((uint)chunks).CopyTo(p, 8);
        if (!Send(p) || Recv(CmdProgram) is null) { _log("Program start failed. Still in ISP mode: run the flash again."); return false; }
        for (int i = 0; i < chunks; i++)
        {
            if (!Send(fw.AsSpan(i * 64, 64))) { _log($"Write failed at chunk {i}. Still in ISP mode: run the flash again."); return false; }
            if ((i + 1) % (chunks / 8) == 0) _log($"  {i + 1}/{chunks}");
        }
        var pr = Recv(CmdProgram);
        if (pr is null) return false;

        uint last = BitConverter.ToUInt32(pr, 60), want = BitConverter.ToUInt32(fw, fw.Length - 4);
        Thread.Sleep(1000);
        var fc = Checksum();
        _log($"[4/5] verify: device checksum 0x{fc:X4}, last word 0x{last:X8} | file 0x{fsum:X4}, 0x{want:X8}");
        if (fc != fsum || last != want) { _log("VERIFY FAILED. Do NOT unplug: the keyboard is still in ISP mode. Flash again."); return false; }
        _log("  verified OK");
        return true;
    }
}
