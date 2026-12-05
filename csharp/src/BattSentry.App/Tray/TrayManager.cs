using System.Runtime.InteropServices;
using BattSentry.App.Tray.Interop;
using BattSentry.Core.Models;

namespace BattSentry.App.Tray;

public sealed class TrayManager : IDisposable
{
    private const string WindowClassName = "BattSentry_TrayMessageWindow";
    public const int LowBatteryThreshold = 20;
    private const int BlinkIntervalMs = 700;

    private readonly record struct IconState(int? Level, DeviceCategory Category, bool Charging, bool IsLow, bool Phase, string Tip);

    private sealed class TraySlot(uint uid)
    {
        public uint UId { get; } = uid;
        public nint HIcon, AlertHIcon;
        public bool IsAdded, WasLow, IsLow;
        public Reading? LastReading;
        public IconState? LastState;
    }

    private nint _hwnd;
    private readonly Win32Tray.WndProcDelegate _wndProc;
    private readonly uint _taskbarCreatedMsg;
    private readonly object _lock = new();
    private readonly Timer _blinkTimer;
    private readonly Dictionary<string, uint> _assignedUIds = [];
    private readonly Dictionary<string, TraySlot> _items = [];
    private readonly TraySlot _fallback = new(1);
    private uint _nextUId = 2;
    private bool _disposed;
    private volatile bool _blinkPhase;
    private DateTime _lastHotplugAt = DateTime.MinValue;
    private List<Reading>? _lastReadings;

    public event Action? OnTogglePanelRequested, OnRefreshRequested, OnExitRequested, OnDeviceChangeDetected;
    public event Action<bool>? OnLowBatteryAlertToggled;
    public bool LowBatteryAlertEnabled { get; private set; } = true;

    public TrayManager()
    {
        _blinkTimer = new Timer(OnBlinkTick, null, Timeout.Infinite, Timeout.Infinite);
        _wndProc = WndProc;

        var wc = new Win32Tray.WNDCLASSW { lpfnWndProc = _wndProc, hInstance = Win32Tray.GetModuleHandle(null), lpszClassName = WindowClassName };
        Win32Tray.RegisterClass(ref wc);
        _hwnd = Win32Tray.CreateWindowEx(0, WindowClassName, "BattSentry_MessageWindow", 0, 0, 0, 0, 0, 0, 0, wc.hInstance, 0);
        try { _taskbarCreatedMsg = Win32Tray.RegisterWindowMessage("TaskbarCreated"); } catch { }
    }

    public void UpdateReadings(IReadOnlyList<Reading> allReadings)
    {
        if (_disposed) return;
        lock (_lock)
        {
            _lastReadings = [.. allReadings];
            var online = allReadings.Where(r => r.Present).DistinctBy(r => r.DeviceKey).ToList();

            if (online.Count == 0)
            {
                foreach (var s in _items.Values) DestroySlot(s);
                _items.Clear();
                if (!_fallback.IsAdded)
                {
                    if (_fallback.HIcon == 0) _fallback.HIcon = DynamicIconDrawer.CreateBatteryIcon(null);
                    _fallback.IsAdded = ApplyIcon(_fallback.UId, _fallback.HIcon, "未连接 2.4G 外设", false);
                }
                _blinkPhase = false;
                SetBlink(false);
                return;
            }

            if (_fallback.IsAdded || _fallback.HIcon != 0) DestroySlot(_fallback);

            var onlineKeys = online.Select(d => d.DeviceKey).ToHashSet();
            foreach (var key in _items.Keys.Where(k => !onlineKeys.Contains(k)).ToList())
            {
                DestroySlot(_items[key]);
                _items.Remove(key);
            }

            bool anyLow = false;
            foreach (var r in online)
            {
                if (!_items.TryGetValue(r.DeviceKey, out var slot))
                {
                    if (!_assignedUIds.TryGetValue(r.DeviceKey, out uint uid)) _assignedUIds[r.DeviceKey] = uid = _nextUId++;
                    _items[r.DeviceKey] = slot = new TraySlot(uid);
                }

                slot.LastReading = r;
                bool isLow = LowBatteryAlertEnabled && !r.Charging && r.Level is <= LowBatteryThreshold;
                slot.IsLow = isLow;
                anyLow |= isLow;
                RenderSlot(slot, r, isLow, isLow && _blinkPhase);

                if (isLow && !slot.WasLow)
                    ShowBalloon(slot.UId, "外设电量不足", $"{r.Name} 电量仅剩 {r.Level}%，请及时充电或更换电池。");
                slot.WasLow = isLow;
            }

            if (LowBatteryAlertEnabled && anyLow) SetBlink(true);
            else { _blinkPhase = false; SetBlink(false); }
        }
    }

