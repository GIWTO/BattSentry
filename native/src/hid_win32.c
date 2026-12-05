#include "core.h"
#include <stdio.h>
#include <string.h>

// 手动声明最小 SetupAPI + HID 类型，全部按需动态加载并在枚举后释放，常驻零 DLL 占用
static const GUID GUID_DEVINTERFACE_HID_LOCAL =
    { 0x4D1E55B2, 0xF16F, 0x11CF, { 0x88, 0xCB, 0x00, 0x11, 0x11, 0x00, 0x00, 0x30 } };

typedef struct { DWORD cbSize; GUID InterfaceClassGuid; DWORD Flags; ULONG_PTR Reserved; } MY_SP_IFACE_DATA;
typedef struct { DWORD cbSize; wchar_t DevicePath[1]; } MY_SP_IFACE_DETAIL_W;

typedef HANDLE (WINAPI *PFN_SetupDiGetClassDevsW)(const GUID*, PCWSTR, HWND, DWORD);
typedef BOOL   (WINAPI *PFN_SetupDiEnumDeviceInterfaces)(HANDLE, void*, const GUID*, DWORD, MY_SP_IFACE_DATA*);
typedef BOOL   (WINAPI *PFN_SetupDiGetDeviceInterfaceDetailW)(HANDLE, MY_SP_IFACE_DATA*, MY_SP_IFACE_DETAIL_W*, DWORD, DWORD*, void*);
typedef BOOL   (WINAPI *PFN_SetupDiDestroyDeviceInfoList)(HANDLE);

typedef struct {
    ULONG  Size;
    USHORT VendorID;
    USHORT ProductID;
    USHORT VersionNumber;
} MY_HIDD_ATTRIBUTES;

typedef struct {
    USHORT Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
    USHORT Reserved[17];
    USHORT NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
    USHORT NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
    USHORT NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
} MY_HIDP_CAPS;

#pragma pack(push, 1)
typedef struct {
    USHORT UsagePage;
    BYTE   ReportID;
    BYTE   IsAlias;
    USHORT BitField;
    USHORT LinkCollection;
    USHORT LinkUsage;
    USHORT LinkUsagePage;
    BYTE   IsRange;
    BYTE   Pad1[43];
    USHORT UsageMin; // 非 Range 时同样位于偏移 56 作为 Usage
    BYTE   Pad2[14];
} MY_HIDP_VALUE_CAPS;
#pragma pack(pop)

_Static_assert(sizeof(MY_HIDP_VALUE_CAPS) == 72, "HIDP_VALUE_CAPS must be 72 bytes");

typedef BOOLEAN (WINAPI *PFN_HidD_GetAttributes)(HANDLE, MY_HIDD_ATTRIBUTES*);
typedef BOOLEAN (WINAPI *PFN_HidD_GetPreparsedData)(HANDLE, void**);
typedef BOOLEAN (WINAPI *PFN_HidD_FreePreparsedData)(void*);
typedef LONG    (WINAPI *PFN_HidP_GetCaps)(void*, MY_HIDP_CAPS*);
typedef BOOLEAN (WINAPI *PFN_HidD_GetProductString)(HANDLE, void*, ULONG);
typedef BOOLEAN (WINAPI *PFN_HidD_GetManufacturerString)(HANDLE, void*, ULONG);
typedef BOOLEAN (WINAPI *PFN_HidD_GetFeature)(HANDLE, void*, ULONG);
typedef BOOLEAN (WINAPI *PFN_HidD_FlushQueue)(HANDLE);
typedef LONG    (WINAPI *PFN_HidP_GetValueCaps)(int, MY_HIDP_VALUE_CAPS*, USHORT*, void*);
typedef LONG    (WINAPI *PFN_HidP_GetUsageValue)(int, USHORT, USHORT, USHORT, ULONG*, void*, char*, ULONG);

static struct {
    bool loaded;
    PFN_HidD_GetAttributes        GetAttributes;
    PFN_HidD_GetPreparsedData     GetPreparsedData;
    PFN_HidD_FreePreparsedData    FreePreparsedData;
    PFN_HidP_GetCaps              GetCaps;
    PFN_HidD_GetProductString     GetProductString;
    PFN_HidD_GetManufacturerString GetManufacturerString;
    PFN_HidD_GetFeature           GetFeature;
    PFN_HidD_FlushQueue           FlushQueue;
    PFN_HidP_GetValueCaps         GetValueCaps;
    PFN_HidP_GetUsageValue        GetUsageValue;
} g_hid;

