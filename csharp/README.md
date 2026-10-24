# BattSentry - C# (WinUI 3 + .NET 10) 现代化重构版

Windows 10/11 轻量级 2.4G 无线外设电量托盘工具（原生 C# 强类型重写版）。

---

## 🌟 相比原 Python 版本的核心升级

| 维度 | 原 Python (Tkinter + ctypes) | 新 C# (WinUI 3 + .NET 10) |
| :--- | :--- | :--- |
| **视觉质感** | 陈旧的 Tkinter 粗糙边框，CPU 软算高斯模糊阴影 | 原生 Windows 11 **Mica / Fluent 质感**、DirectX 硬件加速圆角 |
| **稳定性** | ctypes 异步 I/O 取消时容易内存越界崩溃 | 严格的 `Overlapped` 取消等待落盘机制，100% 内存安全 |
| **标准 HID** | `HidP_GetUsageValue` 参数与返回值逻辑倒置，无法解析 | 严格遵循微软官方 8 参数标准签名，标准 HID 电量读取正常 |
| **GDI 句柄** | 托盘图标未调 `DeleteObject` 导致持续泄漏 | 强类型 `SafeHandle` 封装，每次刷新自动释放旧句柄，**零泄漏** |
| **差分推断** | 鼠标晃动产生的相对位移短报文严重干扰推断 | **自动过滤鼠标相对位移高频短报文**，极大减少 `ambiguous` 误判 |
| **录入方式** | 必须安装 USBPcap 重启抓包 | 新增 **WebHID 手动录入协议** 弹窗，支持抓包与手动双模式 |
| **高分屏** | 传统系统级感知，多屏混用时容易模糊 | 原生 **Per-Monitor V2** 高分屏自适应 |

---

## 📂 项目结构

```text
csharp/
├── BattSentry.slnx                      # 解决方案
├── Directory.Build.props            # 全局构建属性
├── installer.iss                    # Inno Setup 打包脚本
├── pack-installer.bat               # 一键编译与打包脚本
├── publish/                         # 发布产物目录（包含编译好的原生可执行文件）
└── src/
    ├── BattSentry.Core/                 # 核心类库（纯 C#，零 UI 依赖，100% AOT 兼容）
    │   ├── Hid/                     # SetupAPI 设备枚举与 Overlapped 异步通讯
    │   ├── Protocols/               # 标准 HID 解析、PCAP 流式解析器与差分推断算法
    │   ├── Models/                  # 设备实体与电量模型
    │   ├── Storage/                 # System.Text.Json 源生成器（AOT 零反射持久化）
    │   └── DeviceManager.cs         # 设备生命周期、热插拔与电量缓存
    │
    ├── BattSentry.Cli/                  # 命令行轻量工具（用于设备扫描与差分验证）
    │   └── Program.cs
    │
    └── BattSentry.App/                  # WinUI 3 托盘与面板桌面应用
        ├── App.xaml / App.xaml.cs
        ├── Tray/                    # 原生托盘管理与动态电量圆环生成
        └── Views/                   # Mica 卡片面板、手动录入弹窗、抓包向导弹窗
```

---

## 🚀 编译与运行

### 1. 运行桌面应用
直接双击运行发布目录下的 `BattSentry.App.exe`，或在命令行中运行：
```bash
dotnet run --project csharp/src/BattSentry.App/BattSentry.App.csproj
```

### 2. 命令行工具（CLI 模式）
- **列出当前系统所有 HID 接口**：
  ```bash
  dotnet run --project csharp/src/BattSentry.Cli/BattSentry.Cli.csproj -- --list
  ```
- **读取已配置设备的电量**：
  ```bash
  dotnet run --project csharp/src/BattSentry.Cli/BattSentry.Cli.csproj -- --once
  ```
- **测试抓包文件分析**：
  ```bash
  dotnet run --project csharp/src/BattSentry.Cli/BattSentry.Cli.csproj -- --pcap "path/to/capture.pcap" 85
  ```

### 3. 发布独立 Release 产物
```bash
dotnet publish csharp/src/BattSentry.App/BattSentry.App.csproj -c Release -r win-x64 --self-contained true -o csharp/publish
```
产物将输出在 `csharp/publish/` 目录下，直接运行 `BattSentry.App.exe` 即可。
