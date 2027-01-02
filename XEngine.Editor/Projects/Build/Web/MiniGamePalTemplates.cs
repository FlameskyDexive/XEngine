// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Globalization;
using System.Text.Json;

using XEngine.Editor.Projects.Build;

namespace XEngine.Editor.Build.Web;

/// <summary>
/// Generates the thin Platform Abstraction Layer (<c>pal/xengine-pal.js</c>) for each mini-game
/// container. Isolates container API namespaces (<c>wx</c>/<c>tt</c>/…), WASM path instantiation,
/// cached window/device info queries, Android first-tick boot delay, iOS canvas orientation swap
/// guards, and GPU capability shims so the shared boot core stays platform-agnostic.
/// </summary>
internal static class MiniGamePalTemplates
{
    internal const string PalRelativePath = "pal/xengine-pal.js";

    internal static string CreatePalJs(
        MiniGamePlatformDescriptor descriptor,
        string? cdnBaseUrl = null,
        float maxDpr = 0f)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (!descriptor.IsMiniGame)
            throw new ArgumentException("PAL template requires a mini-game platform descriptor.", nameof(descriptor));

        string api = descriptor.GlobalApiName;
        string wasmApi = descriptor.WasmApiName;
        string label = descriptor.DisplayName;
        string idLiteral = JsonSerializer.Serialize(descriptor.Id);
        string labelLiteral = JsonSerializer.Serialize(label);
        string familyLiteral = JsonSerializer.Serialize(descriptor.Family.ToString());
        string apiNameLiteral = JsonSerializer.Serialize(api);
        string wasmApiNameLiteral = JsonSerializer.Serialize(wasmApi);
        string cdnLiteral = JsonSerializer.Serialize(cdnBaseUrl ?? string.Empty);
        float effectiveDpr = maxDpr > 0f ? maxDpr : descriptor.DefaultMaxDpr;
        string maxDprLiteral = effectiveDpr.ToString("0.###", CultureInfo.InvariantCulture);
        string maxConcurrencyLiteral = descriptor.MaxConcurrentDownloads.ToString(CultureInfo.InvariantCulture);
        string allowSimdLiteral = descriptor.AllowSimd ? "true" : "false";
        string allowWebGpuLiteral = descriptor.AllowWebGpu ? "true" : "false";
        string needsAndroidDelayLiteral = descriptor.NeedsAndroidFirstTickDelay ? "true" : "false";
        string needsIosSwapLiteral = descriptor.NeedsIosCanvasSwapFix ? "true" : "false";

        string gpuBlock = descriptor.AllowWebGpu
            ? $$"""
            // GPU capability probe: only invoke getGPU after an explicit typeof function check.
            function installGpuShim() {
              globalThis.__xengineHasWebGpu = false;
              if (typeof {{api}}.getGPU === 'function') {
                try {
                  const gpu = {{api}}.getGPU();
                  if (!globalThis.navigator) globalThis.navigator = {};
                  if (gpu && typeof gpu.requestAdapter === 'function') {
                    if (globalThis.navigator.gpu !== gpu) globalThis.navigator.gpu = gpu;
                    globalThis.__xengineHasWebGpu = true;
                    return true;
                  }
                } catch (e) {
                  console.warn('[XEngine] {{label}} getGPU unavailable:', e);
                }
              }
              return false;
            }
            """
            : """
            // WebGL2-only container; do not probe or install GPU shims.
            function installGpuShim() {
              globalThis.__xengineHasWebGpu = false;
              return false;
            }
            """;

        string validateSimdLine = descriptor.AllowSimd
            ? "if (u8[i] === 0xfd) return true;"
            : "return false;";

