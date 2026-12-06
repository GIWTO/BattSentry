#include "core.h"
#include <shlobj.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

// ===================== 1. 设备型号名解析器 =====================

static const char* kGenericTokens[] = {
    "receiver", "接收器", "接收端", "dongle", "composite", "复合设备", "输入设备", "input device",
    "hid-compliant", "hid compliant", "bootloader", "vendor-defined", "vendor defined",
    "generic", "unknown", "未知", "未识别", NULL
};

static const char* kGenericExact[] = {
    "usb", "usb device", "usb 设备", "usb hid", "hid", "hid device",
    "keyboard", "mouse", "键盘", "鼠标", "2.4g", "wireless", "无线", NULL
};

static const char* kNoiseWords[] = {
    "receiver", "接收器", "接收端", "dongle", "composite", "复合设备", "输入设备", "input device",
    "wireless", "无线", "2.4g", "optical", "光电", "mouse", "鼠标", "keyboard", "键盘", "device", "设备", NULL
};

static bool equals_icase(const char* a, const char* b) {
    while (*a && *b) {
        unsigned char ca = (unsigned char)*a++, cb = (unsigned char)*b++;
        if (ca >= 'A' && ca <= 'Z') ca += 32;
        if (cb >= 'A' && cb <= 'Z') cb += 32;
        if (ca != cb) return false;
    }
    return *a == 0 && *b == 0;
}

static bool is_hex_ch(char c) {
    return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
}

static void trim_copy(const char* src, char* dst, int cap) {
    if (!dst || cap <= 0) return;
    dst[0] = 0;
    if (!src) return;
    while (*src == ' ' || *src == '\t' || *src == '\r' || *src == '\n') src++;
    size_t len = strlen(src);
    while (len > 0 && (src[len - 1] == ' ' || src[len - 1] == '\t' || src[len - 1] == '\r' || src[len - 1] == '\n')) len--;
    if ((int)len >= cap) len = (size_t)(cap - 1);
    memcpy(dst, src, len);
    dst[len] = 0;
}

bool devname_is_generic(const char* name) {
    char s[MAX_STR];
    trim_copy(name, s, sizeof(s));
    size_t len = strlen(s);
    if (len == 0) return true;

    if (len >= 5 && len <= 11 && strchr(s, ':')) {
        bool hex_only = true;
        for (size_t i = 0; i < len; i++)
            if (!is_hex_ch(s[i]) && s[i] != ':' && s[i] != ' ') { hex_only = false; break; }
        if (hex_only) return true;
    }

    for (int i = 0; kGenericExact[i]; i++)
        if (equals_icase(s, kGenericExact[i])) return true;
    for (int i = 0; kGenericTokens[i]; i++)
        if (contains_icase(s, kGenericTokens[i])) return true;
    return false;
}

static bool looks_informative(const char* product) {
    if (!product || !product[0]) return false;
    if (contains_icase(product, "usb") || contains_icase(product, "hid")) return false;

    char buf[MAX_STR];
    trim_copy(product, buf, sizeof(buf));
    for (int i = 0; buf[i]; i++) if (buf[i] >= 'A' && buf[i] <= 'Z') buf[i] = (char)(buf[i] + 32);

    for (int i = 0; kNoiseWords[i]; i++) {
        size_t wlen = strlen(kNoiseWords[i]);
        char* p;
        while ((p = strstr(buf, kNoiseWords[i])) != NULL) memset(p, ' ', wlen);
    }
    for (int i = 0; buf[i]; i++) {
        unsigned char c = (unsigned char)buf[i];
        if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c >= 0x80) return true;
    }
    return false;
}

void devname_resolve(const char* user_name, const char* cached, const char* product, const char* maker, int vid, int pid, char* out, int cap) {
    char tmp[MAX_STR];
    trim_copy(user_name, tmp, sizeof(tmp));
    if (tmp[0]) { strncpy(out, tmp, (size_t)(cap - 1)); out[cap - 1] = 0; return; }

    if (!devname_is_generic(cached)) { trim_copy(cached, out, cap); return; }
    if (!devname_is_generic(product) || looks_informative(product)) { trim_copy(product, out, cap); return; }
    if (!devname_is_generic(maker)) {
        trim_copy(maker, tmp, sizeof(tmp));
        size_t mlen = strlen(tmp);
        if (mlen >= 6 && strcmp(tmp + mlen - 6, "外设") == 0) strncpy(out, tmp, (size_t)(cap - 1));
        else snprintf(out, (size_t)cap, "%s 无线外设", tmp);
        out[cap - 1] = 0;
        return;
    }

    const char* family =
        vid == 0x046D ? "罗技无线外设" :
        (vid == 0x373B || vid == 0x258A || vid == 0x248A || vid == 0x3554) ? "VXE/ATK 无线鼠标" :
        (vid == 0x1532 || vid == 0x1E7D) ? "雷蛇无线外设" :
        vid == 0x05AC ? "苹果无线外设" :
        vid == 0x0B05 ? "华硕无线外设" : "2.4G 无线外设";
    snprintf(out, (size_t)cap, "%s %04X", family, pid & 0xFFFF);
}

DeviceCategory devname_infer_category(const char* name) {
    if (!name || !name[0]) return CAT_GENERIC;
    static const char* m_tok[] = { "mouse","鼠标","superlight","dragonfly","蜻蜓","optical","光电","viper","deathadder","g304","g502","g903","g703","g102","atk","vxe","vgn","f1","r1", NULL };
    static const char* k_tok[] = { "keyboard","键盘","keychron","nuphy","rainy","wk","iqunix","filco","ducky","lofree","洛斐", NULL };
    static const char* h_tok[] = { "headset","headphone","earphone","耳机","耳麦","audio", NULL };
    for (int i = 0; m_tok[i]; i++) if (contains_icase(name, m_tok[i])) return CAT_MOUSE;
    for (int i = 0; k_tok[i]; i++) if (contains_icase(name, k_tok[i])) return CAT_KEYBOARD;
    for (int i = 0; h_tok[i]; i++) if (contains_icase(name, h_tok[i])) return CAT_HEADSET;
    return CAT_GENERIC;
}

