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

EM_JS(int, xengine_js_write_image, (int key, WGPUQueue queue, WGPUTexture texture, int y, int rows), {
    var job = Module['xengineImageJobs'].jobs.get(key);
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

EMSCRIPTEN_KEEPALIVE int xengine_webgpu_write_image(int key, WGPUQueue queue, WGPUTexture texture, int y, int rows)
{
    return xengine_js_write_image(key, queue, texture, y, rows);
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
