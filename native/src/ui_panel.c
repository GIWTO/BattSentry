#include "core.h"
#include <commdlg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define PANEL_W_DIP 430
#define PANEL_H_DIP 580
#define WM_PANEL_ASYNC_RES (WM_APP + 20)

typedef HRESULT (WINAPI *PFN_DwmSetWindowAttribute)(HWND, DWORD, LPCVOID, DWORD);
typedef UINT    (WINAPI *PFN_GetDpiForWindow)(HWND);
typedef BOOL    (WINAPI *PFN_GetOpenFileNameW)(LPOPENFILENAMEW);

typedef struct {
    HINSTANCE             hInst;
    DeviceManager*        dm;
    UiRefreshCallback     on_refresh;
    UiToggleAlertCallback on_alert;
    UiSyncCallback        on_sync;
    void*                 cb_ctx;

    HWND    hwnd;
    bool    dark;
    float   scale;
    int     scroll_y;
    int     hover_id; // 0=none, 1=refresh, 2=more, 3=close, 4=toggle, 100+i=card_menu
    Reading readings[MAX_DEVICES];
    int     reading_count;
    bool    alert_enabled;

    RECT    rc_refresh, rc_more, rc_close, rc_toggle;
    RECT    rc_card_menu[MAX_DEVICES];
} PanelState;

static PanelState g_ui;

static int S(int dip) { return (int)(dip * g_ui.scale + 0.5f); }

static bool is_system_dark_mode(void) {
    DWORD val = 1, sz = sizeof(val);
    if (RegGetValueW(HKEY_CURRENT_USER, L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",
                     L"AppsUseLightTheme", RRF_RT_REG_DWORD, NULL, &val, &sz) == ERROR_SUCCESS)
        return val == 0;
    return true;
}

static float get_window_scale(HWND hwnd) {
    HMODULE u32 = GetModuleHandleW(L"user32.dll");
    if (u32) {
        PFN_GetDpiForWindow fn = (PFN_GetDpiForWindow)GetProcAddress(u32, "GetDpiForWindow");
        if (fn) { UINT d = fn(hwnd); if (d > 0) return d / 96.0f; }
    }
    return 1.0f;
}

static void apply_win11_dwm(HWND hwnd, bool dark) {
    HMODULE dwm = LoadLibraryW(L"dwmapi.dll");
    if (!dwm) return;
    PFN_DwmSetWindowAttribute setAttr = (PFN_DwmSetWindowAttribute)GetProcAddress(dwm, "DwmSetWindowAttribute");
    if (setAttr) {
        BOOL d = dark ? TRUE : FALSE;
        setAttr(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, &d, sizeof(d));
        int corner = 2; // DWMWCP_ROUND
        setAttr(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, &corner, sizeof(corner));
        int backdrop = 4; // DWMSBT_TABBEDWINDOW (Mica Alt)
        if (FAILED(setAttr(hwnd, 38 /* DWMWA_SYSTEMBACKDROP_TYPE */, &backdrop, sizeof(backdrop)))) {
            backdrop = 2; // DWMSBT_MAINWINDOW (Mica)
            setAttr(hwnd, 38, &backdrop, sizeof(backdrop));
        }
    }
    FreeLibrary(dwm);
}

