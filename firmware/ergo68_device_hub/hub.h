// SPDX-License-Identifier: GPL-2.0-or-later
#pragma once
#include "dynamic_keymap.h"
#include "transactions.h"
#include "raw_hid.h"
#include "lib/lib8tion/lib8tion.h"

typedef struct { uint8_t active, r, g, b; } hub_light_t;
static hub_light_t hub_light;
static layer_state_t hub_added_layer, hub_default_before;
static uint16_t hub_seen, hub_sent;
static bool hub_held, hub_sync;
static uint8_t hub_keys_down[7], hub_layer;

static void hub_receive_light(uint8_t size, const void *data, uint8_t out_size, void *out) {
    if (size == sizeof(hub_light)) {
        memcpy(&hub_light, data, size);
        hub_seen = timer_read();
    }
}

void keyboard_post_init_user(void) {
    transaction_register_rpc(HUB_LIGHT_SYNC, hub_receive_light);
}

static void hub_release(void) {
    if (hub_added_layer && (!hub_default_before || (default_layer_state & ~hub_added_layer)))
        default_layer_set(default_layer_state & ~hub_added_layer);
    hub_added_layer = 0;
    hub_held = false;
    hub_light.active = 0;
    hub_sync = true;
}

// Stock VIA and echoed requests cannot acknowledge this extension.
bool via_command_kb(uint8_t *p, uint8_t len) {
    if (len < 15 || p[0] != 0xD7 || p[1] != 'D' || p[2] != 'H' || p[3] != 1) return false;
    p[10] = 0xA5;
    p[11] = dynamic_keymap_get_layer_count();
    p[12] = hub_keys_down[0] != 0; // Original desktop clients only read the first signal.
    p[13] = 0xb2;
    p[14] = 0;
    for (uint8_t i = 0; i < 7; ++i)
        if (hub_keys_down[i]) p[14] |= 1 << i;
    if (p[4] == 1 && p[5] > 0 && p[5] < p[11] && p[5] < sizeof(layer_state_t) * 8) {
        if (hub_held && (hub_layer != p[5] || hub_light.active != p[6] ||
                hub_light.r != p[7] || hub_light.g != p[8] || hub_light.b != p[9])) hub_release();
        if (!hub_held) {
            hub_layer = p[5];
            layer_state_t bit = (layer_state_t)1 << p[5];
            hub_default_before = default_layer_state;
            hub_added_layer = bit & ~default_layer_state;
            default_layer_set(default_layer_state | bit);
            hub_light = (hub_light_t){p[6], p[7], p[8], p[9]};
            hub_sync = true;
        }
        hub_held = true;
        hub_seen = timer_read();
    } else if (p[4] == 2) {
        hub_release();
    } else if (p[4] != 0) {
        p[10] = 0;
    }
    raw_hid_send(p, len);
    return true;
}

void housekeeping_task_user(void) {
    if (is_keyboard_master()) {
        if (hub_held && timer_elapsed(hub_seen) > 1800) hub_release();
        if ((hub_sync && timer_elapsed(hub_sent) >= 20) ||
            (hub_light.active && timer_elapsed(hub_sent) > 450)) {
            hub_sent = timer_read();
            hub_sync = !transaction_rpc_send(HUB_LIGHT_SYNC, sizeof(hub_light), &hub_light);
        }
    } else if (hub_light.active && timer_elapsed(hub_seen) > 1800) {
        hub_light.active = 0;
    }
}
