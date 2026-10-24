using System.Runtime.InteropServices;
using BattSentry.App.Tray.Interop;
using BattSentry.Core.Models;

namespace BattSentry.App.Tray;

public sealed class TrayManager : IDisposable
{
    private const string WindowClassName = "BattSentry_TrayMessageWindow";

    /// <summary>低电量提醒阈值（百分比，低于等于该值触发提醒）。</summary>
    public const int LowBatteryThreshold = 20;

    /// <summary>闪烁节奏：亮/灭各 700ms。</summary>
    private const int BlinkIntervalMs = 700;

    private sealed class DeviceTrayItem
    {
        public required uint UId { get; init; }
        public required string DeviceKey { get; init; }
        public nint HIcon { get; set; }
        public bool IsAdded { get; set; }
        public bool WasLow { get; set; }
        public bool IsLow { get; set; }
        public Reading? LastReading { get; set; }
    }

    private nint _hwnd;
    private readonly Win32Tray.WndProcDelegate _wndProc;
    private readonly uint _taskbarCreatedMsg;
    private DateTime _lastHotplugTime = DateTime.MinValue;

    private readonly object _iconLock = new();
    private readonly System.Threading.Timer _blinkTimer;
    private volatile bool _blinkPhase;
    private bool _disposed;

    // 0 设备在线时的兜底占位图标 uID
    private const uint FallbackUId = 1;
    private uint _nextUId = 2;
    // 缓存 DeviceKey -> uID，保证外设重连时 uID 恒定，防止任务栏位置乱跳
    private readonly Dictionary<string, uint> _assignedUIds = new();
    private readonly Dictionary<string, DeviceTrayItem> _deviceIcons = new();

    private nint _fallbackHIcon = 0;
    private bool _fallbackAdded = false;
    private List<Reading>? _lastAllReadings;

    public event Action? OnTogglePanelRequested;
    public event Action? OnRefreshRequested;
    public event Action? OnExitRequested;
    public event Action? OnDeviceChangeDetected;

    /// <summary>托盘菜单里切换低电量提醒时触发，参数为切换后的开关状态。</summary>
    public event Action<bool>? OnLowBatteryAlertToggled;

    /// <summary>低电量闪烁提醒开关（由 App 从配置同步）。</summary>
    public bool LowBatteryAlertEnabled { get; private set; } = true;

    public TrayManager()
    {
        _blinkTimer = new System.Threading.Timer(OnBlinkTick, null, Timeout.Infinite, Timeout.Infinite);

        _wndProc = WndProc;
        RegisterMessageWindow();

        try
        {
            _taskbarCreatedMsg = Win32Tray.RegisterWindowMessage("TaskbarCreated");
        }
        catch
        {
            _taskbarCreatedMsg = 0;
        }
    }

    private void RegisterMessageWindow()
    {
        var wc = new Win32Tray.WNDCLASSW
        {
            lpfnWndProc = _wndProc,
            hInstance = Win32Tray.GetModuleHandle(null),
            lpszClassName = WindowClassName
        };

        Win32Tray.RegisterClass(ref wc);
        _hwnd = Win32Tray.CreateWindowEx(
            0,
            WindowClassName,
            "BattSentry_MessageWindow",
            0,
            0, 0, 0, 0,
            0, 0,
            wc.hInstance,
            0);
    }

    /// <summary>向后兼容单设备更新接口。</summary>
    public void UpdateIcon(Reading? reading, List<Reading>? allReadings = null)
    {
        if (allReadings != null)
        {
            UpdateReadings(allReadings);
        }
        else if (reading != null)
        {
            UpdateReadings([reading]);
        }
        else
        {
            UpdateReadings([]);
        }
    }

