#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-2.0-or-later
"""Install the Device Hub overlay into a clean, pinned Vial-QMK source tree."""

import argparse
from pathlib import Path
import shutil


def replace(path, old, new):
    text = path.read_text(encoding="utf-8")
    if new in text:
        return
    if text.count(old) != 1:
        raise ValueError(f"Expected one match for {old!r} in {path}")
    path.write_text(text.replace(old, new, 1), encoding="utf-8")


parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("vial_qmk", type=Path)
parser.add_argument("mck_firmware", type=Path)
args = parser.parse_args()

series = args.vial_qmk / "keyboards/trackballseries"
upstream = args.mck_firmware / "trackballseries"
series.mkdir(parents=True, exist_ok=True)
for source in upstream.iterdir():
    if source.is_file():
        shutil.copy2(source, series / source.name)
shutil.copytree(upstream / "61ctc", series / "61ctc", dirs_exist_ok=True)

vial = series / "61ctc/keymaps/vial"
shutil.copy2(Path(__file__).with_name("layers.inc"), vial / "layers.inc")
shutil.copy2(Path(__file__).with_name("oled_animation.inc"), vial / "oled_animation.inc")
shutil.copy2(Path(__file__).with_name("motion.inc"), vial / "motion.inc")
replace(vial / "config.h", "#pragma once", "#pragma once\n\n#define DEVICE_HUB_TRACKBALL61")
replace(vial / "vial.json", '"name": "Trackball 61"', '"name": "Trackball 61 v3.1"')
replace(series / "61ctc/v2/splinky/keyboard.json", '"keyboard_name": "Trackball 61 V2"',
        '"keyboard_name": "Trackball 61 V3.1"')

replace(series / "trackballseries.c", "void charybdis_cycle_pointer_default_dpi_noeeprom(bool forward) {", """#ifdef DEVICE_HUB_TRACKBALL61
void trackball_hud_dpi(uint16_t dpi[3]) {
    dpi[0] = charybdis_get_pointer_default_dpi();
    dpi[1] = charybdis_get_pointer_sniping_dpi();
    uint16_t scroll = g_charybdis_config.pointer_dragscroll_dpi;
    // PMW3389 clamps a stored zero to its minimum of 50 CPI.
    dpi[2] = scroll < 50 ? 50 : scroll;
}

// Returns 0 on success, 1 for an unsupported value, or 3 on a storage error.
uint8_t trackball_save_dpi(const uint16_t dpi[3]) {
    uint16_t previous_dpi[3];
    trackball_hud_dpi(previous_dpi);
    if (memcmp(previous_dpi, dpi, sizeof(previous_dpi)) == 0) return 0;
    if (dpi[0] < CHARYBDIS_MINIMUM_DEFAULT_DPI ||
        (dpi[0] - CHARYBDIS_MINIMUM_DEFAULT_DPI) % CHARYBDIS_DEFAULT_DPI_CONFIG_STEP != 0 ||
        (dpi[0] - CHARYBDIS_MINIMUM_DEFAULT_DPI) / CHARYBDIS_DEFAULT_DPI_CONFIG_STEP > 15 ||
        dpi[1] < CHARYBDIS_MINIMUM_SNIPING_DPI ||
        (dpi[1] - CHARYBDIS_MINIMUM_SNIPING_DPI) % CHARYBDIS_SNIPING_DPI_CONFIG_STEP != 0 ||
        (dpi[1] - CHARYBDIS_MINIMUM_SNIPING_DPI) / CHARYBDIS_SNIPING_DPI_CONFIG_STEP > 3 ||
        (dpi[2] != previous_dpi[2] && (dpi[2] < 50 || dpi[2] > 500 || dpi[2] % 50 != 0))) return 1;

    charybdis_config_t next = g_charybdis_config;
    next.pointer_default_dpi = (dpi[0] - CHARYBDIS_MINIMUM_DEFAULT_DPI) / CHARYBDIS_DEFAULT_DPI_CONFIG_STEP;
    next.pointer_sniping_dpi = (dpi[1] - CHARYBDIS_MINIMUM_SNIPING_DPI) / CHARYBDIS_SNIPING_DPI_CONFIG_STEP;
    if (dpi[2] != previous_dpi[2]) next.pointer_dragscroll_dpi = dpi[2];
    write_charybdis_config_to_eeprom(&next);
    if (eeconfig_read_kb() != next.raw) return 3;
    g_charybdis_config = next;
    maybe_update_pointing_device_cpi(&g_charybdis_config);
    return 0;
}
#endif

void charybdis_cycle_pointer_default_dpi_noeeprom(bool forward) {""")
replace(series / "trackballseries.c", "        pointing_device_task_charybdis(&mouse_report);", """#ifdef DEVICE_HUB_TRACKBALL61
        extern bool trackball_motion_task(report_mouse_t *report);
        if (trackball_motion_task(&mouse_report)) return mouse_report;
#endif
        pointing_device_task_charybdis(&mouse_report);""")

keymap = vial / "keymap.c"
replace(keymap, "static auto_config_t user_config;", 'static auto_config_t user_config;\n\n#include "layers.inc"')
replace(keymap, "bool    is_oled_enabled : 1;  //新加的", """bool    is_oled_enabled : 1;  //新加的
        uint8_t target_layer_plus_one : 4;
        uint8_t precision_threshold : 3;
        bool    has_precision_threshold : 1;""")
