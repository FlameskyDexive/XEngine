/* XEngine MiniGame native C <-> C# host bridge for WeChat & Douyin (browser-wasm).
   Provides deterministic JS -> C -> C# ([UnmanagedCallersOnly]) callbacks for rAF tick,
   touch/pointer, resize, visibility, safe area, memory warning, IME input, and async
   download completion without relying on fragile JSExport / getAssemblyExports in
   frozen mini-game JS environments. */

#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#if defined(__EMSCRIPTEN__)
#include <emscripten.h>
#define XENGINE_EXPORT EMSCRIPTEN_KEEPALIVE
#else
#define XENGINE_EXPORT
#endif

typedef void (*xengine_tick_fn)(double dt_ms);
typedef void (*xengine_pointer_fn)(int kind, int pointer_id, float css_x, float css_y, float css_w, float css_h, int buttons, float pressure, int is_touch);
typedef void (*xengine_wheel_fn)(float css_x, float css_y, float css_w, float css_h, float delta_y);
typedef void (*xengine_resize_fn)(int width, int height);
typedef void (*xengine_visibility_fn)(int visible);
typedef void (*xengine_memory_warning_fn)(int level);
typedef void (*xengine_safe_area_fn)(int left, int top, int right, int bottom, int view_w, int view_h);
typedef void (*xengine_download_complete_fn)(int request_id, int status_code, const uint8_t* data, int length);
typedef void (*xengine_ime_input_fn)(const uint8_t* utf8, int length, int confirmed);

static xengine_tick_fn s_on_tick = NULL;
static xengine_pointer_fn s_on_pointer = NULL;
static xengine_wheel_fn s_on_wheel = NULL;
static xengine_resize_fn s_on_resize = NULL;
static xengine_visibility_fn s_on_visibility = NULL;
static xengine_memory_warning_fn s_on_memory_warning = NULL;
static xengine_safe_area_fn s_on_safe_area = NULL;
static xengine_download_complete_fn s_on_download_complete = NULL;
static xengine_ime_input_fn s_on_ime_input = NULL;
static int s_callbacks_registered = 0;

XENGINE_EXPORT void xengine_host_register_callbacks(
    void* on_tick,
    void* on_pointer,
    void* on_wheel,
    void* on_resize,
    void* on_visibility,
    void* on_memory_warning,
    void* on_safe_area,
    void* on_download_complete,
    void* on_ime_input)
{
    s_on_tick = (xengine_tick_fn)on_tick;
    s_on_pointer = (xengine_pointer_fn)on_pointer;
    s_on_wheel = (xengine_wheel_fn)on_wheel;
    s_on_resize = (xengine_resize_fn)on_resize;
    s_on_visibility = (xengine_visibility_fn)on_visibility;
    s_on_memory_warning = (xengine_memory_warning_fn)on_memory_warning;
    s_on_safe_area = (xengine_safe_area_fn)on_safe_area;
    s_on_download_complete = (xengine_download_complete_fn)on_download_complete;
    s_on_ime_input = (xengine_ime_input_fn)on_ime_input;
    s_callbacks_registered = (s_on_tick != NULL) ? 1 : 0;
}

XENGINE_EXPORT int xengine_host_is_ready(void)
{
    return s_callbacks_registered;
}

XENGINE_EXPORT void xengine_host_tick(double dt_ms)
{
    if (s_on_tick != NULL)
        s_on_tick(dt_ms);
}

XENGINE_EXPORT void xengine_host_pointer(
    int kind,
    int pointer_id,
    float css_x,
    float css_y,
    float css_w,
    float css_h,
    int buttons,
    float pressure,
    int is_touch)
{
    if (s_on_pointer != NULL)
        s_on_pointer(kind, pointer_id, css_x, css_y, css_w, css_h, buttons, pressure, is_touch);
}

XENGINE_EXPORT void xengine_host_wheel(float css_x, float css_y, float css_w, float css_h, float delta_y)
{
    if (s_on_wheel != NULL)
        s_on_wheel(css_x, css_y, css_w, css_h, delta_y);
}

XENGINE_EXPORT void xengine_host_resize(int width, int height)
{
    if (s_on_resize != NULL)
        s_on_resize(width, height);
}

XENGINE_EXPORT void xengine_host_visibility(int visible)
{
    if (s_on_visibility != NULL)
        s_on_visibility(visible);
}

XENGINE_EXPORT void xengine_host_memory_warning(int level)
{
    if (s_on_memory_warning != NULL)
        s_on_memory_warning(level);
}

