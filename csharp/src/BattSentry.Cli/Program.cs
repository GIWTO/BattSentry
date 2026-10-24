using BattSentry.Core;
using BattSentry.Core.Hid;
using BattSentry.Core.Protocols;

namespace BattSentry.Cli;

internal static class Program
{
    private static void Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        if (args.Length == 0 || args[0] is "-o" or "--once")
        {
            ReadOnce();
            return;
        }

        string cmd = args[0].ToLowerInvariant();
        switch (cmd)
        {
            case "--list" or "-l":
                ListHidDevices();
                break;

            case "--pcap" when args.Length >= 3:
                TestPcap(args[1], int.Parse(args[2]));
                break;

            default:
                PrintUsage();
                break;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("=== BattSentry CLI (C# .NET 10 Native AOT) ===");
        Console.WriteLine("用法:");
        Console.WriteLine("  BattSentry.Cli.exe                 # 自动扫描并打印外设电量");
        Console.WriteLine("  BattSentry.Cli.exe --once          # 读取当前设备电量并打印");
        Console.WriteLine("  BattSentry.Cli.exe --list          # 列出所有 HID 接口及详细参数");
        Console.WriteLine("  BattSentry.Cli.exe --pcap <f> <l>  # 对抓包文件执行差分推断");
    }

    private static void ListHidDevices()
    {
        Console.WriteLine("正在枚举系统 HID 接口...");
        var list = HidEnumerator.Enumerate();
        Console.WriteLine($"找到 {list.Count} 个 HID 接口:\n");

        foreach (var dev in list)
        {
            string batteryHint = "";
            if (dev.Vid == LogitechHidppReader.LogitechVid && dev.OutputLength >= 7)
            {
                var reading = LogitechHidppReader.TryRead(dev);
                if (reading != null && reading.Ok && reading.Level.HasValue)
                {
                    batteryHint = $" [★ 读到电量: {reading.Level}% - {reading.Source}]";
                }
            }
            else if (dev.OutputLength >= 17)
            {
                var atk = AtkDragonflyReader.TryRead(dev);
                if (atk != null && atk.Ok && atk.Level.HasValue)
                {
                    batteryHint = $" [★ 读到电量: {atk.Level}% - {atk.Source}]";
                }
            }

            Console.WriteLine($"[{dev.Vid:X4}:{dev.Pid:X4}] UP={dev.UsagePage:X4} U={dev.Usage:X4} | In={dev.InputLength} Out={dev.OutputLength} Feat={dev.FeatureLength} | {dev.Product} ({dev.Manufacturer}){batteryHint}");
        }
    }

    private static void ReadOnce()
    {
        var mgr = new DeviceManager();
        Console.WriteLine("正在读取系统外设电量...\n");

        var results = mgr.RefreshAll();

        if (results.Count == 0)
        {
            Console.WriteLine("未找到支持的 2.4G 外设，请确保接收器已插好或开启鼠标电源。");
            return;
        }

        foreach (var (key, r) in results)
        {
            if (r.Ok)
            {
                string suffix = r.Stale ? $"；{r.Detail}" : $"（{r.Source}）";
                Console.WriteLine($"🔋 {r.Name}：{r.Level}% {suffix}");
            }
            else
            {
                Console.WriteLine($"⚠️ {r.Name}：{r.Status}（{r.Detail}）");
            }
        }
    }

    private static void TestPcap(string file, int level)
    {
        Console.WriteLine($"正在分析抓包文件: {file}，目标电量: {level}%...");
        var frames = PcapParser.ExtractReports(file);
        Console.WriteLine($"已提取 {frames.Count} 个有效 HID 报告帧");

        var res = ProtocolInferer.InferSingle(level, frames);
        Console.WriteLine($"推断状态: {res.Status}");
        Console.WriteLine($"说明: {res.Message}");

        if (res.Protocol != null)
        {
            Console.WriteLine($"电量字节偏移 (Offset): {res.Protocol.Offset}");
            Console.WriteLine($"提取到的候选请求帧数: {res.Protocol.Requests?.Count ?? 0}");
        }
    }
}
