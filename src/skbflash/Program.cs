using System.Globalization;
using SkbFlash;

const string Usage = """
skbflash - firmware and screen-graphics flasher for Sonix-based keyboards (Windows)

  skbflash list [--all]                     show keyboards that expose a Sonix command interface
  skbflash extract <updater.exe> [-o firmware.bin] [--name N] [--list]
                                            copy the firmware image out of a vendor updater (nothing is run)
  skbflash checksum <firmware.bin> [--fix --to HEX --at HEX [-o out.bin]]
                                            show the 16-bit word sum; --fix sets the halfword at --at so it equals --to
  skbflash isp info  [device options]       enter the ROM bootloader, print chip / security / checksum, return to normal
  skbflash isp flash <firmware.bin> [--yes] [--force] [device options]
                                            erase + program + verify the MCU firmware (dry run without --yes)
  skbflash isp exit  [device options]       leave the ROM bootloader and start the firmware (recovery)
  skbflash spi flash <image.bin> [--yes] [device options]
                                            write screen graphics to the external SPI flash from address 0

Device options:
  --dev VID:PID        pick the keyboard (for example 0C45:800A); optional when only one is connected
  --cmd-page HEX       usage page of the 65-byte command interface (default FF13)
  --data-page HEX      usage page of the 4097-byte screen data interface (default FF68)
  --no-reboot          the keyboard is already in the ROM bootloader (skip the reboot magic)

Every write needs --yes. Close the vendor's keyboard app first. Use the USB cable, not the wireless dongle.
""";

if (args.Length == 0 || args[0] is "-h" or "--help" or "help") { Console.WriteLine(Usage); return 0; }

string? Opt(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
bool Flag(string name) => args.Contains(name);
ushort Hex(string? s, ushort def) => s is null ? def : ushort.Parse(s.Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber);
void Log(string s) => Console.WriteLine(s);

ushort cmdPage = Hex(Opt("--cmd-page"), 0xFF13), dataPage = Hex(Opt("--data-page"), 0xFF68);

try
{
    return (args[0], args.Length > 1 ? args[1] : "") switch
    {
        ("list", _) => List(),
        ("extract", _) when args.Length > 1 => ExtractFw(args[1]),
        ("checksum", _) when args.Length > 1 => ChecksumCmd(args[1]),
        ("isp", "info") => IspInfo(),
        ("isp", "flash") when args.Length > 2 => IspFlash(args[2]),
        ("isp", "exit") => IspExit(),
        ("spi", "flash") when args.Length > 2 => SpiFlash(args[2]),
        _ => Bad(),
    };
}
catch (Exception ex)
{
    Console.WriteLine($"Error: {ex.Message}");
    return 1;
}

int Bad() { Console.WriteLine(Usage); return 2; }

int ChecksumCmd(string file)
{
    var fw = File.ReadAllBytes(file);
    ushort sum = Isp.Sum(fw);
    Log($"{Path.GetFileName(file)}: {fw.Length:N0} bytes, word sum 0x{sum:X4}");
    if (!Flag("--fix")) return 0;
    if (Opt("--to") is null || Opt("--at") is null) { Log("--fix needs --to HEX (wanted sum, e.g. C112) and --at HEX (offset of a spare halfword)."); return 2; }
    ushort want = Hex(Opt("--to"), 0);
    int at = int.Parse(Opt("--at")!.Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber);
    if (at < 0 || at % 2 != 0 || at + 2 > fw.Length) { Log("--at must be an even offset inside the file."); return 2; }
    ushort old = BitConverter.ToUInt16(fw, at);
    if (old != 0xFFFF && !Flag("--force"))
    {
        Log($"The halfword at 0x{at:X} is 0x{old:X4}, not erased (0xFFFF). Pick a spare location, or add --force if it is your own compensation word.");
        return 1;
    }
    BitConverter.GetBytes((ushort)0).CopyTo(fw, at);
    BitConverter.GetBytes((ushort)(want - Isp.Sum(fw))).CopyTo(fw, at);
    var outPath = Opt("-o") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, Path.GetFileNameWithoutExtension(file) + "_fixed.bin");
    if (File.Exists(outPath) && !Flag("--force")) { Log($"{outPath} exists; choose another name with -o."); return 1; }
    File.WriteAllBytes(outPath, fw);
    Log($"Set 0x{at:X} = 0x{BitConverter.ToUInt16(fw, at):X4} -> word sum 0x{Isp.Sum(fw):X4}. Saved {outPath}");
    return 0;
}