static HFONT make_font(int dip_px, int weight) {
    return CreateFontW(-S(dip_px), 0, 0, 0, weight, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
                       OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Microsoft YaHei UI");
}

static void fill_round_rect(HDC hdc, RECT r, int rad, COLORREF fill, COLORREF border, bool has_border) {
    HBRUSH br = CreateSolidBrush(fill);
    HPEN pen = has_border ? CreatePen(PS_SOLID, 1, border) : (HPEN)GetStockObject(NULL_PEN);
    HGDIOBJ ob = SelectObject(hdc, br), op = SelectObject(hdc, pen);
    RoundRect(hdc, r.left, r.top, r.right, r.bottom, rad, rad);
    SelectObject(hdc, ob); SelectObject(hdc, op);
    DeleteObject(br);
    if (has_border) DeleteObject(pen);
}

static void draw_utf8_text(HDC hdc, const char* u8, RECT r, UINT fmt, COLORREF clr, HFONT f) {
    wchar_t w[256];
    utf8_to_wide(u8, w, 256);
    HGDIOBJ of = SelectObject(hdc, f);
    SetTextColor(hdc, clr);
    SetBkMode(hdc, TRANSPARENT);
    DrawTextW(hdc, w, -1, &r, fmt | DT_NOPREFIX);
    SelectObject(hdc, of);
}

// 绘制卡片左侧抗锯齿电量圆环徽章（复用 icon_raster.c 的 SDF 光栅器）
static void draw_battery_badge(HDC hdc, int x, int y, int sz, const Reading* r, COLORREF card_bg, COLORREF text_clr, COLORREF sub_clr, HFONT f_num, HFONT f_pct) {
    BITMAPINFO bi;
    memset(&bi, 0, sizeof(bi));
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = sz;
    bi.bmiHeader.biHeight = -sz;
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;

    uint32_t* bits = NULL;
    HBITMAP hbm = CreateDIBSection(hdc, &bi, DIB_RGB_COLORS, (void**)&bits, NULL, 0);
    if (hbm && bits) {
        uint32_t bg = 0xFF000000u | ((uint32_t)GetRValue(card_bg) << 16) | ((uint32_t)GetGValue(card_bg) << 8) | GetBValue(card_bg);
        for (int i = 0; i < sz * sz; i++) bits[i] = bg;
        raster_draw_ring_on_bgra(bits, sz, sz, sz * 0.5f, sz * 0.5f, sz * 0.41f, sz * 0.085f, r->has_level, r->level, r->charging);

        HDC mem = CreateCompatibleDC(hdc);
        HGDIOBJ ob = SelectObject(mem, hbm);
        BitBlt(hdc, x, y, sz, sz, mem, 0, 0, SRCCOPY);
        SelectObject(mem, ob);
        DeleteDC(mem);
        DeleteObject(hbm);
    }

    char num[16];
    if (r->has_level) snprintf(num, sizeof(num), "%d", r->level);
    else strcpy(num, "--");

    RECT rn = { x, y + (int)(sz * 0.22f), x + sz, y + (int)(sz * 0.65f) };
    draw_utf8_text(hdc, num, rn, DT_CENTER | DT_VCENTER | DT_SINGLELINE, text_clr, f_num);
    RECT rp = { x, y + (int)(sz * 0.58f), x + sz, y + (int)(sz * 0.85f) };
    draw_utf8_text(hdc, "%", rp, DT_CENTER | DT_VCENTER | DT_SINGLELINE, sub_clr, f_pct);
}

static void paint_panel(HWND hwnd) {
    PAINTSTRUCT ps;
    HDC hdc = BeginPaint(hwnd, &ps);
    RECT rc; GetClientRect(hwnd, &rc);
    int W = rc.right, H = rc.bottom;

    HDC mem = CreateCompatibleDC(hdc);
    HBITMAP bmp = CreateCompatibleBitmap(hdc, W, H);
    HGDIOBJ old_bmp = SelectObject(mem, bmp);

    bool dk = g_ui.dark;
    COLORREF c_bg     = dk ? RGB(32, 32, 32)   : RGB(243, 243, 243);
    COLORREF c_card   = dk ? RGB(43, 43, 43)   : RGB(255, 255, 255);
    COLORREF c_border = dk ? RGB(60, 60, 60)   : RGB(226, 226, 226);
    COLORREF c_hover  = dk ? RGB(58, 58, 58)   : RGB(232, 232, 232);
    COLORREF c_text   = dk ? RGB(245, 245, 245): RGB(24, 24, 24);
    COLORREF c_sub    = dk ? RGB(175, 175, 175): RGB(96, 96, 96);
    COLORREF c_muted  = dk ? RGB(130, 130, 130): RGB(130, 130, 130);
    COLORREF c_accent = dk ? RGB(96, 205, 255) : RGB(0, 103, 192);

    HBRUSH bg_br = CreateSolidBrush(c_bg);
    FillRect(mem, &rc, bg_br);
    DeleteObject(bg_br);

    HFONT f_title = make_font(16, FW_SEMIBOLD);
    HFONT f_name  = make_font(14, FW_SEMIBOLD);
    HFONT f_sub   = make_font(12, FW_NORMAL);
    HFONT f_small = make_font(11, FW_NORMAL);
    HFONT f_num   = make_font(15, FW_BOLD);
    HFONT f_pct   = make_font(9,  FW_NORMAL);
    HFONT f_btn   = make_font(13, FW_NORMAL);

    int pad = S(18);
    // 1. 顶部工具栏
    RECT rc_title = { pad, S(16), W - S(120), S(44) };
    draw_utf8_text(mem, "⚡ 2.4G 外设电量", rc_title, DT_LEFT | DT_VCENTER | DT_SINGLELINE, c_text, f_title);

    int btn_w = S(30), btn_h = S(28), btn_y = S(16);
    g_ui.rc_close   = (RECT){ W - pad - btn_w, btn_y, W - pad, btn_y + btn_h };
    g_ui.rc_more    = (RECT){ g_ui.rc_close.left - S(4) - btn_w, btn_y, g_ui.rc_close.left - S(4), btn_y + btn_h };
    g_ui.rc_refresh = (RECT){ g_ui.rc_more.left - S(4) - btn_w, btn_y, g_ui.rc_more.left - S(4), btn_y + btn_h };

    RECT btns[3] = { g_ui.rc_refresh, g_ui.rc_more, g_ui.rc_close };
    const char* btn_txt[3] = { "↻", "⋯", "✕" };
    for (int i = 0; i < 3; i++) {
        if (g_ui.hover_id == i + 1) fill_round_rect(mem, btns[i], S(6), c_hover, c_hover, false);
        draw_utf8_text(mem, btn_txt[i], btns[i], DT_CENTER | DT_VCENTER | DT_SINGLELINE, c_text, f_btn);
    }

    // 2. 设备卡片列表区（带裁剪，支持滚轮）
    int list_top = S(56), list_bot = H - S(108);
    HRGN clip = CreateRectRgn(0, list_top, W, list_bot);
    SelectClipRgn(mem, clip);

    if (g_ui.reading_count == 0) {
        RECT re1 = { pad, list_top + S(70), W - pad, list_top + S(96) };
        RECT re2 = { pad, list_top + S(100), W - pad, list_top + S(122) };
        draw_utf8_text(mem, "正在检测系统 2.4G 无线外设...", re1, DT_CENTER | DT_SINGLELINE, c_sub, f_name);
        draw_utf8_text(mem, "请插好 2.4G 接收器或晃动鼠标唤醒", re2, DT_CENTER | DT_SINGLELINE, c_muted, f_small);
    } else {
        int card_h = S(84), gap = S(10);
        int y = list_top - g_ui.scroll_y;
        for (int i = 0; i < g_ui.reading_count; i++) {
            const Reading* r = &g_ui.readings[i];
            RECT card = { pad, y, W - pad, y + card_h };
            fill_round_rect(mem, card, S(12), c_card, c_border, true);

            int bsz = S(54);
            draw_battery_badge(mem, card.left + S(14), card.top + (card_h - bsz) / 2, bsz, r, c_card, c_text, c_muted, f_num, f_pct);

            int tx = card.left + S(82), tr = card.right - S(42);
            draw_utf8_text(mem, r->name,   (RECT){ tx, card.top + S(14), tr, card.top + S(36) }, DT_LEFT | DT_END_ELLIPSIS | DT_SINGLELINE, c_text, f_name);
            draw_utf8_text(mem, r->detail, (RECT){ tx, card.top + S(38), tr, card.top + S(56) }, DT_LEFT | DT_END_ELLIPSIS | DT_SINGLELINE, c_sub, f_sub);
            draw_utf8_text(mem, r->source, (RECT){ tx, card.top + S(58), tr, card.top + S(74) }, DT_LEFT | DT_END_ELLIPSIS | DT_SINGLELINE, c_muted, f_small);

            RECT cm = { card.right - S(36), card.top + (card_h - S(28)) / 2, card.right - S(8), card.top + (card_h + S(28)) / 2 };
            g_ui.rc_card_menu[i] = cm;
            if (g_ui.hover_id == 100 + i) fill_round_rect(mem, cm, S(6), c_hover, c_hover, false);
            draw_utf8_text(mem, "⋯", cm, DT_CENTER | DT_VCENTER | DT_SINGLELINE, c_sub, f_btn);

            y += card_h + gap;
        }
    }
    SelectClipRgn(mem, NULL);
    DeleteObject(clip);

    // 3. 底部：低电量提醒设置卡片 + 状态条
    RECT alert_card = { pad, H - S(96), W - pad, H - S(38) };
    fill_round_rect(mem, alert_card, S(12), c_card, c_border, true);
    draw_utf8_text(mem, "低电量闪烁提醒", (RECT){ alert_card.left + S(14), alert_card.top + S(10), alert_card.right - S(70), alert_card.top + S(30) }, DT_LEFT | DT_SINGLELINE, c_text, f_name);
    draw_utf8_text(mem, "电量 ≤ 20% 时托盘图标闪烁并推送通知", (RECT){ alert_card.left + S(14), alert_card.top + S(32), alert_card.right - S(70), alert_card.top + S(50) }, DT_LEFT | DT_SINGLELINE, c_muted, f_small);

    // 现代 Fluent ToggleSwitch
    int tw = S(42), th = S(22);
    g_ui.rc_toggle = (RECT){ alert_card.right - S(14) - tw, alert_card.top + (S(58) - th) / 2, alert_card.right - S(14), alert_card.top + (S(58) + th) / 2 };
    fill_round_rect(mem, g_ui.rc_toggle, th, g_ui.alert_enabled ? c_accent : c_hover, g_ui.alert_enabled ? c_accent : c_border, true);
    int ksz = th - S(6);
    int kx = g_ui.alert_enabled ? (g_ui.rc_toggle.right - ksz - S(3)) : (g_ui.rc_toggle.left + S(3));
    int ky = g_ui.rc_toggle.top + S(3);
    fill_round_rect(mem, (RECT){ kx, ky, kx + ksz, ky + ksz }, ksz, g_ui.alert_enabled ? RGB(255, 255, 255) : c_sub, c_text, false);

    draw_utf8_text(mem, "• 后台每 60 秒自动更新电量 · 最小化常驻系统托盘", (RECT){ pad, H - S(28), W - pad, H - S(8) }, DT_CENTER | DT_VCENTER | DT_SINGLELINE, c_muted, f_small);

    BitBlt(hdc, 0, 0, W, H, mem, 0, 0, SRCCOPY);
    DeleteObject(f_title); DeleteObject(f_name); DeleteObject(f_sub); DeleteObject(f_small);
    DeleteObject(f_num); DeleteObject(f_pct); DeleteObject(f_btn);
    SelectObject(mem, old_bmp); DeleteObject(bmp); DeleteDC(mem);
    EndPaint(hwnd, &ps);
}

// ===================== 弹窗 1：重命名对话框 =====================
typedef struct { char text[MAX_STR]; bool accepted; HWND edit; } RenameCtx;
static LRESULT CALLBACK rename_dlg_proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    RenameCtx* ctx = (RenameCtx*)GetWindowLongPtrW(h, GWLP_USERDATA);
    if (m == WM_CREATE) {
        CREATESTRUCTW* cs = (CREATESTRUCTW*)l;
        ctx = (RenameCtx*)cs->lpCreateParams;
        SetWindowLongPtrW(h, GWLP_USERDATA, (LONG_PTR)ctx);
        HFONT f = make_font(13, FW_NORMAL);
        wchar_t wcur[MAX_STR]; utf8_to_wide(ctx->text, wcur, MAX_STR);
        HWND lbl = CreateWindowW(L"STATIC", L"输入新的设备显示名称：", WS_CHILD | WS_VISIBLE, S(18), S(16), S(300), S(20), h, NULL, g_ui.hInst, NULL);
        ctx->edit = CreateWindowExW(WS_EX_CLIENTEDGE, L"EDIT", wcur, WS_CHILD | WS_VISIBLE | ES_AUTOHSCROLL, S(18), S(42), S(304), S(28), h, (HMENU)10, g_ui.hInst, NULL);
        HWND b_ok = CreateWindowW(L"BUTTON", L"保存", WS_CHILD | WS_VISIBLE | BS_DEFPUSHBUTTON, S(164), S(86), S(74), S(30), h, (HMENU)IDOK, g_ui.hInst, NULL);
        HWND b_no = CreateWindowW(L"BUTTON", L"取消", WS_CHILD | WS_VISIBLE, S(248), S(86), S(74), S(30), h, (HMENU)IDCANCEL, g_ui.hInst, NULL);
        SendMessageW(lbl, WM_SETFONT, (WPARAM)f, TRUE); SendMessageW(ctx->edit, WM_SETFONT, (WPARAM)f, TRUE);
        SendMessageW(b_ok, WM_SETFONT, (WPARAM)f, TRUE); SendMessageW(b_no, WM_SETFONT, (WPARAM)f, TRUE);
        SetFocus(ctx->edit);
        return 0;
    }
    if (m == WM_COMMAND && ctx) {
        if (LOWORD(w) == IDOK) {
            wchar_t wb[MAX_STR]; GetWindowTextW(ctx->edit, wb, MAX_STR);
            wide_to_utf8(wb, ctx->text, MAX_STR);
            ctx->accepted = ctx->text[0] != 0;
            DestroyWindow(h);
            return 0;
        }
        if (LOWORD(w) == IDCANCEL) { DestroyWindow(h); return 0; }
    }
    return DefWindowProcW(h, m, w, l);
}