XENGINE_EXPORT void xengine_host_safe_area(int left, int top, int right, int bottom, int view_w, int view_h)
{
    if (s_on_safe_area != NULL)
        s_on_safe_area(left, top, right, bottom, view_w, view_h);
}

XENGINE_EXPORT void xengine_host_download_complete(int request_id, int status_code, const uint8_t* data, int length)
{
    if (s_on_download_complete != NULL)
        s_on_download_complete(request_id, status_code, data, length);
}

XENGINE_EXPORT void xengine_host_ime_input(const uint8_t* utf8, int length, int confirmed)
{
    if (s_on_ime_input != NULL)
        s_on_ime_input(utf8, length, confirmed);
}

XENGINE_EXPORT void* xengine_host_alloc(int size)
{
    if (size <= 0)
        return NULL;
    return malloc((size_t)size);
}

XENGINE_EXPORT void xengine_host_free(void* ptr)
{
    if (ptr != NULL)
        free(ptr);
}

XENGINE_EXPORT int xengine_host_dispatch_command(const char* kind_utf8, const char* payload_utf8)
{
#if defined(__EMSCRIPTEN__)
    return EM_ASM_INT({
        var bridge = globalThis.__xengineHostBridge;
        if (!bridge || typeof bridge.dispatchCommand !== 'function')
            return 0;
        var kind = UTF8ToString($0);
        var payload = $1 ? UTF8ToString($1) : "";
        return bridge.dispatchCommand(kind, payload) ? 1 : 0;
    }, kind_utf8, payload_utf8);
#else
    (void)kind_utf8;
    (void)payload_utf8;
    return 0;
#endif
}

XENGINE_EXPORT void* xengine_host_read_package_file(const char* rel_path_utf8, int* out_length)
{
    if (out_length != NULL)
        *out_length = -1;
#if defined(__EMSCRIPTEN__)
    return (void*)EM_ASM_INT({
        var bridge = globalThis.__xengineHostBridge;
        if (!bridge || typeof bridge.readPackageFile !== 'function')
            return 0;
        var path = UTF8ToString($0);
        var buf = bridge.readPackageFile(path);
        if (!buf)
            return 0;
        var u8 = buf instanceof ArrayBuffer
            ? new Uint8Array(buf)
            : (ArrayBuffer.isView(buf) ? new Uint8Array(buf.buffer, buf.byteOffset, buf.byteLength) : null);
        if (!u8)
            return 0;
        var len = u8.byteLength | 0;
        setValue($1, len, 'i32');
        if (len === 0)
            return 0;
        var ptr = _malloc(len);
        if (!ptr)
            return 0;
        HEAPU8.set(u8, ptr);
        return ptr;
    }, rel_path_utf8, out_length);
#else
    (void)rel_path_utf8;
    return NULL;
#endif
}

XENGINE_EXPORT void* xengine_host_read_storage_all(const char* prefix_utf8, int* out_length)
{
    if (out_length != NULL)
        *out_length = -1;
#if defined(__EMSCRIPTEN__)
    return (void*)EM_ASM_INT({
        var bridge = globalThis.__xengineHostBridge;
        if (!bridge || typeof bridge.readAllStorage !== 'function')
            return 0;
        var prefix = $0 ? UTF8ToString($0) : "";
        var buf = bridge.readAllStorage(prefix);
        if (!buf)
            return 0;
        var u8 = buf instanceof ArrayBuffer
            ? new Uint8Array(buf)
            : (ArrayBuffer.isView(buf) ? new Uint8Array(buf.buffer, buf.byteOffset, buf.byteLength) : null);
        if (!u8)
            return 0;
        var len = u8.byteLength | 0;
        setValue($1, len, 'i32');
        if (len === 0)
            return 0;
        var ptr = _malloc(len);
        if (!ptr)
            return 0;
        HEAPU8.set(u8, ptr);
        return ptr;
    }, prefix_utf8, out_length);
#else
    (void)prefix_utf8;
    return NULL;
#endif
}

XENGINE_EXPORT int xengine_host_start_download(int request_id, const char* url_utf8, const char* cache_key_utf8)
{
#if defined(__EMSCRIPTEN__)
    return EM_ASM_INT({
        var bridge = globalThis.__xengineHostBridge;
        if (!bridge || typeof bridge.startDownload !== 'function')
            return 0;
        var url = UTF8ToString($1);
        var cacheKey = $2 ? UTF8ToString($2) : "";
        return bridge.startDownload($0 | 0, url, cacheKey) ? 1 : 0;
    }, request_id, url_utf8, cache_key_utf8);
#else
    (void)request_id;
    (void)url_utf8;
    (void)cache_key_utf8;
    return 0;
#endif
}