    /// <summary>多外设独立托盘图标核心更新入口。</summary>
    public void UpdateReadings(IReadOnlyList<Reading> allReadings)
    {
        if (_disposed)
        {
            return;
        }

        lock (_iconLock)
        {
            _lastAllReadings = [.. allReadings];

            // 筛选当前在线（Present == true）的外设，按 DeviceKey 保证去重
            var online = allReadings
                .Where(r => r.Present)
                .GroupBy(r => r.DeviceKey)
                .Select(g => g.First())
                .ToList();

            if (online.Count == 0)
            {
                // 无在线设备：清理所有外设专属图标，呈现统一未连接兜底图标
                foreach (var item in _deviceIcons.Values)
                {
                    DeleteTrayIcon(item.UId);
                    if (item.HIcon != 0)
                    {
                        Win32Tray.DestroyIcon(item.HIcon);
                    }
                }
                _deviceIcons.Clear();

                EnsureFallbackIcon("未连接 2.4G 外设");
                _blinkPhase = false;
                SetBlink(false);
                return;
            }

            // 有在线设备：移除未连接兜底图标
            RemoveFallbackIcon();

            // 1. 清理已断开离线的外设图标
            var onlineKeys = online.Select(d => d.DeviceKey).ToHashSet();
            var offlineKeys = _deviceIcons.Keys.Where(k => !onlineKeys.Contains(k)).ToList();
            foreach (var key in offlineKeys)
            {
                var item = _deviceIcons[key];
                DeleteTrayIcon(item.UId);
                if (item.HIcon != 0)
                {
                    Win32Tray.DestroyIcon(item.HIcon);
                }
                _deviceIcons.Remove(key);
            }

            // 2. 逐一更新在线外设的托盘图标
            bool hasAnyLow = false;
            foreach (var r in online)
            {
                if (!_deviceIcons.TryGetValue(r.DeviceKey, out var item))
                {
                    if (!_assignedUIds.TryGetValue(r.DeviceKey, out uint uid))
                    {
                        uid = _nextUId++;
                        _assignedUIds[r.DeviceKey] = uid;
                    }

                    item = new DeviceTrayItem
                    {
                        UId = uid,
                        DeviceKey = r.DeviceKey
                    };
                    _deviceIcons[r.DeviceKey] = item;
                }

                item.LastReading = r;
                bool isLow = LowBatteryAlertEnabled && !r.Charging && r.Level.HasValue && r.Level.Value <= LowBatteryThreshold;
                item.IsLow = isLow;
                if (isLow)
                {
                    hasAnyLow = true;
                }

                // 绘制新图标 (传入外设类别与充电/报警状态)
                nint newIcon = DynamicIconDrawer.CreateBatteryIcon(
                    r.Level,
                    r.Category,
                    isCharging: r.Charging,
                    lowAlert: isLow,
                    alertPhase: isLow && _blinkPhase);

                string tip = FormatFull(r);
                if (tip.Length >= 127)
                {
                    tip = tip[..123] + "...";
                }

                UpdateOrCreateTrayIcon(item, newIcon, tip);

                // 低电量单次弹窗报警
                bool becameLow = isLow && !item.WasLow;
                item.WasLow = isLow;
                if (becameLow)
                {
                    ShowBalloon(item.UId, "外设电量不足", $"{r.Name} 电量仅剩 {r.Level}%，请及时充电或更换电池。");
                }
            }

            // 3. 低电量闪烁控制
            if (LowBatteryAlertEnabled && hasAnyLow)
            {
                SetBlink(true);
            }
            else
            {
                _blinkPhase = false;
                SetBlink(false);
            }
        }
    }

    /// <summary>外部（面板开关）同步低电量提醒状态。</summary>
    public void SetLowBatteryAlert(bool enabled)
    {
        if (LowBatteryAlertEnabled == enabled)
        {
            return;
        }

        LowBatteryAlertEnabled = enabled;
        lock (_iconLock)
        {
            if (!enabled)
            {
                _blinkPhase = false;
                foreach (var item in _deviceIcons.Values)
                {
                    item.WasLow = false;
                    item.IsLow = false;
                }
                SetBlink(false);
            }

            if (_lastAllReadings != null)
            {
                UpdateReadings(_lastAllReadings);
            }
        }
    }

