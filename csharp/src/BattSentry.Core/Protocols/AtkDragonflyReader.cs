using BattSentry.Core.Hid;
using BattSentry.Core.Models;

namespace BattSentry.Core.Protocols;

/// <summary>国产 VXE / VGN / ATK 蜻蜓系列无线鼠标原生协议解析器（ATK2 64B + ATK1 17B 0x55 校验）。</summary>
public static class AtkDragonflyReader
{
    private static readonly byte[] Atk2Payload = [0x7D, 0x72, 0x02, 0x00, 0x01, 0x07, 0x01];

    /// <summary>严格过滤：绝不对罗技或系统触摸板/内置设备盲发探测包。</summary>
    public static bool IsCandidate(HidIface iface)
    {
        if (iface.Vid is LogitechHidppReader.LogitechVid or 0x045E or 0x06CB or 0x8087) return false;
        if (iface.OutputLength < 17) return false;

        bool knownBrand = iface.Vid is 0x373B or 0x248A or 0x258A or 0x3554
            || iface.Product.Contains("Dragonfly", StringComparison.OrdinalIgnoreCase)
            || iface.Product.Contains("VGN", StringComparison.OrdinalIgnoreCase)
            || iface.Product.Contains("VXE", StringComparison.OrdinalIgnoreCase)
            || iface.Product.Contains("ATK", StringComparison.OrdinalIgnoreCase);

        return knownBrand ? iface.UsagePage >= 0xFF00 : iface.UsagePage is 0xFF05 or 0xFF02;
    }

    public static Reading? TryRead(HidIface iface, string? channelHint = null)
    {
        if (!IsCandidate(iface)) return null;

        using var dev = new HidDevice(iface.Path, write: true);
        if (!dev.CanWrite) return null;

        // 命中缓存提示时直接走对应版本，避免先等另一版本超时
        if (channelHint == "atk1" && iface.OutputLength >= 17)
            return TryReadAtk1(dev, iface) ?? (iface.OutputLength >= 64 ? TryReadAtk2(dev, iface) : null);

        if (iface.OutputLength >= 64)
        {
            var r2 = TryReadAtk2(dev, iface);
            if (r2 != null) return r2;
        }
        return iface.OutputLength >= 17 ? TryReadAtk1(dev, iface) : null;
    }

    private static Reading? TryReadAtk2(HidDevice dev, HidIface iface)
    {
        Span<byte> req = stackalloc byte[Math.Max(64, (int)iface.OutputLength)];
        req.Clear();
        req[0] = 0x08;
        Atk2Payload.CopyTo(req[1..]);

        return Query(dev, req, iface.InputLength, (buf, n) =>
        {
            if (n <= 7 || buf[1] != 0x72 || buf[5] != 0x07) return null;
            string name = string.IsNullOrWhiteSpace(iface.Product) ? "VXE 蜻蜓无线鼠标" : iface.Product;
            return Reading.Success(name, buf[7], "ATK 协议 2 (64B)", "正常连接", buf[..n].ToArray(), false, "atk2");
        });
    }

    private static Reading? TryReadAtk1(HidDevice dev, HidIface iface)
    {
        Span<byte> req = stackalloc byte[Math.Max(17, (int)iface.OutputLength)];
        req.Clear();
        req[0] = 0x08;
        req[1] = 0x04;
        req[16] = (byte)((0x55 - ((0x08 + 0x04) & 0xFF)) & 0xFF); // 0x49

        return Query(dev, req, iface.InputLength, (buf, n) =>
        {
            if (n < 17 || buf[0] != 0x08 || buf[1] != 0x04) return null;
            int sum = 0;
            for (int i = 0; i < 17; i++) sum += buf[i];
            if ((sum & 0xFF) != 0x55) return null;

            bool wired = buf[7] != 0;
            string name = string.IsNullOrWhiteSpace(iface.Product) ? "VXE 蜻蜓无线鼠标" : iface.Product;
            return Reading.Success(name, buf[6], "ATK 协议 1 (17B / 0x55校验)", wired ? "有线充电中" : "无线放电中", buf[..n].ToArray(), wired, "atk1");
        });
    }

    private static Reading? Query(HidDevice dev, ReadOnlySpan<byte> req, int inputLen, Func<byte[], int, Reading?> parse)
    {
        byte[] buf = new byte[Math.Max(64, inputLen)];
        for (int retry = 0; retry < 2; retry++)
        {
            dev.FlushInput();
            if (!dev.WriteOutput(req)) return null;

            long deadline = Environment.TickCount64 + 150;
            while (true)
            {
                int rem = (int)(deadline - Environment.TickCount64);
                if (rem <= 0 || !dev.TryReadInput(buf, rem, out int n)) break;
                var r = parse(buf, n);
                if (r != null) return r;
            }
        }
        return null;
    }
}
