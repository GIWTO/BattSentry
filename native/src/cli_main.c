#include "core.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static void print_usage(void) {
    printf("=== BattSentry CLI (Pure Native Win32) ===\n");
    printf("用法:\n");
    printf("  BattSentry.Cli.exe                 # 自动扫描并打印外设电量\n");
    printf("  BattSentry.Cli.exe --once          # 读取当前设备电量并打印\n");
    printf("  BattSentry.Cli.exe --list          # 列出所有 HID 接口及详细参数\n");
    printf("  BattSentry.Cli.exe --pcap <f> <l>  # 对抓包文件执行差分推断\n");
}

static void list_hid_devices(void) {
    printf("正在枚举系统 HID 接口...\n");
    HidIface* list = (HidIface*)calloc(MAX_HID_IFACES, sizeof(HidIface));
    if (!list) return;
    int n = hid_enumerate(list, MAX_HID_IFACES, true);
    printf("找到 %d 个 HID 接口:\n\n", n);

    // 同罗技 PID 联合双通道一次性探测
    struct { wchar_t path[MAX_PATH_STR]; Reading r; } logi_hits[16];
    int lhc = 0;
    int seen_pid[16], spc = 0;
    for (int i = 0; i < n; i++) {
        if (list[i].vid != LOGITECH_VID) continue;
        bool seen = false;
        for (int s = 0; s < spc; s++) if (seen_pid[s] == list[i].pid) { seen = true; break; }
        if (seen || spc >= 16) continue;
        seen_pid[spc++] = list[i].pid;

        HidIface cands[32]; int cc = 0;
        for (int j = 0; j < n && cc < 32; j++) if (list[j].vid == LOGITECH_VID && list[j].pid == list[i].pid) cands[cc++] = list[j];
        Reading r; const HidIface* matched = NULL;
        if (logi_try_read_device(cands, cc, NULL, &r, &matched) && matched && lhc < 16) {
            wcsncpy(logi_hits[lhc].path, matched->path, MAX_PATH_STR - 1);
            logi_hits[lhc].r = r;
            lhc++;
        }
    }

    for (int i = 0; i < n; i++) {
        Reading r; bool hit = false;
        for (int h = 0; h < lhc; h++)
            if (wcscmp(logi_hits[h].path, list[i].path) == 0) { r = logi_hits[h].r; hit = true; break; }
        if (!hit && atk_is_candidate(&list[i])) hit = atk_try_read(&list[i], NULL, &r);

        printf("[%04X:%04X] UP=%04X U=%04X | In=%u Out=%u Feat=%u | %s (%s)",
            list[i].vid, list[i].pid, list[i].usage_page, list[i].usage,
            list[i].in_len, list[i].out_len, list[i].feat_len, list[i].product, list[i].manufacturer);
        if (hit && r.ok && r.has_level) printf(" [★ 读到电量: %d%% - %s]", r.level, r.source);
        printf("\n");
    }
    free(list);
}

static void read_once(void) {
    DeviceManager dm;
    dm_init(&dm);
    printf("正在读取系统外设电量...\n\n");
    dm_refresh_all(&dm, true);

    Reading res[MAX_DEVICES];
    int n = dm_get_readings(&dm, res, MAX_DEVICES);
    if (n == 0) {
        printf("未找到支持的 2.4G 外设，请确保接收器已插好或开启鼠标电源。\n");
    } else {
        for (int i = 0; i < n; i++) {
            if (res[i].ok) {
                if (res[i].stale) printf("🔋 %s：%d%% ；%s\n", res[i].name, res[i].level, res[i].detail);
                else printf("🔋 %s：%d%% （%s）\n", res[i].name, res[i].level, res[i].source);
            } else {
                printf("⚠️ %s：%s（%s）\n", res[i].name, res[i].status, res[i].detail);
            }
        }
    }
    dm_destroy(&dm);
}

int main(int argc, char** argv) {
    SetConsoleOutputCP(CP_UTF8);
    if (argc <= 1 || strcmp(argv[1], "-o") == 0 || strcmp(argv[1], "--once") == 0) {
        read_once();
        return 0;
    }
    if (strcmp(argv[1], "-l") == 0 || strcmp(argv[1], "--list") == 0) {
        list_hid_devices();
        return 0;
    }
    if (strcmp(argv[1], "--pcap") == 0 && argc >= 4) {
        wchar_t wpath[MAX_PATH_STR];
        utf8_to_wide(argv[2], wpath, MAX_PATH_STR);
        int level = atoi(argv[3]), fcnt = 0;
        printf("正在分析抓包文件: %s，目标电量: %d%%...\n", argv[2], level);
        InferResult res = pcap_analyze_single(wpath, 0, 0, level, &fcnt);
        printf("已提取 %d 个有效 HID 报告帧\n推断状态: %s\n说明: %s\n",
            fcnt, res.status == 0 ? "Success" : (res.status == 1 ? "Ambiguous" : "NotFound"), res.message);
        if (res.status == 0)
            printf("电量字节偏移 (Offset): %d\n提取到的候选请求帧数: %d\n", res.proto.offset, res.proto.req_count);
        return 0;
    }
    print_usage();
    return 0;
}
