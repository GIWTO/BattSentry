#include "core.h"
#include <shellapi.h>
#include <stdio.h>
#include <string.h>

#define WM_TRAYICON          (WM_APP + 1)
#define WM_APP_REFRESH_DONE  (WM_APP + 2)
#define WM_APP_SHOW_PANEL    (WM_APP + 3)
#define TIMER_POLL           1
#define TIMER_BLINK          2
#define TIMER_HOTPLUG        3
#define TIMER_TRIM           4

typedef struct {
    bool     used;
    UINT     uid;
    char     dev_key[16];
    HICON    hicon;
    HICON    alert_hicon;
    bool     added;
    bool     was_low;
    bool     is_low;
    Reading  last_r;
    // 上一次渲染状态缓存（增量 Diff，零多余 GDI/IPC）
    bool     has_state;
    bool     st_has_level, st_charging, st_low, st_phase;
    int      st_level;
    DeviceCategory st_cat;
    wchar_t  st_tip[128];
} TraySlot;

typedef struct {
    HINSTANCE     hInst;
    HWND          hwnd;
    UINT          msg_taskbar_created;
    DeviceManager dm;
    TraySlot      slots[MAX_DEVICES];
    TraySlot      fallback;
    struct { char key[16]; UINT uid; } uid_map[MAX_DEVICES];
    int           uid_count;
    UINT          next_uid;
    bool          blink_phase;
    bool          blink_active;
    bool          low_alert_enabled;
    volatile LONG refreshing;
} AppState;

static AppState g_app;

static void trim_memory_if_idle(void) {
    if (!ui_panel_is_visible())
        SetProcessWorkingSetSize(GetCurrentProcess(), (SIZE_T)-1, (SIZE_T)-1);
}

static UINT get_or_assign_uid(const char* dev_key) {
    for (int i = 0; i < g_app.uid_count; i++)
        if (strcmp(g_app.uid_map[i].key, dev_key) == 0) return g_app.uid_map[i].uid;
    UINT uid = g_app.next_uid++;
    if (g_app.uid_count < MAX_DEVICES) {
        strncpy(g_app.uid_map[g_app.uid_count].key, dev_key, 15);
        g_app.uid_map[g_app.uid_count].uid = uid;
        g_app.uid_count++;
    }
    return uid;
}

static void apply_icon(UINT uid, HICON hicon, const wchar_t* tip, bool* added) {
    NOTIFYICONDATAW nid;
    memset(&nid, 0, sizeof(nid));
    nid.cbSize = sizeof(nid);
    nid.hWnd = g_app.hwnd;
    nid.uID = uid;
    nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
    nid.uCallbackMessage = WM_TRAYICON;
    nid.hIcon = hicon;
    wcsncpy(nid.szTip, tip, 127);
    if (*added) Shell_NotifyIconW(NIM_MODIFY, &nid);
    else *added = Shell_NotifyIconW(NIM_ADD, &nid) != 0;
}

static void delete_slot(TraySlot* s) {
    if (s->added) {
        NOTIFYICONDATAW nid;
        memset(&nid, 0, sizeof(nid));
        nid.cbSize = sizeof(nid);
        nid.hWnd = g_app.hwnd;
        nid.uID = s->uid;
        Shell_NotifyIconW(NIM_DELETE, &nid);
        s->added = false;
    }
    if (s->hicon) { DestroyIcon(s->hicon); s->hicon = NULL; }
    if (s->alert_hicon) { DestroyIcon(s->alert_hicon); s->alert_hicon = NULL; }
    s->has_state = false;
}

static void show_balloon(UINT uid, const wchar_t* title, const wchar_t* msg) {
    NOTIFYICONDATAW nid;
    memset(&nid, 0, sizeof(nid));
    nid.cbSize = sizeof(nid);
    nid.hWnd = g_app.hwnd;
    nid.uID = uid;
    nid.uFlags = NIF_INFO;
    nid.dwInfoFlags = NIIF_WARNING;
    wcsncpy(nid.szInfoTitle, title, 63);
    wcsncpy(nid.szInfo, msg, 255);
    Shell_NotifyIconW(NIM_MODIFY, &nid);
}

