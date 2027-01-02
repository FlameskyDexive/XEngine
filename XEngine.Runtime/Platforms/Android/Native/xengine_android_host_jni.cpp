// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#define VK_USE_PLATFORM_ANDROID_KHR

#include "xengine_android_player_abi.h"

#include <android/asset_manager.h>
#include <android/asset_manager_jni.h>
#include <android/log.h>
#include <android/native_window.h>
#include <android/native_window_jni.h>
#include <android/trace.h>
#include <jni.h>
#include <unistd.h>
#include <vulkan/vulkan.h>

#include <condition_variable>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

namespace {

constexpr const char* kLogTag = "XEngine";
constexpr const char* kBridgeClassName = "com/xengine/android/XEngineNativeBridge";
constexpr std::size_t kMaxInputQueue = 512;

enum class CommandType {
    Create,
    AttachSurface,
    ResizeSurface,
    DetachSurface,
    SetResumed,
    FocusChanged,
    UpdateInputViewSize,
    UpdateWindowInsets,
    Touch,
    TouchHistory,
    Key,
    HardwareChar,
    TextCommit,
    TextComposing,
    TextDelete,
    TextSelection,
    Back,
    GamepadConnected,
    GamepadButton,
    GamepadMotion,
    InitializeAudio,
    AudioFocusChanged,
    AudioRouteChanged,
    Destroy,
};

struct HostCommand {
    CommandType type;
    ANativeWindow* window = nullptr;
    int32_t i0 = 0;
    int32_t i1 = 0;
    int32_t i2 = 0;
    int32_t i3 = 0;
    int32_t i4 = 0;
    int32_t i5 = 0;
    int64_t l0 = 0;
    float f0 = 0.0f;
    float f1 = 0.0f;
    float f2 = 0.0f;
    float f3 = 0.0f;
    float f4 = 0.0f;
    float f5 = 0.0f;
    float f6 = 0.0f;
    float f7 = 0.0f;
    std::string s0;
    std::string s1;
    std::string s2;
    bool sync = false;
    uint64_t sync_id = 0;
};

struct HostState {
    JavaVM* jvm = nullptr;
    jclass bridge_class = nullptr;
    jmethodID read_shader_method = nullptr;
    jmethodID open_shader_fd_method = nullptr;
    jmethodID keep_screen_on_method = nullptr;
    jmethodID preferred_orientation_method = nullptr;
    jmethodID soft_keyboard_method = nullptr;
    jmethodID target_frame_rate_method = nullptr;

    std::mutex mutex;
    std::condition_variable cv;
    std::condition_variable sync_cv;
    std::thread worker;
    bool worker_running = false;
    bool stop_requested = false;

    jobject activity_ref = nullptr;
    jobject asset_manager_ref = nullptr;
    AAssetManager* asset_manager = nullptr;

    xengine_android_player* player = nullptr;
    ANativeWindow* attached_window = nullptr;
    bool surface_attached = false;

    std::deque<HostCommand> lifecycle_queue;
    std::deque<HostCommand> input_queue;
    bool frame_pending = false;
    int64_t pending_frame_time_nanos = 0;

    uint64_t next_sync_id = 1;
    uint64_t completed_sync_id = 0;
    int32_t last_sync_result = 0;