    private void OnBlinkTick(object? state)
    {
        if (_disposed)
        {
            return;
        }

        _blinkPhase = !_blinkPhase;

        lock (_iconLock)
        {
            if (_disposed)
            {
                return;
            }

            // 性能优化：仅对处于低电量警示状态的设备进行重绘与修改，正常设备不动
            foreach (var item in _deviceIcons.Values)
            {
                if (!item.IsLow || item.LastReading == null)
                {
                    continue;
                }

                var r = item.LastReading;
                nint newIcon = DynamicIconDrawer.CreateBatteryIcon(
                    r.Level,
                    r.Category,
                    isCharging: r.Charging,
                    lowAlert: true,
                    alertPhase: _blinkPhase);

                string tip = FormatFull(r);
                if (tip.Length >= 127)
                {
                    tip = tip[..123] + "...";
                }

                UpdateOrCreateTrayIcon(item, newIcon, tip);
            }
        }
    }

    private void UpdateOrCreateTrayIcon(DeviceTrayItem item, nint newIcon, string tooltip)
    {
        var nid = new Win32Tray.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Tray.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = item.UId,
            uFlags = Win32Tray.NIF_MESSAGE | Win32Tray.NIF_ICON | Win32Tray.NIF_TIP,
            uCallbackMessage = Win32Tray.WM_TRAYICON,
            hIcon = newIcon,
            szTip = tooltip
        };

        if (!item.IsAdded)
        {
            item.IsAdded = Win32Tray.Shell_NotifyIcon(Win32Tray.NIM_ADD, ref nid);
        }
        else
        {
            Win32Tray.Shell_NotifyIcon(Win32Tray.NIM_MODIFY, ref nid);
        }