static void run_modal_dialog(const wchar_t* cls, WNDPROC proc, const wchar_t* title, int w_dip, int h_dip, void* param) {
    WNDCLASSW wc = {0}; wc.lpfnWndProc = proc; wc.hInstance = g_ui.hInst; wc.lpszClassName = cls; wc.hbrBackground = (HBRUSH)(COLOR_WINDOW + 1);
    RegisterClassW(&wc);
    RECT pr; GetWindowRect(g_ui.hwnd, &pr);
    int w = S(w_dip), h = S(h_dip);
    int x = pr.left + (pr.right - pr.left - w) / 2, y = pr.top + (pr.bottom - pr.top - h) / 2;
    HWND dlg = CreateWindowExW(WS_EX_DLGMODALFRAME, cls, title, WS_POPUP | WS_CAPTION | WS_SYSMENU | WS_VISIBLE, x, y, w, h, g_ui.hwnd, NULL, g_ui.hInst, param);
    EnableWindow(g_ui.hwnd, FALSE);
    MSG msg;
    while (IsWindow(dlg) && GetMessageW(&msg, NULL, 0, 0) > 0) {
        if (msg.message == WM_KEYDOWN && msg.wParam == VK_ESCAPE) { DestroyWindow(dlg); continue; }
        if (!IsDialogMessageW(dlg, &msg)) { TranslateMessage(&msg); DispatchMessageW(&msg); }
    }
    EnableWindow(g_ui.hwnd, TRUE);
    SetForegroundWindow(g_ui.hwnd);
}

