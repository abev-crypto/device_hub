/* SPDX-License-Identifier: GPL-2.0-or-later */

#define HUB_OLED_MAX_FRAMES 48
#define HUB_OLED_FRAME_SIZE (2 + OLED_MATRIX_SIZE)
#define HUB_OLED_SLOT_SIZE (7 * FLASH_SECTOR_SIZE)
#define HUB_OLED_FLASH_START (HUB_FLASH_START - 2 * HUB_OLED_SLOT_SIZE)
#define HUB_OLED_MAGIC 0x314f4844u
#define HUB_OLED_CHUNK 24

typedef struct {
    uint32_t magic;
    uint32_t sequence;
    uint32_t checksum;
    uint8_t frame_count;
    uint8_t enabled;
    uint8_t data[HUB_OLED_MAX_FRAMES * HUB_OLED_FRAME_SIZE];
} hub_oled_record_t;

static union {
    hub_oled_record_t record;
    uint8_t bytes[HUB_OLED_SLOT_SIZE];
} oled_stage;
static int8_t oled_slot = -1;
static uint16_t oled_received;
static uint32_t oled_expected_hash;
static bool oled_upload;
static uint8_t oled_frame;
static uint32_t oled_next_frame;
static bool oled_restart = true;

STATIC_ASSERT(OLED_DISPLAY_WIDTH == 128 && OLED_DISPLAY_HEIGHT == 32, "OLED upload expects a 128x32 primary OLED");
STATIC_ASSERT(HUB_FLASH_START >= 2 * HUB_OLED_SLOT_SIZE, "OLED slots must fit before the LED profiles");
STATIC_ASSERT(sizeof(hub_oled_record_t) <= HUB_OLED_SLOT_SIZE, "OLED animation must fit in a flash slot");

static uint32_t oled_hash(const uint8_t *bytes, uint16_t size) {
    uint32_t hash = 2166136261u;
    for (uint16_t i = 0; i < size; ++i) hash = (hash ^ bytes[i]) * 16777619u;
    return hash;
}

static uint32_t oled_load_u32(const uint8_t *bytes) {
    return (uint32_t)bytes[0] | ((uint32_t)bytes[1] << 8) | ((uint32_t)bytes[2] << 16) | ((uint32_t)bytes[3] << 24);
}

static bool oled_storage_available(void) {
    return (uintptr_t)&__flash_binary_end <= XIP_BASE + HUB_OLED_FLASH_START;
}

static const hub_oled_record_t *oled_record(int8_t slot) {
    return (const hub_oled_record_t *)(XIP_BASE + HUB_OLED_FLASH_START + slot * HUB_OLED_SLOT_SIZE);
}

static uint32_t oled_checksum(const hub_oled_record_t *record) {
    const uint8_t *bytes = (const uint8_t *)record;
    return oled_hash(bytes + offsetof(hub_oled_record_t, frame_count), 2 + record->frame_count * HUB_OLED_FRAME_SIZE);
}

static void trackball_oled_init(void) {
    if (!oled_storage_available()) return;
    for (int8_t slot = 0; slot < 2; ++slot) {
        const hub_oled_record_t *record = oled_record(slot);
        if (record->magic != HUB_OLED_MAGIC || record->frame_count == 0 || record->frame_count > HUB_OLED_MAX_FRAMES ||
            record->enabled > 1 || record->checksum != oled_checksum(record)) continue;
        if (oled_slot < 0 || (int32_t)(record->sequence - oled_record(oled_slot)->sequence) > 0) oled_slot = slot;
    }
}

static bool trackball_oled_render(void) {
    if (oled_slot < 0 || !oled_record(oled_slot)->enabled) return false;
    if (user_config.is_oled_enabled) {
        oled_restart = true;
        return false;
    }
    const hub_oled_record_t *record = oled_record(oled_slot);
    if (oled_restart || timer_expired32(timer_read32(), oled_next_frame)) {
        if (oled_restart) oled_frame = 0;
        const uint8_t *frame = record->data + oled_frame * HUB_OLED_FRAME_SIZE;
        oled_set_cursor(0, 0);
        oled_write_raw((const char *)(frame + 2), OLED_MATRIX_SIZE);
        oled_next_frame = timer_read32() + read_le16(frame);
        oled_frame = (oled_frame + 1) % record->frame_count;
        oled_restart = false;
    }
    return true;
}

