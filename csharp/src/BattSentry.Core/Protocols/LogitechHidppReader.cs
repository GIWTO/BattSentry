using System.Text;
using BattSentry.Core.Devices;
using BattSentry.Core.Hid;
using BattSentry.Core.Models;

namespace BattSentry.Core.Protocols;

public static class LogitechHidppReader
{
    public const int LogitechVid = 0x046D;

    // Linux 内核 drivers/hid/hid-logitech-hidpp.c 官方 100 阶单节 Li-Po 放电表 (4186mV=100% ~ 3537mV=1%)
    private static readonly ushort[] LiPoTable =
    [
        4186, 4156, 4143, 4133, 4122, 4113, 4103, 4094, 4086, 4075, 4067, 4059, 4051, 4043, 4035, 4027, 4019, 4011, 4003, 3997,
        3989, 3983, 3976, 3969, 3961, 3955, 3949, 3942, 3935, 3929, 3922, 3916, 3909, 3902, 3896, 3890, 3883, 3877, 3870, 3865,
        3859, 3853, 3848, 3842, 3837, 3833, 3828, 3824, 3819, 3815, 3811, 3808, 3804, 3800, 3797, 3793, 3790, 3787, 3784, 3781,
        3778, 3775, 3772, 3770, 3767, 3764, 3762, 3759, 3757, 3754, 3751, 3748, 3744, 3741, 3737, 3734, 3730, 3726, 3724, 3720,
        3717, 3714, 3710, 3706, 3702, 3697, 3693, 3688, 3683, 3677, 3671, 3666, 3662, 3658, 3654, 3646, 3633, 3612, 3579, 3537
    ];

    private static readonly (int Mv, double Pct)[] AlkalineAnchors =
        [(1550, 100), (1450, 85), (1350, 65), (1280, 45), (1200, 25), (1100, 10), (950, 0)];

    private static readonly byte[] DeviceIndices = [1, 2, 0xFF, 3, 4, 5, 6];
    private static readonly (ushort FeatId, byte Func)[] BatteryFeatures = [(0x1004, 0x01), (0x1001, 0x00), (0x1000, 0x00)];

    private enum CallState { Ok, Unsupported, Asleep, Offline }

    /// <summary>电压 (mV) 换算电量百分比：900~1600mV 走碱性干电池分段插值，其余走官方 100 阶 Li-Po 二分查表插值。</summary>
    public static int VoltageToPercent(int mv)
    {
        if (mv <= 0) return 0;
        if (mv is >= 900 and <= 1600)
        {
            if (mv >= AlkalineAnchors[0].Mv) return 100;
            if (mv <= AlkalineAnchors[^1].Mv) return 0;
            for (int i = 0; i < AlkalineAnchors.Length - 1; i++)
            {
                var (hi, hiP) = AlkalineAnchors[i];
                var (lo, loP) = AlkalineAnchors[i + 1];
                if (mv <= hi && mv >= lo)
                    return Math.Clamp((int)Math.Round(loP + (double)(mv - lo) / (hi - lo) * (hiP - loP)), 0, 100);
            }
            return 0;
        }

        if (mv >= LiPoTable[0]) return 100;
        if (mv <= 3500) return 0;
        int loIdx = 0, hiIdx = LiPoTable.Length - 1;
        if (mv < LiPoTable[hiIdx]) return Math.Clamp((int)Math.Round((double)(mv - 3500) / (LiPoTable[hiIdx] - 3500)), 0, 1);

        while (loIdx + 1 < hiIdx)
        {
            int mid = (loIdx + hiIdx) >> 1;
            if (LiPoTable[mid] >= mv) loIdx = mid;
            else hiIdx = mid;
        }
        int upper = LiPoTable[loIdx], lower = LiPoTable[hiIdx];
        return upper == lower ? 100 - loIdx : (int)Math.Round((100 - hiIdx) + (double)(mv - lower) / (upper - lower));
    }

