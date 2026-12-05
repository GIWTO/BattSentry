#include "core.h"
#include <math.h>
#include <string.h>

#ifndef M_PI
#define M_PI 3.14159265358979323846
#endif

static float clampf(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }

// 预乘/标准 BGRA 混合（源覆盖，抗锯齿 coverage 0..1）
static void blend_px(uint32_t* dst, uint8_t r, uint8_t g, uint8_t b, uint8_t a, float cov) {
    float sa = (a / 255.0f) * clampf(cov, 0.0f, 1.0f);
    if (sa <= 0.001f) return;
    uint32_t d = *dst;
    float da = ((d >> 24) & 0xFF) / 255.0f;
    float dr = ((d >> 16) & 0xFF) / 255.0f;
    float dg = ((d >> 8) & 0xFF) / 255.0f;
    float db = (d & 0xFF) / 255.0f;
    float out_a = sa + da * (1.0f - sa);
    if (out_a <= 0.0001f) return;
    float out_r = ((r / 255.0f) * sa + dr * da * (1.0f - sa)) / out_a;
    float out_g = ((g / 255.0f) * sa + dg * da * (1.0f - sa)) / out_a;
    float out_b = ((b / 255.0f) * sa + db * da * (1.0f - sa)) / out_a;
    *dst = ((uint32_t)(clampf(out_a, 0, 1) * 255.0f + 0.5f) << 24)
         | ((uint32_t)(clampf(out_r, 0, 1) * 255.0f + 0.5f) << 16)
         | ((uint32_t)(clampf(out_g, 0, 1) * 255.0f + 0.5f) << 8)
         |  (uint32_t)(clampf(out_b, 0, 1) * 255.0f + 0.5f);
}

static float sd_segment(float px, float py, float ax, float ay, float bx, float by) {
    float pax = px - ax, pay = py - ay, bax = bx - ax, bay = by - ay;
    float denom = bax * bax + bay * bay;
    float h = denom > 1e-6f ? clampf((pax * bax + pay * bay) / denom, 0.0f, 1.0f) : 0.0f;
    float dx = pax - bax * h, dy = pay - bay * h;
    return sqrtf(dx * dx + dy * dy);
}

static float sd_rounded_box(float px, float py, float cx, float cy, float bx, float by, float r) {
    float qx = fabsf(px - cx) - bx + r;
    float qy = fabsf(py - cy) - by + r;
    float mx = qx > 0 ? qx : 0, my = qy > 0 ? qy : 0;
    float inside = (qx > qy ? qx : qy);
    return sqrtf(mx * mx + my * my) + (inside < 0 ? inside : 0) - r;
}

static bool point_in_poly(float px, float py, const float (*pts)[2], int n) {
    bool inside = false;
    for (int i = 0, j = n - 1; i < n; j = i++) {
        float xi = pts[i][0], yi = pts[i][1], xj = pts[j][0], yj = pts[j][1];
        if (((yi > py) != (yj > py)) && (px < (xj - xi) * (py - yi) / (yj - yi + 1e-6f) + xi))
            inside = !inside;
    }
    return inside;
}

void raster_draw_ring_on_bgra(uint32_t* bgra, int w, int h, float cx, float cy, float radius, float thickness, bool has_level, int level, bool charging) {
    uint8_t ar, ag, ab;
    if (!has_level) { ar = 128; ag = 128; ab = 128; }
    else if (level >= 60) { ar = 46; ag = 204; ab = 113; }
    else if (level >= 30) { ar = 241; ag = 196; ab = 15; }
    else { ar = 231; ag = 76; ab = 60; }

    float half_w = thickness * 0.5f;
    float sweep = (has_level && level > 0) ? (float)(2.0 * M_PI * clampf((float)level, 0.0f, 100.0f) / 100.0) : 0.0f;
    float start_x = cx, start_y = cy - radius;
    float end_ang = -0.5f * (float)M_PI + sweep;
    float end_x = cx + radius * cosf(end_ang);
    float end_y = cy + radius * sinf(end_ang);

    int x0 = (int)floorf(cx - radius - half_w - 2), x1 = (int)ceilf(cx + radius + half_w + 2);
    int y0 = (int)floorf(cy - radius - half_w - 2), y1 = (int)ceilf(cy + radius + half_w + 2);
    if (x0 < 0) x0 = 0; if (y0 < 0) y0 = 0;
    if (x1 >= w) x1 = w - 1; if (y1 >= h) y1 = h - 1;

    for (int y = y0; y <= y1; y++) {
        for (int x = x0; x <= x1; x++) {
            float px = x + 0.5f, py = y + 0.5f;
            float dx = px - cx, dy = py - cy;
            float dist = sqrtf(dx * dx + dy * dy);
            float d_ring = fabsf(dist - radius) - half_w;

            // 1. 底轨圆环
            float cov_track = clampf(0.5f - d_ring, 0.0f, 1.0f);
            if (cov_track > 0.0f) blend_px(&bgra[y * w + x], 50, 60, 75, 165, cov_track);

            // 2. 电量弧度（带圆角端帽）
            if (sweep > 0.001f) {
                float d_arc;
                if (level >= 100) {
                    d_arc = d_ring;
                } else {
                    float ang = atan2f(dy, dx) + 0.5f * (float)M_PI;
                    if (ang < 0) ang += (float)(2.0 * M_PI);
                    if (ang <= sweep) {
                        d_arc = d_ring;
                    } else {
                        float d1 = hypotf(px - start_x, py - start_y) - half_w;
                        float d2 = hypotf(px - end_x, py - end_y) - half_w;
                        d_arc = d1 < d2 ? d1 : d2;
                    }
                }
                float cov_arc = clampf(0.5f - d_arc, 0.0f, 1.0f);
                if (cov_arc > 0.0f) blend_px(&bgra[y * w + x], ar, ag, ab, 255, cov_arc);
            }
        }
    }
    (void)charging;
}

