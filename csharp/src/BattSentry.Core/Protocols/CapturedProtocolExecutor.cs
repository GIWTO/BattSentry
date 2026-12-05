using BattSentry.Core.Hid;
using BattSentry.Core.Models;

namespace BattSentry.Core.Protocols;

public static class CapturedProtocolExecutor
{
    public static Reading? Execute(List<HidIface> ifaces, ProtocolConfig proto, string deviceName = "")
    {
        if (proto.Offset < 1 || proto.Requests is not { Count: > 0 }) return null;

        var reqList = new List<byte[]>(proto.Requests.Count);
        foreach (string hex in proto.Requests)
        {
            try
            {
                byte[] b = Convert.FromHexString(hex.Replace(" ", ""));
                if (b.Length >= 2) reqList.Add(b);
            }
            catch { }
        }
        if (reqList.Count == 0) return null;

        foreach (byte[] req in reqList)
        {
            foreach (var iface in ifaces)
            {
                if (iface.OutputLength < req.Length || iface.InputLength <= proto.Offset) continue;

                using var dev = new HidDevice(iface.Path, write: true);
                if (!dev.CanWrite) continue;

                byte[] outBuf = new byte[Math.Max(iface.OutputLength, req.Length)];
                req.CopyTo(outBuf, 0);

                dev.FlushInput();
                if (!dev.WriteOutput(outBuf)) continue;

                var r = ReadMatching(dev, iface.InputLength, proto.Offset, 800, 1, deviceName, "抓包协议", "回复");
                if (r != null) return r;
            }
        }
        return null;
    }

    public static Reading? Listen(List<HidIface> ifaces, ProtocolConfig proto, int timeoutMs = 1200, string deviceName = "")
    {
        if (proto.Offset < 1) return null;
        foreach (var iface in ifaces)
        {
            if (iface.InputLength <= proto.Offset) continue;
            using var dev = new HidDevice(iface.Path, write: false);
            var r = ReadMatching(dev, iface.InputLength, proto.Offset, timeoutMs, 2, deviceName, "被动监听输入报告", "连续报告");
            if (r != null) return r;
        }
        return null;
    }

    private static Reading? ReadMatching(HidDevice dev, int inputLen, int offset, int timeoutMs, int minCount, string name, string source, string prefix)
    {
        byte[] buf = new byte[Math.Max(64, inputLen)];
        Dictionary<byte, int>? counts = minCount > 1 ? new() : null;
        long deadline = Environment.TickCount64 + timeoutMs;

        while (true)
        {
            int rem = (int)(deadline - Environment.TickCount64);
            if (rem <= 0 || !dev.TryReadInput(buf, rem, out int n)) return null;
            if (n <= offset || buf[offset] > 100) continue;

            byte val = buf[offset];
            if (counts != null)
            {
                int c = counts.GetValueOrDefault(val) + 1;
                counts[val] = c;
                if (c < minCount) continue;
            }

            return Reading.Success(name, val, source, $"{prefix} {Convert.ToHexString(buf.AsSpan(0, Math.Min(8, n)))}", buf[..n]);
        }
    }

    public static (bool Ok, string Message) ValidateProtocol(ProtocolConfig proto, int vid, int pid, int expectedLevel)
    {
        var ifaces = HidEnumerator.Enumerate().Where(d => d.Vid == vid && d.Pid == pid).ToList();
        if (ifaces.Count == 0) return (false, "未找到目标设备的 HID 接口");

        var r = Execute(ifaces, proto) ?? Listen(ifaces, proto, 1200);
        if (r is not { Ok: true, Level: int lv }) return (false, "回读验证失败，设备未响应电量请求");

        if (expectedLevel <= 0 || Math.Abs(lv - expectedLevel) <= 2)
            return (true, $"验证成功，回读电量为 {lv}%");
        return (false, $"回读电量为 {lv}%，与输入的 {expectedLevel}% 不符");
    }
}
