// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#pragma once

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define XENGINE_ANDROID_PLAYER_ABI_VERSION 3u

typedef struct xengine_android_player xengine_android_player;

enum {
    XENGINE_ANDROID_TOUCH_BEGIN = 0,
    XENGINE_ANDROID_TOUCH_MOVE = 1,
    XENGINE_ANDROID_TOUCH_END = 2,
    XENGINE_ANDROID_TOUCH_CANCEL = 3,
};

typedef void (*xengine_android_log_fn)(
    int32_t severity,
    const char* message_utf8,
    void* context);

typedef uint64_t (*xengine_android_create_vulkan_surface_fn)(
    uint64_t vk_instance,
    void* native_window,
    void* context);

typedef int32_t (*xengine_android_read_asset_fn)(
    const char* asset_path_utf8,
    uint8_t** out_data,
    int64_t* out_length,
    void* context);

typedef void (*xengine_android_free_buffer_fn)(
    uint8_t* data,
    void* context);

typedef int32_t (*xengine_android_list_assets_fn)(
    const char* dir_path_utf8,
    uint8_t** out_utf8,
    int32_t* out_length,
    void* context);

typedef int32_t (*xengine_android_read_shader_package_fn)(
    uint8_t** out_data,
    int64_t* out_length,
    void* context);

typedef int32_t (*xengine_android_open_asset_fd_fn)(
    const char* asset_path_utf8,
    int32_t* out_fd,
    int64_t* out_offset,
    int64_t* out_length,
    void* context);

typedef int32_t (*xengine_android_open_shader_package_fd_fn)(
    int32_t* out_fd,
    int64_t* out_offset,
    int64_t* out_length,
    void* context);

typedef int32_t (*xengine_android_set_keep_screen_on_fn)(
    int32_t enabled,
    void* context);

typedef int32_t (*xengine_android_set_preferred_orientation_fn)(
    int32_t packed_orientation,
    void* context);

typedef int32_t (*xengine_android_set_soft_keyboard_fn)(
    int32_t visible,
    int32_t android_input_type,
    void* context);

typedef int32_t (*xengine_android_set_target_frame_rate_fn)(
    int32_t target_fps,
    void* context);

typedef struct xengine_android_player_create_args {
    uint32_t abi_version;
    const char* files_dir_utf8;
    const char* cache_dir_utf8;
    const char* no_backup_dir_utf8;
    void* context;
    xengine_android_log_fn log;
    xengine_android_create_vulkan_surface_fn create_vulkan_surface;
    xengine_android_read_asset_fn read_asset;
    xengine_android_free_buffer_fn free_asset_buffer;
    xengine_android_list_assets_fn list_assets;
    xengine_android_read_shader_package_fn read_shader_package;
    xengine_android_set_keep_screen_on_fn set_keep_screen_on;
    xengine_android_set_preferred_orientation_fn set_preferred_orientation;
    xengine_android_set_soft_keyboard_fn set_soft_keyboard;
    xengine_android_set_target_frame_rate_fn set_target_frame_rate;
    xengine_android_open_asset_fd_fn open_asset_fd;
    xengine_android_open_shader_package_fd_fn open_shader_package_fd;
} xengine_android_player_create_args;

uint32_t xengine_android_player_abi_version(void);
xengine_android_player* xengine_android_player_create(const xengine_android_player_create_args* args);
int32_t xengine_android_player_attach_surface(xengine_android_player* player, void* native_window, int32_t width, int32_t height);
void xengine_android_player_resize_surface(xengine_android_player* player, int32_t width, int32_t height);
void xengine_android_player_detach_surface(xengine_android_player* player);
void xengine_android_player_set_resumed(xengine_android_player* player, int32_t resumed);
void xengine_android_player_tick(xengine_android_player* player, int64_t frame_time_nanos);
void xengine_android_player_update_input_view_size(xengine_android_player* player, int32_t width, int32_t height);
void xengine_android_player_update_window_insets(
    xengine_android_player* player,
    int32_t left,
    int32_t top,
    int32_t right,
    int32_t bottom,
    int32_t view_width,
    int32_t view_height);
void xengine_android_player_focus_changed(xengine_android_player* player, int32_t focused);
void xengine_android_player_touch(
    xengine_android_player* player,
    int32_t pointer_id,
    int32_t action,
    float x,
    float y,
    float pressure);
void xengine_android_player_touch_history(
    xengine_android_player* player,
    int32_t pointer_id,
    float x,
    float y,
    float pressure,
    int64_t event_time_ms);
int32_t xengine_android_player_key(xengine_android_player* player, int32_t android_key_code, int32_t pressed);
int32_t xengine_android_player_hardware_char(xengine_android_player* player, int32_t unicode_char, int32_t pressed);
void xengine_android_player_text_commit(xengine_android_player* player, const char* text_utf8);
void xengine_android_player_text_composing(xengine_android_player* player, const char* text_utf8, int32_t cursor_position);
void xengine_android_player_text_delete(xengine_android_player* player, int32_t before_length, int32_t after_length);
void xengine_android_player_text_selection(xengine_android_player* player, int32_t start, int32_t length);
int32_t xengine_android_player_back(xengine_android_player* player);
int32_t xengine_android_player_gamepad_connected(xengine_android_player* player, int32_t device_id, int32_t connected);
int32_t xengine_android_player_gamepad_button(xengine_android_player* player, int32_t device_id, int32_t key_code, int32_t pressed);
int32_t xengine_android_player_gamepad_motion(
    xengine_android_player* player,
    int32_t device_id,
    float left_x,
    float left_y,
    float right_x,
    float right_y,
    float left_trigger,
    float right_trigger,
    float hat_x,
    float hat_y);
int32_t xengine_android_player_initialize_audio(xengine_android_player* player, int32_t sample_rate, int32_t frames_per_buffer);
void xengine_android_player_audio_focus_changed(xengine_android_player* player, int32_t focus_change);
void xengine_android_player_audio_route_changed(xengine_android_player* player, int32_t device_type, int32_t sample_rate, int32_t frames_per_buffer);
void xengine_android_player_destroy(xengine_android_player* player);

#ifdef __cplusplus
}
#endif
