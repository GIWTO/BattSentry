# BattSentry · 电量哨兵

> Windows 10/11 极致轻量 · 原生免驱无线外设电量托盘工具（纯原生 C17 + Win32 + Win11 DWM Mica，本体仅 **192 KB**，常驻内存 **< 2 MB**）。
> 支持 **罗技 Lightspeed / 优联全系列**、**国产 VXE / VGN / ATK 蜻蜓全系列**、**标准 HID 电池设备** 全自动即插即用毫秒级秒读电量！

---

## ✨ 核心特性

- 🪶 **百倍级超低内存与微米体积**：零托管运行时、零 WinUI/Electron/GDI+ 重型框架，本体仅 **192 KB**，常驻物理私有内存 **< 1.2 MB**（无安全注入干净系统 < 0.5 MB），面板隐藏即销毁归还全部绘图内存；
- ⚡ **双通道毫秒级协议直读**：
  - **罗技全系列**：HID++ 2.0 统一电池 `0x1004` / 端电压 `0x1001`（内置官方 100 阶 Li-Po 标定表 + AA 碱性干电池分段插值）/ 状态 `0x1000` 与 HID++ 1.0；采用 `WaitForMultipleObjects` 长短报文双通道并发收帧 + `ChannelHint` 快速直达 + `HidD_FlushQueue`，唤醒读取低至 **< 10 ms**；
  - **国产蜻蜓全系列**：ATK 17 字节 `0x55` 校验和协议 (F1/R1) 与 64 字节特性协议 (A9/MAD60)；
  - **标准 HID & 自定义抓包协议**：支持 Windows 标准 Battery UsagePage，内置手动录入 (WebHID) 与 USBPcap 单遍差分推断向导；
- 🔄 **毫秒级硬件热插拔感应**：监听 Windows `WM_DEVICECHANGE` 广播，插拔接收器瞬时刷新托盘电量；
- 🏷️ **托盘直显外设型号**：自动过滤 `USB Receiver` / `USB 输入设备` 等通用串，罗技设备经 HID++ 2.0 `0x0005` 特性直读真实型号（如 `G304 Lightspeed` / `PRO X SUPERLIGHT`），支持多外设独立托盘图标与用户自定义重命名；
- 🔋 **低电量闪烁提醒**：电量 ≤ **20%** 时托盘图标在「SDF 抗锯齿电量环」与「红色感叹号」间平滑闪烁并弹出一次系统通知，面板开关与托盘右键菜单双向同步持久化；
- 🎨 **Windows 11 原生 Fluent 质感**：原生 DWM Mica 材质、平滑圆角卡片、自动跟随系统深浅色与 `PerMonitorV2` 高分屏自适应；
- 📦 **极简交付**：
  - 标准图形安装包：[BattSentry-Setup.exe](BattSentry-Setup.exe)（约 **2.1 MB**，Inno Setup LZMA2 压缩）
  - 绿色便携免安装包：[BattSentry-v1.0.0-windows-x64.zip](BattSentry-v1.0.0-windows-x64.zip)（仅 **143 KB**）
  - 原生命令行工具：[BattSentry.Cli.exe](BattSentry.Cli.exe)（仅 **127 KB**）

---

## 🚀 快速使用

### 1. 标准安装包 (推荐)
直接运行根目录的 **`BattSentry-Setup.exe`**，一键免提权安装并自动创建桌面快捷方式与开机自启。

### 2. 命令行工具 (127 KB 原生秒开)
```powershell
# 自动探测当前连接的无线外设并打印电量
.\BattSentry.Cli.exe

# 枚举系统所有 HID 接口详细参数
.\BattSentry.Cli.exe --list

# 对抓包文件执行差分推断
.\BattSentry.Cli.exe --pcap capture.pcap 85
```

### 3. 便携运行
解压 **`BattSentry-v1.0.0-windows-x64.zip`**（仅 2 个文件：`BattSentry.App.exe` + `app.ico`），双击即可运行。

---

## 📂 项目结构

```text
├── BattSentry-Setup.exe                 # Windows 标准图形安装包 (~2.1 MB)
├── BattSentry-v1.0.0-windows-x64.zip    # 绿色便携免安装包 (~143 KB)
├── BattSentry.Cli.exe                   # 纯原生命令行工具 (~127 KB)
├── native/                              # 纯原生 C17 + Win32 + Win11 DWM Mica 工程（默认交付）
│   ├── build.bat                        # 一键编译并打包全部产物
│   └── src/
│       ├── core.h                       # 核心模型与接口定义
│       ├── hid_win32.c                  # SetupAPI 按需动态枚举 + 双通道 WaitForMultipleObjects 异步 I/O
│       ├── protocols.c                  # 罗技 HID++ 2.0/1.0、ATK 双协议、抓包回放与单遍 PCAP 差分
│       ├── config_mgr.c                 # 零依赖 JSON 配置持久化、型号解析与设备管理
│       ├── icon_raster.c                # 零 GDI+ SDF 抗锯齿托盘图标光栅器
│       ├── ui_panel.c                   # Win11 原生 Mica 卡片面板与全套交互弹窗
│       ├── app_main.c                   # 多外设独立托盘管理与消息循环
│       └── cli_main.c                   # 极速原生 CLI 入口
└── csharp/                              # C# (.NET 10 + WinUI 3) 工程与 Inno Setup 安装脚本
    ├── BattSentry.slnx
    ├── installer.iss
    └── src/
```