// ===================== 弹窗 2：手动录入协议 (WebHID) =====================
typedef struct { HWND e_name, e_vp, e_req, e_off, lbl_res, btn_test; } ManualCtx;
static bool parse_manual_inputs(ManualCtx* c, int* vid, int* pid, char req[140], int* off, char err[128]) {
    wchar_t wvp[64], wreq[140], woff[16];
    GetWindowTextW(c->e_vp, wvp, 64); GetWindowTextW(c->e_req, wreq, 140); GetWindowTextW(c->e_off, woff, 16);
    char vp[64], rq[140]; wide_to_utf8(wvp, vp, 64); wide_to_utf8(wreq, rq, 140);
    unsigned v = 0, p = 0;
    if (sscanf(vp, "%x:%x", &v, &p) != 2 && sscanf(vp, "%x-%x", &v, &p) != 2 && sscanf(vp, "%x %x", &v, &p) != 2) {
        strcpy(err, "错误：VID:PID 格式不正确，应形如 373B:1278"); return false;
    }
    int n = 0;
    for (int i = 0; rq[i] && n < 139; i++) if (rq[i] != ' ' && rq[i] != '\t') req[n++] = rq[i];
    req[n] = 0;
    if (n < 2) { strcpy(err, "错误：请求帧 Hex 不能为空"); return false; }
    *vid = (int)v; *pid = (int)p; *off = _wtoi(woff);
    if (*off < 1) *off = 2;
    return true;
}

typedef struct { HWND dlg; int vid, pid; ProtocolConfig proto; char msg[256]; } AsyncTestArg;
static DWORD WINAPI manual_test_worker(LPVOID p) {
    AsyncTestArg* a = (AsyncTestArg*)p;
    captured_validate(&a->proto, a->vid, a->pid, 0, a->msg, sizeof(a->msg));
    PostMessageW(a->dlg, WM_PANEL_ASYNC_RES, 0, (LPARAM)a);
    return 0;
}

