using System.Runtime.InteropServices;
using BattSentry.Core.Hid.Interop;

namespace BattSentry.Core.Hid;

public sealed class HidDevice : IDisposable
{
    private nint _handle = -1;
    private nint _readHandle = -1;
    private bool _disposed;

    public string Path { get; }
    public bool CanWrite { get; private set; }

    public HidDevice(string path, bool write = false)
    {
        Path = path;
        uint access = Win32Hid.GENERIC_READ | (write ? Win32Hid.GENERIC_WRITE : 0);

        _handle = Win32Hid.CreateFile(
            path,
            access,
            Win32Hid.FILE_SHARE_READ | Win32Hid.FILE_SHARE_WRITE,
            0,
            Win32Hid.OPEN_EXISTING,
            0,
            0);

        if (_handle == 0 || _handle == -1)
        {
            if (write)
            {
                // 降级只读打开
                _handle = Win32Hid.CreateFile(
                    path,
                    Win32Hid.GENERIC_READ,
                    Win32Hid.FILE_SHARE_READ | Win32Hid.FILE_SHARE_WRITE,
                    0,
                    Win32Hid.OPEN_EXISTING,
                    0,
                    0);
            }
        }
        else
        {
            CanWrite = write;
        }

        // 独立创建 Overlapped 句柄用于异步 ReadFile，绝不在同一句柄上并发阻塞
        _readHandle = Win32Hid.CreateFile(
            path,
            Win32Hid.GENERIC_READ,
            Win32Hid.FILE_SHARE_READ | Win32Hid.FILE_SHARE_WRITE,
            0,
            Win32Hid.OPEN_EXISTING,
            Win32Hid.FILE_FLAG_OVERLAPPED,
            0);
    }

    public unsafe bool WriteOutput(ReadOnlySpan<byte> data)
    {
        if (_handle == 0 || _handle == -1 || data.IsEmpty)
        {
            return false;
        }

        fixed (byte* pData = data)
        {
            return Win32Hid.WriteFile(_handle, pData, (uint)data.Length, out _, null);
        }
    }

    public unsafe bool TryReadInput(Span<byte> buffer, int timeoutMs, out int bytesRead)
    {
        bytesRead = 0;
        if (_readHandle == 0 || _readHandle == -1 || buffer.IsEmpty)
        {
            return false;
        }

        nint hEvent = Win32Hid.CreateEvent(0, true, false, null);
        if (hEvent == 0)
        {
            return false;
        }

        try
        {
            var ov = new NativeOverlapped { EventHandle = hEvent };

            fixed (byte* pBuf = buffer)
            {
                bool ok = Win32Hid.ReadFile(_readHandle, pBuf, (uint)buffer.Length, out uint read, &ov);
                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != Win32Hid.ERROR_IO_PENDING)
                    {
                        return false;
                    }
                }

                uint waitRes = Win32Hid.WaitForSingleObject(hEvent, (uint)timeoutMs);
                if (waitRes == Win32Hid.WAIT_TIMEOUT)
                {
                    Win32Hid.CancelIoEx(_readHandle, &ov);
                    // 关键保护：必须等待取消完全落盘，防止内核稍后写入已释放/移出作用域的局部栈缓冲区
                    Win32Hid.GetOverlappedResult(_readHandle, &ov, out _, bWait: true);
                    return false;
                }

                bool res = Win32Hid.GetOverlappedResult(_readHandle, &ov, out uint transferred, bWait: false);
                bytesRead = (int)transferred;
                return res && bytesRead > 0;
            }
        }
        finally
        {
            Win32Hid.CloseHandle(hEvent);
        }
    }

    public unsafe byte[]? GetFeatureReport(byte reportId, int length)
    {
        if (_handle == 0 || _handle == -1 || length <= 0)
        {
            return null;
        }

        byte[] buf = new byte[length];
        buf[0] = reportId; // 规范：首字节必须填入欲查询的 Report ID

        fixed (byte* pBuf = buf)
        {
            if (Win32Hid.HidD_GetFeature(_handle, pBuf, (uint)length))
            {
                return buf;
            }
        }
        return null;
    }

    public unsafe bool SetFeature(ReadOnlySpan<byte> data)
    {
        if (_handle == 0 || _handle == -1 || data.IsEmpty)
        {
            return false;
        }

        fixed (byte* pData = data)
        {
            return Win32Hid.HidD_SetFeature(_handle, pData, (uint)data.Length);
        }
    }

    public void Drain()
    {
        byte[] drainBuf = new byte[256];
        while (TryReadInput(drainBuf, 15, out _))
        {
        }
    }

    public unsafe List<Win32Hid.HIDP_VALUE_CAPS> GetValueCaps(int kind)
    {
        var list = new List<Win32Hid.HIDP_VALUE_CAPS>();
        if (_handle == 0 || _handle == -1)
        {
            return list;
        }

        if (!Win32Hid.HidD_GetPreparsedData(_handle, out nint pData))
        {
            return list;
        }

        try
        {
            ushort count = 0;
            Win32Hid.HidP_GetValueCaps(kind, null, ref count, pData);
            if (count == 0)
            {
                return list;
            }

            var caps = new Win32Hid.HIDP_VALUE_CAPS[count];
            fixed (Win32Hid.HIDP_VALUE_CAPS* pCaps = caps)
            {
                if (Win32Hid.HidP_GetValueCaps(kind, pCaps, ref count, pData) == 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        list.Add(caps[i]);
                    }
                }
            }
        }
        finally
        {
            Win32Hid.HidD_FreePreparsedData(pData);
        }

        return list;
    }

    public unsafe uint? GetUsageValue(
        int kind,
        ushort usagePage,
        ushort linkCollection,
        ushort usage,
        ReadOnlySpan<byte> report)
    {
        if (_handle == 0 || _handle == -1 || report.IsEmpty)
        {
            return null;
        }

        if (!Win32Hid.HidD_GetPreparsedData(_handle, out nint pData))
        {
            return null;
        }

        try
        {
            fixed (byte* pRep = report)
            {
                // 正确调用：8 参数标准签名，状态码为 0 代表 HIDP_STATUS_SUCCESS
                int status = Win32Hid.HidP_GetUsageValue(
                    kind,
                    usagePage,
                    linkCollection,
                    usage,
                    out uint val,
                    pData,
                    pRep,
                    (uint)report.Length);

                if (status == 0)
                {
                    return val;
                }
            }
        }
        finally
        {
            Win32Hid.HidD_FreePreparsedData(pData);
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_readHandle != 0 && _readHandle != -1)
        {
            Win32Hid.CloseHandle(_readHandle);
            _readHandle = -1;
        }

        if (_handle != 0 && _handle != -1)
        {
            Win32Hid.CloseHandle(_handle);
            _handle = -1;
        }
    }
}