    // Bound only on the player worker thread.
    JNIEnv* worker_env = nullptr;
};

HostState g_host;

android_LogPriority ToAndroidPriority(int32_t severity)
{
    if (severity >= 8)
        return ANDROID_LOG_ERROR;
    if (severity >= 4)
        return ANDROID_LOG_WARN;
    return ANDROID_LOG_INFO;
}

void LogCallback(int32_t severity, const char* message_utf8, void* /*context*/)
{
    if (message_utf8 == nullptr)
        return;
    __android_log_print(ToAndroidPriority(severity), kLogTag, "%s", message_utf8);
}

uint64_t CreateVulkanSurfaceCallback(uint64_t vk_instance_u64, void* native_window, void* /*context*/)
{
    if (vk_instance_u64 == 0 || native_window == nullptr)
        return 0;

    auto instance = reinterpret_cast<VkInstance>(static_cast<uintptr_t>(vk_instance_u64));
    auto create_fn = reinterpret_cast<PFN_vkCreateAndroidSurfaceKHR>(
        vkGetInstanceProcAddr(instance, "vkCreateAndroidSurfaceKHR"));
    if (create_fn == nullptr) {
        __android_log_print(ANDROID_LOG_ERROR, kLogTag, "vkCreateAndroidSurfaceKHR proc lookup failed.");
        return 0;
    }

    VkAndroidSurfaceCreateInfoKHR create_info{};
    create_info.sType = VK_STRUCTURE_TYPE_ANDROID_SURFACE_CREATE_INFO_KHR;
    create_info.pNext = nullptr;
    create_info.flags = 0;
    create_info.window = static_cast<ANativeWindow*>(native_window);

    VkSurfaceKHR surface = VK_NULL_HANDLE;
    VkResult result = create_fn(instance, &create_info, nullptr, &surface);
    if (result != VK_SUCCESS || surface == VK_NULL_HANDLE) {
        __android_log_print(ANDROID_LOG_ERROR, kLogTag, "vkCreateAndroidSurfaceKHR failed: %d", static_cast<int>(result));
        return 0;
    }
    return static_cast<uint64_t>(reinterpret_cast<uintptr_t>(surface));
}

int32_t ReadAssetCallback(const char* asset_path_utf8, uint8_t** out_data, int64_t* out_length, void* /*context*/)
{
    if (asset_path_utf8 == nullptr || out_data == nullptr || out_length == nullptr)
        return -1;
    *out_data = nullptr;
    *out_length = 0;

    AAssetManager* mgr = g_host.asset_manager;
    if (mgr == nullptr)
        return -1;

    AAsset* asset = AAssetManager_open(mgr, asset_path_utf8, AASSET_MODE_BUFFER);
    if (asset == nullptr)
        return -1;

    off64_t length = AAsset_getLength64(asset);
    if (length < 0) {
        AAsset_close(asset);
        return -1;
    }

    std::size_t alloc_size = length > 0 ? static_cast<std::size_t>(length) : 1;
    auto* buffer = static_cast<uint8_t*>(std::malloc(alloc_size));
    if (buffer == nullptr) {
        AAsset_close(asset);
        return -1;
    }

    int64_t total_read = 0;
    while (total_read < length) {
        int chunk = AAsset_read(
            asset,
            buffer + total_read,
            static_cast<std::size_t>(length - total_read));
        if (chunk <= 0) {
            std::free(buffer);
            AAsset_close(asset);
            return -1;
        }
        total_read += chunk;
    }

    AAsset_close(asset);
    *out_data = buffer;
    *out_length = total_read;
    return 0;
}

void FreeBufferCallback(uint8_t* data, void* /*context*/)
{
    if (data != nullptr)
        std::free(data);
}

int32_t ListAssetsCallback(const char* dir_path_utf8, uint8_t** out_utf8, int32_t* out_length, void* /*context*/)
{
    if (dir_path_utf8 == nullptr || out_utf8 == nullptr || out_length == nullptr)
        return -1;
    *out_utf8 = nullptr;
    *out_length = 0;

    AAssetManager* mgr = g_host.asset_manager;
    if (mgr == nullptr)
        return -1;

    AAssetDir* dir = AAssetManager_openDir(mgr, dir_path_utf8);
    if (dir == nullptr)
        return -1;

    std::string joined;
    while (const char* name = AAssetDir_getNextFileName(dir)) {
        if (!joined.empty())
            joined.push_back('\n');
        joined.append(name);
    }
    AAssetDir_close(dir);

    if (joined.empty())
        return 0;

    auto* buffer = static_cast<uint8_t*>(std::malloc(joined.size()));
    if (buffer == nullptr)
        return -1;
    std::memcpy(buffer, joined.data(), joined.size());
    *out_utf8 = buffer;
    *out_length = static_cast<int32_t>(joined.size());
    return 0;
}

int32_t ReadShaderPackageCallback(uint8_t** out_data, int64_t* out_length, void* /*context*/)
{
    if (out_data == nullptr || out_length == nullptr)
        return -1;
    *out_data = nullptr;
    *out_length = 0;

    JNIEnv* env = g_host.worker_env;
    if (env == nullptr || g_host.bridge_class == nullptr || g_host.read_shader_method == nullptr || g_host.activity_ref == nullptr)
        return -1;

    auto bytes = static_cast<jbyteArray>(env->CallStaticObjectMethod(
        g_host.bridge_class,
        g_host.read_shader_method,
        g_host.activity_ref));
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
        return -1;
    }
    if (bytes == nullptr)
        return -1;

    jsize len = env->GetArrayLength(bytes);
    if (len <= 0) {
        env->DeleteLocalRef(bytes);
        return -1;
    }

    auto* buffer = static_cast<uint8_t*>(std::malloc(static_cast<std::size_t>(len)));
    if (buffer == nullptr) {
        env->DeleteLocalRef(bytes);
        return -1;
    }

    env->GetByteArrayRegion(bytes, 0, len, reinterpret_cast<jbyte*>(buffer));
    env->DeleteLocalRef(bytes);
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
        std::free(buffer);
        return -1;
    }

    *out_data = buffer;
    *out_length = static_cast<int64_t>(len);
    return 0;
}

