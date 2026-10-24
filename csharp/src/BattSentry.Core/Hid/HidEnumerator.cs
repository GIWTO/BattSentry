using System.Runtime.InteropServices;
using BattSentry.Core.Hid.Interop;

namespace BattSentry.Core.Hid;

public static class HidEnumerator
{
    public static unsafe List<HidIface> Enumerate()
    {
        var list = new List<HidIface>();
        nint hDevInfo = Win32Hid.SetupDiGetClassDevsW(
            in Win32Hid.GUID_DEVINTERFACE_HID,
            0,
            0,
            Win32Hid.DIGCF_PRESENT | Win32Hid.DIGCF_DEVICEINTERFACE);

        if (hDevInfo == -1 || hDevInfo == 0)
        {
            return list;
        }

        try
        {
            var ifaceData = new Win32Hid.SP_DEVICE_INTERFACE_DATA();
            ifaceData.cbSize = (uint)sizeof(Win32Hid.SP_DEVICE_INTERFACE_DATA);

            int memberIndex = 0;
            while (Win32Hid.SetupDiEnumDeviceInterfaces(
                hDevInfo,
                0,
                in Win32Hid.GUID_DEVINTERFACE_HID,
                memberIndex++,
                ref ifaceData))
            {
                Win32Hid.SetupDiGetDeviceInterfaceDetailW(
                    hDevInfo,
                    ref ifaceData,
                    null,
                    0,
                    out uint requiredSize,
                    0);

                if (requiredSize == 0)
                {
                    continue;
                }

                byte[] detailBuffer = new byte[requiredSize];
                fixed (byte* pBuffer = detailBuffer)
                {
                    // 设置 SP_DEVICE_INTERFACE_DETAIL_DATA_W 的 cbSize
                    // 64位系统为 8 字节对齐，32位系统为 5 字节
                    uint detailCbSize = (uint)(IntPtr.Size == 8 ? 8 : 5);
                    *(uint*)pBuffer = detailCbSize;

                    if (!Win32Hid.SetupDiGetDeviceInterfaceDetailW(
                        hDevInfo,
                        ref ifaceData,
                        pBuffer,
                        requiredSize,
                        out _,
                        0))
                    {
                        continue;
                    }

                    // DevicePath 从 cbSize (DWORD 4 字节偏移) 开始
                    string devicePath = Marshal.PtrToStringUni((nint)(pBuffer + 4)) ?? string.Empty;
                    if (string.IsNullOrEmpty(devicePath))
                    {
                        continue;
                    }

                    // 读取 InstanceId
                    char[] instanceChars = new char[512];
                    string instanceId = string.Empty;
                    fixed (char* pInst = instanceChars)
                    {
                        if (Win32Hid.SetupDiGetDeviceInstanceIdW(
                            hDevInfo,
                            ref ifaceData,
                            pInst,
                            512,
                            out _))
                        {
                            instanceId = new string(pInst);
                        }
                    }

                    // 打开设备句柄读取属性
                    nint hDev = Win32Hid.CreateFile(
                        devicePath,
                        0, // 只读元数据查询
                        Win32Hid.FILE_SHARE_READ | Win32Hid.FILE_SHARE_WRITE,
                        0,
                        Win32Hid.OPEN_EXISTING,
                        0,
                        0);

                    if (hDev == 0 || hDev == -1)
                    {
                        continue;
                    }

                    try
                    {
                        var attrs = new Win32Hid.HIDD_ATTRIBUTES();
                        attrs.Size = (uint)sizeof(Win32Hid.HIDD_ATTRIBUTES);
                        if (!Win32Hid.HidD_GetAttributes(hDev, ref attrs))
                        {
                            continue;
                        }

                        var caps = new Win32Hid.HIDP_CAPS();
                        if (Win32Hid.HidD_GetPreparsedData(hDev, out nint pData))
                        {
                            try
                            {
                                Win32Hid.HidP_GetCaps(pData, ref caps);
                            }
                            finally
                            {
                                Win32Hid.HidD_FreePreparsedData(pData);
                            }
                        }

                        char[] strBuf = new char[256];
                        string product = string.Empty;
                        string manufacturer = string.Empty;
                        fixed (char* pStr = strBuf)
                        {
                            if (Win32Hid.HidD_GetProductString(hDev, pStr, 512))
                            {
                                product = new string(pStr);
                            }
                            if (Win32Hid.HidD_GetManufacturerString(hDev, pStr, 512))
                            {
                                manufacturer = new string(pStr);
                            }
                        }

                        list.Add(new HidIface
                        {
                            Path = devicePath,
                            Vid = attrs.VendorID,
                            Pid = attrs.ProductID,
                            UsagePage = caps.UsagePage,
                            Usage = caps.Usage,
                            InputLength = caps.InputReportByteLength,
                            OutputLength = caps.OutputReportByteLength,
                            FeatureLength = caps.FeatureReportByteLength,
                            Product = product,
                            Manufacturer = manufacturer,
                            InstanceId = instanceId
                        });
                    }
                    finally
                    {
                        Win32Hid.CloseHandle(hDev);
                    }
                }
            }
        }
        finally
        {
            Win32Hid.SetupDiDestroyDeviceInfoList(hDevInfo);
        }

        return list;
    }
}