// ===================== 2. 轻量零依赖 JSON 读写器（100% 兼容现有 config.json） =====================

typedef struct { const char* p; } JsonP;

static void j_ws(JsonP* j) { while (*j->p == ' ' || *j->p == '\t' || *j->p == '\r' || *j->p == '\n') j->p++; }

static bool j_str(JsonP* j, char* out, int cap) {
    j_ws(j);
    if (*j->p != '"') return false;
    j->p++;
    int n = 0;
    while (*j->p && *j->p != '"') {
        if (*j->p == '\\' && j->p[1]) {
            j->p++;
            char c = *j->p++;
            if (c == 'u' && is_hex_ch(j->p[0]) && is_hex_ch(j->p[1]) && is_hex_ch(j->p[2]) && is_hex_ch(j->p[3])) {
                unsigned cp = 0;
                for (int k = 0; k < 4; k++) {
                    char h = j->p[k];
                    cp = (cp << 4) | (unsigned)((h <= '9') ? h - '0' : (h <= 'F') ? h - 'A' + 10 : h - 'a' + 10);
                }
                j->p += 4;
                wchar_t wc[2] = { (wchar_t)cp, 0 };
                char utf[8] = {0};
                wide_to_utf8(wc, utf, sizeof(utf));
                for (int k = 0; utf[k] && n < cap - 1; k++) out[n++] = utf[k];
            } else {
                char mapped = c == 'n' ? '\n' : c == 'r' ? '\r' : c == 't' ? '\t' : c;
                if (n < cap - 1) out[n++] = mapped;
            }
        } else {
            if (n < cap - 1) out[n++] = *j->p;
            j->p++;
        }
    }
    if (*j->p == '"') j->p++;
    if (out && cap > 0) out[n] = 0;
    return true;
}

static bool j_num(JsonP* j, double* out) {
    j_ws(j);
    char* end = NULL;
    double v = strtod(j->p, &end);
    if (end == j->p) return false;
    j->p = end;
    if (out) *out = v;
    return true;
}

static bool j_bool(JsonP* j, bool* out) {
    j_ws(j);
    if (strncmp(j->p, "true", 4) == 0) { j->p += 4; if (out) *out = true; return true; }
    if (strncmp(j->p, "false", 5) == 0) { j->p += 5; if (out) *out = false; return true; }
    return false;
}

static void j_skip(JsonP* j);
static void j_skip(JsonP* j) {
    j_ws(j);
    if (*j->p == '"') { char tmp[4]; j_str(j, tmp, sizeof(tmp)); return; }
    if (*j->p == '{') {
        j->p++;
        for (;;) {
            j_ws(j);
            if (!*j->p || *j->p == '}') { if (*j->p == '}') j->p++; return; }
            char k[4]; if (!j_str(j, k, sizeof(k))) return;
            j_ws(j); if (*j->p == ':') j->p++;
            j_skip(j);
            j_ws(j); if (*j->p == ',') j->p++;
        }
    }
    if (*j->p == '[') {
        j->p++;
        for (;;) {
            j_ws(j);
            if (!*j->p || *j->p == ']') { if (*j->p == ']') j->p++; return; }
            j_skip(j);
            j_ws(j); if (*j->p == ',') j->p++;
        }
    }
    while (*j->p && *j->p != ',' && *j->p != '}' && *j->p != ']' && *j->p != ' ' && *j->p != '\n' && *j->p != '\r') j->p++;
}

