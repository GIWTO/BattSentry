using System.Text;
using BattSentry.Core.Devices;
using BattSentry.Core.Hid;
using BattSentry.Core.Models;

namespace BattSentry.Core.Protocols;

public static class LogitechHidppReader
{
    public const int LogitechVid = 0x046D;

    public static Reading? TryRead(HidIface iface, bool verbose = false)
    {
        if (iface.Vid != LogitechVid) return null;

        // 罗技 HID++ 必须匹配厂商特定 UsagePage
        // Usage 0x0002 为 Long Reports (20 字节)
        // Usage 0x0001 为 Short Reports (7 字节)
        if (iface.UsagePage != 0xFF00 && iface.UsagePage != 0xFF43)
        {
            return null;
        }

        if (verbose)
        {
            Console.WriteLine($"[Logitech] 正在尝试罗技接口: UP={iface.UsagePage:X4} U={iface.Usage:X4} In={iface.InputLength} Out={iface.OutputLength}");
        }

        using var dev = new HidDevice(iface.Path, write: true);
        if (!dev.CanWrite)
        {
            if (verbose) Console.WriteLine("[Logitech] 无法以写权限打开接口");
            return null;
        }

        // 优先在 20 字节长报文接口上走 HID++ 2.0
        if (iface.OutputLength >= 20 && iface.Usage == 0x0002)
        {
            // 罗技 Lightspeed 鼠标默认配对索引为 1，其次为 2，接收器自身为 0xFF
            byte[] deviceIndices = [1, 2, 0xFF, 3, 4, 5, 6];
            foreach (byte devIdx in deviceIndices)
            {
                var r = ReadHidpp20(dev, iface, devIdx, verbose);
                if (r != null && r.Ok)
                {
                    return r;
                }
            }
        }

        // 在 7 字节短报文接口上尝试 HID++ 1.0
        if (iface.OutputLength >= 7 && iface.Usage == 0x0001)
        {
            byte[] deviceIndices = [1, 2, 0xFF, 3, 4, 5, 6];
            foreach (byte devIdx in deviceIndices)
            {
                var r = ReadHidpp10(dev, iface, devIdx, verbose);
                if (r != null && r.Ok)
                {
                    return r;
                }
            }
        }

        return null;
    }

    private static Reading? ReadHidpp20(HidDevice dev, HidIface iface, byte devIdx, bool verbose)
    {
        // 尝试查询 Feature 0x1004 (Unified Battery) 和 0x1000 (Battery Status)
        (ushort FeatId, string Name)[] features =
        [
            (0x1004, "0x1004 统一电池"),
            (0x1000, "0x1000 电池状态")
        ];

        foreach (var (featId, featName) in features)
        {
            // 1. 获取 Feature Index
            byte[] getFeatParam = [(byte)(featId >> 8), (byte)(featId & 0xFF)];
            var rep = Call(dev, 0x11, devIdx, 0x00, 0x00, getFeatParam, 20, 0.2);
            if (rep == null || rep.Length < 5) continue;

            if (rep[2] == 0xFF)
            {
                // 错误帧，说明该设备索引不支持该 feature
                continue;
            }

            byte featIdx = rep[4];
            if (featIdx == 0) continue;

            if (verbose) Console.WriteLine($"[Logitech] 设备索引 {devIdx} 支持特性 {featName}，特性编号: 0x{featIdx:X2}");

            // 2. 调用具体的电池读取
            var batteryRep = Call(dev, 0x11, devIdx, featIdx, 0x00, [], 20, 0.3);
            if (batteryRep == null || batteryRep.Length < 6) continue;
            if (batteryRep[2] == 0xFF) continue;

            if (featId == 0x1004)
            {
                byte level = batteryRep[4];
                byte status = batteryRep[5];
                string statusStr = (status is 1 or 2 or 4) ? "充电中" : (status == 3 ? "已充满" : "正常放电");
                if (verbose) Console.WriteLine($"[Logitech] 读到电量: {level}%, 状态: {statusStr}");

                var reading = Reading.Success(
                    name: "罗技无线鼠标",
                    level: level,
                    source: "罗技 Lightspeed (HID++ 2.0)",
                    detail: $"{statusStr}",
                    raw: batteryRep);
                reading.Charging = status is 1 or 2 or 3 or 4;
                return reading;
            }

            if (featId == 0x1000 && batteryRep.Length >= 7)
            {
                byte level = batteryRep[4];
                byte status = batteryRep[6];
                string statusStr = (status is 1 or 2 or 4) ? "充电中" : (status == 3 ? "已充满" : "正常放电");
                if (verbose) Console.WriteLine($"[Logitech] 读到电量: {level}%, 状态: {statusStr}");

                var reading = Reading.Success(
                    name: "罗技无线鼠标",
                    level: level,
                    source: "罗技 Lightspeed (HID++ 2.0)",
                    detail: $"{statusStr}",
                    raw: batteryRep);
                reading.Charging = status is 1 or 2 or 3 or 4;
                return reading;
            }
        }

        return null;
    }