int ExtractFw(string exe)
{
    var res = Extract.RcData(exe);
    var sums = res.Select(r => Extract.AsChecksumText(r.Data)).OfType<ushort>().ToHashSet();
    if (Flag("--list") || res.Count == 0)
    {
        Log(res.Count == 0 ? "This file has no RCDATA resources: it is not an updater of the supported kind." : "RCDATA resources:");
        foreach (var r in res)
        {
            var cs = Extract.AsChecksumText(r.Data);
            Log($"  {r.Name,-8} {r.Data.Length,10:N0} bytes" +
                (cs is ushort c ? $"  hex text \"{c:X4}\"" : Extract.IsFirmwareSize(r.Data.Length) ? $"  firmware-sized, word sum 0x{Isp.Sum(r.Data):X4}" : ""));
        }
        if (res.Count == 0 || Flag("--list")) return res.Count == 0 ? 1 : 0;
    }

    var candidates = Opt("--name") is { } name
        ? res.Where(r => r.Name == name).ToList()
        : res.Where(r => Extract.IsFirmwareSize(r.Data.Length)).ToList();
    if (candidates.Count > 1 && sums.Count > 0)
        candidates = candidates.Where(r => sums.Contains(Isp.Sum(r.Data))).DefaultIfEmpty(candidates[0]).ToList();
    if (candidates.Count != 1)
    {
        Log(candidates.Count == 0
            ? "No firmware-sized resource found. Run with --list to see what the file contains, then pick one with --name."
            : $"Several possible images ({string.Join(", ", candidates.Select(c => c.Name))}). Pick one with --name (see --list).");
        return 1;
    }

    var fw = candidates[0];
    ushort sum = Isp.Sum(fw.Data);
    // Sonix ISP Tool updaters store the target keyboard's VID and PID as hex text resources right after each other.
    var hex = res.Select(r => (r.Name, Value: Extract.AsChecksumText(r.Data))).Where(x => x.Value is not null).ToList();
    int vidAt = hex.FindIndex(x => x.Value == 0x0C45);
    if (vidAt >= 0 && vidAt + 1 < hex.Count) Log($"Updater is for keyboard {hex[vidAt].Value:X4}:{hex[vidAt + 1].Value:X4} (compare with 'skbflash list')");
    Log($"Firmware: resource {fw.Name}, {fw.Data.Length:N0} bytes, word sum 0x{sum:X4}");
    Log(sums.Count == 0 ? "  (the updater has no checksum entry to compare with)"
        : sums.Contains(sum) ? "  matches the checksum stored in the updater: the image is complete"
        : "  WARNING: no checksum entry in the updater matches this image; check it before flashing");

    var outPath = Opt("-o") ?? Path.GetFileNameWithoutExtension(exe) + $"_firmware_0x{sum:X4}.bin";
    if (File.Exists(outPath)) { Log($"{outPath} already exists; choose another name with -o."); return 1; }
    File.WriteAllBytes(outPath, fw.Data);
    Log($"Saved {Path.GetFullPath(outPath)}");
    return 0;
}

int List()
{
    var all = Hid.Enumerate();
    var groups = all.GroupBy(i => i.Id).OrderBy(g => g.Key).ToList();
    int shown = 0;
    foreach (var g in groups)
    {
        bool sonix = g.Any(i => i.IsCommand(cmdPage));
        if (!sonix && !Flag("--all")) continue;
        shown++;
        var name = g.Select(i => i.Product).FirstOrDefault(p => p.Length > 0) ?? "";
        Console.WriteLine($"{g.Key}  {name}{(sonix ? "  [Sonix command interface found]" : "")}");
        foreach (var i in g.OrderBy(i => i.UsagePage))
        {
            string role = i.IsCommand(cmdPage) ? "  <- commands / ISP" : i.IsData(dataPage) ? "  <- screen data" : "";
            Console.WriteLine($"    page {i.UsagePage:X4} usage {i.Usage:X4}  in {i.InputLength,4}  out {i.OutputLength,4}  feature {i.FeatureLength,3}{role}");
        }
    }
    if (shown == 0)
        Console.WriteLine(Flag("--all") ? "No HID devices found." : $"No keyboard with a 65-byte feature interface on page {cmdPage:X4}. Try --all, or plug in the USB cable.");
    return 0;
}