static void parse_config_json(const char* text, AppConfig* cfg) {
    // 跳过可选 UTF-8 BOM
    if ((uint8_t)text[0] == 0xEF && (uint8_t)text[1] == 0xBB && (uint8_t)text[2] == 0xBF) text += 3;
    JsonP j = { text };
    j_ws(&j);
    if (*j.p != '{') return;
    j.p++;
    while (*j.p) {
        j_ws(&j);
        if (*j.p == '}') break;
        char key[64];
        if (!j_str(&j, key, sizeof(key))) break;
        j_ws(&j); if (*j.p == ':') j.p++;
        j_ws(&j);

        if (strcmp(key, "interval") == 0) { double v = 60; if (j_num(&j, &v)) cfg->interval = (int)v; }
        else if (strcmp(key, "lowBatteryAlert") == 0) { bool b = true; if (j_bool(&j, &b)) cfg->low_battery_alert = b; }
        else if (strcmp(key, "usbPcap") == 0 && *j.p == '"') { j_str(&j, cfg->usb_pcap, MAX_PATH_STR); }
        else if (strcmp(key, "devices") == 0 && *j.p == '[') {
            j.p++;
            while (*j.p) {
                j_ws(&j); if (*j.p == ']') { j.p++; break; }
                if (*j.p == '{' && cfg->device_count < MAX_DEVICES) {
                    j.p++;
                    DeviceConfig* d = &cfg->devices[cfg->device_count];
                    memset(d, 0, sizeof(*d));
                    while (*j.p) {
                        j_ws(&j); if (*j.p == '}') { j.p++; break; }
                        char dk[32]; if (!j_str(&j, dk, sizeof(dk))) break;
                        j_ws(&j); if (*j.p == ':') j.p++;
                        double nv; bool bv;
                        if (strcmp(dk, "vid") == 0 && j_num(&j, &nv)) d->vid = (int)nv;
                        else if (strcmp(dk, "pid") == 0 && j_num(&j, &nv)) d->pid = (int)nv;
                        else if (strcmp(dk, "name") == 0) j_str(&j, d->name, MAX_STR);
                        else if (strcmp(dk, "nameIsCustom") == 0 && j_bool(&j, &bv)) d->name_is_custom = bv;
                        else j_skip(&j);
                        j_ws(&j); if (*j.p == ',') j.p++;
                    }
                    cfg->device_count++;
                } else j_skip(&j);
                j_ws(&j); if (*j.p == ',') j.p++;
            }
        }
        else if (strcmp(key, "protocols") == 0 && *j.p == '{') {
            j.p++;
            while (*j.p) {
                j_ws(&j); if (*j.p == '}') { j.p++; break; }
                char pk[16]; if (!j_str(&j, pk, sizeof(pk))) break;
                j_ws(&j); if (*j.p == ':') j.p++;
                j_ws(&j);
                if (*j.p == '{' && cfg->proto_count < MAX_DEVICES) {
                    j.p++;
                    ProtocolConfig* pr = &cfg->protos[cfg->proto_count];
                    memset(pr, 0, sizeof(*pr));
                    strncpy(pr->key, pk, sizeof(pr->key) - 1);
                    strncpy(pr->kind, "standard", sizeof(pr->kind) - 1);
                    pr->offset = 2;
                    while (*j.p) {
                        j_ws(&j); if (*j.p == '}') { j.p++; break; }
                        char fk[32]; if (!j_str(&j, fk, sizeof(fk))) break;
                        j_ws(&j); if (*j.p == ':') j.p++;
                        j_ws(&j);
                        double nv;
                        if (strcmp(fk, "kind") == 0) j_str(&j, pr->kind, sizeof(pr->kind));
                        else if (strcmp(fk, "offset") == 0 && j_num(&j, &nv)) pr->offset = (int)nv;
                        else if (strcmp(fk, "requests") == 0 && *j.p == '[') {
                            j.p++;
                            while (*j.p) {
                                j_ws(&j); if (*j.p == ']') { j.p++; break; }
                                if (pr->req_count < MAX_PROTO_REQS) j_str(&j, pr->requests[pr->req_count++], 140);
                                else j_skip(&j);
                                j_ws(&j); if (*j.p == ',') j.p++;
                            }
                        } else j_skip(&j);
                        j_ws(&j); if (*j.p == ',') j.p++;
                    }
                    cfg->proto_count++;
                } else j_skip(&j);
                j_ws(&j); if (*j.p == ',') j.p++;
            }
        }
        else if (strcmp(key, "last") == 0 && *j.p == '{') {
            j.p++;
            while (*j.p) {
                j_ws(&j); if (*j.p == '}') { j.p++; break; }
                char lk[16]; if (!j_str(&j, lk, sizeof(lk))) break;
                j_ws(&j); if (*j.p == ':') j.p++;
                j_ws(&j);
                if (*j.p == '{' && cfg->last_count < MAX_DEVICES) {
                    j.p++;
                    LastKnownReading* lr = &cfg->last[cfg->last_count];
                    memset(lr, 0, sizeof(*lr));
                    strncpy(lr->key, lk, sizeof(lr->key) - 1);
                    while (*j.p) {
                        j_ws(&j); if (*j.p == '}') { j.p++; break; }
                        char fk[32]; if (!j_str(&j, fk, sizeof(fk))) break;
                        j_ws(&j); if (*j.p == ':') j.p++;
                        double nv; bool bv;
                        if (strcmp(fk, "level") == 0 && j_num(&j, &nv)) lr->level = (int)nv;
                        else if (strcmp(fk, "ts") == 0 && j_num(&j, &nv)) lr->ts = (int64_t)nv;
                        else if (strcmp(fk, "name") == 0) j_str(&j, lr->name, MAX_STR);
                        else if (strcmp(fk, "source") == 0) j_str(&j, lr->source, MAX_STR);
                        else if (strcmp(fk, "status") == 0) j_str(&j, lr->status, sizeof(lr->status));
                        else if (strcmp(fk, "vid") == 0 && j_num(&j, &nv)) lr->vid = (int)nv;
                        else if (strcmp(fk, "pid") == 0 && j_num(&j, &nv)) lr->pid = (int)nv;
                        else if (strcmp(fk, "usagePage") == 0 && j_num(&j, &nv)) lr->usage_page = (uint16_t)nv;
                        else if (strcmp(fk, "hidKnown") == 0 && j_bool(&j, &bv)) lr->hid_known = bv;
                        else if (strcmp(fk, "channelHint") == 0) j_str(&j, lr->channel_hint, sizeof(lr->channel_hint));
                        else j_skip(&j);
                        j_ws(&j); if (*j.p == ',') j.p++;
                    }
                    cfg->last_count++;
                } else j_skip(&j);
                j_ws(&j); if (*j.p == ',') j.p++;
            }
        }
        else if (strcmp(key, "names") == 0 && *j.p == '{') {
            j.p++;
            while (*j.p) {
                j_ws(&j); if (*j.p == '}') { j.p++; break; }
                char nk[16]; if (!j_str(&j, nk, sizeof(nk))) break;
                j_ws(&j); if (*j.p == ':') j.p++;
                if (cfg->name_count < MAX_DEVICES) {
                    strncpy(cfg->names[cfg->name_count].key, nk, 15);
                    j_str(&j, cfg->names[cfg->name_count].name, MAX_STR);
                    cfg->name_count++;
                } else j_skip(&j);
                j_ws(&j); if (*j.p == ',') j.p++;
            }
        }
        else j_skip(&j);

        j_ws(&j); if (*j.p == ',') j.p++;
    }
}