static HICON bgra_to_hicon(const uint32_t* bgra, int size) {
    BITMAPV5HEADER bi;
    memset(&bi, 0, sizeof(bi));
    bi.bV5Size = sizeof(bi);
    bi.bV5Width = size;
    bi.bV5Height = -size; // 自顶向下
    bi.bV5Planes = 1;
    bi.bV5BitCount = 32;
    bi.bV5Compression = BI_BITFIELDS;
    bi.bV5RedMask   = 0x00FF0000;
    bi.bV5GreenMask = 0x0000FF00;
    bi.bV5BlueMask  = 0x000000FF;
    bi.bV5AlphaMask = 0xFF000000;

    void* bits = NULL;
    HDC hdc = GetDC(NULL);
    HBITMAP hColor = CreateDIBSection(hdc, (BITMAPINFO*)&bi, DIB_RGB_COLORS, &bits, NULL, 0);
    ReleaseDC(NULL, hdc);
    if (!hColor || !bits) { if (hColor) DeleteObject(hColor); return NULL; }

    memcpy(bits, bgra, (size_t)(size * size * 4));
    HBITMAP hMask = CreateBitmap(size, size, 1, 1, NULL);
    ICONINFO ii = { TRUE, 0, 0, hMask, hColor };
    HICON hIcon = CreateIconIndirect(&ii);
    DeleteObject(hColor);
    DeleteObject(hMask);
    return hIcon;
}

HICON raster_create_battery_icon(bool has_level, int level, DeviceCategory cat, bool charging, bool low_alert, bool alert_phase) {
    enum { S = 32 };
    uint32_t px[S * S];
    memset(px, 0, sizeof(px));

    // 1. 低电量闪烁「亮」相位：实心红底 + 白色感叹号（SDF 抗锯齿）
    if (low_alert && alert_phase) {
        for (int y = 0; y < S; y++) {
            for (int x = 0; x < S; x++) {
                float fx = x + 0.5f, fy = y + 0.5f;
                float d_bg = hypotf(fx - 16.0f, fy - 16.0f) - 14.5f;
                blend_px(&px[y * S + x], 231, 76, 60, 240, 0.5f - d_bg);

                float d_bar = sd_segment(fx, fy, 16.0f, 8.2f, 16.0f, 17.5f) - 1.75f;
                float d_dot = hypotf(fx - 16.0f, fy - 22.8f) - 1.85f;
                float d_fg = d_bar < d_dot ? d_bar : d_dot;
                blend_px(&px[y * S + x], 255, 255, 255, 255, 0.5f - d_fg);
            }
        }
        return bgra_to_hicon(px, S);
    }

    // 2. 电量底轨 + 彩色圆弧
    raster_draw_ring_on_bgra(px, S, S, 16.0f, 16.0f, 12.8f, 3.5f, has_level, level, charging);

    // 3. 中心视觉标识：充电闪电 > 设备微剪影 > 状态微点
    if (charging) {
        static const float bolt[6][2] = {
            {16.8f, 8.5f}, {12.6f, 16.2f}, {15.6f, 16.2f}, {14.5f, 23.5f}, {19.4f, 14.5f}, {16.4f, 14.5f}
        };
        for (int y = 7; y <= 25; y++) {
            for (int x = 11; x <= 21; x++) {
                int hits = 0;
                for (int sy = 0; sy < 4; sy++)
                    for (int sx = 0; sx < 4; sx++)
                        if (point_in_poly(x + (sx + 0.5f) * 0.25f, y + (sy + 0.5f) * 0.25f, bolt, 6)) hits++;
                if (hits > 0) blend_px(&px[y * S + x], 255, 255, 255, 255, hits / 16.0f);
            }
        }
    } else {
        for (int y = 8; y <= 24; y++) {
            for (int x = 8; x <= 24; x++) {
                float fx = x + 0.5f, fy = y + 0.5f;
                float d = 100.0f;
                if (cat == CAT_MOUSE) {
                    float d_box = fabsf(sd_rounded_box(fx, fy, 16.0f, 16.0f, 4.0f, 6.0f, 2.5f)) - 0.65f;
                    float d_whl = sd_segment(fx, fy, 16.0f, 10.2f, 16.0f, 13.4f) - 0.65f;
                    d = d_box < d_whl ? d_box : d_whl;
                } else if (cat == CAT_KEYBOARD) {
                    float d_box = fabsf(sd_rounded_box(fx, fy, 16.0f, 16.0f, 6.5f, 4.0f, 1.5f)) - 0.65f;
                    float d_mid = sd_segment(fx, fy, 12.0f, 16.0f, 20.0f, 16.0f) - 0.6f;
                    d = d_box < d_mid ? d_box : d_mid;
                } else if (cat == CAT_HEADSET) {
                    float d_arc = (fy <= 15.5f) ? (fabsf(hypotf(fx - 16.0f, fy - 15.2f) - 5.0f) - 0.65f) : 100.0f;
                    float d_l = sd_rounded_box(fx, fy, 11.1f, 17.2f, 1.1f, 2.3f, 0.5f);
                    float d_r = sd_rounded_box(fx, fy, 20.9f, 17.2f, 1.1f, 2.3f, 0.5f);
                    d = d_arc < d_l ? d_arc : d_l;
                    if (d_r < d) d = d_r;
                } else if (!has_level) {
                    d = hypotf(fx - 16.0f, fy - 16.0f) - 1.6f;
                }
                if (d < 1.0f) blend_px(&px[y * S + x], 235, 240, 245, 225, 0.5f - d);
            }
        }
    }

    return bgra_to_hicon(px, S);
}