replace(keymap, "    user_config.raw1 = eeconfig_read_user();", "    user_config.raw1 = eeconfig_read_user();\n    trackball_profiles_init();\n    trackball_oled_init();\n    trackball_motion_init();")
replace(keymap, "        master_data();", "        if (!trackball_oled_render()) master_data();")
keymap_text = keymap.read_text(encoding="utf-8")
start = keymap_text.index("report_mouse_t pointing_device_task_user(")
end = keymap_text.index("#endif // CHARYBDIS_AUTO_POINTER_LAYER_TRIGGER_ENABLE", start)
replace(keymap, keymap_text[start:end], """bool pre_process_record_user(uint16_t keycode, keyrecord_t *record) {
    // Inspect the auto layer directly because the resolved keycode already falls through.
    if (auto_active && record->event.pressed && IS_KEYEVENT(record->event) &&
        keymap_key_to_keycode(auto_layer(), record->event.key) == KC_TRNS)
        auto_active = false;
    return true;
}

report_mouse_t pointing_device_task_user(report_mouse_t mouse_report) {
    bool precision = charybdis_get_pointer_sniping_enabled() && !charybdis_get_pointer_dragscroll_enabled();
    uint8_t threshold = precision ? auto_precision_threshold() : CHARYBDIS_AUTO_POINTER_LAYER_TRIGGER_THRESHOLD;
    if (user_config.is_auto_enabled && motion_profile(manual_layer())->binding.mode == HUB_MOTION_POINTER &&
        (abs(mouse_report.x) > threshold || abs(mouse_report.y) > threshold)) {
        auto_active = true;
        auto_pointer_layer_timer = timer_read();
    }
    return mouse_report;
}

void matrix_scan_user(void) {
    if (desktop_layer && timer_elapsed32(desktop_renewed) >= 1800) desktop_select(0);
    uint16_t timeout = CHARYBDIS_AUTO_POINTER_LAYER_TRIGGER_TIMEOUT_MS;
    if (auto_active && timer_elapsed(auto_pointer_layer_timer) >= (timeout ? timeout : 1000))
        auto_active = false;
}
""")
replace(keymap, "layer_state_t layer_state_set_user(layer_state_t state) {", """layer_state_t default_layer_state_set_user(layer_state_t state) {
    trackball_hud_layer_changed(layer_state | state);
    motion_layer_changed(layer_state | state);
    return state;
}

layer_state_t layer_state_set_user(layer_state_t state) {
    trackball_hud_layer_changed(state | default_layer_state);
    motion_layer_changed(state | default_layer_state);""")
replace(keymap, "                user_config.is_auto_enabled ^=  1;",
        "                user_config.is_auto_enabled ^=  1;\n                if (!user_config.is_auto_enabled) auto_active = false;")
replace(keymap, 'oled_write("Mouse", false);', 'oled_write("  9  ", false);')

quantum = args.vial_qmk / "quantum"
replace(quantum / "via.c", '#include "vial.h"\n#endif', '''#include "vial.h"
#ifdef DEVICE_HUB_TRACKBALL61
// Keep the Vial EEPROM layout valid across builds of this firmware.
#undef BUILD_ID
#define BUILD_ID 0x614844u
#endif
#endif''')
replace(quantum / "action_layer.c", "    /* check top layer first */", """#ifdef DEVICE_HUB_TRACKBALL61
    extern int8_t trackball_auto_priority_layer(void);
    extern layer_state_t trackball_desktop_layers(layer_state_t state);
    layers = trackball_desktop_layers(layers);
    int8_t automatic = trackball_auto_priority_layer();
    if (automatic >= 0 && action_for_key(automatic, key).code != ACTION_TRANSPARENT) return automatic;
#endif
    /* check top layer first */""")

replace(quantum / "vialrgb.c", "static uint16_t vialrgb_id_to_qmk_id(uint16_t id) {", """#ifdef DEVICE_HUB_TRACKBALL61
uint16_t vialrgb_id_to_qmk_id(uint16_t id);
#else
static
#endif
uint16_t vialrgb_id_to_qmk_id(uint16_t id) {""")

rgb = quantum / "rgb_matrix/rgb_matrix.c"
replace(rgb, "void rgb_matrix_task(void) {\n    rgb_task_timers();", """void rgb_matrix_task(void) {
    rgb_task_timers();
#ifdef DEVICE_HUB_TRACKBALL61
    extern void trackball_rgb_config(rgb_config_t *config);
    rgb_config_t shared = rgb_matrix_config;
    // The SYNCING step flushes the native RGB settings to EEPROM.
    if (rgb_task_state != SYNCING) trackball_rgb_config(&rgb_matrix_config);
#endif""")
replace(rgb, "    }\n}\n\n__attribute__((weak)) bool rgb_matrix_indicators_modules", """    }
#ifdef DEVICE_HUB_TRACKBALL61
    rgb_matrix_config = shared;
#endif
}

__attribute__((weak)) bool rgb_matrix_indicators_modules""")

split = quantum / "split_common/transactions.c"
replace(split, "    memcpy(&rgb_matrix_sync.rgb_matrix, &rgb_matrix_config, sizeof(rgb_config_t));", """    memcpy(&rgb_matrix_sync.rgb_matrix, &rgb_matrix_config, sizeof(rgb_config_t));
#ifdef DEVICE_HUB_TRACKBALL61
    extern void trackball_rgb_config(rgb_config_t *config);
    trackball_rgb_config(&rgb_matrix_sync.rgb_matrix);
#endif""")
replace(split, "    bool okay = send_if_condition(PUT_LAYER_STATE, &last_layer_state_update, (layer_state != split_shmem->layers.layer_state), &layer_state, sizeof(layer_state));", """    layer_state_t display_state = layer_state;
#ifdef DEVICE_HUB_TRACKBALL61
    extern layer_state_t trackball_display_layer_state(layer_state_t normal);
    display_state = trackball_display_layer_state(display_state | default_layer_state);
#endif
    bool okay = send_if_condition(PUT_LAYER_STATE, &last_layer_state_update, (display_state != split_shmem->layers.layer_state), &display_state, sizeof(display_state));""")