        string platformPreamble = descriptor.SubTarget switch
        {
            WebSubTarget.Alipay => """
            if (typeof globalThis.window === 'undefined') globalThis.window = globalThis;
            globalThis.window.self = globalThis.window;
            """,
            WebSubTarget.Taobao => """
            if (typeof globalThis.window === 'undefined') globalThis.window = globalThis;
            if (typeof $global !== 'undefined') globalThis.self = $global;
            globalThis.__taobaoRequire = function (urlNoSchema) {
              var clean = String(urlNoSchema || '').replace(/^\.\//, '').replace(/^\/+/, '');
              return require('./' + clean);
            };
            """,
            WebSubTarget.Baidu => """
            if (typeof require === 'function') globalThis.__baiduRequire = require;
            """,
            _ => string.Empty,
        };

        string wasmResolveExpr = descriptor.SubTarget switch
        {
            WebSubTarget.WeChat or WebSubTarget.WeChatMiniProgram =>
                "(typeof WXWebAssembly === 'object' && WXWebAssembly) ? WXWebAssembly : null",
            WebSubTarget.Douyin =>
                "(typeof TTWebAssembly === 'object' && TTWebAssembly) ? TTWebAssembly : null",
            WebSubTarget.QQ =>
                "(typeof QQWebAssembly === 'object' && QQWebAssembly) ? QQWebAssembly : ((typeof WXWebAssembly === 'object' && WXWebAssembly) ? WXWebAssembly : ((typeof WebAssembly === 'object' && WebAssembly) ? WebAssembly : null))",
            _ =>
                $"(typeof {wasmApi} === 'object' && {wasmApi}) ? {wasmApi} : ((typeof WebAssembly === 'object' && WebAssembly) ? WebAssembly : null)",
        };

        string preferAsyncJsonLiteral = descriptor.SubTarget == WebSubTarget.Taobao ? "true" : "false";

        string apiResolveExpr = descriptor.Family == MiniGameFamily.QuickGameRuntime
            ? "(typeof qg === 'object' && qg) ? qg : ((typeof ral === 'object' && ral) ? ral : globalThis)"
            : api;