static void format_tip(const Reading* r, wchar_t out[128]) {
    char u8[256];
    if (!r->present) {
        snprintf(u8, sizeof(u8), "%s：未连接", r->name[0] ? r->name : "未连接 2.4G 外设");
    } else if (r->has_level) {
        char det[160] = {0}, warn[64] = {0};
        if (r->detail[0]) snprintf(det, sizeof(det), " · %s", r->detail);
        if (r->level <= LOW_BATT_THRESH && !r->charging) snprintf(warn, sizeof(warn), " · ⚠ 低电量 (%d%%)", r->level);
        snprintf(u8, sizeof(u8), "%s：%d%%%s%s", r->name, r->level, det, warn);
    } else {
        snprintf(u8, sizeof(u8), "%s：%s", r->name, r->detail[0] ? r->detail : "暂无电量数据");
    }
    utf8_to_wide(u8, out, 128);
    if (wcslen(out) >= 126) wcscpy(out + 123, L"...");
}

static void render_slot(TraySlot* s, const Reading* r, bool is_low, bool phase) {
    wchar_t tip[128];
    format_tip(r, tip);

    if (s->added && s->has_state
        && s->st_has_level == r->has_level && s->st_level == r->level
        && s->st_cat == r->category && s->st_charging == r->charging
        && s->st_low == is_low && s->st_phase == phase
        && wcscmp(s->st_tip, tip) == 0) {
        return;
    }

    HICON use_icon;
    if (phase) {
        if (!s->alert_hicon)
            s->alert_hicon = raster_create_battery_icon(r->has_level, r->level, r->category, r->charging, true, true);
        use_icon = s->alert_hicon;
    } else {
        bool vis_changed = !s->hicon || !s->has_state
            || s->st_has_level != r->has_level || s->st_level != r->level
            || s->st_cat != r->category || s->st_charging != r->charging;
        if (vis_changed) {
            HICON fresh = raster_create_battery_icon(r->has_level, r->level, r->category, r->charging, is_low, false);
            if (s->hicon) DestroyIcon(s->hicon);
            s->hicon = fresh;
        }
        use_icon = s->hicon;
    }

    apply_icon(s->uid, use_icon, tip, &s->added);
    s->has_state = true;
    s->st_has_level = r->has_level; s->st_level = r->level;
    s->st_cat = r->category; s->st_charging = r->charging;
    s->st_low = is_low; s->st_phase = phase;
    wcsncpy(s->st_tip, tip, 127);
}

static void set_blink(bool on) {
    if (on == g_app.blink_active) return;
    g_app.blink_active = on;
    if (on) SetTimer(g_app.hwnd, TIMER_BLINK, 700, NULL);
    else KillTimer(g_app.hwnd, TIMER_BLINK);
}

static void sync_tray_and_ui(void) {
    Reading list[MAX_DEVICES];
    int count = dm_get_readings(&g_app.dm, list, MAX_DEVICES);
    ui_panel_update_readings(list, count);

    Reading online[MAX_DEVICES];
    int oc = 0;
    for (int i = 0; i < count; i++) {
        if (!list[i].present) continue;
        bool dup = false;
        for (int j = 0; j < oc; j++) if (strcmp(online[j].device_key, list[i].device_key) == 0) { dup = true; break; }
        if (!dup) online[oc++] = list[i];
    }

    if (oc == 0) {
        for (int i = 0; i < MAX_DEVICES; i++) if (g_app.slots[i].used) { delete_slot(&g_app.slots[i]); g_app.slots[i].used = false; }
        if (!g_app.fallback.added) {
            g_app.fallback.uid = 1;
            if (!g_app.fallback.hicon) g_app.fallback.hicon = raster_create_battery_icon(false, 0, CAT_GENERIC, false, false, false);
            apply_icon(1, g_app.fallback.hicon, L"未连接 2.4G 外设", &g_app.fallback.added);
        }
        g_app.blink_phase = false;
        set_blink(false);
        return;
    }

    delete_slot(&g_app.fallback);

    // 清理已断开离线的槽位
    for (int i = 0; i < MAX_DEVICES; i++) {
        if (!g_app.slots[i].used) continue;
        bool still = false;
        for (int j = 0; j < oc; j++) if (strcmp(online[j].device_key, g_app.slots[i].dev_key) == 0) { still = true; break; }
        if (!still) { delete_slot(&g_app.slots[i]); g_app.slots[i].used = false; }
    }

    bool any_low = false;
    for (int j = 0; j < oc; j++) {
        const Reading* r = &online[j];
        TraySlot* slot = NULL;
        for (int i = 0; i < MAX_DEVICES; i++)
            if (g_app.slots[i].used && strcmp(g_app.slots[i].dev_key, r->device_key) == 0) { slot = &g_app.slots[i]; break; }
        if (!slot) {
            for (int i = 0; i < MAX_DEVICES; i++) {
                if (!g_app.slots[i].used) {
                    slot = &g_app.slots[i];
                    memset(slot, 0, sizeof(*slot));
                    slot->used = true;
                    slot->uid = get_or_assign_uid(r->device_key);
                    strncpy(slot->dev_key, r->device_key, 15);
                    break;
                }
            }
        }
        if (!slot) continue;

        slot->last_r = *r;
        bool is_low = g_app.low_alert_enabled && !r->charging && r->has_level && r->level <= LOW_BATT_THRESH;
        slot->is_low = is_low;
        any_low |= is_low;
        render_slot(slot, r, is_low, is_low && g_app.blink_phase);

        if (is_low && !slot->was_low) {
            char msg8[200]; wchar_t msgw[200];
            snprintf(msg8, sizeof(msg8), "%s 电量仅剩 %d%%，请及时充电或更换电池。", r->name, r->level);
            utf8_to_wide(msg8, msgw, 200);
            show_balloon(slot->uid, L"外设电量不足", msgw);
        }
        slot->was_low = is_low;
    }

    if (g_app.low_alert_enabled && any_low) set_blink(true);
    else { g_app.blink_phase = false; set_blink(false); }
}