    public static bool IsHidppInterface(HidIface iface) =>
        iface.Vid == LogitechVid && iface.UsagePage is 0xFF00 or 0xFF43
        && ((iface.Usage == 0x0002 && iface.OutputLength >= 20) || (iface.Usage == 0x0001 && iface.OutputLength >= 7));

    /// <summary>
    /// 双通道同步收帧读取：往 20B 长报文接口发送 HID++ 2.0 请求，同时用 WaitForMultipleObjects 监听
    /// 长报文(0x11 数据)与短报文(0x10 接收器 0x8F 休眠/空槽错误帧)，唤醒态 ~3ms，休眠态 ~12ms，彻底消除超时空等。
    /// </summary>
    public static (Reading? Reading, HidIface? Matched) TryReadDevice(IReadOnlyList<HidIface> cands, string? channelHint = null)
    {
        var longIface = cands.FirstOrDefault(i => i.Vid == LogitechVid && i.UsagePage is 0xFF00 or 0xFF43 && i.Usage == 0x0002 && i.OutputLength >= 20);
        var shortIface = cands.FirstOrDefault(i => i.Vid == LogitechVid && i.UsagePage is 0xFF00 or 0xFF43 && i.Usage == 0x0001 && i.OutputLength >= 7);

        using var shortDev = shortIface != null ? new HidDevice(shortIface.Path, write: true) : null;
        using var longDev = longIface != null ? new HidDevice(longIface.Path, write: true) : null;
        var errListener = shortDev is { IsOpen: true } ? shortDev : null;

        // 1. 持久化快速通道：单次 USB 往返直达（唤醒 ~3ms，休眠 ~12ms 即刻结束）
        if (TryParseHint(channelHint, out byte hIdx, out ushort hFeatId, out byte hFeatIdx, out byte hFunc, out bool isV20))
        {
            if (isV20 && longDev is { CanWrite: true })
            {
                var (st, rep) = Call(longDev, errListener, 0x11, hIdx, hFeatIdx, hFunc, [], 20, 90);
                if (st == CallState.Ok && rep != null && ParseBattery20(hFeatId, rep, channelHint!) is { } fast)
                    return (fast, longIface);
                if (st == CallState.Asleep) return (null, longIface);
            }
            else if (!isV20 && shortDev is { CanWrite: true } && ReadHidpp10(shortDev, hIdx) is { } r10)
            {
                return (r10, shortIface);
            }
        }

        // 2. 全槽位 HID++ 2.0（双通道监听：未配对槽位 1ms 秒回 0x08，休眠槽位 ~12ms 秒回 0x09）
        bool sawAsleep = false;
        if (longDev is { CanWrite: true })
        {
            foreach (byte devIdx in DeviceIndices)
            {
                var r = ReadHidpp20(longDev, errListener, devIdx, out bool asleep);
                if (r != null) return (r, longIface);
                sawAsleep |= asleep;
            }
            if (sawAsleep) return (null, longIface);
        }

        // 3. 兜底老式 HID++ 1.0 (7B 短报文)
        if (shortDev is { CanWrite: true })
        {
            foreach (byte devIdx in DeviceIndices)
                if (ReadHidpp10(shortDev, devIdx) is { } r) return (r, shortIface);
        }

        return (null, longIface ?? shortIface);
    }

    private static bool TryParseHint(string? hint, out byte devIdx, out ushort featId, out byte featIdx, out byte func, out bool isV20)
    {
        devIdx = featIdx = func = 0; featId = 0; isV20 = false;
        if (string.IsNullOrEmpty(hint)) return false;
        var p = hint.Split(':');
        if (p.Length == 5 && p[0] == "logi20" && byte.TryParse(p[1], out devIdx) && ushort.TryParse(p[2], out featId) && byte.TryParse(p[3], out featIdx) && byte.TryParse(p[4], out func))
        { isV20 = true; return true; }
        return p.Length == 2 && p[0] == "logi10" && byte.TryParse(p[1], out devIdx);
    }

