using System.Runtime.InteropServices;
using BattSentry.Core.Hid.Interop;

namespace BattSentry.Core.Hid;

public sealed class HidDevice : IDisposable
{
    private nint _handle = -1, _readHandle = -1, _readEvent;
    private bool _disposed;

    public bool IsOpen => _handle is not (0 or -1);
    public bool CanWrite { get; }

    public HidDevice(string path, bool write = false, bool openAsyncRead = true)
    {
        uint access = Win32Hid.GENERIC_READ | (write ? Win32Hid.GENERIC_WRITE : 0);
        _handle = Open(path, access, 0);
        if (!IsOpen && write) _handle = Open(path, Win32Hid.GENERIC_READ, 0);
        else CanWrite = write && IsOpen;

        if (openAsyncRead && IsOpen)
        {
            _readHandle = Open(path, Win32Hid.GENERIC_READ, Win32Hid.FILE_FLAG_OVERLAPPED);
            if (_readHandle is not (0 or -1)) _readEvent = Win32Hid.CreateEvent(0, true, false, null);
        }
    }

    private static nint Open(string path, uint access, uint flags) =>
        Win32Hid.CreateFile(path, access, Win32Hid.FILE_SHARE_RW, 0, Win32Hid.OPEN_EXISTING, flags, 0);

    public unsafe bool WriteOutput(ReadOnlySpan<byte> data)
    {
        if (!IsOpen || data.IsEmpty) return false;
        fixed (byte* p = data) return Win32Hid.WriteFile(_handle, p, (uint)data.Length, out _, null);
    }

    /// <summary>微秒级清空内核输入队列，彻底替代原先 15ms 盲等 Drain()。</summary>
    public void FlushInput()
    {
        if (_readHandle is not (0 or -1)) Win32Hid.HidD_FlushQueue(_readHandle);
    }

    public bool TryReadInput(Span<byte> buffer, int timeoutMs, out int bytesRead) =>
        TryReadEither(this, null, buffer, timeoutMs, out bytesRead) == 0;

    /// <summary>
    /// 统一使用 WaitForMultipleObjects 等待 1 或 2 个 HID 异步读句柄（支持罗技 0x11 长报文 + 0x10 短错帧并发监听）。
    /// </summary>
    public static unsafe int TryReadEither(HidDevice primary, HidDevice? secondary, Span<byte> buffer, int timeoutMs, out int bytesRead)
    {
        bytesRead = 0;
        if (primary._readHandle is 0 or -1 || primary._readEvent == 0 || buffer.IsEmpty) return -1;

        bool hasSec = secondary is { _readHandle: not (0 or -1), _readEvent: not 0 };
        Span<byte> secBuf = stackalloc byte[32];
        Win32Hid.ResetEvent(primary._readEvent);
        if (hasSec) Win32Hid.ResetEvent(secondary!._readEvent);

        var ov1 = new NativeOverlapped { EventHandle = primary._readEvent };
        var ov2 = new NativeOverlapped { EventHandle = hasSec ? secondary!._readEvent : 0 };

        fixed (byte* p1 = buffer)
        fixed (byte* p2 = secBuf)
        {
            bool ok1 = StartRead(primary._readHandle, p1, (uint)buffer.Length, &ov1);
            bool ok2 = hasSec && StartRead(secondary!._readHandle, p2, (uint)secBuf.Length, &ov2);
            if (!ok1 && !ok2) return -1;

            nint* handles = stackalloc nint[2];
            handles[0] = primary._readEvent;
            handles[1] = hasSec ? secondary!._readEvent : 0;
            uint res = Win32Hid.WaitForMultipleObjects(hasSec ? 2u : 1u, handles, false, (uint)Math.Max(1, timeoutMs));

            if (res == 0)
            {
                if (ok2) CancelAndSync(secondary!._readHandle, &ov2);
                return FinishRead(primary._readHandle, &ov1, out bytesRead) ? 0 : -1;
            }
            if (hasSec && res == 1)
            {
                if (ok1) CancelAndSync(primary._readHandle, &ov1);
                if (!FinishRead(secondary!._readHandle, &ov2, out bytesRead)) return -1;
                bytesRead = Math.Min(bytesRead, buffer.Length);
                secBuf[..bytesRead].CopyTo(buffer);
                return 1;
            }

            if (ok1) CancelAndSync(primary._readHandle, &ov1);
            if (ok2) CancelAndSync(secondary!._readHandle, &ov2);
            return -1;
        }
    }

    private static unsafe bool StartRead(nint h, byte* buf, uint len, NativeOverlapped* ov) =>
        Win32Hid.ReadFile(h, buf, len, out _, ov) || Marshal.GetLastWin32Error() == Win32Hid.ERROR_IO_PENDING;

    private static unsafe void CancelAndSync(nint h, NativeOverlapped* ov)
    {
        Win32Hid.CancelIoEx(h, ov);
        Win32Hid.GetOverlappedResult(h, ov, out _, bWait: true);
    }

    private static unsafe bool FinishRead(nint h, NativeOverlapped* ov, out int bytesRead)
    {
        bool ok = Win32Hid.GetOverlappedResult(h, ov, out uint n, bWait: false);
        bytesRead = (int)n;
        return ok && bytesRead > 0;
    }

    public unsafe (int Level, ushort Page, ushort Usage, uint RawVal, byte[] Raw)? ReadFeatureBattery(
        int featureLen, ReadOnlySpan<(ushort Page, ushort Usage)> targets)
    {
        if (!IsOpen || featureLen <= 0 || !Win32Hid.HidD_GetPreparsedData(_handle, out nint pData)) return null;
        try
        {
            ushort count = 0;
            Win32Hid.HidP_GetValueCaps(Win32Hid.HIDP_FEATURE, null, ref count, pData);
            if (count == 0) return null;

            var caps = new Win32Hid.HIDP_VALUE_CAPS[count];
            fixed (Win32Hid.HIDP_VALUE_CAPS* pCaps = caps)
                if (Win32Hid.HidP_GetValueCaps(Win32Hid.HIDP_FEATURE, pCaps, ref count, pData) != 0) return null;

            byte[] rep = new byte[featureLen];
            for (int i = 0; i < count; i++)
            {
                var cap = caps[i];
                ushort usage = cap.IsRange != 0 ? cap.UsageMin : cap.Usage;
                bool matched = false;
                foreach (var (p, u) in targets) if (p == cap.UsagePage && u == usage) { matched = true; break; }
                if (!matched) continue;

                Array.Clear(rep);
                rep[0] = cap.ReportID;
                fixed (byte* pRep = rep)
                    if (Win32Hid.HidD_GetFeature(_handle, pRep, (uint)rep.Length)
                        && Win32Hid.HidP_GetUsageValue(Win32Hid.HIDP_FEATURE, cap.UsagePage, cap.LinkCollection, usage, out uint val, pData, pRep, (uint)rep.Length) == 0)
                        return (Math.Clamp((int)val, 0, 100), cap.UsagePage, usage, val, rep);
            }
        }
        finally { Win32Hid.HidD_FreePreparsedData(pData); }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_readEvent != 0) { Win32Hid.CloseHandle(_readEvent); _readEvent = 0; }
        if (_readHandle is not (0 or -1)) { Win32Hid.CloseHandle(_readHandle); _readHandle = -1; }
        if (_handle is not (0 or -1)) { Win32Hid.CloseHandle(_handle); _handle = -1; }
    }
}
