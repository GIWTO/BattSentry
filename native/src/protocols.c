#include "core.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>

// Linux 内核 drivers/hid/hid-logitech-hidpp.c 官方 100 阶单节 Li-Po 标定表 (4186mV=100% ~ 3537mV=1%)
static const uint16_t kLiPoTable[100] = {
    4186, 4156, 4143, 4133, 4122, 4113, 4103, 4094, 4086, 4075, 4067, 4059, 4051, 4043, 4035, 4027, 4019, 4011, 4003, 3997,
    3989, 3983, 3976, 3969, 3961, 3955, 3949, 3942, 3935, 3929, 3922, 3916, 3909, 3902, 3896, 3890, 3883, 3877, 3870, 3865,
    3859, 3853, 3848, 3842, 3837, 3833, 3828, 3824, 3819, 3815, 3811, 3808, 3804, 3800, 3797, 3793, 3790, 3787, 3784, 3781,
    3778, 3775, 3772, 3770, 3767, 3764, 3762, 3759, 3757, 3754, 3751, 3748, 3744, 3741, 3737, 3734, 3730, 3726, 3724, 3720,
    3717, 3714, 3710, 3706, 3702, 3697, 3693, 3688, 3683, 3677, 3671, 3666, 3662, 3658, 3654, 3646, 3633, 3612, 3579, 3537
};

static const struct { int mv; double pct; } kAlkalineAnchors[7] = {
    { 1550, 100.0 }, { 1450, 85.0 }, { 1350, 65.0 }, { 1280, 45.0 }, { 1200, 25.0 }, { 1100, 10.0 }, { 950, 0.0 }
};

static const uint8_t kDeviceIndices[7] = { 1, 2, 0xFF, 3, 4, 5, 6 };
static const struct { uint16_t feat; uint8_t func; } kBatFeatures[3] = {
    { 0x1004, 0x01 }, { 0x1001, 0x00 }, { 0x1000, 0x00 }
};

typedef enum { CALL_OK, CALL_UNSUPPORTED, CALL_ASLEEP, CALL_OFFLINE } CallState;