int32_t OpenAssetFdCallback(
    const char* asset_path_utf8,
    int32_t* out_fd,
    int64_t* out_offset,
    int64_t* out_length,
    void* /*context*/)
{
    if (asset_path_utf8 == nullptr || out_fd == nullptr || out_offset == nullptr || out_length == nullptr)
        return -1;
    *out_fd = -1;
    *out_offset = 0;
    *out_length = 0;

    AAssetManager* mgr = g_host.asset_manager;
    if (mgr == nullptr)
        return -1;

    AAsset* asset = AAssetManager_open(mgr, asset_path_utf8, AASSET_MODE_UNKNOWN);
    if (asset == nullptr)
        return -1;

    off64_t start = 0;
    off64_t length = 0;
    int fd = AAsset_openFileDescriptor64(asset, &start, &length);
    AAsset_close(asset);
    if (fd < 0 || start < 0 || length < 0) {
        if (fd >= 0)
            close(fd);
        return -1;
    }

    *out_fd = static_cast<int32_t>(fd);
    *out_offset = static_cast<int64_t>(start);
    *out_length = static_cast<int64_t>(length);
    return 0;
}

int32_t OpenShaderPackageFdCallback(
    int32_t* out_fd,
    int64_t* out_offset,
    int64_t* out_length,
    void* /*context*/)
{
    if (out_fd == nullptr || out_offset == nullptr || out_length == nullptr)
        return -1;
    *out_fd = -1;
    *out_offset = 0;
    *out_length = 0;

    JNIEnv* env = g_host.worker_env;
    if (env == nullptr || g_host.bridge_class == nullptr || g_host.open_shader_fd_method == nullptr || g_host.activity_ref == nullptr)
        return -1;

    auto descriptor = static_cast<jlongArray>(env->CallStaticObjectMethod(
        g_host.bridge_class,
        g_host.open_shader_fd_method,
        g_host.activity_ref));
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
        return -1;
    }
    if (descriptor == nullptr)
        return -1;

    if (env->GetArrayLength(descriptor) < 3) {
        env->DeleteLocalRef(descriptor);
        return -1;
    }

    jlong values[3] = { -1, 0, 0 };
    env->GetLongArrayRegion(descriptor, 0, 3, values);
    env->DeleteLocalRef(descriptor);
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
        return -1;
    }

    if (values[0] < 0 || values[1] < 0 || values[2] <= 0) {
        if (values[0] >= 0)
            close(static_cast<int>(values[0]));
        return -1;
    }

    *out_fd = static_cast<int32_t>(values[0]);
    *out_offset = static_cast<int64_t>(values[1]);
    *out_length = static_cast<int64_t>(values[2]);
    return 0;
}

int32_t SetKeepScreenOnCallback(int32_t enabled, void* /*context*/)
{
    JNIEnv* env = g_host.worker_env;
    if (env == nullptr || g_host.bridge_class == nullptr || g_host.keep_screen_on_method == nullptr || g_host.activity_ref == nullptr)
        return -1;

    env->CallStaticVoidMethod(
        g_host.bridge_class,
        g_host.keep_screen_on_method,
        g_host.activity_ref,
        enabled != 0 ? JNI_TRUE : JNI_FALSE);
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
        return -1;
    }
    return 0;
}

int32_t SetPreferredOrientationCallback(int32_t packed_orientation, void* /*context*/)
{
    JNIEnv* env = g_host.worker_env;
    if (env == nullptr || g_host.bridge_class == nullptr || g_host.preferred_orientation_method == nullptr || g_host.activity_ref == nullptr)
        return -1;

    env->CallStaticVoidMethod(
        g_host.bridge_class,
        g_host.preferred_orientation_method,
        g_host.activity_ref,
        static_cast<jint>(packed_orientation));
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
        return -1;
    }
    return 0;
}

int32_t SetSoftKeyboardCallback(int32_t visible, int32_t android_input_type, void* /*context*/)
{
    JNIEnv* env = g_host.worker_env;
    if (env == nullptr || g_host.bridge_class == nullptr || g_host.soft_keyboard_method == nullptr || g_host.activity_ref == nullptr)
        return -1;

    env->CallStaticVoidMethod(
        g_host.bridge_class,
        g_host.soft_keyboard_method,
        g_host.activity_ref,
        visible != 0 ? JNI_TRUE : JNI_FALSE,
        static_cast<jint>(android_input_type));
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
        return -1;
    }
    return 0;
}

int32_t SetTargetFrameRateCallback(int32_t target_fps, void* /*context*/)
{
    JNIEnv* env = g_host.worker_env;
    if (env == nullptr || g_host.bridge_class == nullptr || g_host.target_frame_rate_method == nullptr || g_host.activity_ref == nullptr)
        return -1;

    env->CallStaticVoidMethod(
        g_host.bridge_class,
        g_host.target_frame_rate_method,
        g_host.activity_ref,
        static_cast<jint>(target_fps));
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
        return -1;
    }
    return 0;
}

std::string JStringToUtf8(JNIEnv* env, jstring value)
{
    if (value == nullptr)
        return {};
    const char* chars = env->GetStringUTFChars(value, nullptr);
    if (chars == nullptr)
        return {};
    std::string result(chars);
    env->ReleaseStringUTFChars(value, chars);
    return result;
}

void DetachSurfaceOnWorker()
{
    if (g_host.player != nullptr && g_host.surface_attached) {
        xengine_android_player_detach_surface(g_host.player);
    }
    if (g_host.attached_window != nullptr) {
        ANativeWindow_release(g_host.attached_window);
        g_host.attached_window = nullptr;
    }
    g_host.surface_attached = false;
}