HidInterface Command()
{
    var all = Hid.Enumerate();
    var dev = Opt("--dev");
    var candidates = all.Where(i => i.IsCommand(cmdPage)).ToList();
    if (dev is not null)
    {
        var parts = dev.Split(':');
        ushort vid = Hex(parts[0], 0), pid = Hex(parts.ElementAtOrDefault(1), 0);
        candidates = candidates.Where(i => i.Vid == vid && i.Pid == pid).ToList();
        if (candidates.Count == 0) throw new InvalidOperationException($"{dev} has no 65-byte command interface on page {cmdPage:X4}. Run 'skbflash list --all'.");
    }
    var ids = candidates.Select(i => i.Id).Distinct().ToList();
    if (ids.Count == 0) throw new InvalidOperationException("No Sonix keyboard found. Plug in the USB cable and close the vendor app. Run 'skbflash list'.");
    if (ids.Count > 1) throw new InvalidOperationException($"Several keyboards found ({string.Join(", ", ids)}). Pick one with --dev VID:PID.");
    var c = candidates[0];
    Log($"Keyboard {c.Id} {c.Product}");
    return c;
}

Isp.IspInfo? EnterIsp(Isp isp)
{
    if (!Flag("--no-reboot"))
    {
        Log("Sending the reboot-to-bootloader command (the keyboard stops typing until the end)...");
        if (!isp.Reboot()) Log("  reboot command was not accepted; checking whether the bootloader is already running");
    }
    var info = isp.Info();
    if (info is null)
    {
        Log("The ROM bootloader did not answer. This keyboard's firmware may not support the Sonix reboot command.");
        return null;
    }
    Log($"Chip: family {info.Family} id {info.ChipId} rev {info.Revision} -> {info.Chip?.Name ?? "unknown"}" +
        $"{(info.Chip is { Tested: true } ? "" : " (not tested)")}, code security CS{info.SecurityLevel}, flash checksum 0x{isp.Checksum():X4}");
    return info;
}

int IspInfo()
{
    using var isp = new Isp(Command(), Log);
    var info = EnterIsp(isp);
    if (info is null) return 1;
    Log(isp.UserMode() ? "Back to normal mode." : "Could not leave the bootloader; run 'skbflash isp exit'.");
    return 0;
}

int IspExit()
{
    using var isp = new Isp(Command(), Log);
    Log(isp.UserMode() ? "Return-to-firmware sent. The keyboard should type again." : "Command not accepted.");
    return 0;
}

int IspFlash(string file)
{
    var fw = File.ReadAllBytes(file);
    Log($"Image {Path.GetFileName(file)}: {fw.Length:N0} bytes, checksum 0x{Isp.Sum(fw):X4}");
    if (!Flag("--yes"))
    {
        Log("Dry run: nothing is sent. Add --yes to enter the bootloader, erase and program.");
        return 0;
    }
    using var isp = new Isp(Command(), Log);
    var info = EnterIsp(isp);
    if (info is null) return 1;

    int size = info.Chip?.FlashBytes ?? 0;
    if (info.Chip is null && !Flag("--force"))
    {
        Log("Unknown chip: refusing to erase it. If you know its flash size matches the image, add --force.");
        isp.UserMode();
        return 1;
    }
    if (info.Chip is null) size = fw.Length;
    if (fw.Length != size || size % 1024 != 0)
    {
        Log($"The image must be exactly {size:N0} bytes for {info.Chip?.Name ?? "this chip"}. Nothing was erased.");
        isp.UserMode();
        return 1;
    }
    if (!isp.Flash(fw, info)) return 1;
    Log(isp.UserMode() ? "[5/5] firmware started. Done." : "Flashed, but could not start it; run 'skbflash isp exit'.");
    return 0;
}

int SpiFlash(string file)
{
    var img = File.ReadAllBytes(file);
    if (img.Length % Spi.Block != 0) Array.Resize(ref img, (img.Length + Spi.Block - 1) / Spi.Block * Spi.Block);
    int blocks = img.Length / Spi.Block;
    if (blocks > 0xFFFF) { Log("Image too large (more than 65535 blocks)."); return 1; }
    Log($"Image {Path.GetFileName(file)}: {blocks} blocks, SPI 0x000000..0x{img.Length - 1:X6}");
    var cmd = Command();
    var data = Hid.Enumerate(cmd.Vid).FirstOrDefault(i => i.Pid == cmd.Pid && i.IsData(dataPage))
               ?? throw new InvalidOperationException($"No 4097-byte screen data interface on page {dataPage:X4}: this keyboard may not have a screen, or uses another page (see 'skbflash list').");
    if (!Flag("--yes"))
    {
        Log("Dry run: nothing is sent. Add --yes to write. Everything from address 0 up to the end of the image is replaced.");
        return 0;
    }
    return Spi.Flash(cmd, data, img, Log) ? 0 : 1;
}