        return $$"""
            // XEngine Platform Abstraction Layer (PAL) for {{label}} ({{api}} / {{wasmApi}}).
            // Generated cleanly per platform descriptor; shared boot core calls __xenginePal only.
            {{platformPreamble}}
            const api = {{apiResolveExpr}};
            const wasmHostApi = {{wasmResolveExpr}};
            const fs = api.getFileSystemManager();
            const userDataPath = (api.env && api.env.USER_DATA_PATH) ? api.env.USER_DATA_PATH : '';
            const MAX_DPR = {{maxDprLiteral}};
            const MAX_CDN_CONCURRENCY = {{maxConcurrencyLiteral}};
            const ALLOW_SIMD = {{allowSimdLiteral}};
            const ALLOW_WEBGPU = {{allowWebGpuLiteral}};
            const NEEDS_ANDROID_FIRST_TICK_DELAY = {{needsAndroidDelayLiteral}};
            const NEEDS_IOS_CANVAS_SWAP_FIX = {{needsIosSwapLiteral}};
            const PREFER_ASYNC_JSON_READ = {{preferAsyncJsonLiteral}};

            let cachedSystemInfo = null;
            function readFreshSystemInfo() {
              const win = (typeof api.getWindowInfo === 'function') ? (api.getWindowInfo() || {}) : null;
              const dev = (typeof api.getDeviceInfo === 'function') ? (api.getDeviceInfo() || {}) : null;
              const app = (typeof api.getAppBaseInfo === 'function') ? (api.getAppBaseInfo() || {}) : null;
              let legacy = null;
              if ((!win || !dev || !app) && typeof api.getSystemInfoSync === 'function') {
                try { legacy = api.getSystemInfoSync() || {}; } catch (_) { legacy = {}; }
              }
              const merged = {};
              if (legacy) {
                for (const k in legacy) merged[k] = legacy[k];
              }
              if (app) {
                for (const k in app) merged[k] = app[k];
              }
              if (dev) {
                for (const k in dev) merged[k] = dev[k];
              }
              if (win) {
                for (const k in win) merged[k] = win[k];
              }
              cachedSystemInfo = merged;
              return merged;
            }

            function getSystemInfo(forceRefresh) {
              if (!forceRefresh && cachedSystemInfo)
                return cachedSystemInfo;
              return readFreshSystemInfo();
            }

            function getHostOs() {
              const info = getSystemInfo(false);
              const plat = String((info && info.platform) || '').toLowerCase();
              const sys = String((info && info.system) || '').toLowerCase();
              if (plat === 'devtools')
                return 'devtools';
              if (plat === 'ios' || sys.indexOf('ios') >= 0 || sys.indexOf('iphone') >= 0 || sys.indexOf('ipad') >= 0)
                return 'ios';
              if (plat === 'android' || sys.indexOf('android') >= 0)
                return 'android';
              if (plat === 'windows' || sys.indexOf('windows') >= 0)
                return 'windows';
              if (plat === 'mac' || plat === 'macos' || sys.indexOf('mac') >= 0)
                return 'macos';
              return plat || 'unknown';
            }

            function sizeCanvas(canvas, overrideWidth, overrideHeight) {
              const info = getSystemInfo(true);
              const dpr = Math.min(info.pixelRatio || 1, MAX_DPR);
              let cssW = Math.max(1, overrideWidth || info.windowWidth || info.screenWidth || 1);
              let cssH = Math.max(1, overrideHeight || info.windowHeight || info.screenHeight || 1);
              if (NEEDS_IOS_CANVAS_SWAP_FIX && canvas && !overrideWidth && !overrideHeight) {
                const sw = info.screenWidth || cssW;
                const sh = info.screenHeight || cssH;
                if (canvas.width > 0 && canvas.height > 0) {
                  if ((sw < sh && canvas.width > canvas.height) || (sw > sh && canvas.width < canvas.height)) {
                    const tmp = canvas.width;
                    canvas.width = canvas.height;
                    canvas.height = tmp;
                  }
                }
              }
              if (canvas) {
                canvas.width = Math.max(1, Math.floor(cssW * dpr));
                canvas.height = Math.max(1, Math.floor(cssH * dpr));
              }
              return { cssWidth: cssW, cssHeight: cssH, dpr: dpr, info: info };
            }

            function scheduleBoot(fn) {
              if (NEEDS_ANDROID_FIRST_TICK_DELAY && getHostOs() === 'android') {
                // On WeChat Android devices, screen dimensions settle on the second tick.
                if (typeof GameGlobal !== 'undefined' && typeof GameGlobal.requestAnimationFrame === 'function') {
                  GameGlobal.requestAnimationFrame(fn);
                  return;
                }
                if (typeof requestAnimationFrame === 'function') {
                  requestAnimationFrame(fn);
                  return;
                }
                setTimeout(fn, 16);
                return;
              }
              fn();
            }

            {{gpuBlock}}

            function instantiateWasm(path, imports) {
              if (typeof path !== 'string' || !path)
                throw new Error('{{wasmApi}} path must be a non-empty package-relative string');
              if (/^https?:\/\//i.test(path) || path.indexOf('://') >= 0)
                throw new Error('{{wasmApi}} path must be package-relative; do not fetch runtime wasm');
              const rel = path.replace(/^\/+/, '');
              const target = (typeof {{wasmApi}} === 'object' && {{wasmApi}}) ? {{wasmApi}} : wasmHostApi;
              if (!target || typeof target.instantiate !== 'function')
                throw new Error('{{wasmApi}}.instantiate is unavailable in this container');
              const result = (typeof {{wasmApi}} === 'object' && {{wasmApi}} && target === {{wasmApi}})
                ? {{wasmApi}}.instantiate(rel, imports || {})
                : target.instantiate(rel, imports || {});
              if (result && typeof result.then === 'function')
                return result;
              return Promise.resolve(result);
            }

            function validateWasmBytes(source) {
              if (typeof source === 'string' && wasmHostApi && typeof wasmHostApi.validate === 'function')
                return wasmHostApi.validate(source);
              if (wasmHostApi && typeof wasmHostApi.validate === 'function') {
                try { return !!wasmHostApi.validate(source); } catch (_) { /* path-only */ }
              }
              let u8 = null;
              try {
                u8 = source instanceof ArrayBuffer
                  ? new Uint8Array(source)
                  : (source && source.buffer ? new Uint8Array(source.buffer, source.byteOffset || 0, source.byteLength) : null);
              } catch (_) {
                return false;
              }
              if (!u8 || u8.length < 4 || u8[0] !== 0 || u8[1] !== 97 || u8[2] !== 115 || u8[3] !== 109)
                return false;
              for (let i = 0; i < u8.length; i++) {
                {{validateSimdLine}}
              }
              return false;
            }

            function isNativeImageObject(obj) {
              return !!(obj && typeof obj === 'object' && !('_data' in obj) && ('src' in obj || 'width' in obj));
            }

            function fileExists(rel) {
              try { fs.accessSync(rel); return true; } catch (_) { return false; }
            }

            function readFileSync(rel, encoding) {
              if (!encoding && rel.startsWith('dotnet') && rel.endsWith('.wasm.br')) {
                if (typeof fs.readCompressedFileSync !== 'function')
                  throw new Error('Compressed Webcil subpackages require FileSystemManager.readCompressedFileSync');
                const decompressed = fs.readCompressedFileSync({ filePath: rel, compressionAlgorithm: 'br' });
                return (decompressed && decompressed.data) ? decompressed.data : decompressed;
              }
              return encoding ? fs.readFileSync(rel, encoding) : fs.readFileSync(rel);
            }

            function readJsonAsync(rel) {
              return new Promise(function (resolve, reject) {
                if (PREFER_ASYNC_JSON_READ && typeof fs.readFile === 'function') {
                  fs.readFile({
                    filePath: rel,
                    encoding: 'utf8',
                    success: function (res) {
                      try { resolve(JSON.parse(res && res.data ? res.data : '{}')); }
                      catch (parseErr) { reject(parseErr); }
                    },
                    fail: reject
                  });
                  return;
                }
                try {
                  const raw = fs.readFileSync(rel, 'utf8');
                  const text = typeof raw === 'string' ? raw : new TextDecoder('utf-8').decode(raw);
                  resolve(JSON.parse(text));
                } catch (syncErr) {
                  if (typeof fs.readFile === 'function') {
                    fs.readFile({
                      filePath: rel,
                      encoding: 'utf8',
                      success: function (res) {
                        try { resolve(JSON.parse(res && res.data ? res.data : '{}')); }
                        catch (parseErr) { reject(parseErr); }
                      },
                      fail: reject
                    });
                    return;
                  }
                  reject(syncErr);
                }
              });
            }

            function requestAnimationFrameHost(cb, canvas) {
              if (canvas && typeof canvas.requestAnimationFrame === 'function')
                return canvas.requestAnimationFrame(cb);
              if (typeof GameGlobal !== 'undefined' && typeof GameGlobal.requestAnimationFrame === 'function')
                return GameGlobal.requestAnimationFrame(cb);
              if (typeof requestAnimationFrame === 'function')
                return requestAnimationFrame(cb);
              return setTimeout(function () { cb(Date.now()); }, 16);
            }

            function cancelAnimationFrameHost(id, canvas) {
              if (!id) return;
              if (canvas && typeof canvas.cancelAnimationFrame === 'function') {
                canvas.cancelAnimationFrame(id);
                return;
              }
              if (typeof cancelAnimationFrame === 'function') {
                cancelAnimationFrame(id);
                return;
              }
              clearTimeout(id);
            }

            function loadSubpackage(name, onProgress) {
              return new Promise(function (resolve) {
                let done = false;
                function finish(kind, err) {
                  if (done) return;
                  done = true;
                  if (err)
                    console.warn('[XEngine] {{label}} subpackage ' + name + ' ' + kind + ':', err);
                  else
                    console.warn('[XEngine] {{label}} subpackage ' + name + ' ' + kind);
                  resolve({ ok: !err && kind === 'ready', kind: kind, error: err || null });
                }
                if (typeof api.loadSubpackage !== 'function') {
                  finish('skipped-no-api');
                  return;
                }
                const timer = setTimeout(function () { finish('timeout'); }, 8000);
                try {
                  const task = api.loadSubpackage({
                    name: name,
                    success: function () { clearTimeout(timer); finish('ready'); },
                    fail: function (err) { clearTimeout(timer); finish('skipped', err); }
                  });
                  if (task && typeof task.onProgressUpdate === 'function' && typeof onProgress === 'function') {
                    task.onProgressUpdate(function (res) {
                      try { onProgress(res || {}); } catch (_) {}
                    });
                  }
                } catch (e) {
                  clearTimeout(timer);
                  finish('skipped', e);
                }
              });
            }

            function downloadFile(url) {
              return new Promise(function (resolve, reject) {
                api.downloadFile({
                  url: url,
                  success: function (res) {
                    if (res && res.statusCode === 200) {
                      resolve(res.tempFilePath);
                      return;
                    }
                    reject(res || { statusCode: 0 });
                  },
                  fail: reject
                });
              });
            }

            const pal = {
              platformId: {{idLiteral}},
              platformLabel: {{labelLiteral}},
              family: {{familyLiteral}},
              apiName: {{apiNameLiteral}},
              wasmApiName: {{wasmApiNameLiteral}},
              api: api,
              wasmApi: wasmHostApi,
              fs: fs,
              userDataPath: userDataPath,
              cdnBaseUrl: {{cdnLiteral}},
              maxDpr: MAX_DPR,
              maxCdnConcurrency: MAX_CDN_CONCURRENCY,
              allowSimd: ALLOW_SIMD,
              allowWebGpu: ALLOW_WEBGPU,
              needsAndroidFirstTickDelay: NEEDS_ANDROID_FIRST_TICK_DELAY,
              needsIosCanvasSwapFix: NEEDS_IOS_CANVAS_SWAP_FIX,
              createCanvas: function () { return api.createCanvas(); },
              createImage: function () { return typeof api.createImage === 'function' ? api.createImage() : null; },
              createInnerAudioContext: function () { return api.createInnerAudioContext(); },
              createWebAudioContext: function () {
                if (typeof api.createWebAudioContext === 'function') return api.createWebAudioContext();
                if (typeof api.getAudioContext === 'function') return api.getAudioContext();
                return null;
              },
              setInnerAudioOption: function (opts) {
                if (typeof api.setInnerAudioOption === 'function') {
                  try { api.setInnerAudioOption(opts || {}); return true; } catch (_) {}
                }
                return false;
              },
              getOpenDataContext: function () {
                return typeof api.getOpenDataContext === 'function' ? api.getOpenDataContext() : null;
              },
              postOpenDataMessage: function (msg) {
                try {
                  const ctx = typeof api.getOpenDataContext === 'function' ? api.getOpenDataContext() : null;
                  if (ctx && typeof ctx.postMessage === 'function') {
                    ctx.postMessage(msg);
                    return true;
                  }
                } catch (_) {}
                return false;
              },
              getSystemInfo: getSystemInfo,
              getHostOs: getHostOs,
              sizeCanvas: sizeCanvas,
              scheduleBoot: scheduleBoot,
              installGpuShim: installGpuShim,
              instantiateWasm: instantiateWasm,
              validateWasmBytes: validateWasmBytes,
              isNativeImageObject: isNativeImageObject,
              fileExists: fileExists,
              readFileSync: readFileSync,
              writeFileSync: function (p, data, encoding) {
                if (typeof fs.writeFileSync === 'function')
                  return encoding ? fs.writeFileSync(p, data, encoding) : fs.writeFileSync(p, data);
              },
              statSync: function (p) {
                return typeof fs.statSync === 'function' ? fs.statSync(p) : null;
              },
              readJsonAsync: readJsonAsync,
              mkdirSync: function (p, recursive) { fs.mkdirSync(p, recursive); },
              copyFileSync: function (src, dst) { fs.copyFileSync(src, dst); },
              rmdirSync: function (p, recursive) { fs.rmdirSync(p, recursive); },
              unlinkSync: function (p) { if (typeof fs.unlinkSync === 'function') fs.unlinkSync(p); },
              requestAnimationFrame: requestAnimationFrameHost,
              cancelAnimationFrame: cancelAnimationFrameHost,
              loadSubpackage: loadSubpackage,
              downloadFile: downloadFile,
              setStorageSync: function (k, v) { api.setStorageSync(k, v); },
              getStorageSync: function (k) { return api.getStorageSync(k); },
              removeStorageSync: function (k) { if (typeof api.removeStorageSync === 'function') api.removeStorageSync(k); },
              getStorageInfoSync: function () { return typeof api.getStorageInfoSync === 'function' ? api.getStorageInfoSync() : { keys: [] }; },
              onShow: function (cb) { if (typeof api.onShow === 'function') api.onShow(cb); },
              onHide: function (cb) { if (typeof api.onHide === 'function') api.onHide(cb); },
              onWindowResize: function (cb) {
                if (typeof api.onWindowResize === 'function') {
                  api.onWindowResize(function (res) {
                    cachedSystemInfo = null;
                    cb(res);
                  });
                }
              },
              onMemoryWarning: function (cb) { if (typeof api.onMemoryWarning === 'function') api.onMemoryWarning(cb); },
              onAudioInterruptionBegin: function (cb) { if (typeof api.onAudioInterruptionBegin === 'function') api.onAudioInterruptionBegin(cb); },
              onAudioInterruptionEnd: function (cb) { if (typeof api.onAudioInterruptionEnd === 'function') api.onAudioInterruptionEnd(cb); },
              onTouchStart: function (cb) { if (typeof api.onTouchStart === 'function') api.onTouchStart(cb); },
              onTouchMove: function (cb) { if (typeof api.onTouchMove === 'function') api.onTouchMove(cb); },
              onTouchEnd: function (cb) { if (typeof api.onTouchEnd === 'function') api.onTouchEnd(cb); },
              onTouchCancel: function (cb) { if (typeof api.onTouchCancel === 'function') api.onTouchCancel(cb); },
              onKeyboardInput: function (cb) { if (typeof api.onKeyboardInput === 'function') api.onKeyboardInput(cb); },
              onKeyboardConfirm: function (cb) { if (typeof api.onKeyboardConfirm === 'function') api.onKeyboardConfirm(cb); },
              onKeyboardComplete: function (cb) { if (typeof api.onKeyboardComplete === 'function') api.onKeyboardComplete(cb); },
              showKeyboard: function (opts) { if (typeof api.showKeyboard === 'function') { api.showKeyboard(opts); return true; } return false; },
              hideKeyboard: function (opts) { if (typeof api.hideKeyboard === 'function') { api.hideKeyboard(opts || { fail: function () {} }); return true; } return false; },
              vibrateShort: function (type) { if (typeof api.vibrateShort === 'function') { api.vibrateShort({ type: type || 'medium' }); return true; } return false; },
              vibrateLong: function () { if (typeof api.vibrateLong === 'function') { api.vibrateLong({}); return true; } return false; },
              setKeepScreenOn: function (enabled) { if (typeof api.setKeepScreenOn === 'function') { api.setKeepScreenOn({ keepScreenOn: !!enabled }); return true; } return false; },
              setClipboardData: function (data) { if (typeof api.setClipboardData === 'function') { api.setClipboardData({ data: data }); return true; } return false; },
              checkUpdate: function () {
                if (typeof api.getUpdateManager !== 'function') return false;
                try {
                  const mgr = api.getUpdateManager();
                  if (mgr && typeof mgr.onUpdateReady === 'function') {
                    mgr.onUpdateReady(function () {
                      if (typeof mgr.applyUpdate === 'function') mgr.applyUpdate();
                    });
                  }
                  return true;
                } catch (_) {
                  return false;
                }
              }
            };

            globalThis.__xenginePal = pal;
            module.exports = pal;
            """;
    }
}