    private static Reading? ReadHidpp20(HidDevice longDev, HidDevice? shortDev, byte devIdx, out bool asleep)
    {
        asleep = false;
        foreach (var (featId, func) in BatteryFeatures)
        {
            byte featIdx = GetFeatureIndex(longDev, shortDev, devIdx, featId, out CallState st);
            if (st == CallState.Asleep) { asleep = true; return null; }
            if (st == CallState.Offline) return null;
            if (featIdx == 0) continue;

            var (st2, batRep) = Call(longDev, shortDev, 0x11, devIdx, featIdx, func, [], 20, 100);
            if (st2 == CallState.Asleep) { asleep = true; return null; }
            if (st2 == CallState.Offline) return null;
            if (st2 == CallState.Ok && batRep != null && ParseBattery20(featId, batRep, $"logi20:{devIdx}:{featId}:{featIdx}:{func}") is { } r)
                return r;
        }
        return null;
    }

    private static Reading? ParseBattery20(ushort featId, byte[] rep, string hint)
    {
        if (featId is 0x1004 or 0x1000)
        {
            int stIdx = featId == 0x1004 ? 5 : 6;
            if (rep.Length <= stIdx) return null;
            byte st = rep[stIdx];
            string str = st is 1 or 2 or 4 ? "充电中" : st == 3 ? "已充满" : "正常放电";
            return Reading.Success("罗技无线鼠标", rep[4], "罗技 Lightspeed (HID++ 2.0)", str, rep, st is 1 or 2 or 3 or 4, hint);
        }

        if (featId == 0x1001 && rep.Length >= 7)
        {
            int mv = (rep[4] << 8) | rep[5];
            if (mv is <= 0 or > 20000) return null;
            byte flags = rep[6];
            bool ext = (flags & 0x80) != 0, crit = (flags & 0x20) != 0;
            int bits = flags & 0x03;
            bool full = ext && bits is 0b01 or 0b11, notChg = ext && bits == 0b10;

            string str = !ext ? "正常放电" : full ? "已充满" : notChg ? "外部供电未充电"
                : (flags & 0x08) != 0 ? "快充中" : (flags & 0x10) != 0 ? "慢充中" : "充电中";
            string detail = crit ? $"{mv} mV / {str} / 低电告警" : $"{mv} mV / {str}";
            return Reading.Success("罗技无线鼠标", full ? 100 : VoltageToPercent(mv), "罗技 Lightspeed (HID++ 2.0)", detail, rep, ext && !notChg, hint);
        }
        return null;
    }

    /// <summary>通过 HID++ 2.0 特性 0x0005 读取真实设备型号（含 G304 分块重叠去重）。</summary>
    public static string? TryGetDeviceName(HidIface iface)
    {
        if (iface.Vid != LogitechVid || iface.UsagePage is not (0xFF00 or 0xFF43) || iface.Usage != 0x0002 || iface.OutputLength < 20)
            return null;

        using var dev = new HidDevice(iface.Path, write: true);
        if (!dev.CanWrite) return null;

        Span<byte> chunkParam = stackalloc byte[1];
        foreach (byte devIdx in DeviceIndices)
        {
            byte featIdx = GetFeatureIndex(dev, null, devIdx, 0x0005, out _);
            if (featIdx == 0) continue;

            var (st2, cntRep) = Call(dev, null, 0x11, devIdx, featIdx, 0x00, [], 20, 100);
            if (st2 != CallState.Ok || cntRep == null || cntRep.Length < 5 || cntRep[4] is 0 or > 128) continue;

            int len = cntRep[4];
            var sb = new StringBuilder(len);
            for (int c = 0, total = (len + 15) / 16; c < total; c++)
            {
                chunkParam[0] = (byte)c;
                var (st3, rep) = Call(dev, null, 0x11, devIdx, featIdx, 0x01, chunkParam, 20, 100);
                if (st3 != CallState.Ok || rep == null || rep.Length < 20) break;
                int take = Math.Min(16, len - sb.Length);
                if (take <= 0) break;

                string piece = Encoding.UTF8.GetString(rep, 4, take);
                if (sb.Length > 0 && piece.Length >= 4 && sb.ToString().Contains(piece[..Math.Min(8, piece.Length)], StringComparison.Ordinal)) break;
                sb.Append(piece);
            }

            string raw = sb.ToString();
            int nul = raw.IndexOf('\0');
            string model = (nul >= 0 ? raw[..nul] : raw).Trim('\uFFFD', ' ');
            if (!DeviceNameResolver.IsGeneric(model)) return model;
        }
        return null;
    }