static LRESULT CALLBACK manual_dlg_proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    ManualCtx* c = (ManualCtx*)GetWindowLongPtrW(h, GWLP_USERDATA);
    if (m == WM_CREATE) {
        c = (ManualCtx*)((CREATESTRUCTW*)l)->lpCreateParams;
        SetWindowLongPtrW(h, GWLP_USERDATA, (LONG_PTR)c);
        HFONT f = make_font(12, FW_NORMAL);
        int x = S(18), cw = S(340);
        HWND t1 = CreateWindowW(L"STATIC", L"设备名称 (如: 蜻蜓 F1 Pro)", WS_CHILD | WS_VISIBLE, x, S(12), cw, S(18), h, NULL, g_ui.hInst, NULL);
        c->e_name = CreateWindowExW(WS_EX_CLIENTEDGE, L"EDIT", L"", WS_CHILD | WS_VISIBLE | ES_AUTOHSCROLL, x, S(32), cw, S(26), h, NULL, g_ui.hInst, NULL);
        HWND t2 = CreateWindowW(L"STATIC", L"VID:PID (十六进制，如: 373B:1278)", WS_CHILD | WS_VISIBLE, x, S(66), cw, S(18), h, NULL, g_ui.hInst, NULL);
        c->e_vp = CreateWindowExW(WS_EX_CLIENTEDGE, L"EDIT", L"", WS_CHILD | WS_VISIBLE | ES_AUTOHSCROLL, x, S(86), cw, S(26), h, NULL, g_ui.hInst, NULL);
        HWND t3 = CreateWindowW(L"STATIC", L"请求帧 Hex (如: 08 04 00 ...)", WS_CHILD | WS_VISIBLE, x, S(120), cw, S(18), h, NULL, g_ui.hInst, NULL);
        c->e_req = CreateWindowExW(WS_EX_CLIENTEDGE, L"EDIT", L"", WS_CHILD | WS_VISIBLE | ES_AUTOHSCROLL, x, S(140), cw, S(26), h, NULL, g_ui.hInst, NULL);
        HWND t4 = CreateWindowW(L"STATIC", L"电量所在字节偏移 (Offset, 1~64)", WS_CHILD | WS_VISIBLE, x, S(174), cw, S(18), h, NULL, g_ui.hInst, NULL);
        c->e_off = CreateWindowExW(WS_EX_CLIENTEDGE, L"EDIT", L"2", WS_CHILD | WS_VISIBLE | ES_NUMBER, x, S(194), S(100), S(26), h, NULL, g_ui.hInst, NULL);
        c->btn_test = CreateWindowW(L"BUTTON", L"测试回读电量", WS_CHILD | WS_VISIBLE, x, S(230), cw, S(30), h, (HMENU)201, g_ui.hInst, NULL);
        c->lbl_res = CreateWindowW(L"STATIC", L"", WS_CHILD | WS_VISIBLE, x, S(266), cw, S(36), h, NULL, g_ui.hInst, NULL);
        HWND ok = CreateWindowW(L"BUTTON", L"保存", WS_CHILD | WS_VISIBLE | BS_DEFPUSHBUTTON, x + S(176), S(310), S(78), S(30), h, (HMENU)IDOK, g_ui.hInst, NULL);
        HWND no = CreateWindowW(L"BUTTON", L"取消", WS_CHILD | WS_VISIBLE, x + S(262), S(310), S(78), S(30), h, (HMENU)IDCANCEL, g_ui.hInst, NULL);
        HWND all[] = { t1, c->e_name, t2, c->e_vp, t3, c->e_req, t4, c->e_off, c->btn_test, c->lbl_res, ok, no };
        for (int i = 0; i < 12; i++) SendMessageW(all[i], WM_SETFONT, (WPARAM)f, TRUE);
        return 0;
    }
    if (m == WM_PANEL_ASYNC_RES && c) {
        AsyncTestArg* a = (AsyncTestArg*)l;
        wchar_t wm[256]; utf8_to_wide(a->msg, wm, 256);
        SetWindowTextW(c->lbl_res, wm);
        EnableWindow(c->btn_test, TRUE);
        free(a);
        return 0;
    }
    if (m == WM_COMMAND && c) {
        int id = LOWORD(w);
        if (id == 201) {
            int vid, pid, off; char req[140], err[128];
            if (!parse_manual_inputs(c, &vid, &pid, req, &off, err)) {
                wchar_t we[128]; utf8_to_wide(err, we, 128); SetWindowTextW(c->lbl_res, we); return 0;
            }
            EnableWindow(c->btn_test, FALSE);
            SetWindowTextW(c->lbl_res, L"正在测试回读...");
            AsyncTestArg* a = (AsyncTestArg*)calloc(1, sizeof(AsyncTestArg));
            a->dlg = h; a->vid = vid; a->pid = pid;
            strcpy(a->proto.kind, "captured"); a->proto.offset = off; a->proto.req_count = 1; strcpy(a->proto.requests[0], req);
            HANDLE th = CreateThread(NULL, 65536, manual_test_worker, a, 0, NULL);
            if (th) CloseHandle(th); else free(a);
            return 0;
        }
        if (id == IDOK) {
            int vid, pid, off; char req[140], err[128], name[MAX_STR];
            if (!parse_manual_inputs(c, &vid, &pid, req, &off, err)) {
                wchar_t we[128]; utf8_to_wide(err, we, 128); SetWindowTextW(c->lbl_res, we); return 0;
            }
            wchar_t wn[MAX_STR]; GetWindowTextW(c->e_name, wn, MAX_STR); wide_to_utf8(wn, name, MAX_STR);
            if (!name[0]) snprintf(name, sizeof(name), "%04X:%04X", vid, pid);
            ProtocolConfig pr = {0};
            make_proto_key(vid, pid, pr.key); strcpy(pr.kind, "captured"); pr.offset = off; pr.req_count = 1; strcpy(pr.requests[0], req);
            dm_add_device(g_ui.dm, vid, pid, name);
            dm_save_protocol(g_ui.dm, vid, pid, &pr);
            DestroyWindow(h);
            return 0;
        }
        if (id == IDCANCEL) { DestroyWindow(h); return 0; }
    }
    return DefWindowProcW(h, m, w, l);
}

// ===================== 弹窗 3：USBPcap 抓包差分向导 =====================
typedef struct {
    HWND cb_dev, e_path, e_lv, lbl_st, btn_go;
    HidIface ifaces[MAX_HID_IFACES];
    int iface_cnt;
    bool has_proto;
    ProtocolConfig proto;
    HidIface selected;
} CaptureCtx;

typedef struct { HWND dlg; wchar_t path[MAX_PATH_STR]; int vid, pid, level; InferResult res; } AsyncPcapArg;
static DWORD WINAPI pcap_worker(LPVOID p) {
    AsyncPcapArg* a = (AsyncPcapArg*)p;
    int fc = 0;
    a->res = pcap_analyze_single(a->path, a->vid, a->pid, a->level, &fc);
    if (fc == 0 && a->res.status != 0)
        strcpy(a->res.message, "抓包中没有找到该设备的有效报文，请确认接收器已正确插好");
    PostMessageW(a->dlg, WM_PANEL_ASYNC_RES, 0, (LPARAM)a);
    return 0;
}

