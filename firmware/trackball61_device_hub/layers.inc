/* SPDX-License-Identifier: GPL-2.0-or-later */

#include <stddef.h>
#include <string.h>
#include "hardware/regs/addressmap.h"
#include "hardware/sync.h"
#include "wear_leveling_rp2040_flash_config.h"

#define HUB_REPORT_SIZE 32
#define HUB_LAYER_COMMAND 0xd8
#define HUB_LAYER_SIGNATURE 0xa6
#define HUB_RGB_INHERIT UINT16_MAX
#define HUB_RGB_MAGIC 0x314c4844u
// Two alternating pages in separate sectors, adjacent to the stock QMK EEPROM.
#define HUB_FLASH_START (WEAR_LEVELING_RP2040_FLASH_BASE - 2 * FLASH_SECTOR_SIZE)

typedef struct {
    uint8_t bytes[6]; // VialRGB effect (little-endian), speed, hue, saturation, brightness.
} hub_rgb_profile_t;

typedef struct {
    uint32_t magic;
    uint32_t sequence;
    hub_rgb_profile_t layer[DYNAMIC_KEYMAP_LAYER_COUNT];
    uint32_t checksum;
} hub_rgb_record_t;

static const hub_rgb_profile_t shared_profile = {{0xff, 0xff, 0, 0, 0, 0}};
static hub_rgb_record_t profiles;
static int8_t profile_slot = -1;
static bool auto_active;
static layer_state_t desktop_layer;
static uint32_t desktop_renewed;

// A leased overlay never changes the state owned by physical MO/TG keys.
layer_state_t trackball_desktop_layers(layer_state_t state) {
    return state | desktop_layer;
}
static uint8_t hud_layer, hud_previous_layer;
static uint16_t hud_layer_revision;
extern const uint8_t __flash_binary_end;
uint16_t vialrgb_id_to_qmk_id(uint16_t id);
void trackball_hud_dpi(uint16_t dpi[3]);
uint8_t trackball_save_dpi(const uint16_t dpi[3]);

static uint8_t auto_layer(void) {
    uint8_t stored = user_config.target_layer_plus_one;
    return stored > 0 && stored <= DYNAMIC_KEYMAP_LAYER_COUNT ? stored - 1 : LAYER_MOUSE;
}

STATIC_ASSERT(sizeof(auto_config_t) == sizeof(uint32_t), "Auto-layer settings must fit in existing EEPROM");

static uint8_t auto_precision_threshold(void) {
    return user_config.has_precision_threshold ? user_config.precision_threshold : user_config.threshold_value;
}

int8_t trackball_auto_priority_layer(void) {
    return auto_active ? auto_layer() : -1;
}

// The secondary uses the synced state to display the effective layer on its OLED.
layer_state_t trackball_display_layer_state(layer_state_t normal) {
    return auto_active ? ((layer_state_t)1 << auto_layer()) : trackball_desktop_layers(normal);
}

static void trackball_hud_layer_changed(layer_state_t state) {
    uint8_t layer = get_highest_layer(trackball_desktop_layers(state));
    if (layer == hud_layer) return;
    hud_previous_layer = hud_layer;
    hud_layer = layer;
    ++hud_layer_revision;
}

static uint16_t effect_id(hub_rgb_profile_t profile) {
    return profile.bytes[0] | (profile.bytes[1] << 8);
}

static bool valid_profile(hub_rgb_profile_t profile) {
    uint16_t effect = effect_id(profile);
    if (effect == HUB_RGB_INHERIT) return memcmp(&profile, &shared_profile, sizeof(profile)) == 0;
    return effect != 1 && (effect == 0 || vialrgb_id_to_qmk_id(effect) != 0) &&
           profile.bytes[5] <= RGB_MATRIX_MAXIMUM_BRIGHTNESS;
}

static uint32_t profile_checksum(const hub_rgb_record_t *record) {
    const uint8_t *bytes = (const uint8_t *)record;
    uint32_t hash = 2166136261u;
    for (size_t i = 0; i < offsetof(hub_rgb_record_t, checksum); ++i) hash = (hash ^ bytes[i]) * 16777619u;
    return hash;
}

