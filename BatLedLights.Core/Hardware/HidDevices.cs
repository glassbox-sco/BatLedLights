using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BatLedLights.Core.Hardware;

/// <summary>One USB HID interface as Windows lists it.</summary>
public sealed record HidInterface(string Path, ushort VendorId, ushort ProductId, ushort UsagePage, ushort Usage, int OutputLength);

/// <summary>
/// Finds and writes to USB HID devices with Windows' own HID and SetupAPI functions. No driver or DLL is needed:
/// every Ultimarc LED board is a standard HID device.
/// </summary>
public static class HidDevices
{
    /// <summary>Every HID interface Windows can tell us about. Empty on anything but Windows.</summary>
    public static List<HidInterface> List()
    {
        var result = new List<HidInterface>();
        if (!OperatingSystem.IsWindows()) return result;

        HidD_GetHidGuid(out var guid);
        var info = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (info == IntPtr.Zero || info == new IntPtr(-1)) return result;

        try
        {
            for (uint i = 0; ; i++)
            {
                var data = new SpDeviceInterfaceData { Size = Marshal.SizeOf<SpDeviceInterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(info, IntPtr.Zero, ref guid, i, ref data)) break;
                var path = InterfacePath(info, ref data);
                if (path == null) continue;
                var found = Describe(path);
                if (found != null) result.Add(found);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(info);
        }
        return result;
    }

    static string? InterfacePath(IntPtr info, ref SpDeviceInterfaceData data)
    {
        SetupDiGetDeviceInterfaceDetail(info, ref data, IntPtr.Zero, 0, out int needed, IntPtr.Zero);
        if (needed <= 0) return null;
        var buffer = Marshal.AllocHGlobal(needed);
        try
        {
            // The structure starts with its own size, which Windows expects as 8 on 64-bit and 6 on 32-bit.
            Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
            if (!SetupDiGetDeviceInterfaceDetail(info, ref data, buffer, needed, out _, IntPtr.Zero)) return null;
            return Marshal.PtrToStringUni(buffer + 4);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Reads an interface's ids and report sizes. Opens it without read or write access, which always works.</summary>
    static HidInterface? Describe(string path)
    {
        using var handle = CreateFile(path, 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid) return null;

        var attrs = new HiddAttributes { Size = Marshal.SizeOf<HiddAttributes>() };
        if (!HidD_GetAttributes(handle, ref attrs)) return null;
        if (!HidD_GetPreparsedData(handle, out var pre)) return null;
        try
        {
            if (HidP_GetCaps(pre, out var caps) != HidpStatusSuccess) return null;
            return new HidInterface(path, attrs.VendorId, attrs.ProductId, caps.UsagePage, caps.Usage, caps.OutputReportByteLength);
        }
        finally
        {
            HidD_FreePreparsedData(pre);
        }
    }

    /// <summary>Opens an interface for writing reports. Throws if Windows refuses.</summary>
    public static Stream OpenForWriting(string path)
    {
        var handle = CreateFile(path, GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException($"Windows would not open the LED board (error {err}).");
        }
        return new FileStream(handle, FileAccess.Write, 0, false);
    }

    // ------------------------------------------------------------------ Windows

    const int DigcfPresent = 0x02;
    const int DigcfDeviceInterface = 0x10;
    const uint GenericRead = 0x80000000;
    const uint GenericWrite = 0x40000000;
    const uint FileShareRead = 1;
    const uint FileShareWrite = 2;
    const uint OpenExisting = 3;
    const int HidpStatusSuccess = 0x00110000;

    [StructLayout(LayoutKind.Sequential)]
    struct SpDeviceInterfaceData
    {
        public int Size;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HiddAttributes
    {
        public int Size;
        public ushort VendorId;
        public ushort ProductId;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HidpCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle device, ref HiddAttributes attributes);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, out HidpCaps caps);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr parent, int flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr info, IntPtr devInfo, ref Guid guid, uint index, ref SpDeviceInterfaceData data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr info, ref SpDeviceInterfaceData data, IntPtr detail, int size, out int required, IntPtr devInfo);

    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
}