static bool ensure_hid_dll(void) {
    if (g_hid.loaded) return g_hid.GetAttributes != NULL;
    HMODULE m = LoadLibraryW(L"hid.dll");
    if (m) {
        g_hid.GetAttributes         = (PFN_HidD_GetAttributes)GetProcAddress(m, "HidD_GetAttributes");
        g_hid.GetPreparsedData      = (PFN_HidD_GetPreparsedData)GetProcAddress(m, "HidD_GetPreparsedData");
        g_hid.FreePreparsedData     = (PFN_HidD_FreePreparsedData)GetProcAddress(m, "HidD_FreePreparsedData");
        g_hid.GetCaps               = (PFN_HidP_GetCaps)GetProcAddress(m, "HidP_GetCaps");
        g_hid.GetProductString      = (PFN_HidD_GetProductString)GetProcAddress(m, "HidD_GetProductString");
        g_hid.GetManufacturerString = (PFN_HidD_GetManufacturerString)GetProcAddress(m, "HidD_GetManufacturerString");
        g_hid.GetFeature            = (PFN_HidD_GetFeature)GetProcAddress(m, "HidD_GetFeature");
        g_hid.FlushQueue            = (PFN_HidD_FlushQueue)GetProcAddress(m, "HidD_FlushQueue");
        g_hid.GetValueCaps          = (PFN_HidP_GetValueCaps)GetProcAddress(m, "HidP_GetValueCaps");
        g_hid.GetUsageValue         = (PFN_HidP_GetUsageValue)GetProcAddress(m, "HidP_GetUsageValue");
    }
    g_hid.loaded = true;
    return g_hid.GetAttributes != NULL;
}

void utf8_to_wide(const char* src, wchar_t* dst, int dst_cap) {
    if (!dst || dst_cap <= 0) return;
    if (!src || !src[0]) { dst[0] = 0; return; }
    int n = MultiByteToWideChar(CP_UTF8, 0, src, -1, dst, dst_cap);
    if (n <= 0) dst[0] = 0;
}

void wide_to_utf8(const wchar_t* src, char* dst, int dst_cap) {
    if (!dst || dst_cap <= 0) return;
    if (!src || !src[0]) { dst[0] = 0; return; }
    int n = WideCharToMultiByte(CP_UTF8, 0, src, -1, dst, dst_cap, NULL, NULL);
    if (n <= 0) dst[0] = 0;
}

void make_device_key(int vid, int pid, char out[16]) {
    snprintf(out, 16, "x%04X%04X", vid & 0xFFFF, pid & 0xFFFF);
}

void make_proto_key(int vid, int pid, char out[16]) {
    snprintf(out, 16, "%04X:%04X", vid & 0xFFFF, pid & 0xFFFF);
}

bool contains_icase(const char* hay, const char* needle) {
    if (!hay || !needle || !needle[0]) return false;
    size_t nlen = strlen(needle);
    for (const char* p = hay; *p; p++) {
        size_t i = 0;
        while (i < nlen && p[i]) {
            unsigned char a = (unsigned char)p[i], b = (unsigned char)needle[i];
            if (a >= 'A' && a <= 'Z') a += 32;
            if (b >= 'A' && b <= 'Z') b += 32;
            if (a != b) break;
            i++;
        }
        if (i == nlen) return true;
    }
    return false;
}

void hid_read_strings(const wchar_t* path, char* prod, int prod_cap, char* maker, int maker_cap) {
    if (prod && prod_cap > 0) prod[0] = 0;
    if (maker && maker_cap > 0) maker[0] = 0;
    if (!ensure_hid_dll() || !path || !path[0]) return;

    HANDLE h = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, 0, NULL);
    if (h == INVALID_HANDLE_VALUE) return;

    wchar_t wbuf[256];
    if (prod && prod_cap > 0) {
        wbuf[0] = 0;
        if (g_hid.GetProductString(h, wbuf, sizeof(wbuf))) {
            wbuf[255] = 0;
            wide_to_utf8(wbuf, prod, prod_cap);
        }
    }
    if (maker && maker_cap > 0) {
        wbuf[0] = 0;
        if (g_hid.GetManufacturerString(h, wbuf, sizeof(wbuf))) {
            wbuf[255] = 0;
            wide_to_utf8(wbuf, maker, maker_cap);
        }
    }
    CloseHandle(h);
}

