using System.Buffers;
using System.Buffers.Binary;
using BattSentry.Core.Models;

namespace BattSentry.Core.Protocols;

public sealed record PcapFrame(byte Endpoint, byte Transfer, byte[] Payload);
public enum InferStatus { Success, Ambiguous, NotFound }
public sealed record InferResult(InferStatus Status, ProtocolConfig? Protocol, string Message);

public static class PcapParser
{
    private static readonly HashSet<ushort> DescriptorPrefixes = [0x0112, 0x0209, 0x0409, 0x0507, 0x2109, 0x0105, 0x0C05, 0x0006];

    /// <summary>单遍大缓冲流式提取有效 HID 报告，使用 ArrayPool 零每包堆分配。</summary>
    public static List<PcapFrame> ExtractReports(string filePath, int targetVid = 0, int targetPid = 0)
    {
        var frames = new List<PcapFrame>();
        if (!File.Exists(filePath)) return frames;

        bool filter = targetVid != 0;
        var devMap = new Dictionary<(ushort, ushort), (int, int)>();
        var pending = filter ? new List<(ushort Bus, ushort Dev, PcapFrame Frame)>() : null;

        using var s = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        Span<byte> head = stackalloc byte[24], hdr = stackalloc byte[16];
        if (!ReadExact(s, head)) return frames;

        byte[] buf = ArrayPool<byte>.Shared.Rent(4096);
        try
        {
            while (ReadExact(s, hdr))
            {
                uint inclLen = BinaryPrimitives.ReadUInt32LittleEndian(hdr[8..12]);
                if (inclLen == 0 || inclLen > 64 * 1024 * 1024) break;
                if (inclLen > buf.Length) { ArrayPool<byte>.Shared.Return(buf); buf = ArrayPool<byte>.Shared.Rent((int)inclLen); }

                var pkt = buf.AsSpan(0, (int)inclLen);
                if (!ReadExact(s, pkt)) break;
                if (pkt.Length < 27) continue;

                ushort hlen = BinaryPrimitives.ReadUInt16LittleEndian(pkt[..2]);
                uint dlen = BinaryPrimitives.ReadUInt32LittleEndian(pkt[23..27]);
                if (hlen < 27 || hlen > 600 || hlen + dlen > pkt.Length || dlen == 0) continue;

                ushort bus = BinaryPrimitives.ReadUInt16LittleEndian(pkt[17..19]), dev = BinaryPrimitives.ReadUInt16LittleEndian(pkt[19..21]);
                byte ep = pkt[21], transfer = pkt[22];
                var payload = pkt.Slice(hlen, (int)dlen);

                if (filter && payload.Length >= 12)
                {
                    for (int i = 0; i <= payload.Length - 12; i++)
                        if (payload[i] == 18 && payload[i + 1] == 1)
                        {
                            int vid = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(i + 8, 2));
                            int pid = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(i + 10, 2));
                            if (vid != 0 && pid != 0) devMap[(bus, dev)] = (vid, pid);
                            break;
                        }
                }

                if (payload.Length < 4) continue;
                PcapFrame? frame = null;
                if (ep == 0 && payload.Length >= 10 && payload[0] == 0x21 && payload[1] == 0x09)
                {
                    ushort wlen = BinaryPrimitives.ReadUInt16LittleEndian(payload[6..8]);
                    if (wlen >= 3 && 8 + wlen <= payload.Length) frame = new PcapFrame(0x02, 1, payload.Slice(8, wlen).ToArray());
                }
                else if (((ep & 0x80) == 0 || payload.Length > 8) && payload.ContainsAnyExcept((byte)0) && !(ep == 0x80 && IsDescriptorOrControl(payload)))
                {
                    frame = new PcapFrame(ep, transfer, payload.ToArray());
                }

                if (frame == null) continue;
                if (!filter) frames.Add(frame);
                else pending!.Add((bus, dev, frame));
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }

        if (pending != null)
            foreach (var (bus, dev, frame) in pending)
                if (devMap.TryGetValue((bus, dev), out var vp) && vp == (targetVid, targetPid)) frames.Add(frame);

