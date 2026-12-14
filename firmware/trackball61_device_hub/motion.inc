/* SPDX-License-Identifier: GPL-2.0-or-later */

#define HUB_MOTION_FLASH_START (HUB_OLED_FLASH_START - 2 * FLASH_SECTOR_SIZE)
#define HUB_MOTION_LEGACY_MAGIC 0x314d4844u
#define HUB_MOTION_MAGIC 0x324d4844u
#define HUB_MOTION_DEFAULT_DISTANCE 24
#define HUB_MOTION_MIN_DISTANCE 4
#define HUB_MOTION_MAX_DISTANCE 120
#define HUB_MOTION_IDLE_MS 70
#define HUB_MOTION_REPEAT_MS 40
#define HUB_MOTION_DIRECTION_COUNT 4

enum { HUB_MOTION_POINTER, HUB_MOTION_BLOCK_AUTO, HUB_MOTION_DIRECTION };
enum { HUB_MOTION_RIGHT = 0, HUB_MOTION_DOWN = 2, HUB_MOTION_LEFT = 4, HUB_MOTION_UP = 6 };

typedef struct {
    uint8_t mode;
    uint8_t keys[8]; // Retain the original wire offsets, including the old diagonal slots.
} hub_motion_binding_t;

typedef struct {
    uint32_t magic;
    uint32_t sequence;
    hub_motion_binding_t layer[DYNAMIC_KEYMAP_LAYER_COUNT];
    uint32_t checksum;
} hub_motion_legacy_record_t;

typedef struct {
    hub_motion_binding_t binding;
    uint8_t distance;
    uint8_t repeat;
} hub_motion_profile_t;

typedef struct {
    uint32_t magic;
    uint32_t sequence;
    hub_motion_profile_t layer[DYNAMIC_KEYMAP_LAYER_COUNT];
    uint32_t checksum;
} hub_motion_record_t;

STATIC_ASSERT(HUB_OLED_FLASH_START >= 2 * FLASH_SECTOR_SIZE, "Motion slots must fit before OLED storage");
STATIC_ASSERT(sizeof(hub_motion_record_t) <= FLASH_PAGE_SIZE, "Motion settings must fit in a flash page");

static hub_motion_record_t motion_profiles;
static int8_t motion_slot = -1;
static const hub_motion_profile_t default_motion_profile = {.distance = HUB_MOTION_DEFAULT_DISTANCE};
static struct {
    int32_t x, y;
    uint32_t last_movement;
    uint32_t last_trigger;
    bool triggered;
} motion_stroke;

static uint8_t manual_layer(void) {
    return get_highest_layer(trackball_desktop_layers(layer_state | default_layer_state));
}

static const hub_motion_profile_t *motion_profile(uint8_t layer) {
    return layer < DYNAMIC_KEYMAP_LAYER_COUNT ? &motion_profiles.layer[layer] : &default_motion_profile;
}

static void reset_motion_stroke(void) {
    memset(&motion_stroke, 0, sizeof(motion_stroke));
}

static void motion_layer_changed(layer_state_t state) {
    uint8_t layer = get_highest_layer(trackball_desktop_layers(state));
    if (layer != manual_layer()) reset_motion_stroke();
    if (motion_profile(layer)->binding.mode != HUB_MOTION_POINTER) auto_active = false;
}

static bool valid_motion_profile(const hub_motion_profile_t *profile) {
    if (profile->binding.mode > HUB_MOTION_DIRECTION || profile->repeat > 1 ||
        profile->distance < HUB_MOTION_MIN_DISTANCE || profile->distance > HUB_MOTION_MAX_DISTANCE) return false;
    for (uint8_t i = 0; i < sizeof(profile->binding.keys); ++i) {
        uint8_t key = profile->binding.keys[i];
        if (key != KC_NO && !IS_BASIC_KEYCODE(key) && !IS_CONSUMER_KEYCODE(key)) return false;
    }
    return true;
}

static bool motion_storage_available(void) {
    return (uintptr_t)&__flash_binary_end <= XIP_BASE + HUB_MOTION_FLASH_START;
}

static uint32_t motion_checksum(const hub_motion_record_t *record) {
    return oled_hash((const uint8_t *)record, offsetof(hub_motion_record_t, checksum));
}