static DWORD WINAPI refresh_worker(LPVOID param) {
    bool force = (param != NULL);
    dm_refresh_all(&g_app.dm, force);
    InterlockedExchange(&g_app.refreshing, 0);
    PostMessageW(g_app.hwnd, WM_APP_REFRESH_DONE, 0, 0);
    return 0;
}

static void trigger_refresh(bool force_enum) {
    if (InterlockedCompareExchange(&g_app.refreshing, 1, 0) != 0) return;
    HANDLE th = CreateThread(NULL, 65536, refresh_worker, force_enum ? (LPVOID)1 : NULL, 0, NULL);
    if (th) CloseHandle(th);
    else InterlockedExchange(&g_app.refreshing, 0);
}

static void set_low_alert_all(bool enabled) {
    g_app.low_alert_enabled = enabled;
    dm_set_low_battery_alert(&g_app.dm, enabled);
    if (!enabled) {
        g_app.blink_phase = false;
        for (int i = 0; i < MAX_DEVICES; i++) g_app.slots[i].was_low = g_app.slots[i].is_low = false;
        set_blink(false);
    }
    ui_panel_sync_alert(enabled);
    sync_tray_and_ui();
}

static void on_ui_refresh(void* ctx, bool force) { (void)ctx; trigger_refresh(force); }
static void on_ui_alert(void* ctx, bool enabled) { (void)ctx; set_low_alert_all(enabled); }
static void on_ui_sync(void* ctx) { (void)ctx; sync_tray_and_ui(); }

static void show_context_menu(void) {
    HMENU m = CreatePopupMenu();
    AppendMenuW(m, MF_STRING, 101, L"显示面板");
    AppendMenuW(m, MF_STRING, 102, L"立即刷新");
    AppendMenuW(m, MF_SEPARATOR, 0, NULL);
    AppendMenuW(m, MF_STRING | (g_app.low_alert_enabled ? MF_CHECKED : 0), 104, L"低电量闪烁提醒（≤ 20%）");
    AppendMenuW(m, MF_SEPARATOR, 0, NULL);
    AppendMenuW(m, MF_STRING, 103, L"退出");

    POINT pt; GetCursorPos(&pt);
    SetForegroundWindow(g_app.hwnd);
    int cmd = TrackPopupMenu(m, TPM_RETURNCMD | TPM_BOTTOMALIGN | TPM_LEFTALIGN, pt.x, pt.y, 0, g_app.hwnd, NULL);
    DestroyMenu(m);

    if (cmd == 101) ui_panel_toggle();
    else if (cmd == 102) trigger_refresh(true);
    else if (cmd == 103) PostQuitMessage(0);
    else if (cmd == 104) set_low_alert_all(!g_app.low_alert_enabled);
}