static bool oled_store(void) {
    if (!oled_storage_available()) return false;
    hub_oled_record_t *stage = &oled_stage.record;
    stage->magic = HUB_OLED_MAGIC;
    stage->sequence = oled_slot < 0 ? 1 : oled_record(oled_slot)->sequence + 1;
    stage->checksum = oled_checksum(stage);
    uint16_t size = offsetof(hub_oled_record_t, data) + stage->frame_count * HUB_OLED_FRAME_SIZE;
    uint16_t programmed = (size + FLASH_PAGE_SIZE - 1) / FLASH_PAGE_SIZE * FLASH_PAGE_SIZE;
    uint16_t erased = (size + FLASH_SECTOR_SIZE - 1) / FLASH_SECTOR_SIZE * FLASH_SECTOR_SIZE;
    memset(oled_stage.bytes + size, 0xff, programmed - size);
    int8_t slot = oled_slot == 0 ? 1 : 0;
    uint32_t offset = HUB_OLED_FLASH_START + slot * HUB_OLED_SLOT_SIZE;
    uint32_t interrupts = save_and_disable_interrupts();
    flash_range_erase(offset, erased);
    flash_range_program(offset, oled_stage.bytes, programmed);
    restore_interrupts(interrupts);
    if (memcmp(oled_record(slot), stage, size) != 0) return false;
    oled_slot = slot;
    oled_restart = true;
    if (is_keyboard_master()) oled_clear();
    return true;
}

static uint8_t oled_show_animation(void) {
    if (!user_config.is_oled_enabled) return 0;
    auto_config_t updated = user_config;
    updated.is_oled_enabled = false;
    eeconfig_update_user(updated.raw1);
    if (eeconfig_read_user() != updated.raw1) return 3;
    user_config = updated;
    oled_restart = true;
    return 0;
}

static uint8_t oled_upload_command(uint8_t operation, const uint8_t *payload) {
    hub_oled_record_t *stage = &oled_stage.record;
    const hub_oled_record_t *current = oled_slot < 0 ? NULL : oled_record(oled_slot);
    if (!is_keyboard_master() || !oled_storage_available()) return 1;
    switch (operation) {
        case 8:
            return 0;
        case 9:
            oled_upload = false;
            if (payload[0] == 0 || payload[0] > HUB_OLED_MAX_FRAMES) return 1;
            stage->frame_count = payload[0];
            stage->enabled = 1;
            oled_received = 0;
            oled_expected_hash = oled_load_u32(payload + 1);
            oled_upload = true;
            return 0;
        case 10: {
            if (!oled_upload) return 1;
            uint16_t offset = read_le16(payload), total = stage->frame_count * HUB_OLED_FRAME_SIZE;
            if (offset >= total || offset > oled_received) return 1;
            uint16_t remaining = total - offset;
            uint8_t count = remaining < HUB_OLED_CHUNK ? remaining : HUB_OLED_CHUNK;
            if (offset < oled_received)
                return offset + count <= oled_received && memcmp(stage->data + offset, payload + 2, count) == 0 ? 0 : 2;
            memcpy(stage->data + offset, payload + 2, count);
            oled_received += count;
            return 0;
        }
        case 11: {
            uint32_t expected = oled_load_u32(payload + 1);
            if (current && current->enabled && payload[0] == current->frame_count &&
                expected == oled_hash(current->data, current->frame_count * HUB_OLED_FRAME_SIZE))
                return oled_show_animation();
            if (!oled_upload || payload[0] != stage->frame_count || expected != oled_expected_hash ||
                oled_received != stage->frame_count * HUB_OLED_FRAME_SIZE || oled_hash(stage->data, oled_received) != expected) return 1;
            for (uint16_t offset = 0; offset < oled_received; offset += HUB_OLED_FRAME_SIZE) {
                uint16_t delay = read_le16(stage->data + offset);
                if (delay < 45 || delay > 10000) return 1;
            }
            if (!oled_store()) return 3;
            oled_upload = false;
            return oled_show_animation();
        }
        case 12:
            if (payload[0] > 1 || (!current && payload[0] != 0)) return 1;
            if (current && current->enabled != payload[0]) {
                oled_upload = false;
                stage->frame_count = current->frame_count;
                stage->enabled = payload[0];
                memcpy(stage->data, current->data, stage->frame_count * HUB_OLED_FRAME_SIZE);
                if (!oled_store()) return 3;
            }
            return payload[0] ? oled_show_animation() : 0;
        default:
            return 1;
    }
}

static void oled_status(uint8_t *response) {
    response[0] = 1;
    response[1] = OLED_DISPLAY_WIDTH;
    response[2] = OLED_DISPLAY_HEIGHT;
    response[3] = HUB_OLED_MAX_FRAMES;
    if (oled_slot < 0) return;
    const hub_oled_record_t *current = oled_record(oled_slot);
    response[4] = current->frame_count;
    response[5] = current->enabled;
    uint32_t hash = oled_hash(current->data, current->frame_count * HUB_OLED_FRAME_SIZE);
    for (uint8_t i = 0; i < 4; ++i) response[6 + i] = (uint8_t)(hash >> (i * 8));
}