    public void SetLowBatteryAlert(bool enabled)
    {
        if (LowBatteryAlertEnabled == enabled) return;
        LowBatteryAlertEnabled = enabled;
        lock (_lock)
        {
            if (!enabled)
            {
                _blinkPhase = false;
                foreach (var s in _items.Values) s.WasLow = s.IsLow = false;
                SetBlink(false);
            }
            if (_lastReadings != null) UpdateReadings(_lastReadings);
        }
    }

    private void OnBlinkTick(object? _)
    {
        if (_disposed) return;
        _blinkPhase = !_blinkPhase;
        lock (_lock)
        {
            if (_disposed) return;
            foreach (var s in _items.Values)
                if (s.IsLow && s.LastReading != null) RenderSlot(s, s.LastReading, true, _blinkPhase);
        }
    }

    private void RenderSlot(TraySlot slot, Reading r, bool isLow, bool alertPhase)
    {
        string tip = FormatTip(r);
        var state = new IconState(r.Level, r.Category, r.Charging, isLow, alertPhase, tip);
        if (slot.IsAdded && slot.LastState == state) return;

        nint hIcon;
        if (alertPhase)
        {
            if (slot.AlertHIcon == 0) slot.AlertHIcon = DynamicIconDrawer.CreateBatteryIcon(r.Level, r.Category, r.Charging, true, true);
            hIcon = slot.AlertHIcon;
        }
        else
        {
            if (slot.HIcon == 0 || slot.LastState is not { } p || p.Level != r.Level || p.Category != r.Category || p.Charging != r.Charging)
            {
                nint fresh = DynamicIconDrawer.CreateBatteryIcon(r.Level, r.Category, r.Charging, isLow, false);
                if (slot.HIcon != 0) Win32Tray.DestroyIcon(slot.HIcon);
                slot.HIcon = fresh;
            }
            hIcon = slot.HIcon;
        }

        slot.IsAdded = ApplyIcon(slot.UId, hIcon, tip, slot.IsAdded);
        slot.LastState = state;
    }