struct ScopedATrace {
    explicit ScopedATrace(const char* name) { ATrace_beginSection(name); }
    ~ScopedATrace() { ATrace_endSection(); }
};

int32_t ExecuteCommandOnWorker(const HostCommand& cmd)
{
    switch (cmd.type) {
        case CommandType::Create: {
            ScopedATrace trace("XEngine.Worker.Create");
            if (g_host.player != nullptr) {
                DetachSurfaceOnWorker();
                xengine_android_player_destroy(g_host.player);
                g_host.player = nullptr;
            }
            uint32_t abi = xengine_android_player_abi_version();
            if (abi != XENGINE_ANDROID_PLAYER_ABI_VERSION) {
                __android_log_print(
                    ANDROID_LOG_ERROR,
                    kLogTag,
                    "Android player ABI mismatch: host=%u player=%u",
                    XENGINE_ANDROID_PLAYER_ABI_VERSION,
                    abi);
                return 0;
            }
            xengine_android_player_create_args args{};
            args.abi_version = XENGINE_ANDROID_PLAYER_ABI_VERSION;
            args.files_dir_utf8 = cmd.s0.c_str();
            args.cache_dir_utf8 = cmd.s1.c_str();
            args.no_backup_dir_utf8 = cmd.s2.c_str();
            args.context = &g_host;
            args.log = LogCallback;
            args.create_vulkan_surface = CreateVulkanSurfaceCallback;
            args.read_asset = ReadAssetCallback;
            args.free_asset_buffer = FreeBufferCallback;
            args.list_assets = ListAssetsCallback;
            args.read_shader_package = ReadShaderPackageCallback;
            args.set_keep_screen_on = SetKeepScreenOnCallback;
            args.set_preferred_orientation = SetPreferredOrientationCallback;
            args.set_soft_keyboard = SetSoftKeyboardCallback;
            args.set_target_frame_rate = SetTargetFrameRateCallback;
            args.open_asset_fd = OpenAssetFdCallback;
            args.open_shader_package_fd = OpenShaderPackageFdCallback;
            g_host.player = xengine_android_player_create(&args);
            if (g_host.player != nullptr) {
                __android_log_print(ANDROID_LOG_INFO, kLogTag, "XENGINE_ANDROID_NATIVEAOT_READY abi=%u", abi);
                return 1;
            }
            return 0;
        }
        case CommandType::AttachSurface: {
            ScopedATrace trace("XEngine.Worker.AttachSurface");
            if (g_host.player == nullptr || cmd.window == nullptr) {
                if (cmd.window != nullptr)
                    ANativeWindow_release(cmd.window);
                return 0;
            }
            DetachSurfaceOnWorker();
            int32_t ok = xengine_android_player_attach_surface(g_host.player, cmd.window, cmd.i0, cmd.i1);
            if (ok != 0) {
                g_host.attached_window = cmd.window;
                g_host.surface_attached = true;
            } else {
                ANativeWindow_release(cmd.window);
            }
            return ok;
        }
        case CommandType::ResizeSurface:
            if (g_host.player != nullptr && g_host.surface_attached)
                xengine_android_player_resize_surface(g_host.player, cmd.i0, cmd.i1);
            return 1;
        case CommandType::DetachSurface:
            DetachSurfaceOnWorker();
            return 1;
        case CommandType::SetResumed:
            if (g_host.player != nullptr)
                xengine_android_player_set_resumed(g_host.player, cmd.i0);
            return 1;
        case CommandType::FocusChanged:
            if (g_host.player != nullptr)
                xengine_android_player_focus_changed(g_host.player, cmd.i0);
            return 1;
        case CommandType::UpdateInputViewSize:
            if (g_host.player != nullptr)
                xengine_android_player_update_input_view_size(g_host.player, cmd.i0, cmd.i1);
            return 1;
        case CommandType::UpdateWindowInsets:
            if (g_host.player != nullptr)
                xengine_android_player_update_window_insets(g_host.player, cmd.i0, cmd.i1, cmd.i2, cmd.i3, cmd.i4, cmd.i5);
            return 1;
        case CommandType::Touch:
            if (g_host.player != nullptr)
                xengine_android_player_touch(g_host.player, cmd.i0, cmd.i1, cmd.f0, cmd.f1, cmd.f2);
            return 1;
        case CommandType::TouchHistory:
            if (g_host.player != nullptr)
                xengine_android_player_touch_history(g_host.player, cmd.i0, cmd.f0, cmd.f1, cmd.f2, cmd.l0);
            return 1;
        case CommandType::Key:
            if (g_host.player != nullptr)
                return xengine_android_player_key(g_host.player, cmd.i0, cmd.i1);
            return 0;
        case CommandType::HardwareChar:
            if (g_host.player != nullptr)
                return xengine_android_player_hardware_char(g_host.player, cmd.i0, cmd.i1);
            return 0;
        case CommandType::TextCommit:
            if (g_host.player != nullptr)
                xengine_android_player_text_commit(g_host.player, cmd.s0.c_str());
            return 1;
        case CommandType::TextComposing:
            if (g_host.player != nullptr)
                xengine_android_player_text_composing(g_host.player, cmd.s0.c_str(), cmd.i0);
            return 1;
        case CommandType::TextDelete:
            if (g_host.player != nullptr)
                xengine_android_player_text_delete(g_host.player, cmd.i0, cmd.i1);
            return 1;
        case CommandType::TextSelection:
            if (g_host.player != nullptr)
                xengine_android_player_text_selection(g_host.player, cmd.i0, cmd.i1);
            return 1;
        case CommandType::Back:
            if (g_host.player != nullptr)
                return xengine_android_player_back(g_host.player);
            return 0;
        case CommandType::GamepadConnected:
            if (g_host.player != nullptr)
                return xengine_android_player_gamepad_connected(g_host.player, cmd.i0, cmd.i1);
            return 0;
        case CommandType::GamepadButton:
            if (g_host.player != nullptr)
                return xengine_android_player_gamepad_button(g_host.player, cmd.i0, cmd.i1, cmd.i2);
            return 0;
        case CommandType::GamepadMotion:
            if (g_host.player != nullptr)
                return xengine_android_player_gamepad_motion(
                    g_host.player, cmd.i0, cmd.f0, cmd.f1, cmd.f2, cmd.f3, cmd.f4, cmd.f5, cmd.f6, cmd.f7);
            return 0;
        case CommandType::InitializeAudio:
            if (g_host.player != nullptr)
                return xengine_android_player_initialize_audio(g_host.player, cmd.i0, cmd.i1);
            return 0;
        case CommandType::AudioFocusChanged:
            if (g_host.player != nullptr)
                xengine_android_player_audio_focus_changed(g_host.player, cmd.i0);
            return 1;
        case CommandType::AudioRouteChanged:
            if (g_host.player != nullptr)
                xengine_android_player_audio_route_changed(g_host.player, cmd.i0, cmd.i1, cmd.i2);
            return 1;
        case CommandType::Destroy:
            DetachSurfaceOnWorker();
            if (g_host.player != nullptr) {
                xengine_android_player_destroy(g_host.player);
                g_host.player = nullptr;
            }
            return 1;
    }
    return 0;
}