        return frames;
    }

    private static bool ReadExact(Stream s, Span<byte> dest)
    {
        for (int total = 0; total < dest.Length;)
        {
            int n = s.Read(dest[total..]);
            if (n <= 0) return false;
            total += n;
        }
        return true;
    }

    private static bool IsDescriptorOrControl(ReadOnlySpan<byte> d) =>
        (d.Length >= 2 && (DescriptorPrefixes.Contains(BinaryPrimitives.ReadUInt16LittleEndian(d[..2])) || (d[1] == 0x03 && d[0] == d.Length)))
        || (d.Length == 8 && d[0] == 0x80 && d[1] == 0x06);
}

public static class ProtocolInferer
{
    public static InferResult InferSingle(int level, List<PcapFrame> frames)
    {
        if (level is < 0 or > 100) return new(InferStatus.NotFound, null, "电量数值超出有效范围 (0-100)");
        var (ins, outs) = SplitFrames(frames);
        if (ins.Count == 0 || outs.Count == 0) return new(InferStatus.NotFound, null, "抓包中没有找到足够的输入或输出 HID 报文");

        var offsets = new HashSet<int>();
        foreach (var (_, d) in ins)
            for (int off = 1, lim = Math.Min(d.Length, 64); off < lim; off++)
                if (d[off] == level) offsets.Add(off);

        return offsets.Count switch
        {
            0 => new(InferStatus.NotFound, null, "抓包报文中未找到与所填电量匹配的字节"),
            > 1 => new(InferStatus.Ambiguous, null, "存在多个字节符合当前电量，请换一个相差 10% 以上的电量再抓一次"),
            _ => BuildSuccess(offsets.First(), ins, outs, level, $"成功推断电量偏移量为第 {offsets.First()} 字节")
        };
    }

    public static InferResult InferTwo(int levelA, List<PcapFrame> framesA, int levelB, List<PcapFrame> framesB)
    {
        if (levelA == levelB) return new(InferStatus.Ambiguous, null, "两次抓包电量相同，无法进行差分计算");
        var (insA, _) = SplitFrames(framesA);
        var (insB, outsB) = SplitFrames(framesB);

        int delta = levelB - levelA;
        var cands = new List<int>();
        for (int off = 1; off < 64; off++)
        {
            var valsA = insA.Where(x => x.Data.Length > off).Select(x => (int)x.Data[off]).ToHashSet();
            if (valsA.Count > 0 && insB.Any(x => x.Data.Length > off && valsA.Contains(x.Data[off] - delta))) cands.Add(off);
        }

        return cands.Count switch
        {
            0 => new(InferStatus.NotFound, null, "未在两次抓包中找到差值与电量变化一致的字节"),
            > 1 => new(InferStatus.Ambiguous, null, "找到多个差值匹配的候选位置，请在电量差异更大时重新抓取"),
            _ => BuildSuccess(cands[0], insB, outsB, levelB, $"差分匹配成功，电量偏移量为第 {cands[0]} 字节")
        };
    }

    private static InferResult BuildSuccess(int offset, List<(int Index, byte[] Data)> ins, List<(int Index, byte[] Data)> outs, int level, string msg)
    {
        var reqs = new List<byte[]>();
        int outIdx = 0, lastOutIdx = -1;
        byte[]? lastOut = null;

        foreach (var (idx, d) in ins)
        {
            while (outIdx < outs.Count && outs[outIdx].Index < idx) { lastOutIdx = outs[outIdx].Index; lastOut = outs[outIdx].Data; outIdx++; }
            if (d.Length > offset && d[offset] == level && lastOut != null && idx - lastOutIdx <= 80 && !reqs.Any(r => r.AsSpan().SequenceEqual(lastOut)))
                reqs.Add(lastOut);
        }
        if (reqs.Count == 0) reqs.AddRange(outs.Take(6).Select(o => o.Data));

        return new(InferStatus.Success, new ProtocolConfig { Kind = "captured", Offset = offset, Requests = [.. reqs.Take(6).Select(Convert.ToHexString)] }, msg);
    }

    private static (List<(int Index, byte[] Data)> Ins, List<(int Index, byte[] Data)> Outs) SplitFrames(List<PcapFrame> frames)
    {
        var ins = new List<(int, byte[])>();
        var outs = new List<(int, byte[])>();
        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            if ((f.Endpoint & 0x80) != 0 && f.Payload.Length >= 4) ins.Add((i, f.Payload));
            else if (f.Endpoint != 0 && f.Payload.Length >= 3) outs.Add((i, f.Payload));
        }
        return (ins, outs);
    }
}