static int clamp_int(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

int logi_voltage_to_percent(int mv) {
    if (mv <= 0) return 0;
    if (mv >= 900 && mv <= 1600) {
        if (mv >= kAlkalineAnchors[0].mv) return 100;
        if (mv <= kAlkalineAnchors[6].mv) return 0;
        for (int i = 0; i < 6; i++) {
            int hi = kAlkalineAnchors[i].mv, lo = kAlkalineAnchors[i + 1].mv;
            if (mv <= hi && mv >= lo) {
                double ratio = (double)(mv - lo) / (double)(hi - lo);
                double pct = kAlkalineAnchors[i + 1].pct + ratio * (kAlkalineAnchors[i].pct - kAlkalineAnchors[i + 1].pct);
                return clamp_int((int)llround(pct), 0, 100);
            }
        }
        return 0;
    }

    if (mv >= kLiPoTable[0]) return 100;
    if (mv <= 3500) return 0;
    if (mv < kLiPoTable[99]) {
        double f = (double)(mv - 3500) / (double)(kLiPoTable[99] - 3500);
        return clamp_int((int)llround(f), 0, 1);
    }

    int lo = 0, hi = 99;
    while (lo + 1 < hi) {
        int mid = (lo + hi) >> 1;
        if (kLiPoTable[mid] >= mv) lo = mid;
        else hi = mid;
    }
    int upper = kLiPoTable[lo], lower = kLiPoTable[hi];
    if (upper == lower) return 100 - lo;
    double frac = (double)(mv - lower) / (double)(upper - lower);
    return (int)llround((100 - hi) + frac);
}

bool logi_is_hidpp_iface(const HidIface* i) {
    return i && i->vid == LOGITECH_VID && (i->usage_page == 0xFF00 || i->usage_page == 0xFF43)
        && ((i->usage == 0x0002 && i->out_len >= 20) || (i->usage == 0x0001 && i->out_len >= 7));
}

static CallState logi_call(
    HidDevice* primary, HidDevice* short_err, uint8_t report_id, uint8_t dev_idx,
    uint8_t feat_idx, uint8_t func, const uint8_t* params, int param_len,
    int pkt_len, int timeout_ms, uint8_t* rep_out, int* rep_len)
{
    uint8_t body[64];
    memset(body, 0, (size_t)pkt_len);
    body[0] = report_id;
    body[1] = dev_idx;
    body[2] = feat_idx;
    body[3] = (uint8_t)(((func & 0x0F) << 4) | 0x01);
    if (params && param_len > 0) {
        int cp = param_len < pkt_len - 4 ? param_len : pkt_len - 4;
        memcpy(body + 4, params, (size_t)cp);
    }

    hid_flush_input(primary);
    if (short_err) hid_flush_input(short_err);
    if (!hid_write_output(primary, body, pkt_len)) return CALL_OFFLINE;

    uint8_t buf[64];
    ULONGLONG deadline = GetTickCount64() + (ULONGLONG)timeout_ms;
    for (;;) {
        ULONGLONG now = GetTickCount64();
        if (now >= deadline) return CALL_OFFLINE;
        int n = 0;
        int which = hid_read_either(primary, short_err, buf, sizeof(buf), (int)(deadline - now), &n);
        if (which < 0) return CALL_OFFLINE;
        if (n < 4 || buf[1] != dev_idx) continue;

        if (buf[2] == 0x8F) {
            uint8_t err = n >= 6 ? buf[5] : 0;
            return err == 0x09 ? CALL_ASLEEP : (err == 0x05 || err == 0x08) ? CALL_OFFLINE : CALL_UNSUPPORTED;
        }
        if (buf[0] != report_id) continue;
        if (buf[2] == 0xFF) {
            uint8_t err = n >= 6 ? buf[5] : 0;
            return err == 0x09 ? CALL_ASLEEP : CALL_UNSUPPORTED;
        }
        if (buf[2] == feat_idx && ((buf[3] >> 4) & 0x0F) == func) {
            if (rep_out && rep_len) {
                memcpy(rep_out, buf, (size_t)n);
                *rep_len = n;
            }
            return CALL_OK;
        }
    }
}

static bool parse_battery_20(uint16_t feat_id, const uint8_t* rep, int len, const char* hint, Reading* out) {
    memset(out, 0, sizeof(*out));
    if (feat_id == 0x1004 || feat_id == 0x1000) {
        int st_idx = (feat_id == 0x1004) ? 5 : 6;
        if (len <= st_idx) return false;
        uint8_t st = rep[st_idx];
        const char* str = (st == 1 || st == 2 || st == 4) ? "充电中" : (st == 3 ? "已充满" : "正常放电");
        out->ok = true; out->has_level = true; out->level = clamp_int(rep[4], 0, 100);
        out->charging = (st == 1 || st == 2 || st == 3 || st == 4);
        strncpy(out->name, "罗技无线鼠标", MAX_STR - 1);
        strncpy(out->source, "罗技 Lightspeed (HID++ 2.0)", MAX_STR - 1);
        strncpy(out->status, "ok", sizeof(out->status) - 1);
        strncpy(out->detail, str, MAX_STR - 1);
        if (hint) strncpy(out->channel_hint, hint, sizeof(out->channel_hint) - 1);
        return true;
    }
    if (feat_id == 0x1001 && len >= 7) {
        int mv = ((int)rep[4] << 8) | rep[5];
        if (mv <= 0 || mv > 20000) return false;
        uint8_t flags = rep[6];
        bool ext = (flags & 0x80) != 0, crit = (flags & 0x20) != 0;
        int bits = flags & 0x03;
        bool full = ext && (bits == 1 || bits == 3);
        bool not_chg = ext && (bits == 2);
        const char* str = !ext ? "正常放电" : full ? "已充满" : not_chg ? "外部供电未充电"
            : (flags & 0x08) ? "快充中" : (flags & 0x10) ? "慢充中" : "充电中";
        out->ok = true; out->has_level = true;
        out->level = full ? 100 : logi_voltage_to_percent(mv);
        out->charging = ext && !not_chg;
        strncpy(out->name, "罗技无线鼠标", MAX_STR - 1);
        strncpy(out->source, "罗技 Lightspeed (HID++ 2.0)", MAX_STR - 1);
        strncpy(out->status, "ok", sizeof(out->status) - 1);
        if (crit) snprintf(out->detail, MAX_STR, "%d mV / %s / 低电告警", mv, str);
        else snprintf(out->detail, MAX_STR, "%d mV / %s", mv, str);
        if (hint) strncpy(out->channel_hint, hint, sizeof(out->channel_hint) - 1);
        return true;
    }
    return false;
}

static bool read_hidpp_10(HidDevice* dev, uint8_t dev_idx, Reading* out) {
    uint8_t body[7] = { 0x10, dev_idx, 0x0D, 0, 0, 0, 0 };
    hid_flush_input(dev);
    if (!hid_write_output(dev, body, 7)) return false;

    uint8_t buf[64];
    ULONGLONG deadline = GetTickCount64() + 60;
    for (;;) {
        ULONGLONG now = GetTickCount64();
        if (now >= deadline) return false;
        int n = 0;
        if (hid_read_either(dev, NULL, buf, sizeof(buf), (int)(deadline - now), &n) < 0) return false;
        if (n < 4 || buf[1] != dev_idx) continue;
        if (buf[2] == 0x8F) return false;
        if (buf[0] == 0x10 && buf[2] == 0x0D && buf[3] <= 100) {
            memset(out, 0, sizeof(*out));
            out->ok = true; out->has_level = true; out->level = buf[3];
            strncpy(out->name, "罗技无线鼠标", MAX_STR - 1);
            strncpy(out->source, "罗技 HID++ 1.0", MAX_STR - 1);
            strncpy(out->status, "ok", sizeof(out->status) - 1);
            strncpy(out->detail, "正常放电", MAX_STR - 1);
            snprintf(out->channel_hint, sizeof(out->channel_hint), "logi10:%u", dev_idx);
            return true;
        }
    }
}

bool logi_try_read_device(const HidIface* cands, int cand_count, const char* hint, Reading* out, const HidIface** matched) {
    const HidIface *long_if = NULL, *short_if = NULL;
    for (int i = 0; i < cand_count; i++) {
        if (cands[i].vid != LOGITECH_VID || (cands[i].usage_page != 0xFF00 && cands[i].usage_page != 0xFF43)) continue;
        if (!long_if && cands[i].usage == 0x0002 && cands[i].out_len >= 20) long_if = &cands[i];
        if (!short_if && cands[i].usage == 0x0001 && cands[i].out_len >= 7) short_if = &cands[i];
    }
    if (!long_if && !short_if) return false;

    HidDevice long_dev, short_dev;
    bool has_long = long_if && hid_open(&long_dev, long_if->path, true, true) && long_dev.can_write;
    bool has_short = short_if && hid_open(&short_dev, short_if->path, true, true);
    HidDevice* err_dev = has_short ? &short_dev : NULL;
    bool ok = false;

    // 1. 快速通道直达（唤醒 ~3ms，休眠 ~12ms 即刻结束）
    if (hint && hint[0]) {
        unsigned d = 0, fid = 0, fidx = 0, fn = 0;
        if (sscanf(hint, "logi20:%u:%u:%u:%u", &d, &fid, &fidx, &fn) == 4 && has_long) {
            uint8_t rep[64]; int rlen = 0;
            CallState st = logi_call(&long_dev, err_dev, 0x11, (uint8_t)d, (uint8_t)fidx, (uint8_t)fn, NULL, 0, 20, 90, rep, &rlen);
            if (st == CALL_OK && parse_battery_20((uint16_t)fid, rep, rlen, hint, out)) {
                if (matched) *matched = long_if;
                ok = true;
                goto cleanup;
            }
            if (st == CALL_ASLEEP) {
                if (matched) *matched = long_if;
                goto cleanup;
            }
        } else if (sscanf(hint, "logi10:%u", &d) == 1 && has_short && short_dev.can_write) {
            if (read_hidpp_10(&short_dev, (uint8_t)d, out)) {
                if (matched) *matched = short_if;
                ok = true;
                goto cleanup;
            }
        }
    }

    // 2. 双通道全槽位 HID++ 2.0 探测
    if (has_long) {
        bool saw_asleep = false;
        for (int i = 0; i < 7; i++) {
            uint8_t idx = kDeviceIndices[i];
            for (int f = 0; f < 3; f++) {
                uint16_t fid = kBatFeatures[f].feat;
                uint8_t fn = kBatFeatures[f].func;
                uint8_t p[2] = { (uint8_t)(fid >> 8), (uint8_t)(fid & 0xFF) };
                uint8_t rep[64]; int rlen = 0;
                CallState st = logi_call(&long_dev, err_dev, 0x11, idx, 0x00, 0x00, p, 2, 20, 80, rep, &rlen);
                if (st == CALL_ASLEEP) { saw_asleep = true; break; }
                if (st == CALL_OFFLINE) break;
                if (st != CALL_OK || rlen < 5 || rep[4] == 0) continue;

                uint8_t fidx = rep[4];
                st = logi_call(&long_dev, err_dev, 0x11, idx, fidx, fn, NULL, 0, 20, 100, rep, &rlen);
                if (st == CALL_ASLEEP) { saw_asleep = true; break; }
                if (st == CALL_OFFLINE) break;
                char new_hint[64];
                snprintf(new_hint, sizeof(new_hint), "logi20:%u:%u:%u:%u", idx, fid, fidx, fn);
                if (st == CALL_OK && parse_battery_20(fid, rep, rlen, new_hint, out)) {
                    if (matched) *matched = long_if;
                    ok = true;
                    goto cleanup;
                }
            }
        }
        if (saw_asleep) { if (matched) *matched = long_if; goto cleanup; }
    }

    // 3. 兜底 HID++ 1.0
    if (has_short && short_dev.can_write) {
        for (int i = 0; i < 7; i++) {
            if (read_hidpp_10(&short_dev, kDeviceIndices[i], out)) {
                if (matched) *matched = short_if;
                ok = true;
                goto cleanup;
            }
        }
    }

cleanup:
    if (has_long) hid_close(&long_dev);
    if (has_short) hid_close(&short_dev);
    return ok;
}

bool logi_try_get_device_name(const HidIface* iface, char* out_name, int cap) {
    if (!iface || iface->vid != LOGITECH_VID || (iface->usage_page != 0xFF00 && iface->usage_page != 0xFF43)
        || iface->usage != 0x0002 || iface->out_len < 20) return false;

    HidDevice dev;
    if (!hid_open(&dev, iface->path, true, true) || !dev.can_write) { hid_close(&dev); return false; }

    bool found = false;
    uint8_t p_feat[2] = { 0x00, 0x05 };
    for (int i = 0; i < 7 && !found; i++) {
        uint8_t idx = kDeviceIndices[i];
        uint8_t rep[64]; int rlen = 0;
        if (logi_call(&dev, NULL, 0x11, idx, 0x00, 0x00, p_feat, 2, 20, 80, rep, &rlen) != CALL_OK || rlen < 5 || rep[4] == 0)
            continue;
        uint8_t fidx = rep[4];
        if (logi_call(&dev, NULL, 0x11, idx, fidx, 0x00, NULL, 0, 20, 100, rep, &rlen) != CALL_OK || rlen < 5)
            continue;
        int len = rep[4];
        if (len <= 0 || len > 128) continue;

        char raw[140] = {0};
        int cur = 0;
        for (int c = 0, total = (len + 15) / 16; c < total && cur < len; c++) {
            uint8_t cp = (uint8_t)c;
            if (logi_call(&dev, NULL, 0x11, idx, fidx, 0x01, &cp, 1, 20, 100, rep, &rlen) != CALL_OK || rlen < 20) break;
            int take = len - cur;
            if (take > 16) take = 16;
            char piece[17];
            memcpy(piece, rep + 4, (size_t)take);
            piece[take] = 0;

            // G304 (C53F) 固件重复分块去重截断
            if (cur > 0 && take >= 4) {
                char head[9];
                int hlen = take < 8 ? take : 8;
                memcpy(head, piece, (size_t)hlen);
                head[hlen] = 0;
                if (strstr(raw, head) != NULL) break;
            }
            memcpy(raw + cur, piece, (size_t)take);
            cur += take;
            raw[cur] = 0;
        }

        // 去除尾随空格与 NUL
        int end = (int)strlen(raw);
        while (end > 0 && (raw[end - 1] == ' ' || raw[end - 1] == '\t' || raw[end - 1] == '\r' || raw[end - 1] == '\n'))
            raw[--end] = 0;
        if (!devname_is_generic(raw)) {
            strncpy(out_name, raw, (size_t)(cap - 1));
            out_name[cap - 1] = 0;
            found = true;
        }
    }

    hid_close(&dev);
    return found;
}

// --- 国产 VXE / VGN / ATK 蜻蜓双协议 ---
bool atk_is_candidate(const HidIface* i) {
    if (!i || i->vid == LOGITECH_VID || i->vid == 0x045E || i->vid == 0x06CB || i->vid == 0x8087) return false;
    if (i->out_len < 17) return false;
    bool brand = (i->vid == 0x373B || i->vid == 0x248A || i->vid == 0x258A || i->vid == 0x3554)
        || contains_icase(i->product, "Dragonfly") || contains_icase(i->product, "VGN")
        || contains_icase(i->product, "VXE") || contains_icase(i->product, "ATK");
    return brand ? (i->usage_page >= 0xFF00) : (i->usage_page == 0xFF05 || i->usage_page == 0xFF02);
}

static bool atk_try_v2(HidDevice* dev, const HidIface* iface, Reading* out) {
    static const uint8_t payload[7] = { 0x7D, 0x72, 0x02, 0x00, 0x01, 0x07, 0x01 };
    int req_len = iface->out_len > 64 ? iface->out_len : 64;
    if (req_len > 128) req_len = 128;
    uint8_t req[128] = {0}, buf[128];
    req[0] = 0x08;
    memcpy(req + 1, payload, 7);

    for (int r = 0; r < 2; r++) {
        hid_flush_input(dev);
        if (!hid_write_output(dev, req, req_len)) return false;
        ULONGLONG deadline = GetTickCount64() + 150;
        for (;;) {
            ULONGLONG now = GetTickCount64();
            if (now >= deadline) break;
            int n = 0;
            if (hid_read_either(dev, NULL, buf, sizeof(buf), (int)(deadline - now), &n) < 0) break;
            if (n > 7 && buf[1] == 0x72 && buf[5] == 0x07) {
                memset(out, 0, sizeof(*out));
                out->ok = true; out->has_level = true; out->level = clamp_int(buf[7], 0, 100);
                strncpy(out->name, iface->product[0] ? iface->product : "VXE 蜻蜓无线鼠标", MAX_STR - 1);
                strncpy(out->source, "ATK 协议 2 (64B)", MAX_STR - 1);
                strncpy(out->status, "ok", sizeof(out->status) - 1);
                strncpy(out->detail, "正常连接", MAX_STR - 1);
                strncpy(out->channel_hint, "atk2", sizeof(out->channel_hint) - 1);
                return true;
            }
        }
    }
    return false;
}

static bool atk_try_v1(HidDevice* dev, const HidIface* iface, Reading* out) {
    int req_len = iface->out_len > 17 ? iface->out_len : 17;
    if (req_len > 128) req_len = 128;
    uint8_t req[128] = {0}, buf[128];
    req[0] = 0x08; req[1] = 0x04; req[16] = 0x49; // (0x55 - 0x0C) & 0xFF

    for (int r = 0; r < 2; r++) {
        hid_flush_input(dev);
        if (!hid_write_output(dev, req, req_len)) return false;
        ULONGLONG deadline = GetTickCount64() + 150;
        for (;;) {
            ULONGLONG now = GetTickCount64();
            if (now >= deadline) break;
            int n = 0;
            if (hid_read_either(dev, NULL, buf, sizeof(buf), (int)(deadline - now), &n) < 0) break;
            if (n >= 17 && buf[0] == 0x08 && buf[1] == 0x04) {
                int sum = 0;
                for (int i = 0; i < 17; i++) sum += buf[i];
                if ((sum & 0xFF) == 0x55) {
                    bool wired = buf[7] != 0;
                    memset(out, 0, sizeof(*out));
                    out->ok = true; out->has_level = true; out->level = clamp_int(buf[6], 0, 100);
                    out->charging = wired;
                    strncpy(out->name, iface->product[0] ? iface->product : "VXE 蜻蜓无线鼠标", MAX_STR - 1);
                    strncpy(out->source, "ATK 协议 1 (17B / 0x55校验)", MAX_STR - 1);
                    strncpy(out->status, "ok", sizeof(out->status) - 1);
                    strncpy(out->detail, wired ? "有线充电中" : "无线放电中", MAX_STR - 1);
                    strncpy(out->channel_hint, "atk1", sizeof(out->channel_hint) - 1);
                    return true;
                }
            }
        }
    }
    return false;
}

bool atk_try_read(const HidIface* iface, const char* hint, Reading* out) {
    if (!atk_is_candidate(iface)) return false;
    HidDevice dev;
    if (!hid_open(&dev, iface->path, true, true) || !dev.can_write) { hid_close(&dev); return false; }

    bool ok = false;
    if (hint && strcmp(hint, "atk1") == 0 && iface->out_len >= 17) {
        ok = atk_try_v1(&dev, iface, out) || (iface->out_len >= 64 && atk_try_v2(&dev, iface, out));
    } else {
        if (iface->out_len >= 64) ok = atk_try_v2(&dev, iface, out);
        if (!ok && iface->out_len >= 17) ok = atk_try_v1(&dev, iface, out);
    }
    hid_close(&dev);
    return ok;
}

// --- 抓包/手动协议回放 ---
static int parse_hex_str(const char* hex, uint8_t* out, int cap) {
    int n = 0;
    while (*hex && n < cap) {
        while (*hex == ' ' || *hex == '\t' || *hex == '-') hex++;
        if (!hex[0] || !hex[1]) break;
        int hi = (hex[0] >= '0' && hex[0] <= '9') ? hex[0] - '0' : (hex[0] >= 'A' && hex[0] <= 'F') ? hex[0] - 'A' + 10 : (hex[0] >= 'a' && hex[0] <= 'f') ? hex[0] - 'a' + 10 : -1;
        int lo = (hex[1] >= '0' && hex[1] <= '9') ? hex[1] - '0' : (hex[1] >= 'A' && hex[1] <= 'F') ? hex[1] - 'A' + 10 : (hex[1] >= 'a' && hex[1] <= 'f') ? hex[1] - 'a' + 10 : -1;
        if (hi < 0 || lo < 0) return 0;
        out[n++] = (uint8_t)((hi << 4) | lo);
        hex += 2;
    }
    return n;
}

static bool read_matching_level(HidDevice* dev, int offset, int timeout_ms, int min_cnt, const char* name, const char* src, const char* pfx, Reading* out) {
    uint8_t buf[128];
    uint8_t counts[101] = {0};
    ULONGLONG deadline = GetTickCount64() + (ULONGLONG)timeout_ms;
    for (;;) {
        ULONGLONG now = GetTickCount64();
        if (now >= deadline) return false;
        int n = 0;
        if (hid_read_either(dev, NULL, buf, sizeof(buf), (int)(deadline - now), &n) < 0) return false;
        if (n <= offset || buf[offset] > 100) continue;
        uint8_t val = buf[offset];
        if (min_cnt > 1 && ++counts[val] < min_cnt) continue;

        memset(out, 0, sizeof(*out));
        out->ok = true; out->has_level = true; out->level = val;
        strncpy(out->name, name ? name : "", MAX_STR - 1);
        strncpy(out->source, src, MAX_STR - 1);
        strncpy(out->status, "ok", sizeof(out->status) - 1);
        char hex[20] = {0};
        int show = n < 8 ? n : 8;
        for (int i = 0; i < show; i++) snprintf(hex + i * 2, 3, "%02X", buf[i]);
        snprintf(out->detail, MAX_STR, "%s %s", pfx, hex);
        return true;
    }
}

bool captured_execute(const HidIface* cands, int count, const ProtocolConfig* proto, const char* dev_name, Reading* out) {
    if (!proto || proto->offset < 1 || proto->req_count <= 0) return false;
    for (int r = 0; r < proto->req_count; r++) {
        uint8_t req[128];
        int rlen = parse_hex_str(proto->requests[r], req, sizeof(req));
        if (rlen < 2) continue;
        for (int i = 0; i < count; i++) {
            if (cands[i].out_len < rlen || cands[i].in_len <= proto->offset) continue;
            HidDevice dev;
            if (!hid_open(&dev, cands[i].path, true, true) || !dev.can_write) { hid_close(&dev); continue; }
            uint8_t obuf[128] = {0};
            int olen = cands[i].out_len > rlen ? cands[i].out_len : rlen;
            if (olen > 128) olen = 128;
            memcpy(obuf, req, (size_t)rlen);
            hid_flush_input(&dev);
            bool hit = hid_write_output(&dev, obuf, olen) && read_matching_level(&dev, proto->offset, 800, 1, dev_name, "抓包协议", "回复", out);
            hid_close(&dev);
            if (hit) return true;
        }
    }
    return false;
}

bool captured_listen(const HidIface* cands, int count, const ProtocolConfig* proto, int timeout_ms, const char* dev_name, Reading* out) {
    if (!proto || proto->offset < 1) return false;
    for (int i = 0; i < count; i++) {
        if (cands[i].in_len <= proto->offset) continue;
        HidDevice dev;
        if (!hid_open(&dev, cands[i].path, false, true)) continue;
        bool hit = read_matching_level(&dev, proto->offset, timeout_ms, 2, dev_name, "被动监听输入报告", "连续报告", out);
        hid_close(&dev);
        if (hit) return true;
    }
    return false;
}

bool captured_validate(const ProtocolConfig* proto, int vid, int pid, int expected_level, char* msg_out, int msg_cap) {
    HidIface* all = (HidIface*)calloc(MAX_HID_IFACES, sizeof(HidIface));
    if (!all) { strncpy(msg_out, "内存不足", (size_t)(msg_cap - 1)); return false; }
    HidIface cands[32];
    int total = hid_enumerate(all, MAX_HID_IFACES, false), cc = 0;
    for (int i = 0; i < total && cc < 32; i++)
        if (all[i].vid == vid && all[i].pid == pid) cands[cc++] = all[i];
    free(all);
    if (cc == 0) { strncpy(msg_out, "未找到目标设备的 HID 接口", (size_t)(msg_cap - 1)); return false; }

    Reading r;
    bool ok = captured_execute(cands, cc, proto, "", &r) || captured_listen(cands, cc, proto, 1200, "", &r);
    if (!ok || !r.has_level) { strncpy(msg_out, "回读验证失败，设备未响应电量请求", (size_t)(msg_cap - 1)); return false; }

    if (expected_level <= 0 || abs(r.level - expected_level) <= 2) {
        snprintf(msg_out, (size_t)msg_cap, "验证成功，回读电量为 %d%%", r.level);
        return true;
    }
    snprintf(msg_out, (size_t)msg_cap, "回读电量为 %d%%，与输入的 %d%% 不符", r.level, expected_level);
    return false;
}

// --- PCAP 单遍流式解析 + 差分推断 ---
static uint16_t rd_u16(const uint8_t* p) { return (uint16_t)(p[0] | (p[1] << 8)); }
static uint32_t rd_u32(const uint8_t* p) { return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24); }