static bool profile_storage_available(void) {
    return (uintptr_t)&__flash_binary_end <= XIP_BASE + HUB_FLASH_START;
}

static const hub_rgb_record_t *profile_flash(int8_t slot) {
    return (const hub_rgb_record_t *)(XIP_BASE + HUB_FLASH_START + slot * FLASH_SECTOR_SIZE);
}

static void trackball_profiles_init(void) {
    for (uint8_t layer = 0; layer < DYNAMIC_KEYMAP_LAYER_COUNT; ++layer) profiles.layer[layer] = shared_profile;
    if (!profile_storage_available()) return;
    for (int8_t slot = 0; slot < 2; ++slot) {
        const hub_rgb_record_t *record = profile_flash(slot);
        if (record->magic != HUB_RGB_MAGIC || record->checksum != profile_checksum(record)) continue;
        if (profile_slot >= 0 && (int32_t)(record->sequence - profiles.sequence) <= 0) continue;
        profiles = *record;
        profile_slot = slot;
    }
    for (uint8_t layer = 0; layer < DYNAMIC_KEYMAP_LAYER_COUNT; ++layer) {
        if (!valid_profile(profiles.layer[layer])) profiles.layer[layer] = shared_profile;
    }
}

static bool program_profile_page(uint32_t offset, const void *record, size_t size) {
    uint8_t page[FLASH_PAGE_SIZE];
    memset(page, 0xff, sizeof(page));
    memcpy(page, record, size);
    uint32_t interrupts = save_and_disable_interrupts();
    flash_range_erase(offset, FLASH_SECTOR_SIZE);
    flash_range_program(offset, page, sizeof(page));
    restore_interrupts(interrupts);
    return memcmp((const void *)(XIP_BASE + offset), record, size) == 0;
}

static bool save_profile(uint8_t layer, hub_rgb_profile_t profile) {
    STATIC_ASSERT(sizeof(hub_rgb_record_t) <= FLASH_PAGE_SIZE, "Layers must fit into a flash page");
    STATIC_ASSERT(WEAR_LEVELING_RP2040_FLASH_BASE >= 2 * FLASH_SECTOR_SIZE, "Layer storage requires two flash sectors");
    if (!profile_storage_available()) return false;
    hub_rgb_record_t next = profiles;
    next.magic = HUB_RGB_MAGIC;
    next.sequence++;
    next.layer[layer] = profile;
    next.checksum = profile_checksum(&next);
    int8_t slot = profile_slot == 0 ? 1 : 0;
    uint32_t offset = HUB_FLASH_START + slot * FLASH_SECTOR_SIZE;
    if (!program_profile_page(offset, &next, sizeof(next))) return false;
    profiles = next;
    profile_slot = slot;
    return true;
}

static void write_le16(uint8_t *bytes, uint16_t value) {
    bytes[0] = (uint8_t)value;
    bytes[1] = (uint8_t)(value >> 8);
}

static uint16_t read_le16(const uint8_t *bytes) {
    return (uint16_t)bytes[0] | ((uint16_t)bytes[1] << 8);
}

#define HUB_POINTER_SETTINGS_SIZE 9

#include "oled_animation.inc"
#include "motion.inc"

static void desktop_select(uint8_t layer) {
    desktop_renewed = timer_read32();
    layer_state_t next = layer ? (layer_state_t)1 << layer : 0;
    if (desktop_layer == next) return;
    desktop_layer = next;
    auto_active = false;
    reset_motion_stroke();
    trackball_hud_layer_changed(layer_state | default_layer_state);
}

static void read_pointer_settings(uint8_t *bytes) {
    uint16_t dpi[3];
    trackball_hud_dpi(dpi);
    for (uint8_t i = 0; i < 3; ++i) write_le16(bytes + 2 * i, dpi[i]);
    write_le16(bytes + 6, user_config.auto_time);
    bytes[8] = user_config.is_oled_enabled;
}