    /// <summary>
    /// 通过 HID++ 2.0 特性 0x0005 (Device Name) 读取鼠标/键盘真实型号。
    /// 接收器的 USB 产品串往往只是 "USB Receiver"，只有这条特性才拿得到 "PRO X SUPERLIGHT" 之类的型号名。
    /// </summary>
    public static string? TryGetDeviceName(HidIface iface, bool verbose = false)
    {
        if (iface.Vid != LogitechVid) return null;
        if (iface.UsagePage != 0xFF00 && iface.UsagePage != 0xFF43) return null;
        // 只看 20 字节长报文接口 (Usage 0x0002)
        if (iface.Usage != 0x0002 || iface.OutputLength < 20) return null;

        using var dev = new HidDevice(iface.Path, write: true);
        if (!dev.CanWrite) return null;

        byte[] deviceIndices = [1, 2, 0xFF, 3, 4, 5, 6];
        foreach (byte devIdx in deviceIndices)
        {
            string? model = QueryDeviceName(dev, devIdx, verbose);
            if (!string.IsNullOrWhiteSpace(model))
            {
                return model;
            }
        }

        return null;
    }

    private static string? QueryDeviceName(HidDevice dev, byte devIdx, bool verbose)
    {
        // 1. 取特性索引
        var featRep = Call(dev, 0x11, devIdx, 0x00, 0x00, [0x00, 0x05], 20, 0.25);
        if (featRep == null || featRep.Length < 5 || featRep[2] == 0xFF) return null;

        byte featIdx = featRep[4];
        if (featIdx == 0) return null;

        // 2. getCount -> 型号名字节长度
        var countRep = Call(dev, 0x11, devIdx, featIdx, 0x00, [], 20, 0.3);
        if (countRep == null || countRep.Length < 5 || countRep[2] == 0xFF) return null;

        int length = countRep[4];
        if (length is <= 0 or > 128) return null;

        // 3. getDeviceName(chunkIndex) 逐块取 16 字节
        var sb = new StringBuilder(length);
        int chunks = (length + 15) / 16;
        for (int chunk = 0; chunk < chunks; chunk++)
        {
            var chunkRep = Call(dev, 0x11, devIdx, featIdx, 0x01, [(byte)chunk], 20, 0.3);
            if (chunkRep == null || chunkRep.Length < 20 || chunkRep[2] == 0xFF) break;

            int take = Math.Min(16, length - sb.Length);
            if (take <= 0) break;

            string piece = Encoding.UTF8.GetString(chunkRep, 4, take);

            // 部分接收器固件（如 G304 的 C53F）会把「名称开头的若干字节」当后续块再返回一次，
            // 拼出来就是 "G304 Lightspeed 304 Lightspeed W04 Li" 这种脏串。
            // 一旦发现本块内容与已累积内容重叠，即判定为重复脏数据并截断。
            if (sb.Length > 0)
            {
                string head = piece.Length >= 8 ? piece[..8] : piece;
                if (head.Length >= 4 && sb.ToString().Contains(head, StringComparison.Ordinal))
                {
                    break;
                }
            }

            sb.Append(piece);
        }

        string raw = sb.ToString();
        int nulAt = raw.IndexOf('\0');
        if (nulAt >= 0)
        {
            raw = raw[..nulAt];
        }

        string model = raw.Trim('\uFFFD', ' ');
        if (verbose) Console.WriteLine($"[Logitech] 设备索引 {devIdx} 型号: {model}");

        return DeviceNameResolver.IsGeneric(model) ? null : model;
    }

    private static Reading? ReadHidpp10(HidDevice dev, HidIface iface, byte devIdx, bool verbose)
    {
        byte[] body = new byte[7];
        body[0] = 0x10;
        body[1] = devIdx;
        body[2] = 0x0D; // 电池查询
        body[3] = 0x00;

        dev.Drain();
        if (!dev.WriteOutput(body)) return null;

        byte[] readBuf = new byte[64];
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(250);

        while (DateTime.UtcNow < deadline)
        {
            if (dev.TryReadInput(readBuf, 80, out int bytesRead))
            {
                if (bytesRead >= 4 && readBuf[0] == 0x10 && readBuf[1] == devIdx && readBuf[2] == 0x0D)
                {
                    byte level = readBuf[3];
                    if (level <= 100)
                    {
                        if (verbose) Console.WriteLine($"[Logitech] 读到 HID++ 1.0 电量: {level}%");
                        return Reading.Success(
                            name: "罗技无线鼠标",
                            level: level,
                            source: "罗技 HID++ 1.0",
                            detail: "正常放电",
                            raw: readBuf[..bytesRead]);
                    }
                }
            }
        }

        return null;
    }

    private static byte[]? Call(
        HidDevice dev,
        byte reportId,
        byte devIdx,
        byte featIdx,
        byte func,
        byte[] parameters,
        int length,
        double timeoutSec)
    {
        byte[] body = new byte[length];
        body[0] = reportId;
        body[1] = devIdx;
        body[2] = featIdx;
        body[3] = (byte)(((func & 0x0F) << 4) | 0x01); // Software ID = 1

        if (parameters.Length > 0)
        {
            Array.Copy(parameters, 0, body, 4, Math.Min(parameters.Length, length - 4));
        }

        dev.Drain();
        if (!dev.WriteOutput(body))
        {
            return null;
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
        byte[] readBuf = new byte[Math.Max(64, length)];

        while (DateTime.UtcNow < deadline)
        {
            if (dev.TryReadInput(readBuf, 60, out int bytesRead))
            {
                if (bytesRead >= 4 && readBuf[0] == reportId && readBuf[1] == devIdx)
                {
                    if (readBuf[2] == 0xFF) // 错误帧
                    {
                        return readBuf[..bytesRead];
                    }

                    if (readBuf[2] == featIdx && ((readBuf[3] >> 4) & 0x0F) == func)
                    {
                        return readBuf[..bytesRead];
                    }
                }
            }
        }

        return null;
    }
}
