namespace SkbFlash;

/// <summary>
/// Writes the external SPI flash that holds the screen graphics on Sonix keyboards with a TFT screen, using the
/// keyboard's own vendor command (protocol documented by AuRoN89 for the AULA F108 Pro, CC BY 4.0):
///   04 18 enter flash mode (poll GET_FEATURE until it echoes 04 18)
///   04 38 .. [8..9] = block count LE (the firmware always starts at SPI address 0)
///   N × 4096-byte output reports on the data interface, one input ack each
///   04 02 apply, 04 F0 finalize
/// It never touches the MCU firmware.
/// </summary>
public static class Spi
{
    public const int Block = 4096;

    public static bool Flash(HidInterface command, HidInterface data, byte[] img, Action<string> log)
    {
        int blocks = img.Length / Block;
        using var hc = Hid.Open(command.Path);
        using var hd = Hid.Open(data.Path, overlapped: true);
        using var ds = new FileStream(hd, FileAccess.ReadWrite, 0, true);

        byte[] Pkt(byte c, Action<byte[]>? f = null) { var b = new byte[65]; b[1] = 4; b[2] = c; f?.Invoke(b); return b; }
        byte[] Get() { var b = new byte[65]; Hid.HidD_GetFeature(hc, b, 65); return b; }

        bool entered = false;
        for (int i = 1; i <= 5 && !entered; i++)
        {
            if (!Hid.HidD_SetFeature(hc, Pkt(0x18), 65)) { Thread.Sleep(500); continue; }
            log($"[1/4] enter flash mode (attempt {i})");
            Thread.Sleep(1500);
            var r = Get();
            entered = r[1] == 4 && r[2] == 0x18;
            if (!entered) Thread.Sleep(500);
        }
        if (!entered) { log("The keyboard did not confirm flash mode. Nothing was written."); return false; }

        if (!Hid.HidD_SetFeature(hc, Pkt(0x38, b => { b[9] = (byte)blocks; b[10] = (byte)(blocks >> 8); }), 65))
        { log("Start command failed. Nothing was written."); return false; }
        var ra = Get();
        if (!(ra[1] == 4 && ra[2] == 0x38)) { log($"Start command not acknowledged ({Convert.ToHexString(ra, 0, 8)}). Nothing was written."); return false; }
        log("[2/4] start at SPI address 0x000000");
        Thread.Sleep(500);

        int inLen = data.InputLength > 0 ? data.InputLength : 65;
        int step = Math.Max(1, blocks / 20);
        for (int b = 0; b < blocks; b++)
        {
            var ack = new byte[inLen];
            var readTask = ds.ReadAsync(ack, 0, inLen);
            var buf = new byte[Block + 1];
            Buffer.BlockCopy(img, b * Block, buf, 1, Block);
            if (!ds.WriteAsync(buf, 0, buf.Length).Wait(2000)) { log($"Write timeout at block {b}. Re-run the flash."); return false; }
            if (!readTask.Wait(5000)) { log($"No acknowledgement at block {b}. Re-run the flash."); return false; }
            if ((b + 1) % step == 0 || b + 1 == blocks) log($"[3/4] block {b + 1}/{blocks} @0x{b * Block:X6}");
        }
        Thread.Sleep(500);
        Hid.HidD_SetFeature(hc, Pkt(0x02), 65); Get();
        Hid.HidD_SetFeature(hc, Pkt(0xF0), 65); Get();
        log("[4/4] applied and finalized. Done.");
        return true;
    }
}