static LRESULT CALLBACK capture_dlg_proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    CaptureCtx* c = (CaptureCtx*)GetWindowLongPtrW(h, GWLP_USERDATA);
    if (m == WM_CREATE) {
        c = (CaptureCtx*)((CREATESTRUCTW*)l)->lpCreateParams;
        SetWindowLongPtrW(h, GWLP_USERDATA, (LONG_PTR)c);
        HFONT f = make_font(12, FW_NORMAL);
        int x = S(18), cw = S(360);
        HWND t1 = CreateWindowW(L"STATIC", L"选择目标 2.4G 设备接口", WS_CHILD | WS_VISIBLE, x, S(12), cw, S(18), h, NULL, g_ui.hInst, NULL);
        c->cb_dev = CreateWindowW(L"COMBOBOX", NULL, WS_CHILD | WS_VISIBLE | CBS_DROPDOWNLIST | WS_VSCROLL, x, S(32), cw, S(180), h, NULL, g_ui.hInst, NULL);

        HidIface all[MAX_HID_IFACES];
        int total = hid_enumerate(all, MAX_HID_IFACES, false);
        c->iface_cnt = 0;
        for (int i = 0; i < total; i++) {
            if (all[i].usage_page >= 0xFF00 || all[i].out_len >= 2) {
                c->ifaces[c->iface_cnt++] = all[i];
                wchar_t lbl[128];
                swprintf(lbl, 128, L"%04X:%04X UP=%04X U=%04X in=%u out=%u feat=%u",
                         all[i].vid, all[i].pid, all[i].usage_page, all[i].usage, all[i].in_len, all[i].out_len, all[i].feat_len);
                SendMessageW(c->cb_dev, CB_ADDSTRING, 0, (LPARAM)lbl);
            }
        }
        if (c->iface_cnt > 0) SendMessageW(c->cb_dev, CB_SETCURSEL, 0, 0);

        HWND t2 = CreateWindowW(L"STATIC", L"PCAP 抓包文件路径", WS_CHILD | WS_VISIBLE, x, S(66), cw, S(18), h, NULL, g_ui.hInst, NULL);
        c->e_path = CreateWindowExW(WS_EX_CLIENTEDGE, L"EDIT", L"", WS_CHILD | WS_VISIBLE | ES_AUTOHSCROLL, x, S(86), cw - S(76), S(26), h, NULL, g_ui.hInst, NULL);
        HWND b_br = CreateWindowW(L"BUTTON", L"浏览...", WS_CHILD | WS_VISIBLE, x + cw - S(70), S(85), S(70), S(28), h, (HMENU)301, g_ui.hInst, NULL);
        HWND t3 = CreateWindowW(L"STATIC", L"当前厂商官方软件显示的电量 (%)", WS_CHILD | WS_VISIBLE, x, S(122), cw, S(18), h, NULL, g_ui.hInst, NULL);
        c->e_lv = CreateWindowExW(WS_EX_CLIENTEDGE, L"EDIT", L"85", WS_CHILD | WS_VISIBLE | ES_NUMBER, x, S(142), S(100), S(26), h, NULL, g_ui.hInst, NULL);
        c->btn_go = CreateWindowW(L"BUTTON", L"执行差分分析与推断", WS_CHILD | WS_VISIBLE, x, S(180), cw, S(30), h, (HMENU)302, g_ui.hInst, NULL);
        c->lbl_st = CreateWindowW(L"STATIC", L"", WS_CHILD | WS_VISIBLE, x, S(218), cw, S(42), h, NULL, g_ui.hInst, NULL);
        HWND ok = CreateWindowW(L"BUTTON", L"保存并启用", WS_CHILD | WS_VISIBLE | BS_DEFPUSHBUTTON, x + cw - S(176), S(268), S(90), S(30), h, (HMENU)IDOK, g_ui.hInst, NULL);
        HWND no = CreateWindowW(L"BUTTON", L"取消", WS_CHILD | WS_VISIBLE, x + cw - S(80), S(268), S(80), S(30), h, (HMENU)IDCANCEL, g_ui.hInst, NULL);
        HWND allw[] = { t1, c->cb_dev, t2, c->e_path, b_br, t3, c->e_lv, c->btn_go, c->lbl_st, ok, no };
        for (int i = 0; i < 11; i++) SendMessageW(allw[i], WM_SETFONT, (WPARAM)f, TRUE);
        return 0;
    }
    if (m == WM_PANEL_ASYNC_RES && c) {
        AsyncPcapArg* a = (AsyncPcapArg*)l;
        EnableWindow(c->btn_go, TRUE);
        if (a->res.status == 0) {
            c->has_proto = true; c->proto = a->res.proto;
            char okm[160]; snprintf(okm, sizeof(okm), "推断成功！电量位于第 %d 字节，点击「保存并启用」完成添加。", c->proto.offset);
            wchar_t wm[160]; utf8_to_wide(okm, wm, 160); SetWindowTextW(c->lbl_st, wm);
        } else {
            c->has_proto = false;
            wchar_t wm[256]; utf8_to_wide(a->res.message, wm, 256); SetWindowTextW(c->lbl_st, wm);
        }
        free(a);
        return 0;
    }
    if (m == WM_COMMAND && c) {
        int id = LOWORD(w);
        if (id == 301) {
            HMODULE cm = LoadLibraryW(L"comdlg32.dll");
            if (cm) {
                PFN_GetOpenFileNameW fn = (PFN_GetOpenFileNameW)GetProcAddress(cm, "GetOpenFileNameW");
                wchar_t file[MAX_PATH_STR] = {0};
                OPENFILENAMEW ofn = {0};
                ofn.lStructSize = sizeof(ofn); ofn.hwndOwner = h;
                ofn.lpstrFilter = L"PCAP 抓包文件 (*.pcap;*.cap)\0*.pcap;*.cap\0所有文件 (*.*)\0*.*\0";
                ofn.lpstrFile = file; ofn.nMaxFile = MAX_PATH_STR;
                ofn.Flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST;
                if (fn && fn(&ofn)) SetWindowTextW(c->e_path, file);
                FreeLibrary(cm);
            }
            return 0;
        }
        if (id == 302) {
            wchar_t wp[MAX_PATH_STR], wlv[16];
            GetWindowTextW(c->e_path, wp, MAX_PATH_STR); GetWindowTextW(c->e_lv, wlv, 16);
            if (!wp[0] || GetFileAttributesW(wp) == INVALID_FILE_ATTRIBUTES) {
                SetWindowTextW(c->lbl_st, L"错误：PCAP 文件不存在，请先浏览选择有效的抓包文件"); return 0;
            }
            int sel = (int)SendMessageW(c->cb_dev, CB_GETCURSEL, 0, 0);
            if (sel >= 0 && sel < c->iface_cnt) c->selected = c->ifaces[sel];
            EnableWindow(c->btn_go, FALSE);
            SetWindowTextW(c->lbl_st, L"正在解析 PCAP 报文并过滤噪声...");
            AsyncPcapArg* a = (AsyncPcapArg*)calloc(1, sizeof(AsyncPcapArg));
            a->dlg = h; wcsncpy(a->path, wp, MAX_PATH_STR - 1);
            a->vid = (sel >= 0 && sel < c->iface_cnt) ? c->selected.vid : 0;
            a->pid = (sel >= 0 && sel < c->iface_cnt) ? c->selected.pid : 0;
            a->level = _wtoi(wlv);
            HANDLE th = CreateThread(NULL, 65536, pcap_worker, a, 0, NULL);
            if (th) CloseHandle(th); else free(a);
            return 0;
        }
        if (id == IDOK) {
            if (!c->has_proto) { SetWindowTextW(c->lbl_st, L"请先选择设备并成功分析推断协议后再保存"); return 0; }
            char name[MAX_STR] = {0};
            hid_read_strings(c->selected.path, name, MAX_STR, NULL, 0);
            if (!name[0]) snprintf(name, sizeof(name), "%04X:%04X", c->selected.vid, c->selected.pid);
            make_proto_key(c->selected.vid, c->selected.pid, c->proto.key);
            dm_add_device(g_ui.dm, c->selected.vid, c->selected.pid, name);
            dm_save_protocol(g_ui.dm, c->selected.vid, c->selected.pid, &c->proto);
            DestroyWindow(h);
            return 0;
        }
        if (id == IDCANCEL) { DestroyWindow(h); return 0; }
    }
    return DefWindowProcW(h, m, w, l);
}

