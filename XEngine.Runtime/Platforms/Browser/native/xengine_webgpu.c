/* emdawnwebgpu canvas surface helper. Linked only when the player passes
   --use-port=native/emdawnwebgpu_pkg/emdawnwebgpu.port.py (Browser / WeChat).
   Douyin must not compile this file. */

#if defined(__EMSCRIPTEN__)

#include <string.h>
#include <webgpu/webgpu.h>
#include <emscripten.h>

/* requestAdapter/requestDevice promises are resolved in the JS bootloader, before
   managed startup. Importing the objects synchronously avoids blocking the same
   event loop which would need to deliver the async WebGPU callbacks. */
EM_JS_DEPS(xengine_webgpu_import_deps, "$WebGPU,emwgpuCreateAdapter,emwgpuCreateDevice,emwgpuCreateQueue");
EM_JS(WGPUAdapter, xengine_webgpu_js_adapter, (WGPUInstance instance), {
    const prepared = globalThis.__xengineWebGpu;
    return prepared ? WebGPU.importJsAdapter(prepared.adapter, instance) : 0;
});
EM_JS(WGPUDevice, xengine_webgpu_js_device, (WGPUAdapter adapter), {
    const prepared = globalThis.__xengineWebGpu;
    return prepared ? WebGPU.importJsDevice(prepared.device, adapter) : 0;
});

/* Async browser decoding. Blob takes a copy before returning to WASM. Never retain
   an Emscripten heap view (or a managed pointer) across the promise boundary. */
EM_JS(int, xengine_js_begin_image, (const unsigned char *bytes, int length, int width, int height), {
    if (typeof createImageBitmap !== 'function' || typeof Blob !== 'function' || length < 4)
        return 0;
    var store = WebGPU['xengineImageJobs'];
    if (!store) store = WebGPU['xengineImageJobs'] = { next: 1, jobs: new Map() };
    var key = store.next++;
    var job = { state: 0, image: null };
    store.jobs.set(key, job);
    try {
        var mime = HEAPU8[bytes] === 137 ? 'image/png' : 'image/jpeg';
        var blob = new Blob([HEAPU8.subarray(bytes, bytes + length)], { type: mime });
        createImageBitmap(blob, { colorSpaceConversion: 'none', premultiplyAlpha: 'none' }).then(function(image) {
            if (store.jobs.get(key) !== job || image.width !== width || image.height !== height) {
                image.close();
                job.state = -1;
                return;
            }
            job.image = image;
            job.state = 1;
        }, function() { job.state = -1; });
    } catch (error) {
        store.jobs.delete(key);
        return 0;
    }
    return key;
});

EM_JS(int, xengine_js_check_image, (int key), {
    var job = WebGPU['xengineImageJobs'].jobs.get(key);
    return job ? job.state : -1;
});

EM_JS(int, xengine_js_write_image, (int key, WGPUQueue queue, WGPUTexture texture, int y, int rows), {
    var job = WebGPU['xengineImageJobs'].jobs.get(key);
    if (!job || !job.image || !queue || !texture) return 0;
    var image = job.image;
    try {
        // Atlas rows use a bottom-left origin in XEngine. Only flip this subrectangle.
        WebGPU.getJsObject(queue).copyExternalImageToTexture(
            { source: image, origin: [0, image.height - y - rows], flipY: true },
            { texture: WebGPU.getJsObject(texture), origin: [0, y], premultipliedAlpha: false },
            [image.width, rows, 1]);
        return 1;
    } catch (error) { return 0; }
});

EM_JS(void, xengine_js_release_image, (int key), {
    var jobs = WebGPU['xengineImageJobs'].jobs;
    var job = jobs.get(key);
    if (job && job.image) job.image.close();
    jobs.delete(key);
});

EMSCRIPTEN_KEEPALIVE int xengine_webgpu_begin_image(const unsigned char *bytes, int length, int width, int height)
{
    return xengine_js_begin_image(bytes, length, width, height);
}

EMSCRIPTEN_KEEPALIVE int xengine_webgpu_check_image(int key)
{
    return xengine_js_check_image(key);
}

EMSCRIPTEN_KEEPALIVE int xengine_webgpu_write_image(int key, WGPUQueue queue, WGPUTexture texture, int y, int rows)
{
    return xengine_js_write_image(key, queue, texture, y, rows);
}

EMSCRIPTEN_KEEPALIVE void xengine_webgpu_release_image(int key)
{
    xengine_js_release_image(key);
}

/* EM_JS defines wasm imports. Export C thunks so both Mono's generated
   P/Invoke table and wasm-ld --export can resolve the public entry points. */
EMSCRIPTEN_KEEPALIVE WGPUAdapter xengine_webgpu_import_adapter(WGPUInstance instance)
{
    return xengine_webgpu_js_adapter(instance);
}

EMSCRIPTEN_KEEPALIVE WGPUDevice xengine_webgpu_import_device(WGPUAdapter adapter)
{
    return xengine_webgpu_js_device(adapter);
}

EMSCRIPTEN_KEEPALIVE WGPUSurface xengine_webgpu_create_canvas_surface(WGPUInstance instance, const char* selector)
{
    const char* target = (selector != NULL && selector[0] != '\0') ? selector : "#canvas";
    WGPUEmscriptenSurfaceSourceCanvasHTMLSelector source;
    memset(&source, 0, sizeof(source));
    source.chain.sType = WGPUSType_EmscriptenSurfaceSourceCanvasHTMLSelector;
    source.selector.data = target;
    source.selector.length = WGPU_STRLEN;
    WGPUSurfaceDescriptor desc;
    memset(&desc, 0, sizeof(desc));
    desc.nextInChain = (WGPUChainedStruct*)&source;
    return wgpuInstanceCreateSurface(instance, &desc);
}

#else

void* xengine_webgpu_create_canvas_surface(void* instance, const char* selector)
{
    (void)instance;
    (void)selector;
    return 0;
}

#endif