        if (item.HIcon != 0)
        {
            Win32Tray.DestroyIcon(item.HIcon);
        }
        item.HIcon = newIcon;
    }

    private void DeleteTrayIcon(uint uId)
    {
        var nid = new Win32Tray.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Tray.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = uId
        };
        Win32Tray.Shell_NotifyIcon(Win32Tray.NIM_DELETE, ref nid);
    }

    private void EnsureFallbackIcon(string tooltip)
    {
        nint newIcon = DynamicIconDrawer.CreateBatteryIcon(
            null,
            DeviceCategory.Generic,
            isCharging: false,
            lowAlert: false,
            alertPhase: false);

        var nid = new Win32Tray.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Tray.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = FallbackUId,
            uFlags = Win32Tray.NIF_MESSAGE | Win32Tray.NIF_ICON | Win32Tray.NIF_TIP,
            uCallbackMessage = Win32Tray.WM_TRAYICON,
            hIcon = newIcon,
            szTip = tooltip
        };

        if (!_fallbackAdded)
        {
            _fallbackAdded = Win32Tray.Shell_NotifyIcon(Win32Tray.NIM_ADD, ref nid);
        }
        else
        {
            Win32Tray.Shell_NotifyIcon(Win32Tray.NIM_MODIFY, ref nid);
        }

        if (_fallbackHIcon != 0)
        {
            Win32Tray.DestroyIcon(_fallbackHIcon);
        }
        _fallbackHIcon = newIcon;
    }

    private void RemoveFallbackIcon()
    {
        if (_fallbackAdded)
        {
            DeleteTrayIcon(FallbackUId);
            _fallbackAdded = false;
        }
        if (_fallbackHIcon != 0)
        {
            Win32Tray.DestroyIcon(_fallbackHIcon);
            _fallbackHIcon = 0;
        }
    }

    private void SetBlink(bool on)
    {
        try
        {
            _blinkTimer.Change(
                on ? BlinkIntervalMs : Timeout.Infinite,
                on ? BlinkIntervalMs : Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
            // 退出中忽略
        }
    }

    private static string FormatFull(Reading r)
    {
        if (!r.Present)
        {
            return string.IsNullOrWhiteSpace(r.Name) ? "未连接 2.4G 外设" : $"{r.Name}：未连接";
        }

        if (r.Level.HasValue)
        {
            string detail = string.IsNullOrWhiteSpace(r.Detail) ? string.Empty : $" · {r.Detail}";
            string warn = (r.Level.Value <= LowBatteryThreshold && !r.Charging) ? $" · ⚠ 低电量 ({r.Level}%)" : string.Empty;
            return $"{r.Name}：{r.Level}%{detail}{warn}";
        }

        return string.IsNullOrWhiteSpace(r.Detail) ? $"{r.Name}：暂无电量数据" : $"{r.Name}：{r.Detail}";
    }

    private void ShowBalloon(uint uId, string title, string message)
    {
        var nid = new Win32Tray.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Tray.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = uId,
            uFlags = Win32Tray.NIF_INFO,
            szInfo = message,
            szInfoTitle = title,
            dwInfoFlags = Win32Tray.NIIF_WARNING
        };

        Win32Tray.Shell_NotifyIcon(Win32Tray.NIM_MODIFY, ref nid);
    }

    private nint WndProc(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        // 1. 托盘鼠标交互 (wParam 为触发事件图标的 uID)
        if (msg == Win32Tray.WM_TRAYICON)
        {
            uint cmd = (uint)lParam & 0xFFFF;
            if (cmd == Win32Tray.WM_LBUTTONUP)
            {
                OnTogglePanelRequested?.Invoke();
                return 0;
            }
            if (cmd == Win32Tray.WM_RBUTTONUP)
            {
                ShowContextMenu();
                return 0;
            }
        }

        // 2. 硬件即插即用广播 (USB 接收器插拔 / 更换鼠标)
        if (msg == Win32Tray.WM_DEVICECHANGE)
        {
            if ((DateTime.UtcNow - _lastHotplugTime).TotalMilliseconds > 300)
            {
                _lastHotplugTime = DateTime.UtcNow;
                Task.Delay(200).ContinueWith(_ => OnDeviceChangeDetected?.Invoke());
            }
            return 0;
        }

        // 3. 资源管理器崩溃重启恢复 (TaskbarCreated 广播)
        if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
        {
            lock (_iconLock)
            {
                _fallbackAdded = false;
                foreach (var item in _deviceIcons.Values)
                {
                    item.IsAdded = false;
                }
                if (_lastAllReadings != null)
                {
                    UpdateReadings(_lastAllReadings);
                }
            }
            return 0;
        }

        return Win32Tray.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        nint hMenu = Win32Tray.CreatePopupMenu();
        Win32Tray.AppendMenu(hMenu, 0, 101, "显示面板");
        Win32Tray.AppendMenu(hMenu, 0, 102, "立即刷新");
        Win32Tray.AppendMenu(hMenu, Win32Tray.MF_SEPARATOR, 0, "-");
        Win32Tray.AppendMenu(
            hMenu,
            LowBatteryAlertEnabled ? Win32Tray.MF_CHECKED : 0u,
            104,
            $"低电量闪烁提醒（≤ {LowBatteryThreshold}%）");
        Win32Tray.AppendMenu(hMenu, Win32Tray.MF_SEPARATOR, 0, "-");
        Win32Tray.AppendMenu(hMenu, 0, 103, "退出");

        Win32Tray.GetCursorPos(out var pt);
        Win32Tray.SetForegroundWindow(_hwnd);

        int selected = Win32Tray.TrackPopupMenu(
            hMenu,
            Win32Tray.TPM_RETURNCMD | Win32Tray.TPM_BOTTOMALIGN | Win32Tray.TPM_LEFTALIGN,
            pt.x,
            pt.y,
            0,
            _hwnd,
            0);

        Win32Tray.DestroyMenu(hMenu);

        switch (selected)
        {
            case 101:
                OnTogglePanelRequested?.Invoke();
                break;
            case 102:
                OnRefreshRequested?.Invoke();
                break;
            case 103:
                OnExitRequested?.Invoke();
                break;
            case 104:
                SetLowBatteryAlert(!LowBatteryAlertEnabled);
                OnLowBatteryAlertToggled?.Invoke(LowBatteryAlertEnabled);
                break;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _blinkTimer.Change(Timeout.Infinite, Timeout.Infinite);
        _blinkTimer.Dispose();

        lock (_iconLock)
        {
            RemoveFallbackIcon();

            foreach (var item in _deviceIcons.Values)
            {
                DeleteTrayIcon(item.UId);
                if (item.HIcon != 0)
                {
                    Win32Tray.DestroyIcon(item.HIcon);
                    item.HIcon = 0;
                }
            }
            _deviceIcons.Clear();
        }

        if (_hwnd != 0)
        {
            Win32Tray.DestroyWindow(_hwnd);
            _hwnd = 0;
        }
    }
}