void PlayerWorkerMain()
{
    JNIEnv* env = nullptr;
    if (g_host.jvm != nullptr) {
        JavaVMAttachArgs attach_args{};
        attach_args.version = JNI_VERSION_1_6;
        attach_args.name = "XEnginePlayer";
        attach_args.group = nullptr;
        if (g_host.jvm->AttachCurrentThread(&env, &attach_args) == JNI_OK) {
            g_host.worker_env = env;
        }
    }

    while (true) {
        HostCommand cmd{};
        bool has_cmd = false;
        bool run_frame = false;
        int64_t frame_time_nanos = 0;

        {
            std::unique_lock<std::mutex> lock(g_host.mutex);
            g_host.cv.wait(lock, []() {
                return g_host.stop_requested ||
                    !g_host.lifecycle_queue.empty() ||
                    !g_host.input_queue.empty() ||
                    g_host.frame_pending;
            });

            if (!g_host.lifecycle_queue.empty()) {
                cmd = std::move(g_host.lifecycle_queue.front());
                g_host.lifecycle_queue.pop_front();
                has_cmd = true;
            } else if (!g_host.input_queue.empty()) {
                cmd = std::move(g_host.input_queue.front());
                g_host.input_queue.pop_front();
                has_cmd = true;
            } else if (g_host.frame_pending) {
                run_frame = true;
                frame_time_nanos = g_host.pending_frame_time_nanos;
                g_host.frame_pending = false;
            } else if (g_host.stop_requested) {
                break;
            }
        }

        if (has_cmd) {
            int32_t result = ExecuteCommandOnWorker(cmd);
            if (cmd.sync) {
                std::lock_guard<std::mutex> lock(g_host.mutex);
                g_host.last_sync_result = result;
                g_host.completed_sync_id = cmd.sync_id;
                g_host.sync_cv.notify_all();
            }
        } else if (run_frame) {
            if (g_host.player != nullptr && g_host.surface_attached)
                xengine_android_player_tick(g_host.player, frame_time_nanos);
        }
    }

    DetachSurfaceOnWorker();
    if (g_host.player != nullptr) {
        xengine_android_player_destroy(g_host.player);
        g_host.player = nullptr;
    }

    if (g_host.worker_env != nullptr && g_host.jvm != nullptr) {
        g_host.worker_env = nullptr;
        g_host.jvm->DetachCurrentThread();
    }
}

void EnsureWorkerStartedLocked()
{
    if (g_host.worker_running)
        return;
    g_host.stop_requested = false;
    g_host.worker_running = true;
    g_host.worker = std::thread(PlayerWorkerMain);
}

