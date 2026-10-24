using BattSentry.Core.Models;

namespace BattSentry.Core.Protocols;

public enum InferStatus
{
    Success,
    Ambiguous,
    NotFound
}

public sealed record InferResult(InferStatus Status, ProtocolConfig? Protocol, string Message);

public static class ProtocolInferer
{
    public static InferResult InferSingle(int level, List<PcapFrame> frames)
    {
        if (level < 0 || level > 100)
        {
            return new InferResult(InferStatus.NotFound, null, "电量数值超出有效范围 (0-100)");
        }

        var (ins, outs) = SplitFrames(frames);
        if (ins.Count == 0 || outs.Count == 0)
        {
            return new InferResult(InferStatus.NotFound, null, "抓包中没有找到足够的输入或输出 HID 报文");
        }

        var matchOffsets = new HashSet<int>();
        foreach (var (_, d) in ins)
        {
            for (int off = 1; off < Math.Min(d.Length, 64); off++)
            {
                if (d[off] == level)
                {
                    matchOffsets.Add(off);
                }
            }
        }

        if (matchOffsets.Count == 0)
        {
            return new InferResult(InferStatus.NotFound, null, "抓包报文中未找到与所填电量匹配的字节");
        }

        if (matchOffsets.Count > 1)
        {
            return new InferResult(InferStatus.Ambiguous, null, "存在多个字节符合当前电量，请换一个相差 10% 以上的电量再抓一次");
        }

        int targetOffset = matchOffsets.First();
        var requests = ExtractRequests(frames, ins, outs, targetOffset, level);

        var proto = new ProtocolConfig
        {
            Kind = "captured",
            Offset = targetOffset,
            Requests = requests.Select(r => Convert.ToHexString(r)).Take(6).ToList()
        };

        return new InferResult(InferStatus.Success, proto, $"成功推断电量偏移量为第 {targetOffset} 字节");
    }

    public static InferResult InferTwo(int levelA, List<PcapFrame> framesA, int levelB, List<PcapFrame> framesB)
    {
        if (levelA == levelB)
        {
            return new InferResult(InferStatus.Ambiguous, null, "两次抓包电量相同，无法进行差分计算");
        }

        var (insA, outsA) = SplitFrames(framesA);
        var (insB, outsB) = SplitFrames(framesB);

        int delta = levelB - levelA;
        var candidates = new List<int>();

        for (int off = 1; off < 64; off++)
        {
            var valuesA = insA.Where(x => x.Data.Length > off).Select(x => (int)x.Data[off]).ToHashSet();
            var valuesB = insB.Where(x => x.Data.Length > off).Select(x => (int)x.Data[off]).ToHashSet();

            if (valuesA.Any(va => valuesB.Any(vb => (vb - va) == delta)))
            {
                candidates.Add(off);
            }
        }

        if (candidates.Count == 0)
        {
            return new InferResult(InferStatus.NotFound, null, "未在两次抓包中找到差值与电量变化一致的字节");
        }

        if (candidates.Count > 1)
        {
            return new InferResult(InferStatus.Ambiguous, null, "找到多个差值匹配的候选位置，请在电量差异更大时重新抓取");
        }

        int bestOffset = candidates[0];
        var requests = ExtractRequests(framesB, insB, outsB, bestOffset, levelB);

        var proto = new ProtocolConfig
        {
            Kind = "captured",
            Offset = bestOffset,
            Requests = requests.Select(r => Convert.ToHexString(r)).Take(6).ToList()
        };

        return new InferResult(InferStatus.Success, proto, $"差分匹配成功，电量偏移量为第 {bestOffset} 字节");
    }

    private static (List<(int Index, byte[] Data)> Ins, List<(int Index, byte[] Data)> Outs) SplitFrames(List<PcapFrame> frames)
    {
        var ins = new List<(int, byte[])>();
        var outs = new List<(int, byte[])>();

        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            if ((f.Endpoint & 0x80) != 0)
            {
                if (f.Payload.Length >= 4)
                {
                    ins.Add((i, f.Payload));
                }
            }
            else if (f.Endpoint != 0 && f.Payload.Length >= 3)
            {
                outs.Add((i, f.Payload));
            }
        }

        return (ins, outs);
    }

    private static List<byte[]> ExtractRequests(
        List<PcapFrame> frames,
        List<(int Index, byte[] Data)> ins,
        List<(int Index, byte[] Data)> outs,
        int offset,
        int level)
    {
        var reqs = new List<byte[]>();
        int outIdx = 0;
        byte[]? lastOut = null;
        int lastOutIndex = -1;

        foreach (var (idx, d) in ins)
        {
            while (outIdx < outs.Count && outs[outIdx].Index < idx)
            {
                lastOutIndex = outs[outIdx].Index;
                lastOut = outs[outIdx].Data;
                outIdx++;
            }

            if (d.Length <= offset || d[offset] != level) continue;

            if (lastOut != null && (idx - lastOutIndex <= 80))
            {
                if (!reqs.Any(r => r.AsSpan().SequenceEqual(lastOut)))
                {
                    reqs.Add(lastOut);
                }
            }
        }

        if (reqs.Count == 0)
        {
            reqs = outs.Select(o => o.Data).Take(6).ToList();
        }

        return reqs;
    }
}
