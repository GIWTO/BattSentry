using BattSentry.Core.Hid;
using BattSentry.Core.Models;

namespace BattSentry.Core.Protocols;

/// <summary>
/// 国产 VXE / VGN / ATK 蜻蜓 (Dragonfly) 系列无线鼠标原生协议解析器
/// 支持 ATK1 (17字节校验和) 与 ATK2 (64字节特性帧)
/// </summary>
public static class AtkDragonflyReader
{
    // 常见 VGN / ATK / VXE 蜻蜓鼠标 VID: 0x373B, 0x248A, 0x258A 等
    private static readonly byte[] Atk2Payload = [0x7D, 0x72, 0x02, 0x00, 0x01, 0x07, 0x01];

    public static Reading? TryRead(HidIface iface)
    {
        // 蜻蜓鼠标通常通过 UsagePage 0xFF05 (64字节) 或 0xFF02 (17字节) 通讯
        bool isAtk2Candidate = iface.OutputLength >= 64 && (iface.UsagePage == 0xFF05 || iface.UsagePage >= 0xFF00);
        bool isAtk1Candidate = iface.OutputLength >= 17 && (iface.UsagePage == 0xFF02 || iface.UsagePage >= 0xFF00);

        if (!isAtk2Candidate && !isAtk1Candidate)
        {
            return null;
        }

        using var dev = new HidDevice(iface.Path, write: true);
        if (!dev.CanWrite) return null;

        // 1. 优先尝试 ATK 协议 2 (新版蜻蜓 / MAD60 / A9 / 64字节协议)
        if (iface.OutputLength >= 64)
        {
            var r2 = TryReadAtk2(dev, iface);
            if (r2 != null && r2.Ok) return r2;
        }

        // 2. 尝试 ATK 协议 1 (经典蜻蜓 F1 / F1 Pro / R1 / 17字节 0x55 校验和协议)
        if (iface.OutputLength >= 17)
        {
            var r1 = TryReadAtk1(dev, iface);
            if (r1 != null && r1.Ok) return r1;
        }

        return null;
    }

    private static Reading? TryReadAtk2(HidDevice dev, HidIface iface)
    {
        byte[] req = new byte[Math.Max(64, (int)iface.OutputLength)];
        req[0] = 0x08; // Report ID
        Array.Copy(Atk2Payload, 0, req, 1, Atk2Payload.Length);

        byte[] readBuf = new byte[Math.Max(64, (int)iface.InputLength)];

        for (int retry = 0; retry < 2; retry++)
        {
            dev.Drain();
            if (!dev.WriteOutput(req)) return null;

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(500);
            while (DateTime.UtcNow < deadline)
            {
                if (dev.TryReadInput(readBuf, 100, out int bytesRead))
                {
                    // 回复特征：长度 > 7，rep[1] == 0x72 且 rep[5] == 0x07，电量在 rep[7]
                    if (bytesRead > 7 && readBuf[1] == 0x72 && readBuf[5] == 0x07)
                    {
                        byte level = Math.Clamp(readBuf[7], (byte)0, (byte)100);
                        string prodName = string.IsNullOrWhiteSpace(iface.Product) ? "VXE 蜻蜓无线鼠标" : iface.Product;
                        return Reading.Success(
                            name: prodName,
                            level: level,
                            source: "ATK 协议 2 (64B)",
                            detail: "正常连接",
                            raw: readBuf[..bytesRead]);
                    }
                }
            }
        }

        return null;
    }

    private static Reading? TryReadAtk1(HidDevice dev, HidIface iface)
    {
        // 17 字节请求命令: ReportID(0x08) + [0x04, 0x00...14个0] + 校验字节
        byte[] cmd = new byte[16];
        cmd[0] = 0x04;
        cmd[15] = CalculateAtk1Checksum(0x08, cmd);

        byte[] req = new byte[Math.Max(17, (int)iface.OutputLength)];
        req[0] = 0x08;
        Array.Copy(cmd, 0, req, 1, 16);

        byte[] readBuf = new byte[Math.Max(64, (int)iface.InputLength)];

        for (int retry = 0; retry < 2; retry++)
        {
            dev.Drain();
            if (!dev.WriteOutput(req)) return null;

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(500);
            while (DateTime.UtcNow < deadline)
            {
                if (dev.TryReadInput(readBuf, 100, out int bytesRead))
                {
                    // 校验 ATK1 回复合规性
                    if (bytesRead >= 17 && readBuf[0] == 0x08 && readBuf[1] == 0x04)
                    {
                        int sum = 0;
                        for (int i = 0; i < 17; i++) sum += readBuf[i];
                        if ((sum & 0xFF) == 0x55)
                        {
                            byte level = Math.Clamp(readBuf[6], (byte)0, (byte)100);
                            bool wired = readBuf[7] != 0;
                            string status = wired ? "有线充电中" : "无线放电中";
                            string prodName = string.IsNullOrWhiteSpace(iface.Product) ? "VXE 蜻蜓无线鼠标" : iface.Product;

                            var reading = Reading.Success(
                                name: prodName,
                                level: level,
                                source: "ATK 协议 1 (17B / 0x55校验)",
                                detail: status,
                                raw: readBuf[..bytesRead]);
                            reading.Charging = wired;
                            return reading;
                        }
                    }
                }
            }
        }

        return null;
    }

    private static byte CalculateAtk1Checksum(byte reportId, byte[] cmd)
    {
        int total = reportId;
        for (int i = 0; i < 15; i++)
        {
            total += cmd[i];
        }
        return (byte)((0x55 - (total & 0xFF)) & 0xFF);
    }
}