int hid_enumerate(HidIface* out, int max_count, bool read_strings) {
    if (!ensure_hid_dll() || !out || max_count <= 0) return 0;

    HMODULE hSetup = LoadLibraryW(L"setupapi.dll");
    if (!hSetup) return 0;
    PFN_SetupDiGetClassDevsW pGetDevs = (PFN_SetupDiGetClassDevsW)GetProcAddress(hSetup, "SetupDiGetClassDevsW");
    PFN_SetupDiEnumDeviceInterfaces pEnum = (PFN_SetupDiEnumDeviceInterfaces)GetProcAddress(hSetup, "SetupDiEnumDeviceInterfaces");
    PFN_SetupDiGetDeviceInterfaceDetailW pDetail = (PFN_SetupDiGetDeviceInterfaceDetailW)GetProcAddress(hSetup, "SetupDiGetDeviceInterfaceDetailW");
    PFN_SetupDiDestroyDeviceInfoList pDestroy = (PFN_SetupDiDestroyDeviceInfoList)GetProcAddress(hSetup, "SetupDiDestroyDeviceInfoList");
    if (!pGetDevs || !pEnum || !pDetail || !pDestroy) { FreeLibrary(hSetup); return 0; }

    HANDLE hInfo = pGetDevs(&GUID_DEVINTERFACE_HID_LOCAL, NULL, NULL, 0x00000012 /* PRESENT | DEVICEINTERFACE */);
    if (hInfo == INVALID_HANDLE_VALUE) { FreeLibrary(hSetup); return 0; }

    // 同一 VID:PID USB 字符串去重缓存（完全在栈上，零堆分配）
    struct { int vid, pid; char prod[MAX_STR], maker[MAX_STR]; } cache[32];
    int cache_cnt = 0;

    BYTE detail_buf[1024];
    MY_SP_IFACE_DATA idata;
    idata.cbSize = sizeof(idata);

    int count = 0;
    for (DWORD idx = 0; count < max_count && pEnum(hInfo, NULL, &GUID_DEVINTERFACE_HID_LOCAL, idx, &idata); idx++) {
        DWORD req = 0;
        pDetail(hInfo, &idata, NULL, 0, &req, NULL);
        if (req <= 4 || req > sizeof(detail_buf)) continue;

        MY_SP_IFACE_DETAIL_W* detail = (MY_SP_IFACE_DETAIL_W*)detail_buf;
        detail->cbSize = (DWORD)(sizeof(void*) == 8 ? 8 : 5);
        if (!pDetail(hInfo, &idata, detail, req, NULL, NULL)) continue;

        HANDLE hDev = CreateFileW(detail->DevicePath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, 0, NULL);
        if (hDev == INVALID_HANDLE_VALUE) continue;

        MY_HIDD_ATTRIBUTES attrs = { sizeof(MY_HIDD_ATTRIBUTES), 0, 0, 0 };
        if (g_hid.GetAttributes(hDev, &attrs)) {
            MY_HIDP_CAPS caps;
            memset(&caps, 0, sizeof(caps));
            void* pData = NULL;
            if (g_hid.GetPreparsedData(hDev, &pData)) {
                g_hid.GetCaps(pData, &caps);
                g_hid.FreePreparsedData(pData);
            }

            HidIface* dst = &out[count];
            memset(dst, 0, sizeof(*dst));
            wcsncpy(dst->path, detail->DevicePath, MAX_PATH_STR - 1);
            dst->vid = attrs.VendorID;
            dst->pid = attrs.ProductID;
            dst->usage_page = caps.UsagePage;
            dst->usage = caps.Usage;
            dst->in_len = caps.InputReportByteLength;
            dst->out_len = caps.OutputReportByteLength;
            dst->feat_len = caps.FeatureReportByteLength;

            if (read_strings) {
                int hit = -1;
                for (int c = 0; c < cache_cnt; c++)
                    if (cache[c].vid == dst->vid && cache[c].pid == dst->pid) { hit = c; break; }

                if (hit >= 0) {
                    strncpy(dst->product, cache[hit].prod, MAX_STR - 1);
                    strncpy(dst->manufacturer, cache[hit].maker, MAX_STR - 1);
                } else {
                    wchar_t wbuf[256];
                    wbuf[0] = 0;
                    if (g_hid.GetProductString(hDev, wbuf, sizeof(wbuf))) { wbuf[255] = 0; wide_to_utf8(wbuf, dst->product, MAX_STR); }
                    wbuf[0] = 0;
                    if (g_hid.GetManufacturerString(hDev, wbuf, sizeof(wbuf))) { wbuf[255] = 0; wide_to_utf8(wbuf, dst->manufacturer, MAX_STR); }
                    if (cache_cnt < 32) {
                        cache[cache_cnt].vid = dst->vid;
                        cache[cache_cnt].pid = dst->pid;
                        strncpy(cache[cache_cnt].prod, dst->product, MAX_STR - 1);
                        strncpy(cache[cache_cnt].maker, dst->manufacturer, MAX_STR - 1);
                        cache_cnt++;
                    }
                }
            }
            count++;
        }
        CloseHandle(hDev);
    }

    pDestroy(hInfo);
    FreeLibrary(hSetup);
    return count;
}