int32_t EnqueueSync(HostCommand cmd, bool is_lifecycle = true)
{
    std::unique_lock<std::mutex> lock(g_host.mutex);
    if (!g_host.worker_running)
        return 0;
    uint64_t id = g_host.next_sync_id++;
    cmd.sync = true;
    cmd.sync_id = id;
    if (is_lifecycle)
        g_host.lifecycle_queue.push_back(std::move(cmd));
    else
        g_host.input_queue.push_back(std::move(cmd));
    g_host.cv.notify_one();
    g_host.sync_cv.wait(lock, [id]() { return g_host.completed_sync_id >= id || !g_host.worker_running; });
    return g_host.last_sync_result;
}

void EnqueueAsync(HostCommand cmd, bool is_lifecycle)
{
    std::lock_guard<std::mutex> lock(g_host.mutex);
    if (!g_host.worker_running)
        return;
    if (is_lifecycle) {
        g_host.lifecycle_queue.push_back(std::move(cmd));
    } else {
        if (g_host.input_queue.size() >= kMaxInputQueue)
            g_host.input_queue.pop_front();
        g_host.input_queue.push_back(std::move(cmd));
    }
    g_host.cv.notify_one();
}

} // namespace

extern "C" {

JNIEXPORT jint JNICALL JNI_OnLoad(JavaVM* vm, void* /*reserved*/)
{
    g_host.jvm = vm;
    JNIEnv* env = nullptr;
    if (vm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) != JNI_OK || env == nullptr)
        return JNI_ERR;

    jclass local_cls = env->FindClass(kBridgeClassName);
    if (local_cls == nullptr)
        return JNI_ERR;

    g_host.bridge_class = static_cast<jclass>(env->NewGlobalRef(local_cls));
    env->DeleteLocalRef(local_cls);
    if (g_host.bridge_class == nullptr)
        return JNI_ERR;

    g_host.read_shader_method = env->GetStaticMethodID(
        g_host.bridge_class, "readShaderPackage", "(Landroid/app/Activity;)[B");
    g_host.open_shader_fd_method = env->GetStaticMethodID(
        g_host.bridge_class, "openShaderPackageFd", "(Landroid/app/Activity;)[J");
    g_host.keep_screen_on_method = env->GetStaticMethodID(
        g_host.bridge_class, "applyKeepScreenOn", "(Landroid/app/Activity;Z)V");
    g_host.preferred_orientation_method = env->GetStaticMethodID(
        g_host.bridge_class, "applyPreferredOrientation", "(Landroid/app/Activity;I)V");
    g_host.soft_keyboard_method = env->GetStaticMethodID(
        g_host.bridge_class, "applySoftKeyboard", "(Landroid/app/Activity;ZI)V");
    g_host.target_frame_rate_method = env->GetStaticMethodID(
        g_host.bridge_class, "applyTargetFrameRate", "(Landroid/app/Activity;I)V");
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
        return JNI_ERR;
    }
    return JNI_VERSION_1_6;
}