typedef struct { char* buf; size_t len, cap; } StrBuf;
static void sb_append(StrBuf* sb, const char* s) {
    size_t n = strlen(s);
    if (sb->len + n + 1 > sb->cap) {
        sb->cap = (sb->cap ? sb->cap * 2 : 4096) + n;
        sb->buf = (char*)realloc(sb->buf, sb->cap);
    }
    memcpy(sb->buf + sb->len, s, n + 1);
    sb->len += n;
}
static void sb_jstr(StrBuf* sb, const char* s) {
    sb_append(sb, "\"");
    for (const char* p = s ? s : ""; *p; p++) {
        char c = *p;
        if (c == '"' || c == '\\') { char t[3] = { '\\', c, 0 }; sb_append(sb, t); }
        else if (c == '\n') sb_append(sb, "\\n");
        else if (c == '\r') sb_append(sb, "\\r");
        else { char t[2] = { c, 0 }; sb_append(sb, t); }
    }
    sb_append(sb, "\"");
}

static uint64_t fnv1a(const char* s, size_t n) {
    uint64_t h = 14695981039346656037ULL;
    for (size_t i = 0; i < n; i++) { h ^= (uint8_t)s[i]; h *= 1099511628211ULL; }
    return h;
}

static void save_config_locked(DeviceManager* dm) {
    StrBuf sb = {0};
    char tmp[256];
    sb_append(&sb, "{\n  \"devices\": [");
    for (int i = 0; i < dm->cfg.device_count; i++) {
        DeviceConfig* d = &dm->cfg.devices[i];
        sb_append(&sb, i ? ",\n    {" : "\n    {");
        snprintf(tmp, sizeof(tmp), "\n      \"vid\": %d,\n      \"pid\": %d,\n      \"name\": ", d->vid, d->pid);
        sb_append(&sb, tmp); sb_jstr(&sb, d->name);
        snprintf(tmp, sizeof(tmp), ",\n      \"nameIsCustom\": %s\n    }", d->name_is_custom ? "true" : "false");
        sb_append(&sb, tmp);
    }
    sb_append(&sb, dm->cfg.device_count ? "\n  ],\n  \"protocols\": {" : "],\n  \"protocols\": {");
    for (int i = 0; i < dm->cfg.proto_count; i++) {
        ProtocolConfig* p = &dm->cfg.protos[i];
        sb_append(&sb, i ? ",\n    " : "\n    "); sb_jstr(&sb, p->key); sb_append(&sb, ": {\n      \"kind\": ");
        sb_jstr(&sb, p->kind);
        if (p->req_count > 0) {
            sb_append(&sb, ",\n      \"requests\": [");
            for (int r = 0; r < p->req_count; r++) { if (r) sb_append(&sb, ", "); sb_jstr(&sb, p->requests[r]); }
            sb_append(&sb, "]");
        }
        snprintf(tmp, sizeof(tmp), ",\n      \"offset\": %d\n    }", p->offset);
        sb_append(&sb, tmp);
    }
    sb_append(&sb, dm->cfg.proto_count ? "\n  },\n  \"last\": {" : "},\n  \"last\": {");
    for (int i = 0; i < dm->cfg.last_count; i++) {
        LastKnownReading* l = &dm->cfg.last[i];
        sb_append(&sb, i ? ",\n    " : "\n    "); sb_jstr(&sb, l->key);
        snprintf(tmp, sizeof(tmp), ": {\n      \"level\": %d,\n      \"ts\": %lld,\n      \"name\": ", l->level, (long long)l->ts);
        sb_append(&sb, tmp); sb_jstr(&sb, l->name);
        sb_append(&sb, ",\n      \"source\": "); sb_jstr(&sb, l->source);
        sb_append(&sb, ",\n      \"status\": "); sb_jstr(&sb, l->status);
        snprintf(tmp, sizeof(tmp), ",\n      \"vid\": %d,\n      \"pid\": %d,\n      \"usagePage\": %u,\n      \"hidKnown\": %s",
            l->vid, l->pid, l->usage_page, l->hid_known ? "true" : "false");
        sb_append(&sb, tmp);
        if (l->channel_hint[0]) { sb_append(&sb, ",\n      \"channelHint\": "); sb_jstr(&sb, l->channel_hint); }
        sb_append(&sb, "\n    }");
    }
    sb_append(&sb, dm->cfg.last_count ? "\n  },\n  \"names\": {" : "},\n  \"names\": {");
    for (int i = 0; i < dm->cfg.name_count; i++) {
        sb_append(&sb, i ? ",\n    " : "\n    "); sb_jstr(&sb, dm->cfg.names[i].key);
        sb_append(&sb, ": "); sb_jstr(&sb, dm->cfg.names[i].name);
    }
    sb_append(&sb, dm->cfg.name_count ? "\n  }" : "}");
    snprintf(tmp, sizeof(tmp), ",\n  \"interval\": %d,\n  \"lowBatteryAlert\": %s",
        dm->cfg.interval > 0 ? dm->cfg.interval : 60, dm->cfg.low_battery_alert ? "true" : "false");
    sb_append(&sb, tmp);
    if (dm->cfg.usb_pcap[0]) { sb_append(&sb, ",\n  \"usbPcap\": "); sb_jstr(&sb, dm->cfg.usb_pcap); }
    sb_append(&sb, "\n}\n");

    uint64_t h = fnv1a(sb.buf, sb.len);
    if (h != dm->last_saved_hash) {
        wchar_t tmp_path[MAX_PATH_STR];
        swprintf(tmp_path, MAX_PATH_STR, L"%ls.tmp", dm->config_path);
        FILE* fp = _wfopen(tmp_path, L"wb");
        if (fp) {
            fwrite(sb.buf, 1, sb.len, fp);
            fclose(fp);
            MoveFileExW(tmp_path, dm->config_path, MOVEFILE_REPLACE_EXISTING);
            dm->last_saved_hash = h;
        }
    }
    free(sb.buf);
}