static LRESULT CALLBACK tray_wnd_proc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    if (msg == WM_TRAYICON) {
        UINT ev = (UINT)(lParam & 0xFFFF);
        if (ev == WM_LBUTTONUP) { ui_panel_toggle(); return 0; }
        if (ev == WM_RBUTTONUP) { show_context_menu(); return 0; }
    } else if (msg == WM_APP_REFRESH_DONE) {
        sync_tray_and_ui();
        SetTimer(hwnd, TIMER_TRIM, 1000, NULL);
        return 0;
    } else if (msg == WM_APP_SHOW_PANEL) {
        if (!ui_panel_is_visible()) ui_panel_toggle();
        return 0;
    } else if (msg == WM_TIMER) {
        if (wParam == TIMER_POLL) trigger_refresh(false);
        else if (wParam == TIMER_BLINK) {
            g_app.blink_phase = !g_app.blink_phase;
            for (int i = 0; i < MAX_DEVICES; i++)
                if (g_app.slots[i].used && g_app.slots[i].is_low)
                    render_slot(&g_app.slots[i], &g_app.slots[i].last_r, true, g_app.blink_phase);
        } else if (wParam == TIMER_HOTPLUG) {
            KillTimer(hwnd, TIMER_HOTPLUG);
            trigger_refresh(true);
        } else if (wParam == TIMER_TRIM) {
            KillTimer(hwnd, TIMER_TRIM);
            trim_memory_if_idle();
        }
        return 0;
    } else if (msg == WM_DEVICECHANGE) {
        // 尾沿防抖：每次事件重置 350ms 定时器，确保复合 USB 设备枚举完全就绪后再刷新
        SetTimer(hwnd, TIMER_HOTPLUG, 350, NULL);
        return 0;
    } else if (g_app.msg_taskbar_created && msg == g_app.msg_taskbar_created) {
        g_app.fallback.added = false;
        for (int i = 0; i < MAX_DEVICES; i++) g_app.slots[i].added = false;
        sync_tray_and_ui();
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

int WINAPI WinMain(HINSTANCE hInst, HINSTANCE hPrev, LPSTR lpCmd, int nShow) {
    (void)hPrev; (void)lpCmd; (void)nShow;

    // 单实例互斥保护：重复启动时唤起已有实例的面板并退出
    HANDLE hMutex = CreateMutexW(NULL, TRUE, L"Local\\BattSentry_SingleInstance");
    if (hMutex && GetLastError() == ERROR_ALREADY_EXISTS) {
        HWND existing = FindWindowW(L"BattSentry_TrayMessageWindow", NULL);
        if (existing) PostMessageW(existing, WM_APP_SHOW_PANEL, 0, 0);
        CloseHandle(hMutex);
        return 0;
    }

    // PerMonitorV2 高分屏感知（动态加载兼容 Win10 1703+）
    typedef BOOL (WINAPI *PFN_SetDpiCtx)(HANDLE);
    HMODULE u32 = GetModuleHandleW(L"user32.dll");
    if (u32) {
        PFN_SetDpiCtx fn = (PFN_SetDpiCtx)GetProcAddress(u32, "SetProcessDpiAwarenessContext");
        if (fn) fn((HANDLE)(intptr_t)-4); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
    }

    memset(&g_app, 0, sizeof(g_app));
    g_app.hInst = hInst;
    g_app.next_uid = 2;

    dm_init(&g_app.dm);
    g_app.low_alert_enabled = dm_get_low_battery_alert(&g_app.dm);

    WNDCLASSW wc = {0};
    wc.lpfnWndProc = tray_wnd_proc;
    wc.hInstance = hInst;
    wc.lpszClassName = L"BattSentry_TrayMessageWindow";
    RegisterClassW(&wc);

    // 使用顶级隐藏消息窗（才能接收 WM_DEVICECHANGE 与 TaskbarCreated 广播）
    g_app.hwnd = CreateWindowExW(0, wc.lpszClassName, L"BattSentry_MessageWindow", 0, 0, 0, 0, 0, NULL, NULL, hInst, NULL);
    g_app.msg_taskbar_created = RegisterWindowMessageW(L"TaskbarCreated");

    ui_panel_init(hInst, &g_app.dm, on_ui_refresh, on_ui_alert, on_ui_sync, NULL);

    // 首次立即异步扫描 + 定时轮询
    trigger_refresh(true);
    int interval_ms = (g_app.dm.cfg.interval >= 15 ? g_app.dm.cfg.interval : 60) * 1000;
    SetTimer(g_app.hwnd, TIMER_POLL, (UINT)interval_ms, NULL);

    MSG msg;
    while (GetMessageW(&msg, NULL, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    KillTimer(g_app.hwnd, TIMER_POLL);
    set_blink(false);
    ui_panel_destroy();
    delete_slot(&g_app.fallback);
    for (int i = 0; i < MAX_DEVICES; i++) if (g_app.slots[i].used) delete_slot(&g_app.slots[i]);
    DestroyWindow(g_app.hwnd);
    dm_destroy(&g_app.dm);
    if (hMutex) {
        ReleaseMutex(hMutex);
        CloseHandle(hMutex);
    }
    return 0;
}
