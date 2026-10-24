# BattSentry · 电量哨兵

> Windows 10/11 极简轻量 · 原生免驱无线外设电量托盘工具（C# WinUI 3 + Native AOT）。
> 支持 **罗技 Lightspeed / 优联全系列**、**国产 VXE / VGN / ATK 蜻蜓全系列**、**标准 HID 电池设备** 全自动即插即用秒读电量！

---

## ✨ 核心特性

- 🖱️ **全自动设备发现**：插上无线接收器即刻自动识别，无需手动选择底层接口，无需抓包填参；
- ⚡ **原生协议直读**：
  - **罗技全系列**：HID++ 2.0 (统一电池 `0x1004` / 状态 `0x1000`) 与 HID++ 1.0；
  - **国产蜻蜓全系列**：ATK 17 字节校验和协议 (F1/R1) 与 64 字节特性协议 (A9/MAD60)；
  - **标准 HID**：支持 Windows 标准 Battery UsagePage 报文；
- 🔄 **毫秒级硬件热插拔感应**：深度监听 Windows `WM_DEVICECHANGE` 广播，更换鼠标、插拔接收器瞬时刷新托盘电量；
- 🏷️ **托盘直显外设型号**：自动过滤 `USB Receiver` / `USB 输入设备` / `USB Composite Device` 等无意义通用串，罗技设备经 HID++ 2.0 `0x0005` 特性直读真实型号（如 `PRO X SUPERLIGHT`），多设备横向汇总；用户重命名优先于一切自动探测；
- 🔋 **低电量闪烁提醒**：电量低于 **20%** 时托盘图标在「电量环」与「红色感叹号」间闪烁，并弹出一次系统通知；面板开关与托盘右键菜单均可一键开启/关闭，状态持久化到配置；
- 🎨 **Windows 11 Fluent 质感**：原生 Mica 材质背景、平滑圆角卡片、`PerMonitorV2` 高分屏自适应无裁切；
- 🛡️ **内存与句柄 0 泄漏**：Win32 GDI 图标采用 `SafeHandle` RAII 机制，异步 Overlapped I/O 安全等待，杜绝闪退与内存上涨；
- 📦 **全套编译交付**：提供轻量 Windows 标准图形安装包（`BattSentry-Setup.exe`，约 18MB）、便携免安装包（`.zip`，约 25MB）以及纯 Native AOT 机器码工具（2.6MB）。

---

## 🚀 快速使用

### 1. 标准安装包 (推荐)
直接运行根目录的 **`BattSentry-Setup.exe`**，一键安装并自动创建桌面快捷方式与开机自启。

### 2. 命令行工具 (AOT 极速秒开)
```powershell
# 自动探测当前连接的无线外设并打印电量
.\BattSentry.Cli.exe

# 枚举系统所有 HID 接口详细参数
.\BattSentry.Cli.exe --list
```

### 3. 便携运行
解压 **`BattSentry-v1.0.0-windows-x64.zip`**，直接双击 `BattSentry.App.exe` 即可运行。

---

## 📂 项目结构

```text
├── BattSentry-Setup.exe                 # Windows 标准图形安装包
├── BattSentry-v1.0.0-windows-x64.zip     # 绿色便携免安装包
├── BattSentry.Cli.exe                   # 2.6MB 纯 Native AOT 命令行工具
└── csharp/                          # 完整 C# 源代码工程
    ├── BattSentry.slnx                  # 解决方案
    ├── installer.iss                    # Inno Setup 现代化轻量安装包脚本 (LZMA2 极限压缩)
    ├── pack-installer.bat               # 一键编译并打包脚本
    └── src/
        ├── BattSentry.Core/             # 核心库 (SetupAPI, HID, 罗技/蜻蜓协议, 设备管理)
        ├── BattSentry.App/              # WinUI 3 托盘与 Mica 卡片面板
        ├── BattSentry.Cli/              # Native AOT 极速命令行
        └── BattSentry.Installer/        # 现代化 Windows 安装向导源码
```