bool hid_open(HidDevice* dev, const wchar_t* path, bool write, bool open_async_read) {
    memset(dev, 0, sizeof(*dev));
    dev->handle = INVALID_HANDLE_VALUE;
    dev->read_handle = INVALID_HANDLE_VALUE;
    if (!ensure_hid_dll() || !path || !path[0]) return false;

    DWORD access = GENERIC_READ | (write ? GENERIC_WRITE : 0);
    dev->handle = CreateFileW(path, access, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, 0, NULL);
    if (dev->handle == INVALID_HANDLE_VALUE && write) {
        dev->handle = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, 0, NULL);
    } else if (dev->handle != INVALID_HANDLE_VALUE) {
        dev->can_write = write;
    }

    if (dev->handle == INVALID_HANDLE_VALUE) return false;

    if (open_async_read) {
        dev->read_handle = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, NULL);
        if (dev->read_handle != INVALID_HANDLE_VALUE)
            dev->read_event = CreateEventW(NULL, TRUE, FALSE, NULL);
    }
    return true;
}

void hid_close(HidDevice* dev) {
    if (!dev) return;
    if (dev->read_event) { CloseHandle(dev->read_event); dev->read_event = NULL; }
    if (dev->read_handle != INVALID_HANDLE_VALUE && dev->read_handle != NULL) { CloseHandle(dev->read_handle); dev->read_handle = INVALID_HANDLE_VALUE; }
    if (dev->handle != INVALID_HANDLE_VALUE && dev->handle != NULL) { CloseHandle(dev->handle); dev->handle = INVALID_HANDLE_VALUE; }
    dev->can_write = false;
}

bool hid_write_output(HidDevice* dev, const uint8_t* data, int len) {
    if (!dev || dev->handle == INVALID_HANDLE_VALUE || !data || len <= 0) return false;
    DWORD written = 0;
    return WriteFile(dev->handle, data, (DWORD)len, &written, NULL) != 0;
}

void hid_flush_input(HidDevice* dev) {
    if (dev && dev->read_handle != INVALID_HANDLE_VALUE && g_hid.FlushQueue)
        g_hid.FlushQueue(dev->read_handle);
}

static bool start_read(HANDLE h, uint8_t* buf, DWORD len, OVERLAPPED* ov) {
    DWORD n = 0;
    return ReadFile(h, buf, len, &n, ov) != 0 || GetLastError() == ERROR_IO_PENDING;
}

static void cancel_and_sync(HANDLE h, OVERLAPPED* ov) {
    CancelIoEx(h, ov);
    DWORD tr = 0;
    GetOverlappedResult(h, ov, &tr, TRUE);
}