// ===================== 3. DeviceManager 核心业务 =====================

static ProtocolConfig* find_proto(AppConfig* c, const char* key) {
    for (int i = 0; i < c->proto_count; i++) if (strcmp(c->protos[i].key, key) == 0) return &c->protos[i];
    return NULL;
}
static LastKnownReading* find_last(AppConfig* c, const char* key) {
    for (int i = 0; i < c->last_count; i++) if (strcmp(c->last[i].key, key) == 0) return &c->last[i];
    return NULL;
}
static CachedName* find_name(AppConfig* c, const char* key) {
    for (int i = 0; i < c->name_count; i++) if (strcmp(c->names[i].key, key) == 0) return &c->names[i];
    return NULL;
}

void dm_init(DeviceManager* dm) {
    memset(dm, 0, sizeof(*dm));
    InitializeCriticalSection(&dm->lock);
    dm->cfg.interval = 60;
    dm->cfg.low_battery_alert = true;

    wchar_t appdata[MAX_PATH] = {0};
    if (SUCCEEDED(SHGetFolderPathW(NULL, CSIDL_APPDATA, NULL, 0, appdata))) {
        wchar_t dir[MAX_PATH_STR];
        swprintf(dir, MAX_PATH_STR, L"%ls\\BattSentry", appdata);
        CreateDirectoryW(dir, NULL);
        swprintf(dm->config_path, MAX_PATH_STR, L"%ls\\config.json", dir);

        // 兼容旧版 BatteryTray 目录自动迁移（只复制不删旧）
        if (GetFileAttributesW(dm->config_path) == INVALID_FILE_ATTRIBUTES) {
            wchar_t legacy[MAX_PATH_STR];
            swprintf(legacy, MAX_PATH_STR, L"%ls\\BatteryTray\\config.json", appdata);
            if (GetFileAttributesW(legacy) != INVALID_FILE_ATTRIBUTES)
                CopyFileW(legacy, dm->config_path, TRUE);
        }

        FILE* fp = _wfopen(dm->config_path, L"rb");
        if (fp) {
            fseek(fp, 0, SEEK_END);
            long sz = ftell(fp);
            fseek(fp, 0, SEEK_SET);
            if (sz > 0 && sz < 1024 * 1024) {
                char* buf = (char*)malloc((size_t)sz + 1);
                if (buf) {
                    size_t n = fread(buf, 1, (size_t)sz, fp);
                    buf[n] = 0;
                    dm->last_saved_hash = fnv1a(buf, n);
                    parse_config_json(buf, &dm->cfg);
                    free(buf);
                }
            }
            fclose(fp);
        }
    }
}

void dm_destroy(DeviceManager* dm) { DeleteCriticalSection(&dm->lock); }

static bool should_probe_model(DeviceManager* dm, const char* key) {
    ULONGLONG now = GetTickCount64();
    for (int i = 0; i < dm->probe_count; i++) {
        if (strcmp(dm->probe_at[i].key, key) == 0) {
            if (now - dm->probe_at[i].at_ms < 180000ULL) return false;
            dm->probe_at[i].at_ms = now;
            return true;
        }
    }
    if (dm->probe_count < MAX_DEVICES) {
        strncpy(dm->probe_at[dm->probe_count].key, key, 15);
        dm->probe_at[dm->probe_count].at_ms = now;
        dm->probe_count++;
    }
    return true;
}

static bool auto_discover_locked(DeviceManager* dm, const HidIface* all, int total) {
    bool added = false;
    for (int i = 0; i < total; i++) {
        int vid = all[i].vid, pid = all[i].pid;
        bool exists = false;
        for (int d = 0; d < dm->cfg.device_count; d++)
            if (dm->cfg.devices[d].vid == vid && dm->cfg.devices[d].pid == pid) { exists = true; break; }
        if (exists || dm->cfg.device_count >= MAX_DEVICES) continue;

        bool match_logi = (vid == LOGITECH_VID);
        bool match_atk = false;
        char prod[MAX_STR] = {0};

        if (match_logi) {
            hid_read_strings(all[i].path, prod, sizeof(prod), NULL, 0);
        } else if (vid != 0x045E && vid != 0x06CB && vid != 0x8087 && all[i].usage_page >= 0xFF00 && all[i].out_len >= 17) {
            HidIface enriched = all[i];
            if (!enriched.product[0]) hid_read_strings(all[i].path, enriched.product, MAX_STR, NULL, 0);
            if (atk_is_candidate(&enriched)) {
                match_atk = true;
                strncpy(prod, enriched.product, MAX_STR - 1);
            }
        }

        if (match_logi || match_atk) {
            DeviceConfig* dc = &dm->cfg.devices[dm->cfg.device_count++];
            memset(dc, 0, sizeof(*dc));
            dc->vid = vid; dc->pid = pid;
            strncpy(dc->name, prod[0] ? prod : (match_logi ? "罗技无线鼠标" : "VXE 蜻蜓无线鼠标"), MAX_STR - 1);
            char pkey[16]; make_proto_key(vid, pid, pkey);
            if (!find_proto(&dm->cfg, pkey) && dm->cfg.proto_count < MAX_DEVICES) {
                ProtocolConfig* pc = &dm->cfg.protos[dm->cfg.proto_count++];
                memset(pc, 0, sizeof(*pc));
                strncpy(pc->key, pkey, 15);
                strncpy(pc->kind, "standard", sizeof(pc->kind) - 1);
                pc->offset = 2;
            }
            added = true;
        }
    }
    return added;
}

