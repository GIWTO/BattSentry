using System.Runtime.InteropServices;
using BattSentry.Core.Hid.Interop;

namespace BattSentry.Core.Hid;

public static class HidEnumerator
{
    public static unsafe (string Product, string Manufacturer) ReadStrings(string devicePath)
    {
        nint hDev = Win32Hid.CreateFile(devicePath, 0, Win32Hid.FILE_SHARE_RW, 0, Win32Hid.OPEN_EXISTING, 0, 0);
        if (hDev is 0 or -1) return ("", "");
        try
        {
            char* buf = stackalloc char[256];
            string prod = Win32Hid.HidD_GetProductString(hDev, buf, 512) ? new string(buf) : "";
            string maker = Win32Hid.HidD_GetManufacturerString(hDev, buf, 512) ? new string(buf) : "";
            return (prod, maker);
        }
        finally { Win32Hid.CloseHandle(hDev); }
    }

    public static unsafe List<HidIface> Enumerate(bool readStrings = true)
    {
        var list = new List<HidIface>(24);
        nint hDevInfo = Win32Hid.SetupDiGetClassDevsW(in Win32Hid.GUID_DEVINTERFACE_HID, 0, 0, Win32Hid.DIGCF_PRESENT_IFACE);
        if (hDevInfo is 0 or -1) return list;

        Dictionary<(int, int), (string, string)>? strCache = readStrings ? new() : null;
        byte* stackDetail = stackalloc byte[512];
        char* strBuf = stackalloc char[256];
        uint detailCbSize = (uint)(IntPtr.Size == 8 ? 8 : 5);

        try
        {
            var ifaceData = new Win32Hid.SP_DEVICE_INTERFACE_DATA { cbSize = (uint)sizeof(Win32Hid.SP_DEVICE_INTERFACE_DATA) };
            for (int i = 0; Win32Hid.SetupDiEnumDeviceInterfaces(hDevInfo, 0, in Win32Hid.GUID_DEVINTERFACE_HID, i, ref ifaceData); i++)
            {
                Win32Hid.SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, null, 0, out uint reqSize, 0);
                if (reqSize <= 4) continue;

                string? path;
                if (reqSize <= 512)
                {
                    *(uint*)stackDetail = detailCbSize;
                    path = Win32Hid.SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, stackDetail, reqSize, out _, 0)
                        ? Marshal.PtrToStringUni((nint)(stackDetail + 4)) : null;
                }
                else
                {
                    byte[] heapBuf = new byte[reqSize];
                    fixed (byte* p = heapBuf)
                    {
                        *(uint*)p = detailCbSize;
                        path = Win32Hid.SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, p, reqSize, out _, 0)
                            ? Marshal.PtrToStringUni((nint)(p + 4)) : null;
                    }
                }
                if (string.IsNullOrEmpty(path)) continue;

                nint hDev = Win32Hid.CreateFile(path, 0, Win32Hid.FILE_SHARE_RW, 0, Win32Hid.OPEN_EXISTING, 0, 0);
                if (hDev is 0 or -1) continue;

                try
                {
                    var attrs = new Win32Hid.HIDD_ATTRIBUTES { Size = (uint)sizeof(Win32Hid.HIDD_ATTRIBUTES) };
                    if (!Win32Hid.HidD_GetAttributes(hDev, ref attrs)) continue;

                    var caps = new Win32Hid.HIDP_CAPS();
                    if (Win32Hid.HidD_GetPreparsedData(hDev, out nint pData))
                    {
                        try { Win32Hid.HidP_GetCaps(pData, ref caps); }
                        finally { Win32Hid.HidD_FreePreparsedData(pData); }
                    }

                    string prod = "", maker = "";
                    if (strCache != null)
                    {
                        var key = ((int)attrs.VendorID, (int)attrs.ProductID);
                        if (!strCache.TryGetValue(key, out var cached))
                        {
                            prod = Win32Hid.HidD_GetProductString(hDev, strBuf, 512) ? new string(strBuf) : "";
                            maker = Win32Hid.HidD_GetManufacturerString(hDev, strBuf, 512) ? new string(strBuf) : "";
                            strCache[key] = (prod, maker);
                        }
                        else (prod, maker) = cached;
                    }

                    list.Add(new HidIface(path, attrs.VendorID, attrs.ProductID, caps.UsagePage, caps.Usage,
                        caps.InputReportByteLength, caps.OutputReportByteLength, caps.FeatureReportByteLength, prod, maker));
                }
                finally { Win32Hid.CloseHandle(hDev); }
            }
        }
        finally { Win32Hid.SetupDiDestroyDeviceInfoList(hDevInfo); }
        return list;
    }
}