static uint8_t save_pointer_settings(const uint8_t *before, const uint8_t *next) {
    uint8_t current[HUB_POINTER_SETTINGS_SIZE];
    read_pointer_settings(current);
    if (memcmp(next, current, sizeof(current)) == 0) return 0;
    if (memcmp(before, current, sizeof(current)) != 0) return 2;

    uint16_t delay = read_le16(next + 6);
    if ((delay > 3000 && delay != user_config.auto_time) || next[8] > 1) return 1;
    auto_config_t previous = user_config, updated = user_config;
    updated.auto_time = delay;
    updated.is_oled_enabled = next[8];
    if (updated.raw1 != previous.raw1) {
        eeconfig_update_user(updated.raw1);
        if (eeconfig_read_user() != updated.raw1) return 3;
    }

    uint16_t dpi[] = {read_le16(next), read_le16(next + 2), read_le16(next + 4)};
    uint8_t status = trackball_save_dpi(dpi);
    if (status != 0) {
        if (updated.raw1 != previous.raw1) {
            eeconfig_update_user(previous.raw1);
            if (eeconfig_read_user() != previous.raw1) return 3;
        }
        return status;
    }
    user_config = updated;
#ifdef OLED_ENABLE
    if (previous.is_oled_enabled != updated.is_oled_enabled && is_keyboard_master()) oled_clear();
#endif
    return 0;
}

void trackball_rgb_config(rgb_config_t *config) {
    if (!is_keyboard_master()) return;
    uint8_t layer = auto_active ? auto_layer() : manual_layer();
    if (layer >= DYNAMIC_KEYMAP_LAYER_COUNT) return;
    hub_rgb_profile_t profile = profiles.layer[layer];
    uint16_t effect = effect_id(profile);
    if (effect == HUB_RGB_INHERIT) return;
    config->enable = effect != 0;
    if (effect == 0) return;
    config->mode = vialrgb_id_to_qmk_id(effect);
    config->speed = profile.bytes[2];
    config->hsv = (hsv_t){profile.bytes[3], profile.bytes[4], profile.bytes[5]};
}