static void update_fast_cache(DeviceManager* dm, const char* key, const HidIface* ifaces, int cnt) {
    int slot = -1;
    for (int i = 0; i < dm->fast_count; i++) if (strcmp(dm->fast_cache[i].key, key) == 0) { slot = i; break; }
    if (cnt <= 0) {
        if (slot >= 0) dm->fast_cache[slot] = dm->fast_cache[--dm->fast_count];
        return;
    }
    if (slot < 0 && dm->fast_count < MAX_DEVICES) slot = dm->fast_count++;
    if (slot < 0) return;
    strncpy(dm->fast_cache[slot].key, key, 15);
    dm->fast_cache[slot].count = cnt > 4 ? 4 : cnt;
    for (int i = 0; i < dm->fast_cache[slot].count; i++) dm->fast_cache[slot].ifaces[i] = ifaces[i];
}

static Reading read_single_device(DeviceManager* dm, const DeviceConfig* dev, const HidIface* all, int total, bool* cfg_changed) {
    HidIface cands[32]; int cc = 0;
    for (int i = 0; i < total && cc < 32; i++)
        if (all[i].vid == dev->vid && all[i].pid == dev->pid) cands[cc++] = all[i];

    char dkey[16], pkey[16];
    make_device_key(dev->vid, dev->pid, dkey);
    make_proto_key(dev->vid, dev->pid, pkey);

    ProtocolConfig proto_copy; bool has_proto = false;
    LastKnownReading last_copy; bool has_last = false;
    char cached_model[MAX_STR] = {0};

    EnterCriticalSection(&dm->lock);
    ProtocolConfig* pp = find_proto(&dm->cfg, pkey);
    if (pp) { proto_copy = *pp; has_proto = true; }
    LastKnownReading* lp = find_last(&dm->cfg, dkey);
    if (lp) { last_copy = *lp; has_last = true; }
    CachedName* np = find_name(&dm->cfg, dkey);
    if (np) strncpy(cached_model, np->name, MAX_STR - 1);
    LeaveCriticalSection(&dm->lock);

    char prod[MAX_STR] = {0}, maker[MAX_STR] = {0};
    for (int i = 0; i < cc; i++) {
        if (!prod[0] && cands[i].product[0]) strncpy(prod, cands[i].product, MAX_STR - 1);
        if (!maker[0] && cands[i].manufacturer[0]) strncpy(maker, cands[i].manufacturer, MAX_STR - 1);
    }
    const char* user_name = dev->name_is_custom ? dev->name : NULL;
    if (cc > 0 && !prod[0] && !user_name && devname_is_generic(cached_model) && devname_is_generic(dev->name))
        hid_read_strings(cands[0].path, prod, MAX_STR, maker, MAX_STR);

    const char* prod_guess = prod[0] ? prod : (dev->name_is_custom ? "" : dev->name);
    char name[MAX_STR];
    devname_resolve(user_name, cached_model, prod_guess, maker, dev->vid, dev->pid, name, MAX_STR);

    Reading out;
    memset(&out, 0, sizeof(out));
    out.vid = dev->vid; out.pid = dev->pid;
    strncpy(out.device_key, dkey, sizeof(out.device_key) - 1);
    strncpy(out.name, name, MAX_STR - 1);
    out.category = devname_infer_category(name);

    if (cc == 0) {
        EnterCriticalSection(&dm->lock); update_fast_cache(dm, dkey, NULL, 0); LeaveCriticalSection(&dm->lock);
        out.present = false;
        strncpy(out.status, has_proto ? "unplugged" : "unknown_proto", sizeof(out.status) - 1);
        strncpy(out.detail, "未连接", MAX_STR - 1);
        return out;
    }

    Reading r; memset(&r, 0, sizeof(r));
    const HidIface* matched = NULL;
    const char* hint = has_last ? last_copy.channel_hint : "";
    bool ok = false;

    if (dev->vid == LOGITECH_VID) {
        ok = logi_try_read_device(cands, cc, hint, &r, &matched);
    } else {
        for (int i = 0; i < cc && !ok; i++)
            if (atk_is_candidate(&cands[i]) && atk_try_read(&cands[i], hint, &r)) { ok = true; matched = &cands[i]; }
        for (int i = 0; i < cc && !ok; i++)
            if (cands[i].feat_len > 0 && hid_read_standard_battery(&cands[i], &r)) { ok = true; matched = &cands[i]; }
    }

    if (!ok && has_proto && strcmp(proto_copy.kind, "standard") != 0)
        ok = captured_execute(cands, cc, &proto_copy, name, &r) || captured_listen(cands, cc, &proto_copy, 1000, name, &r);

    // 缓存通信接口列表以支持下次热轮询跳过 SetupDi
    HidIface to_cache[4]; int tc = 0;
    if (dev->vid == LOGITECH_VID) {
        for (int i = 0; i < cc && tc < 4; i++) if (logi_is_hidpp_iface(&cands[i])) to_cache[tc++] = cands[i];
    } else if (matched) {
        to_cache[tc++] = *matched;
    }
    if (tc > 0) { EnterCriticalSection(&dm->lock); update_fast_cache(dm, dkey, to_cache, tc); LeaveCriticalSection(&dm->lock); }

    if (ok && r.has_level) {
        if (!has_proto) {
            EnterCriticalSection(&dm->lock);
            if (!find_proto(&dm->cfg, pkey) && dm->cfg.proto_count < MAX_DEVICES) {
                ProtocolConfig* pc = &dm->cfg.protos[dm->cfg.proto_count++];
                memset(pc, 0, sizeof(*pc)); strncpy(pc->key, pkey, 15); strncpy(pc->kind, "standard", 15); pc->offset = 2;
                *cfg_changed = true;
            }
            LeaveCriticalSection(&dm->lock);
        }

        // 刚唤醒成功且无真实型号时，读取罗技 HID++ 0x0005 真实型号
        if (dev->vid == LOGITECH_VID && !user_name && devname_is_generic(cached_model) && devname_is_generic(prod_guess) && should_probe_model(dm, dkey)) {
            char model[MAX_STR];
            for (int i = 0; i < cc; i++) {
                if (logi_try_get_device_name(&cands[i], model, sizeof(model))) {
                    EnterCriticalSection(&dm->lock);
                    CachedName* cn = find_name(&dm->cfg, dkey);
                    if (!cn && dm->cfg.name_count < MAX_DEVICES) cn = &dm->cfg.names[dm->cfg.name_count++];
                    if (cn) { strncpy(cn->key, dkey, 15); strncpy(cn->name, model, MAX_STR - 1); }
                    LeaveCriticalSection(&dm->lock);
                    strncpy(name, model, MAX_STR - 1);
                    *cfg_changed = true;
                    break;
                }
            }
        }

        r.vid = dev->vid; r.pid = dev->pid; r.present = true;
        r.timestamp = (int64_t)time(NULL);
        strncpy(r.device_key, dkey, sizeof(r.device_key) - 1);
        strncpy(r.name, name, MAX_STR - 1);
        r.category = devname_infer_category(name);

        EnterCriticalSection(&dm->lock);
        LastKnownReading* dst = find_last(&dm->cfg, dkey);
        if (!dst && dm->cfg.last_count < MAX_DEVICES) dst = &dm->cfg.last[dm->cfg.last_count++];
        if (dst) {
            memset(dst, 0, sizeof(*dst));
            strncpy(dst->key, dkey, 15);
            dst->level = r.level; dst->ts = r.timestamp;
            strncpy(dst->name, name, MAX_STR - 1);
            strncpy(dst->source, r.source, MAX_STR - 1);
            strncpy(dst->status, r.status, sizeof(dst->status) - 1);
            dst->vid = dev->vid; dst->pid = dev->pid;
            dst->usage_page = matched ? matched->usage_page : cands[0].usage_page;
            dst->hid_known = true;
            strncpy(dst->channel_hint, r.channel_hint[0] ? r.channel_hint : hint, sizeof(dst->channel_hint) - 1);
            *cfg_changed = true;
        }
        LeaveCriticalSection(&dm->lock);
        return r;
    }

    out.present = true;
    if (!has_proto) {
        strncpy(out.status, "unknown_proto", sizeof(out.status) - 1);
        strncpy(out.source, "HID 通用", MAX_STR - 1);
        strncpy(out.detail, "协议未知，无法读取电量", MAX_STR - 1);
        return out;
    }

    if (has_last) {
        time_t tt = (time_t)last_copy.ts;
        struct tm ltm;
        localtime_s(&ltm, &tt);
        out.ok = true; out.has_level = true; out.level = last_copy.level;
        out.stale = true; out.timestamp = last_copy.ts;
        strncpy(out.status, "asleep", sizeof(out.status) - 1);
        strncpy(out.source, last_copy.source, MAX_STR - 1);
        snprintf(out.detail, MAX_STR, "上次更新 %02d:%02d · 设备休眠", ltm.tm_hour, ltm.tm_min);
        return out;
    }

    strncpy(out.status, "asleep", sizeof(out.status) - 1);
    strncpy(out.source, dev->vid == LOGITECH_VID ? "罗技 Lightspeed" : (strcmp(proto_copy.kind, "standard") == 0 ? "标准 HID 电量" : "抓包协议"), MAX_STR - 1);
    strncpy(out.detail, dev->vid == LOGITECH_VID ? "休眠中，请晃动鼠标" : "设备休眠", MAX_STR - 1);
    return out;
}