// ===================== 主面板窗口过程 =====================
static int hit_test_panel(POINT pt) {
    if (PtInRect(&g_ui.rc_refresh, pt)) return 1;
    if (PtInRect(&g_ui.rc_more, pt))    return 2;
    if (PtInRect(&g_ui.rc_close, pt))   return 3;
    if (PtInRect(&g_ui.rc_toggle, pt))  return 4;
    for (int i = 0; i < g_ui.reading_count; i++)
        if (PtInRect(&g_ui.rc_card_menu[i], pt)) return 100 + i;
    return 0;
}

static LRESULT CALLBACK panel_wnd_proc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    switch (msg) {
        case WM_PAINT: paint_panel(hwnd); return 0;
        case WM_ERASEBKGND: return 1;
        case WM_MOUSEMOVE: {
            POINT pt = { (short)LOWORD(lParam), (short)HIWORD(lParam) };
            int hit = hit_test_panel(pt);
            if (hit != g_ui.hover_id) { g_ui.hover_id = hit; InvalidateRect(hwnd, NULL, FALSE); }
            SetCursor(LoadCursorW(NULL, hit ? IDC_HAND : IDC_ARROW));
            return 0;
        }
        case WM_MOUSEWHEEL: {
            int delta = GET_WHEEL_DELTA_WPARAM(wParam);
            int content_h = g_ui.reading_count * S(94);
            RECT rc; GetClientRect(hwnd, &rc);
            int view_h = (rc.bottom - S(108)) - S(56);
            int max_scroll = content_h > view_h ? (content_h - view_h) : 0;
            g_ui.scroll_y -= (delta / 120) * S(36);
            if (g_ui.scroll_y < 0) g_ui.scroll_y = 0;
            if (g_ui.scroll_y > max_scroll) g_ui.scroll_y = max_scroll;
            InvalidateRect(hwnd, NULL, FALSE);
            return 0;
        }
        case WM_LBUTTONUP: {
            POINT pt = { (short)LOWORD(lParam), (short)HIWORD(lParam) };
            int hit = hit_test_panel(pt);
            if (hit == 1) { if (g_ui.on_refresh) g_ui.on_refresh(g_ui.cb_ctx, true); }
            else if (hit == 2) {
                HMENU m = CreatePopupMenu();
                AppendMenuW(m, MF_STRING, 1, L"手动录入协议 (WebHID)");
                AppendMenuW(m, MF_STRING, 2, L"USBPcap 抓包差分向导");
                POINT sp; GetCursorPos(&sp);
                int cmd = TrackPopupMenu(m, TPM_RETURNCMD | TPM_RIGHTALIGN, sp.x, sp.y, 0, hwnd, NULL);
                DestroyMenu(m);
                if (cmd == 1) {
                    ManualCtx mc = {0};
                    run_modal_dialog(L"BS_ManualDlg", manual_dlg_proc, L"手动录入协议 (WebHID)", 392, 392, &mc);
                    if (g_ui.on_refresh) g_ui.on_refresh(g_ui.cb_ctx, true);
                } else if (cmd == 2) {
                    CaptureCtx cc = {0};
                    run_modal_dialog(L"BS_CaptureDlg", capture_dlg_proc, L"USBPcap 抓包差分向导", 412, 350, &cc);
                    if (g_ui.on_refresh) g_ui.on_refresh(g_ui.cb_ctx, true);
                }
            }
            else if (hit == 3) { ui_panel_destroy(); }
            else if (hit == 4) {
                if (g_ui.on_alert) g_ui.on_alert(g_ui.cb_ctx, !g_ui.alert_enabled);
            }
            else if (hit >= 100 && hit - 100 < g_ui.reading_count) {
                int idx = hit - 100;
                Reading target = g_ui.readings[idx];
                HMENU m = CreatePopupMenu();
                AppendMenuW(m, MF_STRING, 1, L"重命名");
                AppendMenuW(m, MF_SEPARATOR, 0, NULL);
                AppendMenuW(m, MF_STRING, 2, L"从列表移除");
                POINT sp; GetCursorPos(&sp);
                int cmd = TrackPopupMenu(m, TPM_RETURNCMD | TPM_RIGHTALIGN, sp.x, sp.y, 0, hwnd, NULL);
                DestroyMenu(m);
                if (cmd == 1) {
                    RenameCtx rctx = {0};
                    strncpy(rctx.text, target.name, MAX_STR - 1);
                    run_modal_dialog(L"BS_RenameDlg", rename_dlg_proc, L"重命名设备", 356, 166, &rctx);
                    if (rctx.accepted) {
                        dm_rename_device(g_ui.dm, target.device_key, rctx.text);
                        if (g_ui.on_sync) g_ui.on_sync(g_ui.cb_ctx);
                    }
                } else if (cmd == 2) {
                    wchar_t wname[MAX_STR], wmsg[200];
                    utf8_to_wide(target.name, wname, MAX_STR);
                    swprintf(wmsg, 200, L"确定要移除设备 [%ls] 吗？", wname);
                    if (MessageBoxW(hwnd, wmsg, L"确认移除", MB_YESNO | MB_ICONQUESTION) == IDYES) {
                        dm_remove_device(g_ui.dm, target.device_key);
                        if (g_ui.on_sync) g_ui.on_sync(g_ui.cb_ctx);
                    }
                }
            }
            return 0;
        }
        case WM_KEYDOWN:
            if (wParam == VK_ESCAPE) { ui_panel_destroy(); return 0; }
            break;
        case WM_CLOSE:
            ui_panel_destroy();
            return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

void ui_panel_init(HINSTANCE hInst, DeviceManager* dm, UiRefreshCallback on_refresh, UiToggleAlertCallback on_alert, UiSyncCallback on_sync, void* ctx) {
    memset(&g_ui, 0, sizeof(g_ui));
    g_ui.hInst = hInst; g_ui.dm = dm;
    g_ui.on_refresh = on_refresh; g_ui.on_alert = on_alert; g_ui.on_sync = on_sync; g_ui.cb_ctx = ctx;
    g_ui.alert_enabled = dm_get_low_battery_alert(dm);
}

bool ui_panel_is_visible(void) { return g_ui.hwnd != NULL && IsWindow(g_ui.hwnd); }

void ui_panel_toggle(void) {
    if (ui_panel_is_visible()) { ui_panel_destroy(); return; }

    WNDCLASSW wc = {0};
    wc.lpfnWndProc = panel_wnd_proc;
    wc.hInstance = g_ui.hInst;
    wc.lpszClassName = L"BattSentry_NativePanel";
    wc.hIcon = LoadIconW(g_ui.hInst, MAKEINTRESOURCEW(1));
    wc.hCursor = LoadCursorW(NULL, IDC_ARROW);
    RegisterClassW(&wc);

    g_ui.dark = is_system_dark_mode();
    g_ui.scroll_y = 0; g_ui.hover_id = 0;
    g_ui.reading_count = dm_get_readings(g_ui.dm, g_ui.readings, MAX_DEVICES);
    g_ui.alert_enabled = dm_get_low_battery_alert(g_ui.dm);

    // 先创建获取真实 PerMonitorV2 DPI，再精准定位到右下角托盘上方
    g_ui.hwnd = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, wc.lpszClassName, L"2.4G 外设电量",
                                WS_POPUP | WS_BORDER, 0, 0, 100, 100, NULL, NULL, g_ui.hInst, NULL);
    if (!g_ui.hwnd) return;

    g_ui.scale = get_window_scale(g_ui.hwnd);
    apply_win11_dwm(g_ui.hwnd, g_ui.dark);

    int w = S(PANEL_W_DIP), h = S(PANEL_H_DIP);
    RECT wa; SystemParametersInfoW(SPI_GETWORKAREA, 0, &wa, 0);
    int x = wa.right - w - S(14);
    int y = wa.bottom - h - S(14);
    if (x < wa.left) x = wa.left;
    if (y < wa.top) y = wa.top;

    SetWindowPos(g_ui.hwnd, HWND_TOPMOST, x, y, w, h, SWP_SHOWWINDOW);
    SetForegroundWindow(g_ui.hwnd);
    InvalidateRect(g_ui.hwnd, NULL, TRUE);
}

void ui_panel_update_readings(const Reading* readings, int count) {
    g_ui.reading_count = count < MAX_DEVICES ? count : MAX_DEVICES;
    if (g_ui.reading_count > 0) memcpy(g_ui.readings, readings, (size_t)g_ui.reading_count * sizeof(Reading));
    if (ui_panel_is_visible()) InvalidateRect(g_ui.hwnd, NULL, FALSE);
}

void ui_panel_sync_alert(bool enabled) {
    g_ui.alert_enabled = enabled;
    if (ui_panel_is_visible()) InvalidateRect(g_ui.hwnd, NULL, FALSE);
}

void ui_panel_destroy(void) {
    if (g_ui.hwnd) {
        DestroyWindow(g_ui.hwnd);
        g_ui.hwnd = NULL;
    }
    // 面板关闭立即归还物理工作集内存
    SetProcessWorkingSetSize(GetCurrentProcess(), (SIZE_T)-1, (SIZE_T)-1);
}
