#pragma once
#define UNICODE
#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <stdbool.h>
#include <stddef.h>

#define MAX_DEVICES      32
#define MAX_HID_IFACES   512
#define MAX_PROTO_REQS   8
#define MAX_STR          128
#define MAX_PATH_STR     512
#define LOGITECH_VID     0x046D
#define LOW_BATT_THRESH  20

typedef enum {
    CAT_GENERIC  = 0,
    CAT_MOUSE    = 1,
    CAT_KEYBOARD = 2,
    CAT_HEADSET  = 3
} DeviceCategory;

typedef struct {
    wchar_t path[MAX_PATH_STR];
    int     vid, pid;
    uint16_t usage_page, usage;
    uint16_t in_len, out_len, feat_len;
    char    product[MAX_STR];      // UTF-8
    char    manufacturer[MAX_STR]; // UTF-8
} HidIface;

typedef struct {
    int  vid, pid;
    char name[MAX_STR];
    bool name_is_custom;
} DeviceConfig;

typedef struct {
    char key[16]; // "XXXX:XXXX"
    char kind[16]; // "standard" or "captured"
    int  offset;
    int  req_count;
    char requests[MAX_PROTO_REQS][140];
} ProtocolConfig;

typedef struct {
    char key[16]; // "xXXXXYYYY"
    int  level;
    int64_t ts;
    char name[MAX_STR];
    char source[MAX_STR];
    char status[32];
    int  vid, pid;
    uint16_t usage_page;
    bool hid_known;
    char channel_hint[64];
} LastKnownReading;

typedef struct {
    char key[16];
    char name[MAX_STR];
} CachedName;

typedef struct {
    int device_count;
    DeviceConfig devices[MAX_DEVICES];
    int proto_count;
    ProtocolConfig protos[MAX_DEVICES];
    int last_count;
    LastKnownReading last[MAX_DEVICES];
    int name_count;
    CachedName names[MAX_DEVICES];
    int  interval;
    char usb_pcap[MAX_PATH_STR];
    bool low_battery_alert;
} AppConfig;

typedef struct {
    bool ok, stale, present, charging;
    bool has_level;
    int  level;
    int  vid, pid;
    uint16_t usage_page;
    int64_t timestamp;
    DeviceCategory category;
    char device_key[16];
    char name[MAX_STR];
    char source[MAX_STR];
    char status[32];
    char detail[MAX_STR];
    char channel_hint[64];
} Reading;

typedef struct {
    HANDLE handle;
    HANDLE read_handle;
    HANDLE read_event;
    bool   can_write;
} HidDevice;

typedef struct {
    int  status; // 0=Success, 1=Ambiguous, 2=NotFound
    ProtocolConfig proto;
    char message[256];
} InferResult;

// --- 编码与字符串工具 ---
void utf8_to_wide(const char* src, wchar_t* dst, int dst_cap);
void wide_to_utf8(const wchar_t* src, char* dst, int dst_cap);
void make_device_key(int vid, int pid, char out[16]);
void make_proto_key(int vid, int pid, char out[16]);
bool contains_icase(const char* hay, const char* needle);

// --- HID 底层 (hid_win32.c) ---
int  hid_enumerate(HidIface* out, int max_count, bool read_strings);
void hid_read_strings(const wchar_t* path, char* prod, int prod_cap, char* maker, int maker_cap);
bool hid_open(HidDevice* dev, const wchar_t* path, bool write, bool open_async_read);
void hid_close(HidDevice* dev);
bool hid_write_output(HidDevice* dev, const uint8_t* data, int len);
void hid_flush_input(HidDevice* dev);
int  hid_read_either(HidDevice* primary, HidDevice* secondary, uint8_t* buf, int buf_len, int timeout_ms, int* out_read);
bool hid_read_standard_battery(const HidIface* iface, Reading* out);

// --- 协议层与 PCAP (protocols.c) ---
int  logi_voltage_to_percent(int mv);
bool logi_is_hidpp_iface(const HidIface* iface);
bool logi_try_read_device(const HidIface* cands, int cand_count, const char* hint, Reading* out, const HidIface** matched);
bool logi_try_get_device_name(const HidIface* iface, char* out_name, int cap);
bool atk_is_candidate(const HidIface* iface);
bool atk_try_read(const HidIface* iface, const char* hint, Reading* out);
bool captured_execute(const HidIface* cands, int count, const ProtocolConfig* proto, const char* dev_name, Reading* out);
bool captured_listen(const HidIface* cands, int count, const ProtocolConfig* proto, int timeout_ms, const char* dev_name, Reading* out);
bool captured_validate(const ProtocolConfig* proto, int vid, int pid, int expected_level, char* msg_out, int msg_cap);
InferResult pcap_analyze_single(const wchar_t* file_path, int target_vid, int target_pid, int level, int* out_frame_count);

// --- 配置、名称解析与设备管理 (config_mgr.c) ---
bool devname_is_generic(const char* name);
void devname_resolve(const char* user_name, const char* cached, const char* product, const char* maker, int vid, int pid, char* out, int cap);
DeviceCategory devname_infer_category(const char* name);

typedef struct {
    CRITICAL_SECTION lock;
    AppConfig cfg;
    Reading   readings[MAX_DEVICES];
    int       reading_count;
    wchar_t   config_path[MAX_PATH_STR];
    uint64_t  last_saved_hash;
    // 型号探测冷却与快速接口缓存
    struct { char key[16]; uint64_t at_ms; } probe_at[MAX_DEVICES];
    int       probe_count;
    struct { char key[16]; int count; HidIface ifaces[4]; } fast_cache[MAX_DEVICES];
    int       fast_count;
} DeviceManager;

void dm_init(DeviceManager* dm);
void dm_destroy(DeviceManager* dm);
int  dm_refresh_all(DeviceManager* dm, bool force_enumerate);
int  dm_get_readings(DeviceManager* dm, Reading* out, int max_count);
bool dm_get_low_battery_alert(DeviceManager* dm);
void dm_set_low_battery_alert(DeviceManager* dm, bool enabled);
void dm_add_device(DeviceManager* dm, int vid, int pid, const char* name);
void dm_rename_device(DeviceManager* dm, const char* dev_key, const char* new_name);
void dm_remove_device(DeviceManager* dm, const char* dev_key);
void dm_save_protocol(DeviceManager* dm, int vid, int pid, const ProtocolConfig* proto);

// --- 零 GDI+ 抗锯齿图标光栅器 (icon_raster.c) ---
HICON raster_create_battery_icon(bool has_level, int level, DeviceCategory cat, bool charging, bool low_alert, bool alert_phase);
void  raster_draw_ring_on_bgra(uint32_t* bgra, int w, int h, float cx, float cy, float radius, float thickness, bool has_level, int level, bool charging);

// --- Win11 原生 Mica 面板与弹窗 (ui_panel.c) ---
typedef void (*UiRefreshCallback)(void* ctx, bool force_enum);
typedef void (*UiToggleAlertCallback)(void* ctx, bool enabled);
typedef void (*UiSyncCallback)(void* ctx);

void ui_panel_init(HINSTANCE hInst, DeviceManager* dm, UiRefreshCallback on_refresh, UiToggleAlertCallback on_alert, UiSyncCallback on_sync, void* ctx);
void ui_panel_toggle(void);
void ui_panel_update_readings(const Reading* readings, int count);
void ui_panel_sync_alert(bool enabled);
void ui_panel_destroy(void);
bool ui_panel_is_visible(void);
