using BattSentry.Core.Hid;
using BattSentry.Core.Models;

namespace BattSentry.Core.Protocols;

public static class CapturedProtocolExecutor
{
    public static Reading? Execute(List<HidIface> ifaces, ProtocolConfig proto, string deviceName = "")
    {
        if (proto.Offset < 1 || proto.Requests == null || proto.Requests.Count == 0)
        {
            return null;
        }

        var reqBytesList = new List<byte[]>();
        foreach (var hex in proto.Requests)
        {
            try
            {
                byte[] b = Convert.FromHexString(hex.Replace(" ", ""));
                if (b.Length >= 2)
                {
                    reqBytesList.Add(b);
                }
            }
            catch
            {
                // 忽略非法 hex 字符串
            }
        }

        if (reqBytesList.Count == 0) return null;

        foreach (var req in reqBytesList)
        {
            foreach (var iface in ifaces)
            {
                if (iface.OutputLength < req.Length || iface.InputLength <= proto.Offset)
                {
                    continue;
                }

                using var dev = new HidDevice(iface.Path, write: true);
                if (!dev.CanWrite) continue;

                // 准备输出 buffer，填充至 output_len
                byte[] buf = new byte[Math.Max(iface.OutputLength, req.Length)];
                req.CopyTo(buf, 0);

                dev.Drain();
                if (!dev.WriteOutput(buf))
                {
                    continue;
                }

                DateTime deadline = DateTime.UtcNow.AddMilliseconds(1200);
                byte[] readBuf = new byte[Math.Max(64, (int)iface.InputLength)];

                while (DateTime.UtcNow < deadline)
                {
                    if (dev.TryReadInput(readBuf, 250, out int bytesRead))
                    {
                        if (bytesRead > proto.Offset)
                        {
                            byte val = readBuf[proto.Offset];
                            if (val <= 100)
                            {
                                return Reading.Success(
                                    name: deviceName,
                                    level: val,
                                    source: "抓包协议",
                                    detail: $"回复 {Convert.ToHexString(readBuf.AsSpan(0, Math.Min(8, bytesRead)))}",
                                    raw: readBuf[..bytesRead]);
                            }
                        }
                    }
                }
            }
        }

        return null;
    }

    public static Reading? Listen(List<HidIface> ifaces, ProtocolConfig proto, int timeoutMs = 1500, string deviceName = "")
    {
        if (proto.Offset < 1) return null;

        foreach (var iface in ifaces)
        {
            if (iface.InputLength <= proto.Offset) continue;

            using var dev = new HidDevice(iface.Path, write: false);
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            byte[] readBuf = new byte[Math.Max(64, (int)iface.InputLength)];

            var seenCounts = new Dictionary<byte, int>();
            while (DateTime.UtcNow < deadline)
            {
                if (dev.TryReadInput(readBuf, 250, out int bytesRead))
                {
                    if (bytesRead > proto.Offset)
                    {
                        byte val = readBuf[proto.Offset];
                        if (val <= 100)
                        {
                            seenCounts[val] = seenCounts.GetValueOrDefault(val) + 1;
                            if (seenCounts[val] >= 2)
                            {
                                return Reading.Success(
                                    name: deviceName,
                                    level: val,
                                    source: "被动监听输入报告",
                                    detail: $"连续报告 {Convert.ToHexString(readBuf.AsSpan(0, Math.Min(8, bytesRead)))}",
                                    raw: readBuf[..bytesRead]);
                            }
                        }
                    }
                }
            }
        }

        return null;
    }

    public static (bool Ok, string Message) ValidateProtocol(ProtocolConfig proto, int vid, int pid, int expectedLevel)
    {
        var ifaces = HidEnumerator.Enumerate().Where(d => d.Vid == vid && d.Pid == pid).ToList();
        if (ifaces.Count == 0)
        {
            return (false, "未找到目标设备的 HID 接口");
        }

        var reading = Execute(ifaces, proto);
        if (reading == null || !reading.Ok || !reading.Level.HasValue)
        {
            // 尝试被动监听一次
            reading = Listen(ifaces, proto, 1500);
        }

        if (reading == null || !reading.Ok || !reading.Level.HasValue)
        {
            return (false, "回读验证失败，设备未响应电量请求");
        }

        if (Math.Abs(reading.Level.Value - expectedLevel) <= 2)
        {
            return (true, $"验证成功，回读电量为 {reading.Level.Value}%");
        }

        return (false, $"回读电量为 {reading.Level.Value}%，与输入的 {expectedLevel}% 不符");
    }
}