int dm_refresh_all(DeviceManager* dm, bool force_enumerate) {
    DeviceConfig devs[MAX_DEVICES];
    int dcnt = 0;
    HidIface* all_ifaces = (HidIface*)calloc(MAX_HID_IFACES, sizeof(HidIface));
    if (!all_ifaces) return 0;
    int total = 0;
    bool use_fast = false;

    EnterCriticalSection(&dm->lock);
    dcnt = dm->cfg.device_count;
    memcpy(devs, dm->cfg.devices, (size_t)dcnt * sizeof(DeviceConfig));
    if (!force_enumerate && dcnt > 0 && dm->fast_count >= dcnt) {
        use_fast = true;
        for (int i = 0; i < dcnt && use_fast; i++) {
            char key[16]; make_device_key(devs[i].vid, devs[i].pid, key);
            int hit = -1;
            for (int f = 0; f < dm->fast_count; f++) if (strcmp(dm->fast_cache[f].key, key) == 0) { hit = f; break; }
            if (hit < 0) { use_fast = false; break; }
            for (int k = 0; k < dm->fast_cache[hit].count && total < MAX_HID_IFACES; k++)
                all_ifaces[total++] = dm->fast_cache[hit].ifaces[k];
        }
    }
    LeaveCriticalSection(&dm->lock);

    if (use_fast) {
        for (int i = 0; i < total; i++) {
            HANDLE h = CreateFileW(all_ifaces[i].path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, 0, NULL);
            if (h == INVALID_HANDLE_VALUE) { use_fast = false; break; }
            CloseHandle(h);
        }
    }

    bool cfg_changed = false;
    if (!use_fast) {
        total = hid_enumerate(all_ifaces, MAX_HID_IFACES, false);
        EnterCriticalSection(&dm->lock);
        if (auto_discover_locked(dm, all_ifaces, total)) cfg_changed = true;
        dcnt = dm->cfg.device_count;
        memcpy(devs, dm->cfg.devices, (size_t)dcnt * sizeof(DeviceConfig));
        LeaveCriticalSection(&dm->lock);
    }

    Reading res[MAX_DEVICES];
    for (int i = 0; i < dcnt; i++) res[i] = read_single_device(dm, &devs[i], all_ifaces, total, &cfg_changed);
    free(all_ifaces);

    EnterCriticalSection(&dm->lock);
    dm->reading_count = dcnt;
    memcpy(dm->readings, res, (size_t)dcnt * sizeof(Reading));
    if (cfg_changed) save_config_locked(dm);
    LeaveCriticalSection(&dm->lock);
    return dcnt;
}

