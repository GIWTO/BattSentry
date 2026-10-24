using System.Buffers.Binary;

namespace BattSentry.Core.Protocols;

public sealed record PcapFrame(byte Endpoint, byte Transfer, byte[] Payload);

public static class PcapParser
{
    private static readonly HashSet<ushort> DescriptorPrefixes =
    [
        0x0112, // 设备描述符 12 01 (小端序)
        0x0209, // 配置描述符 09 02
        0x0409, // 接口描述符 09 04
        0x0507, // 端点描述符 07 05
        0x2109, // HID 描述符 09 21
        0x0105, // 报告描述符：通用桌面 05 01
        0x0c05, // 报告描述符：消费控制 05 0C
        0x0006  // 报告描述符：厂商页 06 00
    ];

    public static IEnumerable<(ushort Bus, ushort Dev, byte Ep, byte Transfer, byte[] Payload)> IterPackets(string filePath)
    {
        if (!File.Exists(filePath)) yield break;

        using var stream = File.OpenRead(filePath);
        byte[] head = new byte[24];
        if (stream.Read(head) < 24) yield break;

        byte[] pktHeader = new byte[16];
        while (stream.Read(pktHeader) == 16)
        {
            uint inclLen = BinaryPrimitives.ReadUInt32LittleEndian(pktHeader.AsSpan(8, 4));
            if (inclLen == 0 || inclLen > 64 * 1024 * 1024) yield break;

            byte[] pkt = new byte[inclLen];
            if (stream.Read(pkt) < inclLen) yield break;
            if (pkt.Length < 27) continue;

            ushort hlen = BinaryPrimitives.ReadUInt16LittleEndian(pkt.AsSpan(0, 2));
            if (hlen < 27 || hlen > 600 || pkt.Length < hlen) continue;

            uint dlen = BinaryPrimitives.ReadUInt32LittleEndian(pkt.AsSpan(23, 4));
            if (hlen + dlen > pkt.Length) continue;

            ushort bus = BinaryPrimitives.ReadUInt16LittleEndian(pkt.AsSpan(17, 2));
            ushort dev = BinaryPrimitives.ReadUInt16LittleEndian(pkt.AsSpan(19, 2));
            byte ep = pkt[21];
            byte transfer = pkt[22];

            byte[] payload = new byte[dlen];
            Array.Copy(pkt, hlen, payload, 0, dlen);

            yield return (bus, dev, ep, transfer, payload);
        }
    }

    public static Dictionary<(ushort Bus, ushort Dev), (int Vid, int Pid)> ScanDeviceMap(string filePath)
    {
        var map = new Dictionary<(ushort Bus, ushort Dev), (int Vid, int Pid)>();
        foreach (var (bus, dev, _, _, payload) in IterPackets(filePath))
        {
            if (payload.Length < 12) continue;
            for (int i = 0; i <= payload.Length - 12; i++)
            {
                // 查找 USB 设备描述符 bLength=18, bDescriptorType=1
                if (payload[i] == 18 && payload[i + 1] == 1)
                {
                    int vid = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(i + 8, 2));
                    int pid = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(i + 10, 2));
                    if (vid != 0 && pid != 0)
                    {
                        map[(bus, dev)] = (vid, pid);
                    }
                    break;
                }
            }
        }
        return map;
    }

    public static List<PcapFrame> ExtractReports(string filePath, int targetVid = 0, int targetPid = 0)
    {
        var map = ScanDeviceMap(filePath);
        HashSet<(ushort, ushort)>? targetDevs = null;
        if (targetVid != 0)
        {
            targetDevs = map.Where(kv => kv.Value == (targetVid, targetPid)).Select(kv => kv.Key).ToHashSet();
        }

        var frames = new List<PcapFrame>();
        foreach (var (bus, dev, ep, transfer, payload) in IterPackets(filePath))
        {
            if (targetDevs != null && !targetDevs.Contains((bus, dev)))
            {
                continue;
            }

            if (payload.Length < 4) continue;

            // HID SET_REPORT 控制传输：把报告本体作为 OUT 帧
            if (ep == 0 && payload.Length >= 10 && payload[0] == 0x21 && payload[1] == 0x09)
            {
                ushort wlen = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(6, 2));
                if (8 + wlen <= payload.Length)
                {
                    byte[] report = payload[8..(8 + wlen)];
                    if (report.Length >= 3)
                    {
                        frames.Add(new PcapFrame(0x02, 1, report));
                    }
                    continue;
                }
            }

            // 过滤噪声（高频鼠标相对移动/滚轮短报文，通常 <= 8 字节）
            if ((ep & 0x80) != 0 && payload.Length <= 8)
            {
                continue;
            }

            // 过滤全 0 报文
            if (payload.All(b => b == 0))
            {
                continue;
            }

            // 过滤标准控制 setup 和描述符
            if (ep == 0x80 && IsDescriptorOrControl(payload))
            {
                continue;
            }

            frames.Add(new PcapFrame(ep, transfer, payload));
        }

        return frames;
    }

    private static bool IsDescriptorOrControl(byte[] d)
    {
        if (d.Length >= 2)
        {
            ushort prefix = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(0, 2));
            if (DescriptorPrefixes.Contains(prefix)) return true;
        }

        // 字符串描述符
        if (d.Length >= 2 && d[1] == 0x03 && d[0] == d.Length) return true;

        // 标准控制 Setup
        if (d.Length == 8 && d[0] == 0x80 && d[1] == 0x06) return true;

        return false;
    }
}
