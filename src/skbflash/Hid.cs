using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SkbFlash;

/// <summary>One HID top-level collection (Windows exposes each keyboard interface / usage page as its own device path).</summary>
public sealed record HidInterface(string Path, ushort Vid, ushort Pid, ushort UsagePage, ushort Usage,
    int InputLength, int OutputLength, int FeatureLength, string Product)
{
    public string Id => $"{Vid:X4}:{Pid:X4}";

    /// <summary>The 65-byte feature interface Sonix vendor firmware uses for commands (and the ROM ISP after the reboot magic).</summary>
    public bool IsCommand(ushort page) => UsagePage == page && FeatureLength == 65;

    /// <summary>The 4097-byte output interface Sonix screen keyboards use for 4 KiB data pages.</summary>
    public bool IsData(ushort page) => UsagePage == page && OutputLength == 4097;
}

public static class Hid
{
    [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid g; public int flags; public IntPtr r; }
    [StructLayout(LayoutKind.Sequential)] struct HIDD_ATTRIBUTES { public int Size; public ushort Vid, Pid, Ver; }
    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, In, Out, Feat;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] r;
        public ushort a, b, c, d, e, f, g, h, i, j;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out HIDP_CAPS c);
    [DllImport("hid.dll")] static extern bool HidD_GetProductString(SafeFileHandle h, byte[] buf, int len);
    [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
    [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int f);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int req, IntPtr di);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string n, uint acc, uint share, IntPtr sa, uint disp, uint fl, IntPtr t);

    public static SafeFileHandle Open(string path, bool overlapped = false)
    {
        var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, overlapped ? 0x40000000u : 0, IntPtr.Zero);
        if (h.IsInvalid) throw new IOException($"Could not open the device (error {Marshal.GetLastWin32Error()}). Close the vendor app and try again.");
        return h;
    }

    /// <summary>Every HID collection on the system, optionally filtered by vendor ID.</summary>
    public static List<HidInterface> Enumerate(ushort? vid = null)
    {
        var list = new List<HidInterface>();
        HidD_GetHidGuid(out var g);
        IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);
        try
        {
            for (int i = 0; ; i++)
            {
                var d = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;
                SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out int req, IntPtr.Zero);
                IntPtr mem = Marshal.AllocHGlobal(req);
                try
                {
                    Marshal.WriteInt32(mem, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref d, mem, req, out _, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(mem + 4)!;
                    using var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    if (h.IsInvalid) continue;
                    var a = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                    if (!HidD_GetAttributes(h, ref a) || (vid is not null && a.Vid != vid)) continue;
                    if (!HidD_GetPreparsedData(h, out var p)) continue;
                    HidP_GetCaps(p, out var c);
                    HidD_FreePreparsedData(p);
                    var name = new byte[256];
                    string product = HidD_GetProductString(h, name, name.Length)
                        ? Encoding.Unicode.GetString(name).TrimEnd('\0') : "";
                    list.Add(new HidInterface(path, a.Vid, a.Pid, c.UsagePage, c.Usage, c.In, c.Out, c.Feat, product));
                }
                finally { Marshal.FreeHGlobal(mem); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }
}