JNIEXPORT jboolean JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeCreate(
    JNIEnv* env,
    jclass /*cls*/,
    jobject activity,
    jobject asset_manager,
    jstring files_dir,
    jstring cache_dir,
    jstring no_backup_dir)
{
    std::string files = JStringToUtf8(env, files_dir);
    std::string cache = JStringToUtf8(env, cache_dir);
    std::string no_backup = JStringToUtf8(env, no_backup_dir);

    {
        std::lock_guard<std::mutex> lock(g_host.mutex);
        if (g_host.activity_ref != nullptr) {
            env->DeleteGlobalRef(g_host.activity_ref);
            g_host.activity_ref = nullptr;
        }
        if (g_host.asset_manager_ref != nullptr) {
            env->DeleteGlobalRef(g_host.asset_manager_ref);
            g_host.asset_manager_ref = nullptr;
        }
        g_host.activity_ref = activity != nullptr ? env->NewGlobalRef(activity) : nullptr;
        g_host.asset_manager_ref = asset_manager != nullptr ? env->NewGlobalRef(asset_manager) : nullptr;
        g_host.asset_manager = g_host.asset_manager_ref != nullptr
            ? AAssetManager_fromJava(env, g_host.asset_manager_ref)
            : nullptr;
        EnsureWorkerStartedLocked();
    }

    HostCommand cmd{};
    cmd.type = CommandType::Create;
    cmd.s0 = std::move(files);
    cmd.s1 = std::move(cache);
    cmd.s2 = std::move(no_backup);
    return EnqueueSync(std::move(cmd), /*is_lifecycle=*/true) != 0 ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT jboolean JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeAttachSurface(
    JNIEnv* env,
    jclass /*cls*/,
    jobject surface,
    jint width,
    jint height)
{
    if (surface == nullptr)
        return JNI_FALSE;
    ANativeWindow* window = ANativeWindow_fromSurface(env, surface);
    if (window == nullptr)
        return JNI_FALSE;

    HostCommand cmd{};
    cmd.type = CommandType::AttachSurface;
    cmd.window = window;
    cmd.i0 = static_cast<int32_t>(width);
    cmd.i1 = static_cast<int32_t>(height);
    return EnqueueSync(std::move(cmd), /*is_lifecycle=*/true) != 0 ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeResizeSurface(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint width,
    jint height)
{
    HostCommand cmd{};
    cmd.type = CommandType::ResizeSurface;
    cmd.i0 = static_cast<int32_t>(width);
    cmd.i1 = static_cast<int32_t>(height);
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/true);
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeDetachSurface(
    JNIEnv* /*env*/,
    jclass /*cls*/)
{
    HostCommand cmd{};
    cmd.type = CommandType::DetachSurface;
    (void)EnqueueSync(std::move(cmd), /*is_lifecycle=*/true);
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeSetResumed(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jboolean resumed)
{
    HostCommand cmd{};
    cmd.type = CommandType::SetResumed;
    cmd.i0 = resumed ? 1 : 0;
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/true);
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeTick(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jlong frame_time_nanos)
{
    std::lock_guard<std::mutex> lock(g_host.mutex);
    if (!g_host.worker_running)
        return;
    g_host.pending_frame_time_nanos = static_cast<int64_t>(frame_time_nanos);
    g_host.frame_pending = true;
    g_host.cv.notify_one();
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeUpdateInputViewSize(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint width,
    jint height)
{
    HostCommand cmd{};
    cmd.type = CommandType::UpdateInputViewSize;
    cmd.i0 = static_cast<int32_t>(width);
    cmd.i1 = static_cast<int32_t>(height);
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/true);
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeUpdateWindowInsets(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint left,
    jint top,
    jint right,
    jint bottom,
    jint view_width,
    jint view_height)
{
    HostCommand cmd{};
    cmd.type = CommandType::UpdateWindowInsets;
    cmd.i0 = static_cast<int32_t>(left);
    cmd.i1 = static_cast<int32_t>(top);
    cmd.i2 = static_cast<int32_t>(right);
    cmd.i3 = static_cast<int32_t>(bottom);
    cmd.i4 = static_cast<int32_t>(view_width);
    cmd.i5 = static_cast<int32_t>(view_height);
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/true);
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeFocusChanged(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jboolean focused)
{
    HostCommand cmd{};
    cmd.type = CommandType::FocusChanged;
    cmd.i0 = focused ? 1 : 0;
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/true);
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeTouch(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint pointer_id,
    jint action,
    jfloat x,
    jfloat y,
    jfloat pressure)
{
    HostCommand cmd{};
    cmd.type = CommandType::Touch;
    cmd.i0 = static_cast<int32_t>(pointer_id);
    cmd.i1 = static_cast<int32_t>(action);
    cmd.f0 = static_cast<float>(x);
    cmd.f1 = static_cast<float>(y);
    cmd.f2 = static_cast<float>(pressure);
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/false);
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeTouchHistory(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint pointer_id,
    jfloat x,
    jfloat y,
    jfloat pressure,
    jlong event_time_ms)
{
    HostCommand cmd{};
    cmd.type = CommandType::TouchHistory;
    cmd.i0 = static_cast<int32_t>(pointer_id);
    cmd.f0 = static_cast<float>(x);
    cmd.f1 = static_cast<float>(y);
    cmd.f2 = static_cast<float>(pressure);
    cmd.l0 = static_cast<int64_t>(event_time_ms);
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/false);
}

JNIEXPORT jboolean JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeKey(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint key_code,
    jboolean pressed)
{
    HostCommand cmd{};
    cmd.type = CommandType::Key;
    cmd.i0 = static_cast<int32_t>(key_code);
    cmd.i1 = pressed ? 1 : 0;
    return EnqueueSync(std::move(cmd), /*is_lifecycle=*/false) != 0 ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT jboolean JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeHardwareChar(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint unicode_char,
    jboolean pressed)
{
    HostCommand cmd{};
    cmd.type = CommandType::HardwareChar;
    cmd.i0 = static_cast<int32_t>(unicode_char);
    cmd.i1 = pressed ? 1 : 0;
    return EnqueueSync(std::move(cmd), /*is_lifecycle=*/false) != 0 ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeTextCommit(
    JNIEnv* env,
    jclass /*cls*/,
    jstring text)
{
    HostCommand cmd{};
    cmd.type = CommandType::TextCommit;
    cmd.s0 = JStringToUtf8(env, text);
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/false);
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeTextComposing(
    JNIEnv* env,
    jclass /*cls*/,
    jstring text,
    jint cursor_position)
{
    HostCommand cmd{};
    cmd.type = CommandType::TextComposing;
    cmd.s0 = JStringToUtf8(env, text);
    cmd.i0 = static_cast<int32_t>(cursor_position);
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/false);
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeTextDelete(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint before_length,
    jint after_length)
{
    HostCommand cmd{};
    cmd.type = CommandType::TextDelete;
    cmd.i0 = static_cast<int32_t>(before_length);
    cmd.i1 = static_cast<int32_t>(after_length);
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/false);
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeTextSelection(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint start,
    jint length)
{
    HostCommand cmd{};
    cmd.type = CommandType::TextSelection;
    cmd.i0 = static_cast<int32_t>(start);
    cmd.i1 = static_cast<int32_t>(length);
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/false);
}

JNIEXPORT jboolean JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeBack(
    JNIEnv* /*env*/,
    jclass /*cls*/)
{
    HostCommand cmd{};
    cmd.type = CommandType::Back;
    return EnqueueSync(std::move(cmd), /*is_lifecycle=*/false) != 0 ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT jboolean JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeGamepadConnected(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint device_id,
    jboolean connected)
{
    HostCommand cmd{};
    cmd.type = CommandType::GamepadConnected;
    cmd.i0 = static_cast<int32_t>(device_id);
    cmd.i1 = connected ? 1 : 0;
    return EnqueueSync(std::move(cmd), /*is_lifecycle=*/false) != 0 ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT jboolean JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeGamepadButton(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint device_id,
    jint key_code,
    jboolean pressed)
{
    HostCommand cmd{};
    cmd.type = CommandType::GamepadButton;
    cmd.i0 = static_cast<int32_t>(device_id);
    cmd.i1 = static_cast<int32_t>(key_code);
    cmd.i2 = pressed ? 1 : 0;
    return EnqueueSync(std::move(cmd), /*is_lifecycle=*/false) != 0 ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT jboolean JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeGamepadMotion(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint device_id,
    jfloat left_x,
    jfloat left_y,
    jfloat right_x,
    jfloat right_y,
    jfloat left_trigger,
    jfloat right_trigger,
    jfloat hat_x,
    jfloat hat_y)
{
    HostCommand cmd{};
    cmd.type = CommandType::GamepadMotion;
    cmd.i0 = static_cast<int32_t>(device_id);
    cmd.f0 = static_cast<float>(left_x);
    cmd.f1 = static_cast<float>(left_y);
    cmd.f2 = static_cast<float>(right_x);
    cmd.f3 = static_cast<float>(right_y);
    cmd.f4 = static_cast<float>(left_trigger);
    cmd.f5 = static_cast<float>(right_trigger);
    cmd.f6 = static_cast<float>(hat_x);
    cmd.f7 = static_cast<float>(hat_y);
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/false);
    return JNI_TRUE;
}

JNIEXPORT jboolean JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeInitializeAudio(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint sample_rate,
    jint frames_per_buffer)
{
    HostCommand cmd{};
    cmd.type = CommandType::InitializeAudio;
    cmd.i0 = static_cast<int32_t>(sample_rate);
    cmd.i1 = static_cast<int32_t>(frames_per_buffer);
    // Run audio initialization asynchronously on the player worker thread so onCreate does not
    // block the UI thread waiting for AAudio HAL stream open/start.
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/true);
    return JNI_TRUE;
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeAudioFocusChanged(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint focus_change)
{
    HostCommand cmd{};
    cmd.type = CommandType::AudioFocusChanged;
    cmd.i0 = static_cast<int32_t>(focus_change);
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/true);
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeAudioRouteChanged(
    JNIEnv* /*env*/,
    jclass /*cls*/,
    jint device_type,
    jint sample_rate,
    jint frames_per_buffer)
{
    HostCommand cmd{};
    cmd.type = CommandType::AudioRouteChanged;
    cmd.i0 = static_cast<int32_t>(device_type);
    cmd.i1 = static_cast<int32_t>(sample_rate);
    cmd.i2 = static_cast<int32_t>(frames_per_buffer);
    EnqueueAsync(std::move(cmd), /*is_lifecycle=*/true);
}

JNIEXPORT void JNICALL Java_com_xengine_android_XEngineNativeBridge_nativeDestroy(
    JNIEnv* env,
    jclass /*cls*/)
{
    HostCommand cmd{};
    cmd.type = CommandType::Destroy;
    (void)EnqueueSync(std::move(cmd), /*is_lifecycle=*/true);

    std::thread worker_to_join;
    {
        std::lock_guard<std::mutex> lock(g_host.mutex);
        g_host.stop_requested = true;
        g_host.frame_pending = false;
        g_host.cv.notify_all();
        if (g_host.worker_running) {
            worker_to_join = std::move(g_host.worker);
            g_host.worker_running = false;
        }
    }
    if (worker_to_join.joinable())
        worker_to_join.join();

    std::lock_guard<std::mutex> lock(g_host.mutex);
    g_host.asset_manager = nullptr;
    if (g_host.asset_manager_ref != nullptr) {
        env->DeleteGlobalRef(g_host.asset_manager_ref);
        g_host.asset_manager_ref = nullptr;
    }
    if (g_host.activity_ref != nullptr) {
        env->DeleteGlobalRef(g_host.activity_ref);
        g_host.activity_ref = nullptr;
    }
}

} // extern "C"