static void trackball_motion_init(void) {
    for (uint8_t layer = 0; layer < DYNAMIC_KEYMAP_LAYER_COUNT; ++layer) motion_profiles.layer[layer] = default_motion_profile;
    if (!motion_storage_available()) return;
    for (int8_t slot = 0; slot < 2; ++slot) {
        uint32_t offset = HUB_MOTION_FLASH_START + slot * FLASH_SECTOR_SIZE;
        const hub_motion_record_t *record = (const hub_motion_record_t *)(XIP_BASE + offset);
        if (motion_slot >= 0 && (int32_t)(record->sequence - motion_profiles.sequence) <= 0) continue;
        if (record->magic == HUB_MOTION_LEGACY_MAGIC) {
            const hub_motion_legacy_record_t *legacy = (const hub_motion_legacy_record_t *)record;
            if (legacy->checksum != oled_hash((const uint8_t *)legacy, offsetof(hub_motion_legacy_record_t, checksum))) continue;
            motion_profiles.sequence = legacy->sequence;
            for (uint8_t layer = 0; layer < DYNAMIC_KEYMAP_LAYER_COUNT; ++layer) {
                motion_profiles.layer[layer] = default_motion_profile;
                motion_profiles.layer[layer].binding = legacy->layer[layer];
            }
        } else {
            if (record->magic != HUB_MOTION_MAGIC || record->checksum != motion_checksum(record)) continue;
            memcpy(&motion_profiles, record, sizeof(motion_profiles));
        }
        motion_slot = slot;
    }
    for (uint8_t layer = 0; layer < DYNAMIC_KEYMAP_LAYER_COUNT; ++layer) {
        if (!valid_motion_profile(&motion_profiles.layer[layer]))
            motion_profiles.layer[layer] = default_motion_profile;
    }
}

static uint8_t save_motion_profile(uint8_t layer, const uint8_t *payload, size_t size) {
    const hub_motion_profile_t *current = motion_profile(layer);
    hub_motion_profile_t desired = *current;
    memcpy(&desired, payload + size, size);
    if (!valid_motion_profile(&desired)) return 1;
    if (memcmp(&desired, current, size) == 0) return 0;
    if (memcmp(payload, current, size) != 0) return 2;

    hub_motion_record_t next;
    memcpy(&next, &motion_profiles, sizeof(next));
    next.magic = HUB_MOTION_MAGIC;
    next.sequence++;
    next.layer[layer] = desired;
    next.checksum = motion_checksum(&next);
    int8_t slot = motion_slot == 0 ? 1 : 0;
    uint32_t offset = HUB_MOTION_FLASH_START + slot * FLASH_SECTOR_SIZE;
    if (!program_profile_page(offset, &next, sizeof(next))) return 3;
    memcpy(&motion_profiles, &next, sizeof(motion_profiles));
    motion_slot = slot;
    if (layer == manual_layer()) {
        reset_motion_stroke();
        if (desired.binding.mode != HUB_MOTION_POINTER) auto_active = false;
    }
    return 0;
}

static uint8_t motion_direction(int32_t x, int32_t y) {
    if (abs(x) >= abs(y)) return x > 0 ? HUB_MOTION_RIGHT : HUB_MOTION_LEFT;
    return y > 0 ? HUB_MOTION_DOWN : HUB_MOTION_UP;
}

// The keyboard hook calls this before converting motion into scroll events.
bool trackball_motion_task(report_mouse_t *report) {
    const hub_motion_profile_t *profile = motion_profile(manual_layer());
    if (profile->binding.mode != HUB_MOTION_DIRECTION) return false;
    int32_t x = report->x, y = report->y;
    report->x = 0;
    report->y = 0;
    if (x == 0 && y == 0) return true;

    uint32_t now = timer_read32();
    if (now - motion_stroke.last_movement >= HUB_MOTION_IDLE_MS) reset_motion_stroke();
    motion_stroke.last_movement = now;
    if (motion_stroke.triggered && !profile->repeat) return true;

    x = (motion_stroke.x += x);
    y = (motion_stroke.y += y);
    int32_t distance = profile->distance;
    if (abs(x) < distance && abs(y) < distance && x * x + y * y < distance * distance) return true;
    if (motion_stroke.triggered && now - motion_stroke.last_trigger < HUB_MOTION_REPEAT_MS) return true;

    motion_stroke.x = motion_stroke.y = 0;
    motion_stroke.triggered = true;
    motion_stroke.last_trigger = now;
    uint8_t key = profile->binding.keys[motion_direction(x, y)];
    if (key != KC_NO && !is_key_pressed(key)) tap_code(key);
    return true;
}