    private static byte GetFeatureIndex(HidDevice longDev, HidDevice? shortDev, byte devIdx, ushort featId, out CallState state)
    {
        Span<byte> param = [(byte)(featId >> 8), (byte)(featId & 0xFF)];
        var (st, rep) = Call(longDev, shortDev, 0x11, devIdx, 0x00, 0x00, param, 20, 80);
        state = st;
        return st == CallState.Ok && rep is { Length: >= 5 } ? rep[4] : (byte)0;
    }

    private static Reading? ReadHidpp10(HidDevice dev, byte devIdx)
    {
        Span<byte> body = [0x10, devIdx, 0x0D, 0, 0, 0, 0];
        dev.FlushInput();
        if (!dev.WriteOutput(body)) return null;

        Span<byte> buf = stackalloc byte[64];
        long deadline = Environment.TickCount64 + 60;
        while (true)
        {
            int rem = (int)(deadline - Environment.TickCount64);
            if (rem <= 0 || !dev.TryReadInput(buf, rem, out int n)) return null;
            if (n < 4 || buf[1] != devIdx) continue;
            if (buf[2] == 0x8F) return null;
            if (buf[0] == 0x10 && buf[2] == 0x0D && buf[3] <= 100)
                return Reading.Success("罗技无线鼠标", buf[3], "罗技 HID++ 1.0", "正常放电", buf[..n].ToArray(), false, $"logi10:{devIdx}");
        }
    }

    private static (CallState State, byte[]? Reply) Call(
        HidDevice primary, HidDevice? shortErrDev, byte reportId, byte devIdx, byte featIdx, byte func, ReadOnlySpan<byte> parameters, int length, int timeoutMs)
    {
        Span<byte> body = stackalloc byte[length];
        body.Clear();
        body[0] = reportId; body[1] = devIdx; body[2] = featIdx;
        body[3] = (byte)(((func & 0x0F) << 4) | 0x01);
        parameters[..Math.Min(parameters.Length, length - 4)].CopyTo(body[4..]);

        primary.FlushInput();
        shortErrDev?.FlushInput();
        if (!primary.WriteOutput(body)) return (CallState.Offline, null);

        Span<byte> buf = stackalloc byte[Math.Max(64, length)];
        long deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            int rem = (int)(deadline - Environment.TickCount64);
            if (rem <= 0) return (CallState.Offline, null);

            int which = HidDevice.TryReadEither(primary, shortErrDev, buf, rem, out int n);
            if (which < 0) return (CallState.Offline, null);
            if (n < 4 || buf[1] != devIdx) continue;

            // 副通道(0x10)或主通道(0x11)收到的接收器错误帧 0x8F：0x09=休眠，0x05/0x08=空槽
            if (buf[2] == 0x8F)
            {
                byte err = n >= 6 ? buf[5] : (byte)0;
                return (err == 0x09 ? CallState.Asleep : err is 0x05 or 0x08 ? CallState.Offline : CallState.Unsupported, buf[..n].ToArray());
            }

            if (buf[0] != reportId) continue;
            if (buf[2] == 0xFF)
                return (n >= 6 && buf[5] == 0x09 ? CallState.Asleep : CallState.Unsupported, buf[..n].ToArray());
            if (buf[2] == featIdx && ((buf[3] >> 4) & 0x0F) == func)
                return (CallState.Ok, buf[..n].ToArray());
        }
    }
}
