using System.Runtime.InteropServices;
using System.Text;

namespace SkbFlash;

/// <summary>
/// Pulls the raw firmware image out of a vendor firmware-updater .exe (the common Sonix "ISP Tool" updaters keep it as
/// an RCDATA resource, with its 16-bit checksum as a short UTF-16 hex string in another RCDATA resource).
/// The .exe is opened as a data file only: none of its code runs.
/// </summary>
public static class Extract
{
    public sealed record Resource(string Name, byte[] Data);

    private const uint LoadAsDatafile = 0x2, LoadAsImageResource = 0x20;
    private static readonly IntPtr RtRcdata = 10;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool EnumResourceNames(IntPtr h, IntPtr type, EnumResNameProc cb, IntPtr param);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindResource(IntPtr h, IntPtr name, IntPtr type);
    [DllImport("kernel32.dll")] static extern IntPtr LoadResource(IntPtr h, IntPtr res);
    [DllImport("kernel32.dll")] static extern IntPtr LockResource(IntPtr data);
    [DllImport("kernel32.dll")] static extern uint SizeofResource(IntPtr h, IntPtr res);
    delegate bool EnumResNameProc(IntPtr h, IntPtr type, IntPtr name, IntPtr param);

    /// <summary>All RCDATA resources of the file.</summary>
    public static List<Resource> RcData(string exe)
    {
        var h = LoadLibraryEx(Path.GetFullPath(exe), IntPtr.Zero, LoadAsDatafile | LoadAsImageResource);
        if (h == IntPtr.Zero) throw new IOException($"Not a Windows executable, or it can't be opened (error {Marshal.GetLastWin32Error()}).");
        var list = new List<Resource>();
        try
        {
            EnumResourceNames(h, RtRcdata, (mod, type, name, _) =>
            {
                string label = (long)name >> 16 == 0 ? ((long)name).ToString() : Marshal.PtrToStringUni(name) ?? "?";
                var res = FindResource(mod, name, type);
                if (res == IntPtr.Zero) return true;
                uint size = SizeofResource(mod, res);
                var ptr = LockResource(LoadResource(mod, res));
                if (ptr == IntPtr.Zero || size == 0) return true;
                var data = new byte[size];
                Marshal.Copy(ptr, data, 0, (int)size);
                list.Add(new Resource(label, data));
                return true;
            }, IntPtr.Zero);
        }
        finally { FreeLibrary(h); }
        return list;
    }

    /// <summary>A resource that is just a 4-digit hex number in UTF-16 (or ASCII), like "C112".</summary>
    public static ushort? AsChecksumText(byte[] d)
    {
        string s = d.Length is 8 or 10 ? Encoding.Unicode.GetString(d) : d.Length is 4 or 5 ? Encoding.ASCII.GetString(d) : "";
        s = s.TrimEnd('\0').Trim();
        return s.Length == 4 && ushort.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : null;
    }

    /// <summary>Sizes that match a known chip's flash, so a resource of that size is a likely firmware image.</summary>
    public static bool IsFirmwareSize(int n) => Isp.KnownChips.Any(c => c.FlashBytes == n);
}