int dm_get_readings(DeviceManager* dm, Reading* out, int max_count) {
    EnterCriticalSection(&dm->lock);
    int n = dm->reading_count < max_count ? dm->reading_count : max_count;
    if (n > 0) memcpy(out, dm->readings, (size_t)n * sizeof(Reading));
    LeaveCriticalSection(&dm->lock);
    return n;
}

bool dm_get_low_battery_alert(DeviceManager* dm) {
    EnterCriticalSection(&dm->lock); bool v = dm->cfg.low_battery_alert; LeaveCriticalSection(&dm->lock); return v;
}

void dm_set_low_battery_alert(DeviceManager* dm, bool enabled) {
    EnterCriticalSection(&dm->lock);
    if (dm->cfg.low_battery_alert != enabled) { dm->cfg.low_battery_alert = enabled; save_config_locked(dm); }
    LeaveCriticalSection(&dm->lock);
}

void dm_add_device(DeviceManager* dm, int vid, int pid, const char* name) {
    EnterCriticalSection(&dm->lock);
    bool exists = false;
    for (int i = 0; i < dm->cfg.device_count; i++)
        if (dm->cfg.devices[i].vid == vid && dm->cfg.devices[i].pid == pid) { exists = true; break; }
    if (!exists && dm->cfg.device_count < MAX_DEVICES) {
        DeviceConfig* d = &dm->cfg.devices[dm->cfg.device_count++];
        memset(d, 0, sizeof(*d));
        d->vid = vid; d->pid = pid;
        strncpy(d->name, name ? name : "", MAX_STR - 1);
        d->name_is_custom = !devname_is_generic(name);
        save_config_locked(dm);
    }
    LeaveCriticalSection(&dm->lock);
}

void dm_rename_device(DeviceManager* dm, const char* dev_key, const char* new_name) {
    EnterCriticalSection(&dm->lock);
    for (int i = 0; i < dm->cfg.device_count; i++) {
        char k[16]; make_device_key(dm->cfg.devices[i].vid, dm->cfg.devices[i].pid, k);
        if (strcmp(k, dev_key) == 0) {
            strncpy(dm->cfg.devices[i].name, new_name, MAX_STR - 1);
            dm->cfg.devices[i].name_is_custom = true;
            break;
        }
    }
    for (int i = 0; i < dm->reading_count; i++) {
        if (strcmp(dm->readings[i].device_key, dev_key) == 0) {
            strncpy(dm->readings[i].name, new_name, MAX_STR - 1);
            dm->readings[i].category = devname_infer_category(new_name);
        }
    }
    save_config_locked(dm);
    LeaveCriticalSection(&dm->lock);
}

void dm_remove_device(DeviceManager* dm, const char* dev_key) {
    EnterCriticalSection(&dm->lock);
    for (int i = 0; i < dm->cfg.device_count; i++) {
        char k[16]; make_device_key(dm->cfg.devices[i].vid, dm->cfg.devices[i].pid, k);
        if (strcmp(k, dev_key) == 0) {
            char pk[16]; make_proto_key(dm->cfg.devices[i].vid, dm->cfg.devices[i].pid, pk);
            memmove(&dm->cfg.devices[i], &dm->cfg.devices[i + 1], (size_t)(dm->cfg.device_count - i - 1) * sizeof(DeviceConfig));
            dm->cfg.device_count--;
            for (int p = 0; p < dm->cfg.proto_count; p++)
                if (strcmp(dm->cfg.protos[p].key, pk) == 0) { dm->cfg.protos[p] = dm->cfg.protos[--dm->cfg.proto_count]; break; }
            for (int l = 0; l < dm->cfg.last_count; l++)
                if (strcmp(dm->cfg.last[l].key, dev_key) == 0) { dm->cfg.last[l] = dm->cfg.last[--dm->cfg.last_count]; break; }
            for (int n = 0; n < dm->cfg.name_count; n++)
                if (strcmp(dm->cfg.names[n].key, dev_key) == 0) { dm->cfg.names[n] = dm->cfg.names[--dm->cfg.name_count]; break; }
            for (int r = 0; r < dm->reading_count; r++)
                if (strcmp(dm->readings[r].device_key, dev_key) == 0) {
                    memmove(&dm->readings[r], &dm->readings[r + 1], (size_t)(dm->reading_count - r - 1) * sizeof(Reading));
                    dm->reading_count--;
                    break;
                }
            update_fast_cache(dm, dev_key, NULL, 0);
            save_config_locked(dm);
            break;
        }
    }
    LeaveCriticalSection(&dm->lock);
}

void dm_save_protocol(DeviceManager* dm, int vid, int pid, const ProtocolConfig* proto) {
    EnterCriticalSection(&dm->lock);
    char pk[16]; make_proto_key(vid, pid, pk);
    ProtocolConfig* dst = find_proto(&dm->cfg, pk);
    if (!dst && dm->cfg.proto_count < MAX_DEVICES) dst = &dm->cfg.protos[dm->cfg.proto_count++];
    if (dst) { *dst = *proto; strncpy(dst->key, pk, 15); }
    save_config_locked(dm);
    LeaveCriticalSection(&dm->lock);
}