static bool is_desc_or_ctrl(const uint8_t* d, int len) {
    static const uint16_t pfx[8] = { 0x0112, 0x0209, 0x0409, 0x0507, 0x2109, 0x0105, 0x0C05, 0x0006 };
    if (len >= 2) {
        uint16_t v = rd_u16(d);
        for (int i = 0; i < 8; i++) if (v == pfx[i]) return true;
        if (d[1] == 0x03 && d[0] == len) return true;
    }
    return len == 8 && d[0] == 0x80 && d[1] == 0x06;
}

InferResult pcap_analyze_single(const wchar_t* file_path, int target_vid, int target_pid, int level, int* out_frame_count) {
    InferResult res;
    memset(&res, 0, sizeof(res));
    res.status = 2;
    if (out_frame_count) *out_frame_count = 0;
    if (level < 0 || level > 100) { strncpy(res.message, "电量数值超出有效范围 (0-100)", sizeof(res.message) - 1); return res; }

    FILE* fp = _wfopen(file_path, L"rb");
    if (!fp) { strncpy(res.message, "无法打开 PCAP 文件", sizeof(res.message) - 1); return res; }
    char* io_buf = (char*)malloc(65536);
    if (io_buf) setvbuf(fp, io_buf, _IOFBF, 65536);

    uint8_t head[24], hdr[16];
    if (fread(head, 1, 24, fp) != 24) {
        fclose(fp); free(io_buf);
        strncpy(res.message, "PCAP 文件头损坏", sizeof(res.message) - 1);
        return res;
    }
    uint32_t magic = rd_u32(head);
    if (magic == 0x0A0D0D0A) {
        fclose(fp); free(io_buf);
        strncpy(res.message, "暂不支持 pcapng 格式，请在 Wireshark 中另存为传统 .pcap 格式", sizeof(res.message) - 1);
        return res;
    }
    if (magic != 0xA1B2C3D4 && magic != 0xA1B23C4D) {
        fclose(fp); free(io_buf);
        strncpy(res.message, "不支持的 PCAP 文件魔数（需小端标准 .pcap 格式）", sizeof(res.message) - 1);
        return res;
    }

    typedef struct { uint16_t bus, dev; uint8_t ep; uint8_t len; uint8_t data[64]; } MiniFrame;
    int cap_frames = 2048, cnt = 0;
    MiniFrame* frames = (MiniFrame*)malloc((size_t)cap_frames * sizeof(MiniFrame));
    struct { uint16_t bus, dev; int vid, pid; } dev_map[64];
    int map_cnt = 0;

    uint8_t* pkt = (uint8_t*)malloc(4096);
    uint32_t pkt_cap = 4096;
    if (!frames || !pkt) {
        fclose(fp); free(io_buf); free(frames); free(pkt);
        strncpy(res.message, "内存不足，无法解析 PCAP", sizeof(res.message) - 1);
        return res;
    }

    while (fread(hdr, 1, 16, fp) == 16) {
        uint32_t incl = rd_u32(hdr + 8);
        if (incl == 0 || incl > 16 * 1024 * 1024) break;
        if (incl > pkt_cap) {
            uint8_t* np = (uint8_t*)realloc(pkt, incl);
            if (!np) break;
            pkt = np; pkt_cap = incl;
        }
        if (fread(pkt, 1, incl, fp) != incl) break;
        if (incl < 27) continue;

        uint16_t hlen = rd_u16(pkt);
        uint32_t dlen = rd_u32(pkt + 23);
        if (hlen < 27 || hlen > 600 || hlen + dlen > incl || dlen == 0) continue;

        uint16_t bus = rd_u16(pkt + 17), dev = rd_u16(pkt + 19);
        uint8_t ep = pkt[21];
        const uint8_t* pl = pkt + hlen;

        if (target_vid != 0 && dlen >= 12) {
            for (uint32_t i = 0; i <= dlen - 12; i++) {
                if (pl[i] == 18 && pl[i + 1] == 1) {
                    int v = rd_u16(pl + i + 8), p = rd_u16(pl + i + 10);
                    if (v != 0 && p != 0 && map_cnt < 64) {
                        int k = -1;
                        for (int m = 0; m < map_cnt; m++) if (dev_map[m].bus == bus && dev_map[m].dev == dev) { k = m; break; }
                        if (k < 0) k = map_cnt++;
                        dev_map[k].bus = bus; dev_map[k].dev = dev; dev_map[k].vid = v; dev_map[k].pid = p;
                    }
                    break;
                }
            }
        }
        if (dlen < 4) continue;

        const uint8_t* use_pl = pl;
        int use_len = (int)dlen;
        uint8_t use_ep = ep;
        if (ep == 0 && dlen >= 10 && pl[0] == 0x21 && pl[1] == 0x09) {
            uint16_t wl = rd_u16(pl + 6);
            if (wl < 3 || 8u + wl > dlen) continue;
            use_pl = pl + 8; use_len = wl; use_ep = 0x02;
        } else {
            if ((ep & 0x80) && dlen <= 8) continue;
            bool all_zero = true;
            for (uint32_t i = 0; i < dlen; i++) if (pl[i] != 0) { all_zero = false; break; }
            if (all_zero) continue;
            if (ep == 0x80 && is_desc_or_ctrl(pl, (int)dlen)) continue;
        }

        if (cnt == cap_frames) {
            cap_frames *= 2;
            MiniFrame* nf = (MiniFrame*)realloc(frames, (size_t)cap_frames * sizeof(MiniFrame));
            if (!nf) break;
            frames = nf;
        }
        MiniFrame* f = &frames[cnt++];
        f->bus = bus; f->dev = dev; f->ep = use_ep;
        f->len = (uint8_t)(use_len > 64 ? 64 : use_len);
        memcpy(f->data, use_pl, f->len);
    }
    fclose(fp);
    free(io_buf);
    free(pkt);

    // 若指定了 target_vid，过滤归属该设备的帧
    if (target_vid != 0) {
        int dst = 0;
        for (int i = 0; i < cnt; i++) {
            bool match = false;
            for (int m = 0; m < map_cnt; m++)
                if (dev_map[m].bus == frames[i].bus && dev_map[m].dev == frames[i].dev
                    && dev_map[m].vid == target_vid && dev_map[m].pid == target_pid) { match = true; break; }
            if (match) frames[dst++] = frames[i];
        }
        cnt = dst;
    }
    if (out_frame_count) *out_frame_count = cnt;

    int in_cnt = 0, out_cnt = 0;
    uint64_t off_mask = 0;
    for (int i = 0; i < cnt; i++) {
        if ((frames[i].ep & 0x80) && frames[i].len >= 4) {
            in_cnt++;
            for (int off = 1; off < frames[i].len && off < 64; off++)
                if (frames[i].data[off] == (uint8_t)level) off_mask |= (1ULL << off);
        } else if (frames[i].ep != 0 && frames[i].len >= 3) {
            out_cnt++;
        }
    }

    if (in_cnt == 0 || out_cnt == 0) {
        strncpy(res.message, "抓包中没有找到足够的输入或输出 HID 报文", sizeof(res.message) - 1);
    } else if (off_mask == 0) {
        strncpy(res.message, "抓包报文中未找到与所填电量匹配的字节", sizeof(res.message) - 1);
    } else if ((off_mask & (off_mask - 1)) != 0) {
        res.status = 1;
        strncpy(res.message, "存在多个字节符合当前电量，请换一个相差 10% 以上的电量再抓一次", sizeof(res.message) - 1);
    } else {
        int off = 0;
        while (((off_mask >> off) & 1ULL) == 0) off++;
        res.status = 0;
        strncpy(res.proto.kind, "captured", sizeof(res.proto.kind) - 1);
        res.proto.offset = off;

        int last_out = -1;
        for (int i = 0; i < cnt && res.proto.req_count < 6; i++) {
            if (!(frames[i].ep & 0x80) && frames[i].ep != 0 && frames[i].len >= 3) {
                last_out = i;
            } else if ((frames[i].ep & 0x80) && frames[i].len > off && frames[i].data[off] == (uint8_t)level && last_out >= 0 && i - last_out <= 80) {
                char hex[132] = {0};
                for (int b = 0; b < frames[last_out].len; b++) snprintf(hex + b * 2, 3, "%02X", frames[last_out].data[b]);
                bool dup = false;
                for (int r = 0; r < res.proto.req_count; r++) if (strcmp(res.proto.requests[r], hex) == 0) { dup = true; break; }
                if (!dup) strncpy(res.proto.requests[res.proto.req_count++], hex, sizeof(res.proto.requests[0]) - 1);
            }
        }
        if (res.proto.req_count == 0) {
            for (int i = 0; i < cnt && res.proto.req_count < 6; i++) {
                if (!(frames[i].ep & 0x80) && frames[i].ep != 0 && frames[i].len >= 3) {
                    char hex[132] = {0};
                    for (int b = 0; b < frames[i].len; b++) snprintf(hex + b * 2, 3, "%02X", frames[i].data[b]);
                    strncpy(res.proto.requests[res.proto.req_count++], hex, sizeof(res.proto.requests[0]) - 1);
                }
            }
        }
        snprintf(res.message, sizeof(res.message), "成功推断电量偏移量为第 %d 字节", off);
    }

    free(frames);
    return res;
}
