#include "../src/core.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static int g_pass = 0, g_fail = 0;

#define EXPECT_EQ(a, b, msg) do { \
    int _a = (int)(a), _b = (int)(b); \
    if (_a == _b) { g_pass++; } \
    else { g_fail++; printf("[FAIL] %s: got %d, expected %d\n", (msg), _a, _b); } \
} while (0)

#define EXPECT_STR(a, b, msg) do { \
    if (strcmp((a), (b)) == 0) { g_pass++; } \
    else { g_fail++; printf("[FAIL] %s: got \"%s\", expected \"%s\"\n", (msg), (a), (b)); } \
} while (0)

static void test_voltage_curve(void) {
    // Li-Po 曲线边界与中段
    EXPECT_EQ(logi_voltage_to_percent(0), 0, "lipo 0mV");
    EXPECT_EQ(logi_voltage_to_percent(4200), 100, "lipo 4200mV");
    EXPECT_EQ(logi_voltage_to_percent(4186), 100, "lipo 4186mV");
    EXPECT_EQ(logi_voltage_to_percent(3537), 1, "lipo 3537mV");
    EXPECT_EQ(logi_voltage_to_percent(3500), 0, "lipo 3500mV");
    int mid = logi_voltage_to_percent(3815);
    EXPECT_EQ(mid >= 48 && mid <= 53, 1, "lipo mid ~50%");

    // AA 碱性电池曲线
    EXPECT_EQ(logi_voltage_to_percent(1550), 100, "aa 1550mV");
    EXPECT_EQ(logi_voltage_to_percent(1450), 85, "aa 1450mV");
    EXPECT_EQ(logi_voltage_to_percent(1350), 65, "aa 1350mV");
    EXPECT_EQ(logi_voltage_to_percent(1200), 25, "aa 1200mV");
    EXPECT_EQ(logi_voltage_to_percent(950), 0, "aa 950mV");
}

static void test_device_naming(void) {
    EXPECT_EQ(devname_is_generic("USB Receiver"), 1, "generic USB Receiver");
    EXPECT_EQ(devname_is_generic("046D:C53F"), 1, "generic VID:PID");
    EXPECT_EQ(devname_is_generic("PRO X SUPERLIGHT"), 0, "real model");

    char out[MAX_STR];
    devname_resolve(NULL, "", "USB Receiver", "Logitech", 0x046D, 0xC53F, out, sizeof(out));
    EXPECT_STR(out, "Logitech 无线外设", "fallback to manufacturer");

    devname_resolve("我的主力鼠", "G304 Lightspeed", "USB Receiver", "Logitech", 0x046D, 0xC53F, out, sizeof(out));
    EXPECT_STR(out, "我的主力鼠", "user custom name priority");

    EXPECT_EQ(devname_infer_category("G304 Lightspeed"), CAT_MOUSE, "infer mouse");
    EXPECT_EQ(devname_infer_category("Keychron K2 Keyboard"), CAT_KEYBOARD, "infer keyboard");
    EXPECT_EQ(devname_infer_category("HyperX Headset"), CAT_HEADSET, "infer headset");
}

static void write_u16(FILE* fp, uint16_t v) { uint8_t b[2] = { (uint8_t)v, (uint8_t)(v >> 8) }; fwrite(b, 1, 2, fp); }
static void write_u32(FILE* fp, uint32_t v) { uint8_t b[4] = { (uint8_t)v, (uint8_t)(v >> 8), (uint8_t)(v >> 16), (uint8_t)(v >> 24) }; fwrite(b, 1, 4, fp); }

static void write_usbpcap_pkt(FILE* fp, uint8_t ep, const uint8_t* payload, uint32_t plen) {
    uint32_t incl = 27 + plen;
    write_u32(fp, 0); write_u32(fp, 0); write_u32(fp, incl); write_u32(fp, incl);
    uint8_t uhdr[27];
    memset(uhdr, 0, sizeof(uhdr));
    uhdr[0] = 27; uhdr[1] = 0; // header len
    uhdr[17] = 1; uhdr[19] = 2; // bus=1, dev=2
    uhdr[21] = ep;
    uhdr[23] = (uint8_t)plen; uhdr[24] = (uint8_t)(plen >> 8);
    fwrite(uhdr, 1, 27, fp);
    fwrite(payload, 1, plen, fp);
}

static void test_pcap_analyzer(void) {
    const wchar_t* ng_path = L"test_tmp.pcapng";
    FILE* fp = _wfopen(ng_path, L"wb");
    if (fp) {
        uint8_t buf[24] = { 0x0A, 0x0D, 0x0D, 0x0A };
        fwrite(buf, 1, 24, fp);
        fclose(fp);
        InferResult r = pcap_analyze_single(ng_path, 0, 0, 80, NULL);
        EXPECT_EQ(r.status, 2, "pcapng rejected");
        EXPECT_EQ(strstr(r.message, "pcapng") != NULL, 1, "pcapng hint message");
        _wremove(ng_path);
    }

    const wchar_t* ok_path = L"test_tmp.pcap";
    fp = _wfopen(ok_path, L"wb");
    if (fp) {
        write_u32(fp, 0xA1B2C3D4); write_u16(fp, 2); write_u16(fp, 4);
        write_u32(fp, 0); write_u32(fp, 0); write_u32(fp, 65535); write_u32(fp, 249);
        uint8_t out_req[8] = { 0x08, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x49 };
        uint8_t in_rep[12] = { 0x08, 0x04, 0x01, 0x02, 0x03, 0x04, 87, 0x00, 0x10, 0x20, 0x30, 0x40 };
        write_usbpcap_pkt(fp, 0x02, out_req, sizeof(out_req));
        write_usbpcap_pkt(fp, 0x81, in_rep, sizeof(in_rep));
        fclose(fp);

        int fcnt = 0;
        InferResult r = pcap_analyze_single(ok_path, 0, 0, 87, &fcnt);
        EXPECT_EQ(fcnt, 2, "pcap frame count");
        EXPECT_EQ(r.status, 0, "pcap infer success");
        EXPECT_EQ(r.proto.offset, 6, "pcap inferred offset=6");
        EXPECT_EQ(r.proto.req_count, 1, "pcap extracted 1 request");
        _wremove(ok_path);
    }
}

int main(void) {
    SetConsoleOutputCP(CP_UTF8);
    test_voltage_curve();
    test_device_naming();
    test_pcap_analyzer();
    printf("BattSentry Core Tests: %d passed, %d failed\n", g_pass, g_fail);
    return g_fail == 0 ? 0 : 1;
}