    private bool ApplyIcon(uint uId, nint hIcon, string tip, bool exists)
    {
        var nid = new Win32Tray.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Tray.NOTIFYICONDATAW>(), hWnd = _hwnd, uID = uId, hIcon = hIcon, szTip = tip,
            uFlags = Win32Tray.NIF_MESSAGE | Win32Tray.NIF_ICON | Win32Tray.NIF_TIP, uCallbackMessage = Win32Tray.WM_TRAYICON
        };
        return exists ? (Win32Tray.Shell_NotifyIcon(Win32Tray.NIM_MODIFY, ref nid) || true) : Win32Tray.Shell_NotifyIcon(Win32Tray.NIM_ADD, ref nid);
    }

    private void DestroySlot(TraySlot s)
    {
        if (s.IsAdded)
        {
            var nid = new Win32Tray.NOTIFYICONDATAW { cbSize = (uint)Marshal.SizeOf<Win32Tray.NOTIFYICONDATAW>(), hWnd = _hwnd, uID = s.UId };
            Win32Tray.Shell_NotifyIcon(Win32Tray.NIM_DELETE, ref nid);
            s.IsAdded = false;
        }
        if (s.HIcon != 0) { Win32Tray.DestroyIcon(s.HIcon); s.HIcon = 0; }
        if (s.AlertHIcon != 0) { Win32Tray.DestroyIcon(s.AlertHIcon); s.AlertHIcon = 0; }
        s.LastState = null;
    }

    private void SetBlink(bool on)
    {
        try { _blinkTimer.Change(on ? BlinkIntervalMs : Timeout.Infinite, on ? BlinkIntervalMs : Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    private void ShowBalloon(uint uId, string title, string msg)
    {
        var nid = new Win32Tray.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Tray.NOTIFYICONDATAW>(), hWnd = _hwnd, uID = uId,
            uFlags = Win32Tray.NIF_INFO, szInfo = msg, szInfoTitle = title, dwInfoFlags = Win32Tray.NIIF_WARNING
        };
        Win32Tray.Shell_NotifyIcon(Win32Tray.NIM_MODIFY, ref nid);
    }

    private static string FormatTip(Reading r)
    {
        string text = !r.Present ? (string.IsNullOrWhiteSpace(r.Name) ? "未连接 2.4G 外设" : $"{r.Name}：未连接")
            : r.Level is int lv ? $"{r.Name}：{lv}%{(string.IsNullOrWhiteSpace(r.Detail) ? "" : $" · {r.Detail}")}{(lv <= LowBatteryThreshold && !r.Charging ? $" · ⚠ 低电量 ({lv}%)" : "")}"
            : string.IsNullOrWhiteSpace(r.Detail) ? $"{r.Name}：暂无电量数据" : $"{r.Name}：{r.Detail}";
        return text.Length >= 127 ? text[..123] + "..." : text;
    }

    private nint WndProc(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        if (msg == Win32Tray.WM_TRAYICON)
        {
            uint cmd = (uint)lParam & 0xFFFF;
            if (cmd == Win32Tray.WM_LBUTTONUP) { OnTogglePanelRequested?.Invoke(); return 0; }
            if (cmd == Win32Tray.WM_RBUTTONUP) { ShowContextMenu(); return 0; }
        }
        else if (msg == Win32Tray.WM_DEVICECHANGE && (DateTime.UtcNow - _lastHotplugAt).TotalMilliseconds > 300)
        {
            _lastHotplugAt = DateTime.UtcNow;
            _ = Task.Delay(200).ContinueWith(_ => OnDeviceChangeDetected?.Invoke());
            return 0;
        }
        else if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
        {
            lock (_lock)
            {
                _fallback.IsAdded = false;
                foreach (var s in _items.Values) s.IsAdded = false;
                if (_lastReadings != null) UpdateReadings(_lastReadings);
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
        Win32Tray.AppendMenu(hMenu, LowBatteryAlertEnabled ? Win32Tray.MF_CHECKED : 0u, 104, $"低电量闪烁提醒（≤ {LowBatteryThreshold}%）");
        Win32Tray.AppendMenu(hMenu, Win32Tray.MF_SEPARATOR, 0, "-");
        Win32Tray.AppendMenu(hMenu, 0, 103, "退出");

        Win32Tray.GetCursorPos(out var pt);
        Win32Tray.SetForegroundWindow(_hwnd);
        int selected = Win32Tray.TrackPopupMenu(hMenu, Win32Tray.TPM_RETURNCMD | Win32Tray.TPM_BOTTOMALIGN, pt.x, pt.y, 0, _hwnd, 0);
        Win32Tray.DestroyMenu(hMenu);

        if (selected == 101) OnTogglePanelRequested?.Invoke();
        else if (selected == 102) OnRefreshRequested?.Invoke();
        else if (selected == 103) OnExitRequested?.Invoke();
        else if (selected == 104) { SetLowBatteryAlert(!LowBatteryAlertEnabled); OnLowBatteryAlertToggled?.Invoke(LowBatteryAlertEnabled); }
    }

    public void Dispose()
    {
        _disposed = true;
        _blinkTimer.Change(Timeout.Infinite, Timeout.Infinite);
        _blinkTimer.Dispose();
        lock (_lock) { DestroySlot(_fallback); foreach (var s in _items.Values) DestroySlot(s); _items.Clear(); }
        if (_hwnd != 0) { Win32Tray.DestroyWindow(_hwnd); _hwnd = 0; }
    }
}