// D8 'D' 'H' version operation layer. Response echoes the header, adds signature,
// status (0 OK, 1 invalid, 2 conflict, 3 storage failure) and the saved value.
void raw_hid_receive_kb(uint8_t *data, uint8_t length) {
    if (length != HUB_REPORT_SIZE || data[0] != HUB_LAYER_COMMAND || data[1] != 'D' || data[2] != 'H' || data[3] != 1) {
        data[0] = 0xff;
        return;
    }
    uint8_t operation = data[4];
    uint8_t layer = data[5];
    uint8_t *payload = data + 6;
    uint8_t response[20] = {0};
    uint8_t status = 0;
    switch (operation) {
        case 0: // Capabilities
            response[4] = 1; // Temporary desktop layer.
            response[0] = DYNAMIC_KEYMAP_LAYER_COUNT;
            response[1] = motion_storage_available();
            if (response[1]) {
                response[2] = HUB_MOTION_DIRECTION_COUNT;
                response[3] = 1; // Per-layer motion distance and repeat.
            }
            break;
        case 2: // Compare and save enable and destination (legacy client).
        case 6: { // Compare and save enable, destination and both thresholds.
            uint8_t current[] = {user_config.is_auto_enabled, auto_layer(), user_config.threshold_value, auto_precision_threshold()};
            uint8_t size = operation == 6 ? sizeof(current) : 2;
            uint8_t *next = payload + size;
            bool matches_current = memcmp(payload, current, size) == 0;
            bool already_saved = memcmp(next, current, size) == 0;
            if (next[0] > 1 || next[1] >= DYNAMIC_KEYMAP_LAYER_COUNT ||
                (operation == 6 && (next[2] > 7 || next[3] > 7))) status = 1;
            else if (!matches_current && !already_saved) status = 2;
            else if (!already_saved) {
                auto_config_t previous = user_config;
                user_config.is_auto_enabled = next[0];
                user_config.target_layer_plus_one = next[1] + 1;
                if (operation == 6) {
                    user_config.threshold_value = next[2];
                    user_config.precision_threshold = next[3];
                    user_config.has_precision_threshold = true;
                }
                eeconfig_update_user(user_config.raw1);
                if (eeconfig_read_user() != user_config.raw1) {
                    user_config = previous;
                    status = 3;
                } else if (current[0] != next[0] || current[1] != next[1]) auto_active = false;
            }
        }
        // Fall through to the readback.
        case 1:
            response[0] = user_config.is_auto_enabled;
            response[1] = auto_layer();
            response[2] = user_config.threshold_value;
            response[3] = auto_precision_threshold();
            response[4] = 1; // Separate normal and precision thresholds supported.
            break;
        case 3: // Read a layer profile.
        case 4: { // Compare and save a layer profile.
            if (layer >= DYNAMIC_KEYMAP_LAYER_COUNT) {
                status = 1;
                break;
            }
            hub_rgb_profile_t current = profiles.layer[layer];
            if (operation == 4) {
                hub_rgb_profile_t before, after;
                memcpy(&before, payload, sizeof(before));
                memcpy(&after, payload + sizeof(before), sizeof(after));
                if (!valid_profile(after)) status = 1;
                else if (memcmp(&after, &current, sizeof(after)) != 0) {
                    if (memcmp(&before, &current, sizeof(before)) != 0) status = 2;
                    else if (!save_profile(layer, after)) status = 3;
                }
            }
            memcpy(response, &profiles.layer[layer], sizeof(hub_rgb_profile_t));
            break;
        }
        case 5: { // Read current settings for the desktop notification.
            uint16_t dpi[3];
            trackball_hud_dpi(dpi);
            for (uint8_t i = 0; i < 3; ++i) {
                response[2 * i] = (uint8_t)dpi[i];
                response[2 * i + 1] = (uint8_t)(dpi[i] >> 8);
            }
            response[6] = user_config.is_auto_enabled;
            response[7] = auto_layer();
            response[8] = (uint8_t)user_config.auto_time;
            response[9] = (uint8_t)(user_config.auto_time >> 8);
            response[10] = user_config.threshold_value;
            response[11] = auto_precision_threshold();
            response[12] = 1;
            response[13] = 1; // Pointer settings can be saved; byte 14 is the OLED page.
            response[14] = user_config.is_oled_enabled;
            response[15] = 1; // Manual layer status version.
            response[16] = hud_layer;
            response[17] = hud_previous_layer;
            write_le16(response + 18, hud_layer_revision);
            break;
        }
        case 7:
            status = save_pointer_settings(payload, payload + HUB_POINTER_SETTINGS_SIZE);
            read_pointer_settings(response);
            break;
        case 8 ... 12:
            status = oled_upload_command(operation, payload);
            if (status == 0 && operation != 10) oled_status(response);
            break;
        case 13: // Read layer motion bindings (legacy).
        case 14: // Compare and save layer motion bindings (legacy).
        case 15: // Read layer motion settings, including distance and repeat.
        case 16: // Compare and save all layer motion settings.
            if (layer >= DYNAMIC_KEYMAP_LAYER_COUNT || !motion_storage_available()) status = 1;
            else {
                size_t size = operation <= 14 ? sizeof(hub_motion_binding_t) : sizeof(hub_motion_profile_t);
                if (operation == 14 || operation == 16) status = save_motion_profile(layer, payload, size);
                memcpy(response, motion_profile(layer), size);
            }
            break;
        case 17:
            if (layer >= DYNAMIC_KEYMAP_LAYER_COUNT) status = 1;
            else {
                desktop_select(layer);
                response[0] = layer;
                response[1] = 1;
            }
            break;
        default:
            status = 1;
            break;
    }
    memset(payload, 0, length - 6);
    payload[0] = HUB_LAYER_SIGNATURE;
    payload[1] = status;
    memcpy(payload + 2, response, sizeof(response));
}
