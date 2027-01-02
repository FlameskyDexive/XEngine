/* Shared by the browser WebGPU and WebGL2 players. */
#if defined(__EMSCRIPTEN__)
#include <emscripten.h>

/* Async browser decoding. Blob takes a copy before returning to WASM. Never retain
   an Emscripten heap view (or a managed pointer) across the promise boundary. */
EM_JS(int, xengine_js_begin_image, (const unsigned char *bytes, int length, int width, int height, int flip), {
    if (typeof createImageBitmap !== 'function' || typeof Blob !== 'function' || length < 4)
        return 0;
    var store = Module['xengineImageJobs'];
    if (!store) store = Module['xengineImageJobs'] = { next: 1, jobs: new Map() };
    var key = store.next++;
    var job = { state: 0, image: null };
    store.jobs.set(key, job);
    try {
        var mime = HEAPU8[bytes] === 137 ? 'image/png' : 'image/jpeg';
        var blob = new Blob([HEAPU8.subarray(bytes, bytes + length)], { type: mime });
        var options = { colorSpaceConversion: 'none', premultiplyAlpha: 'none' };
        if (flip) options.imageOrientation = 'flipY';
        createImageBitmap(blob, options).then(function(image) {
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
    var job = Module['xengineImageJobs'].jobs.get(key);
    return job ? job.state : -1;
});

EM_JS(void, xengine_js_release_image, (int key), {
    var jobs = Module['xengineImageJobs'].jobs;
    var job = jobs.get(key);
    if (job && job.image) job.image.close();
    jobs.delete(key);
});

EMSCRIPTEN_KEEPALIVE int xengine_web_begin_image(const unsigned char *bytes, int length, int width, int height, int flip)
{
    return xengine_js_begin_image(bytes, length, width, height, flip);
}

EMSCRIPTEN_KEEPALIVE int xengine_web_check_image(int key)
{
    return xengine_js_check_image(key);
}

EMSCRIPTEN_KEEPALIVE void xengine_web_release_image(int key)
{
    xengine_js_release_image(key);
}

#endif