int hid_read_either(HidDevice* primary, HidDevice* secondary, uint8_t* buf, int buf_len, int timeout_ms, int* out_read) {
    *out_read = 0;
    if (!primary || primary->read_handle == INVALID_HANDLE_VALUE || !primary->read_event || !buf || buf_len <= 0)
        return -1;

    bool has_sec = secondary && secondary->read_handle != INVALID_HANDLE_VALUE && secondary->read_event != NULL;
    uint8_t sec_buf[32];

    ResetEvent(primary->read_event);
    OVERLAPPED ov1 = {0}; ov1.hEvent = primary->read_event;
    OVERLAPPED ov2 = {0};
    if (has_sec) { ResetEvent(secondary->read_event); ov2.hEvent = secondary->read_event; }

    bool ok1 = start_read(primary->read_handle, buf, (DWORD)buf_len, &ov1);
    bool ok2 = has_sec && start_read(secondary->read_handle, sec_buf, sizeof(sec_buf), &ov2);
    if (!ok1 && !ok2) return -1;

    HANDLE handles[2] = { primary->read_event, has_sec ? secondary->read_event : NULL };
    DWORD res = WaitForMultipleObjects(has_sec ? 2 : 1, handles, FALSE, (DWORD)(timeout_ms > 0 ? timeout_ms : 1));

    if (res == WAIT_OBJECT_0) {
        if (ok2) cancel_and_sync(secondary->read_handle, &ov2);
        DWORD tr = 0;
        if (GetOverlappedResult(primary->read_handle, &ov1, &tr, FALSE) && tr > 0) {
            *out_read = (int)tr;
            return 0;
        }
        return -1;
    }
    if (has_sec && res == WAIT_OBJECT_0 + 1) {
        if (ok1) cancel_and_sync(primary->read_handle, &ov1);
        DWORD tr = 0;
        if (GetOverlappedResult(secondary->read_handle, &ov2, &tr, FALSE) && tr > 0) {
            int copy = (int)tr < buf_len ? (int)tr : buf_len;
            memcpy(buf, sec_buf, (size_t)copy);
            *out_read = copy;
            return 1;
        }
        return -1;
    }

    if (ok1) cancel_and_sync(primary->read_handle, &ov1);
    if (ok2) cancel_and_sync(secondary->read_handle, &ov2);
    return -1;
}

bool hid_read_standard_battery(const HidIface* iface, Reading* out) {
    if (!iface || iface->feat_len == 0 || !ensure_hid_dll()) return false;
    static const struct { USHORT page, usage; } targets[3] = {
        { 0x0006, 0x0020 }, { 0x000D, 0x003B }, { 0x0085, 0x0065 }
    };

    HidDevice dev;
    if (!hid_open(&dev, iface->path, false, false)) return false;

    bool found = false;
    void* pData = NULL;
    if (g_hid.GetPreparsedData(dev.handle, &pData)) {
        USHORT cnt = 0;
        g_hid.GetValueCaps(2 /* HidP_Feature */, NULL, &cnt, pData);
        if (cnt > 0 && cnt <= 64) {
            MY_HIDP_VALUE_CAPS caps[64];
            if (g_hid.GetValueCaps(2, caps, &cnt, pData) == 0) {
                uint8_t rep[512];
                int rep_len = iface->feat_len < 512 ? iface->feat_len : 512;
                for (USHORT i = 0; i < cnt && !found; i++) {
                    USHORT usage = caps[i].UsageMin;
                    bool match = false;
                    for (int t = 0; t < 3; t++)
                        if (caps[i].UsagePage == targets[t].page && usage == targets[t].usage) { match = true; break; }
                    if (!match) continue;

                    memset(rep, 0, (size_t)rep_len);
                    rep[0] = caps[i].ReportID;
                    ULONG val = 0;
                    if (g_hid.GetFeature(dev.handle, rep, (ULONG)rep_len)
                        && g_hid.GetUsageValue(2, caps[i].UsagePage, caps[i].LinkCollection, usage, &val, pData, (char*)rep, (ULONG)rep_len) == 0) {
                        memset(out, 0, sizeof(*out));
                        out->ok = true;
                        out->has_level = true;
                        out->level = val > 100 ? 100 : (int)val;
                        strncpy(out->name, iface->product, MAX_STR - 1);
                        strncpy(out->source, "标准 HID 电量字段", MAX_STR - 1);
                        strncpy(out->status, "ok", sizeof(out->status) - 1);
                        snprintf(out->detail, MAX_STR, "UsagePage=0x%04X Usage=0x%04X 原值=%lu", caps[i].UsagePage, usage, val);
                        strncpy(out->channel_hint, "std", sizeof(out->channel_hint) - 1);
                        found = true;
                    }
                }
            }
        }
        g_hid.FreePreparsedData(pData);
    }

    hid_close(&dev);
    return found;
}
