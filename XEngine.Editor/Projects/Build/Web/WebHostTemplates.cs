// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Editor.Build.Web;

/// <summary>
/// JS / HTML adapters. Browser may use stock <c>dotnet.js</c> (fetch + instantiateStreaming).
/// WeChat and Douyin must instantiate by package path (<c>WXWebAssembly</c> / <c>TTWebAssembly</c>)
/// and must not fetch runtime wasm from a CDN.
/// </summary>
internal static class WebHostTemplates
{
    internal static string CreateIndexHtml(string applicationLabel) =>
        $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1, user-scalable=no" />
          <title>{{Xml(applicationLabel)}}</title>
          <style>
            html, body { margin: 0; padding: 0; background: #000; overflow: hidden; height: 100%; }
            canvas { display: block; width: 100vw; height: 100vh; }
          </style>
        </head>
        <body>
          <canvas id="canvas"></canvas>
          <script type="module" src="./main.js"></script>
        </body>
        </html>
        """;

    internal static string CreateBrowserMainJs() =>
        """
        import { dotnet } from './_framework/dotnet.js';

        const canvas = document.getElementById('canvas');
        function fail(err) {
          console.error('[XEngine]', err);
          window.__xengineBootError = err;
          let text = '';
          try {
            if (err && typeof err === 'object') {
              text = [err.name, err.message, err.stack, err.toString && err.toString()]
                .filter(Boolean)
                .join('\n');
              if (!text)
                text = JSON.stringify(err, Object.getOwnPropertyNames(err));
            }
          } catch (_) { /* ignore */ }
          if (!text)
            text = String(err);
          const pre = document.createElement('pre');
          pre.id = 'xengine-boot-error';
          pre.textContent = text;
          pre.style.cssText = 'position:fixed;inset:0;margin:0;padding:12px;color:#f88;background:#200;white-space:pre-wrap;z-index:9';
          document.body.appendChild(pre);
        }
        function syncCanvasSize() {
          const dpr = window.devicePixelRatio || 1;
          canvas.width = Math.max(1, Math.floor(canvas.clientWidth * dpr));
          canvas.height = Math.max(1, Math.floor(canvas.clientHeight * dpr));
        }
        syncCanvasSize();
        globalThis.Module = globalThis.Module || {};
        Module.canvas = canvas;

        try {
          const { getAssemblyExports, getConfig, runMain } = await dotnet
            .withDiagnosticTracing(false)
            .withConfig({ environmentVariables: { DOTNET_SYSTEM_GLOBALIZATION_INVARIANT: '1' } })
            .create();

          await runMain();
          const exports = await getAssemblyExports(getConfig().mainAssemblyName);
          const player = exports.XEngine.Generated.Web.BrowserPlayer;
          player.SetAssetBase(new URL('.', import.meta.url).href);
          player.ConfigurePlatform(navigator.language || 'en', navigator.onLine !== false);
          player.InitializeAudio('webaudio');
          player.AttachCanvas(canvas.width, canvas.height, navigator.gpu ? 1 : 0);

          let audioCtx = null;
          function ensureWebAudio() {
            if (audioCtx)
              return audioCtx;
            const Ctx = window.AudioContext || window.webkitAudioContext;
            if (!Ctx)
              return null;
            audioCtx = new Ctx({ sampleRate: 44100 });
            const processor = audioCtx.createScriptProcessor(2048, 0, 2);
            const gain = audioCtx.createGain();
            gain.gain.value = player.GetMasterVolume();
            processor.onaudioprocess = (e) => {
              player.OnAudioProcess(e.outputBuffer.length);
              const out = e.outputBuffer;
              for (let c = 0; c < out.numberOfChannels; c++)
                out.getChannelData(c).fill(0);
            };
            processor.connect(gain);
            gain.connect(audioCtx.destination);
            audioCtx.__xengineGain = gain;
            return audioCtx;
          }

          function cssPos(ev) {
            const r = canvas.getBoundingClientRect();
            return [ev.clientX - r.left, ev.clientY - r.top, canvas.clientWidth || 1, canvas.clientHeight || 1];
          }
          canvas.addEventListener('pointerdown', ev => {
            canvas.setPointerCapture(ev.pointerId);
            const ctx = ensureWebAudio();
            if (ctx && ctx.resume)
              ctx.resume();
            const p = cssPos(ev);
            player.OnPointer(0, ev.pointerId, p[0], p[1], p[2], p[3], ev.buttons, ev.pressure || 1, ev.pointerType === 'touch' ? 1 : 0);
          });
          canvas.addEventListener('pointermove', ev => {
            const p = cssPos(ev);
            player.OnPointer(1, ev.pointerId, p[0], p[1], p[2], p[3], ev.buttons, ev.pressure || 1, ev.pointerType === 'touch' ? 1 : 0);
          });
          function pointerEnd(kind, ev) {
            const p = cssPos(ev);
            player.OnPointer(kind, ev.pointerId, p[0], p[1], p[2], p[3], ev.buttons, ev.pressure || 1, ev.pointerType === 'touch' ? 1 : 0);
          }
          canvas.addEventListener('pointerup', ev => pointerEnd(2, ev));
          canvas.addEventListener('pointercancel', ev => pointerEnd(3, ev));
          canvas.addEventListener('wheel', ev => {
            const p = cssPos(ev);
            player.OnWheel(p[0], p[1], p[2], p[3], ev.deltaY || 0);
          }, { passive: true });
          window.addEventListener('keydown', ev => player.OnKey(ev.code || '', 1, ev.key || ''));
          window.addEventListener('keyup', ev => player.OnKey(ev.code || '', 0, ev.key || ''));

          window.addEventListener('resize', () => {
            syncCanvasSize();
            player.OnResize(canvas.width, canvas.height);
          });
          document.addEventListener('visibilitychange', () => {
            const visible = document.visibilityState !== 'hidden';
            player.OnVisibility(visible);
            if (!audioCtx)
              return;
            if (visible)
              audioCtx.resume();
            else
              audioCtx.suspend();
          });

          function pollGamepads() {
            if (!navigator.getGamepads) return;
            const pads = navigator.getGamepads();
            for (let i = 0; i < pads.length && i < 4; i++) {
              const pad = pads[i];
              if (!pad) continue;
              let mask = 0;
              for (let b = 0; b < pad.buttons.length && b < 16; b++)
                if (pad.buttons[b].pressed) mask |= (1 << b);
              const lt = pad.buttons[6] ? pad.buttons[6].value : 0;
              const rt = pad.buttons[7] ? pad.buttons[7].value : 0;
              player.OnGamepad(i, mask, pad.axes[0] || 0, pad.axes[1] || 0, pad.axes[2] || 0, pad.axes[3] || 0, lt, rt);
            }
          }

          function loop(timeMs) {
            pollGamepads();
            player.OnAnimationFrame(timeMs);
            if (audioCtx && audioCtx.__xengineGain)
              audioCtx.__xengineGain.gain.value = player.GetMasterVolume();
            const url = player.TakePendingOpenUrl();
            if (url) window.open(url, '_blank');
            const clip = player.TakePendingClipboardWrite();
            if (clip && navigator.clipboard && navigator.clipboard.writeText)
              navigator.clipboard.writeText(clip).catch(() => {});
            const orientationLock = player.TakePendingOrientationLock();
            if (orientationLock) {
              if (screen.orientation && screen.orientation.lock)
                screen.orientation.lock(orientationLock).catch(() => {
                  // Fullscreen-only on most browsers; the engine keeps the request as state.
                });
              else
                player.NoteScreenOrientationUnsupported();
            }
            requestAnimationFrame(loop);
          }
          requestAnimationFrame(loop);
          if (screen.orientation && screen.orientation.addEventListener) {
            const reportOrientation = () => player.ReportScreenOrientation(screen.orientation.type || '');
            screen.orientation.addEventListener('change', reportOrientation);
            reportOrientation();
          }
        } catch (err) {
          fail(err);
        }
        """;

    internal static string CreateWeChatGameJson(
        string deviceOrientation = "landscape",
        bool enableIOSHighPerformanceMode = true) =>
        $$"""
        {
          "deviceOrientation": {{System.Text.Json.JsonSerializer.Serialize(string.IsNullOrWhiteSpace(deviceOrientation) ? "landscape" : deviceOrientation)}},
          "showStatusBar": false,
          "enableIOSHighPerformanceMode": {{(enableIOSHighPerformanceMode ? "true" : "false")}},
          "subpackages": [
            {
              "name": "dotnet",
              "root": "dotnet/"
            },
            {
              "name": "cdn",
              "root": "cdn/"
            }
          ],
          "networkTimeout": {
            "request": 60000,
            "connectSocket": 60000,
            "uploadFile": 60000,
            "downloadFile": 60000
          }
        }
        """;

    /// <summary>
    /// DevTools <c>isGameApp</c> is keyed by AppID, not <c>compileType</c>.
    /// Mini-program tourist is <c>touristappid</c> (<c>gameApp: false</c>);
    /// mini-game tourist is <c>wx6ac3f5090a6b99c5</c>.
    /// </summary>
    internal const string WeChatGameTouristAppId = "wx6ac3f5090a6b99c5";

    internal static string CreateWeChatProjectConfig(string applicationLabel, string? appId = null)
    {
        string effectiveAppId = string.IsNullOrWhiteSpace(appId) ? WeChatGameTouristAppId : appId.Trim();
        bool isTourist = string.Equals(effectiveAppId, WeChatGameTouristAppId, StringComparison.Ordinal);
        return $$"""
        {
          "description": "XEngine WeChat mini-game",
          "packOptions": { "ignore": [] },
          "setting": {
            "urlCheck": false,
            "es6": false,
            "enhance": false,
            "postcss": false,
            "minified": false
          },
          "compileType": "game",
          "libVersion": "widelyUsed",
          "appid": {{System.Text.Json.JsonSerializer.Serialize(effectiveAppId)}},
          "projectname": {{System.Text.Json.JsonSerializer.Serialize(applicationLabel)}},
          "isGameTourist": {{(isTourist ? "true" : "false")}},
          "condition": {}
        }
        """;
    }

    /// <summary>
    /// WeChat requires <c>game.js</c> in every subpackage root. Boot stays in the main package.
    /// </summary>
    internal static string CreateWeChatSubpackageGameJs() =>
        """
        // WeChat requires game.js in every subpackage root. Boot stays in the main package.
        module.exports = {};
        """;

    internal static string CreateWeChatGameJs(string? cdnBaseUrl = null) =>
        CreateMiniGameGameJs(isDouyin: false, cdnBaseUrl: cdnBaseUrl);

    internal static string CreateDouyinGameJson(
        string deviceOrientation = "landscape",
        bool enableIOSHighPerformanceMode = true) =>
        $$"""
        {
          "deviceOrientation": {{System.Text.Json.JsonSerializer.Serialize(string.IsNullOrWhiteSpace(deviceOrientation) ? "landscape" : deviceOrientation)}},
          "showStatusBar": false,
          "enableIOSHighPerformanceMode": {{(enableIOSHighPerformanceMode ? "true" : "false")}},
          "subpackages": [
            {
              "name": "dotnet",
              "root": "dotnet/"
            },
            {
              "name": "cdn",
              "root": "cdn/"
            }
          ],
          "networkTimeout": {
            "request": 60000,
            "connectSocket": 60000,
            "uploadFile": 60000,
            "downloadFile": 60000
          }
        }
        """;

    internal static string CreateDouyinProjectConfig(string applicationLabel, string? appId = null)
    {
        string effectiveAppId = string.IsNullOrWhiteSpace(appId) ? "testAppId" : appId.Trim();
        return $$"""
        {
          "description": "XEngine Douyin mini-game",
          "setting": {
            "urlCheck": false,
            "es6": false,
            "minified": false
          },
          "compileType": "game",
          "appid": {{System.Text.Json.JsonSerializer.Serialize(effectiveAppId)}},
          "projectname": {{System.Text.Json.JsonSerializer.Serialize(applicationLabel)}},
          "condition": {}
        }
        """;
    }

    internal static string CreateDouyinGameJs(string? cdnBaseUrl = null) =>
        CreateMiniGameGameJs(isDouyin: true, cdnBaseUrl: cdnBaseUrl);

    /// <summary>
    /// Shared CommonJS mini-game runtime adapter for WeChat (<c>wx</c> / <c>WXWebAssembly</c>)
    /// and Douyin (<c>tt</c> / <c>TTWebAssembly</c>). Douyin omits all GPU/WebGPU shim code.
    /// </summary>
    private static string CreateMiniGameGameJs(bool isDouyin, string? cdnBaseUrl)
    {
        string api = isDouyin ? "tt" : "wx";
        string wasmApi = isDouyin ? "TTWebAssembly" : "WXWebAssembly";
        string label = isDouyin ? "Douyin" : "WeChat";
        string cdnLiteral = System.Text.Json.JsonSerializer.Serialize(cdnBaseUrl ?? string.Empty);

        string gpuBlock = isDouyin
            ? """
        // Douyin uses WebGL2 exclusively; SIMD is disabled for iOS containers.
        globalThis.__xengineHasWebGpu = false;
        """
            : """
        // GPU shim: call getGPU only after a typeof function check. No 内测 → no GPU.
        function installGpuShim() {
          globalThis.__xengineHasWebGpu = false;
          if (typeof wx.getGPU === 'function') {
            try {
              const gpu = wx.getGPU();
              globalThis.navigator = globalThis.navigator || {};
              if (gpu) {
                globalThis.navigator.gpu = gpu;
                globalThis.__xengineHasWebGpu = true;
              }
            } catch (e) {
              console.warn('[XEngine] wx.getGPU 内测 not granted:', e);
            }
          }
        }
        installGpuShim();
        """;

        string attachGpuArg = isDouyin ? "0" : "globalThis.__xengineHasWebGpu ? 1 : 0";
        string validateSimdLine = isDouyin ? "return false;" : "if (u8[i] === 0xfd) return true;";
        string maxCdnConcurrency = isDouyin ? "4" : "6";

        return $$"""
        // {{label}} mini-game adapter. Runtime wasm MUST be instantiated from a code-package
        // path ({{wasmApi}}.instantiate). Do not copy the browser fetch/ESM boot.
        // Module.canvas is the {{api}} canvas used by emscripten.
        console.warn('[XEngine] {{label}} game.js start');
        const canvas = {{api}}.createCanvas();
        {{gpuBlock}}
        let viewportCssW = 1;
        let viewportCssH = 1;
        let viewportDpr = 1;
        function sizeCanvasToWindow() {
          const info = (typeof {{api}}.getWindowInfo === 'function' ? {{api}}.getWindowInfo() : null)
            || (typeof {{api}}.getSystemInfoSync === 'function' ? {{api}}.getSystemInfoSync() : null)
            || {};
          viewportDpr = Math.min(info.pixelRatio || 1, 2);
          viewportCssW = Math.max(1, info.windowWidth || info.screenWidth || 1);
          viewportCssH = Math.max(1, info.windowHeight || info.screenHeight || 1);
          canvas.width = Math.max(1, Math.floor(viewportCssW * viewportDpr));
          canvas.height = Math.max(1, Math.floor(viewportCssH * viewportDpr));
          return info;
        }
        const initialInfo = sizeCanvasToWindow();
        console.warn('[XEngine] {{label}} canvas', canvas.width, 'x', canvas.height, 'css', viewportCssW, 'x', viewportCssH, 'dpr', viewportDpr);
        globalThis.Module = globalThis.Module || {};
        Module.canvas = canvas;
        Module.onAbort = function (what) {
          console.error('[XEngine] {{label}} wasm abort', what);
        };
        Module.printErr = function (text) {
          console.error('[XEngine] {{label}} printErr', text);
        };
        globalThis.__xengineCanvas = canvas;
        globalThis.__xengineCdnBaseUrl = {{cdnLiteral}};
        // Leave the canvas unused so emscripten can own the WebGL2 context.

        const innerAudio = {{api}}.createInnerAudioContext();
        globalThis.__xengineInnerAudio = innerAudio;
        const innerAudioPool = [];
        let webAudioCtx = null;
        function acquireInnerAudio() {
          for (let i = 0; i < innerAudioPool.length; i++) {
            if (innerAudioPool[i].__idle)
              return innerAudioPool[i];
          }
          if (innerAudioPool.length < 8) {
            const ctx = {{api}}.createInnerAudioContext();
            ctx.__idle = false;
            ctx.onEnded(function () { ctx.__idle = true; });
            ctx.onStop(function () { ctx.__idle = true; });
            ctx.onError(function () { ctx.__idle = true; });
            innerAudioPool.push(ctx);
            return ctx;
          }
          return innerAudio;
        }
        function applyInnerAudio(cmd) {
          if (!cmd) return;
          if (cmd.indexOf('play|') === 0) {
            innerAudio.src = cmd.slice(5);
            innerAudio.play();
          } else if (cmd.indexOf('oneshot|') === 0) {
            const ctx = acquireInnerAudio();
            ctx.__idle = false;
            ctx.src = cmd.slice(8);
            ctx.play();
          } else if (cmd.indexOf('volume|') === 0) {
            const v = Math.max(0, Math.min(1, parseFloat(cmd.slice(7)) || 1));
            innerAudio.volume = v;
            for (let i = 0; i < innerAudioPool.length; i++)
              innerAudioPool[i].volume = v;
          } else if (cmd.indexOf('loop|') === 0) {
            innerAudio.loop = cmd.slice(5) === '1';
          } else if (cmd === 'pause') {
            innerAudio.pause();
            for (let i = 0; i < innerAudioPool.length; i++)
              innerAudioPool[i].pause();
          } else if (cmd === 'resume') {
            if (innerAudio.src) innerAudio.play();
          } else if (cmd === 'stop') {
            innerAudio.stop();
            for (let i = 0; i < innerAudioPool.length; i++)
              innerAudioPool[i].stop();
          }
        }
        globalThis.__xengineApplyInnerAudio = applyInnerAudio;

        const fs = {{api}}.getFileSystemManager();
        const userDataRoot = ({{api}}.env && {{api}}.env.USER_DATA_PATH) ? {{api}}.env.USER_DATA_PATH : '';
        const cacheRoot = userDataRoot ? (userDataRoot + '/xengine-cache') : '';
        function ensureCacheDir() {
          if (!cacheRoot) return false;
          try { fs.accessSync(cacheRoot); return true; } catch (_) {}
          try { fs.mkdirSync(cacheRoot, true); return true; } catch (_) { return false; }
        }
        function sanitizeCacheKey(key) {
          return String(key || '').replace(/[^A-Za-z0-9._-]/g, '_');
        }

        function installHostShims() {
          installWebAssemblyShim();
          if (typeof globalThis.window === 'undefined')
            globalThis.window = globalThis;
          if (typeof globalThis.crypto === 'undefined')
            globalThis.crypto = {};
          if (typeof globalThis.crypto.subtle !== 'object' || !globalThis.crypto.subtle)
            globalThis.crypto.subtle = {};
          if (typeof globalThis.crypto.getRandomValues !== 'function') {
            globalThis.crypto.getRandomValues = function (arr) {
              if (!arr) return arr;
              for (var i = 0; i < arr.length; i++)
                arr[i] = (Math.random() * 256) | 0;
              return arr;
            };
          }
          if (typeof globalThis.addEventListener !== 'function') {
            globalThis.addEventListener = function () {};
            globalThis.removeEventListener = function () {};
          }
          const canvasOf = function () {
            return (globalThis.Module && globalThis.Module.canvas) || globalThis.__xengineCanvas || null;
          };
          if (typeof globalThis.requestAnimationFrame !== 'function') {
            globalThis.requestAnimationFrame = function (cb) {
              var c = canvasOf();
              if (c && typeof c.requestAnimationFrame === 'function')
                return c.requestAnimationFrame(cb);
              return setTimeout(function () { cb(Date.now()); }, 16);
            };
          }
          if (typeof globalThis.cancelAnimationFrame !== 'function') {
            globalThis.cancelAnimationFrame = function (id) {
              var c = canvasOf();
              if (c && typeof c.cancelAnimationFrame === 'function')
                return c.cancelAnimationFrame(id);
              clearTimeout(id);
            };
          }
          globalThis.document = {
            baseURI: 'https://xengine.local/dotnet/',
            body: { appendChild: function () {} },
            createElement: function () { return { style: {}, innerHTML: '' }; },
            querySelector: function (sel) {
              if (sel === '#canvas' || sel === 'canvas')
                return canvasOf();
              return null;
            },
            getElementById: function (id) {
              if (id === 'canvas')
                return canvasOf();
              return null;
            }
          };
          if (typeof globalThis.URL !== 'function') {
            globalThis.URL = function (path, base) {
              var p = String(path || '');
              var b = String(base || 'https://xengine.local/dotnet/');
              if (/^[a-zA-Z][a-zA-Z\d+\-.]*:/.test(p))
                this.href = p;
              else {
                var dir = b.replace(/[?#].*$/, '');
                if (dir.charAt(dir.length - 1) !== '/') {
                  var slash = dir.lastIndexOf('/');
                  dir = slash >= 0 ? dir.slice(0, slash + 1) : dir + '/';
                }
                this.href = dir + p.replace(/^\/+/, '');
              }
              this.toString = function () { return this.href; };
            };
          }
          const info = initialInfo || {};
          globalThis.navigator = globalThis.navigator || {};
          if (!globalThis.navigator.language)
            globalThis.navigator.language = info.language || 'zh';
          if (typeof globalThis.navigator.onLine === 'undefined')
            globalThis.navigator.onLine = true;
          if (!globalThis.navigator.userAgent)
            globalThis.navigator.userAgent = 'XEngine-{{label}}';
          globalThis.fetch = function packageRead(url) {
            const rel = resolveFetchedPackagePath(url);
            if (typeof rel !== 'string' || !rel)
              throw new Error('package-relative read only');
            if (/^https?:\/\//i.test(rel) || rel.indexOf('://') >= 0)
              throw new Error('package-relative read only; do not download runtime wasm');
            const data = fs.readFileSync(rel);
            return Promise.resolve({
              ok: true,
              status: 200,
              statusText: 'OK',
              url: rel,
              headers: { length: 0, get: function () { return null; } },
              arrayBuffer: function () { return Promise.resolve(data); },
              json: function () {
                const text = typeof data === 'string' ? data : new TextDecoder('utf-8').decode(data);
                return Promise.resolve(JSON.parse(text));
              },
              text: function () {
                const text = typeof data === 'string' ? data : new TextDecoder('utf-8').decode(data);
                return Promise.resolve(text);
              }
            });
          };
        }

        const SETTINGS_PREFIX = 'xengine.settings.';
        function setSettings(key, value) {
          if (typeof key !== 'string' || key.indexOf(SETTINGS_PREFIX) !== 0)
            throw new Error('v1 storage is settings keys only');
          if (typeof value === 'string' && value.length > 1024)
            throw new Error('settings value too large');
          {{api}}.setStorageSync(key, value);
        }
        function getSettings(key) {
          try { return {{api}}.getStorageSync(key); } catch (_) { return ''; }
        }
        function readPackageFile(rel) {
          return fs.readFileSync(rel);
        }
        function packageFileExists(rel) {
          try { fs.accessSync(rel); return true; } catch (_) { return false; }
        }
        // Enforce platform downloadFile concurrency cap (Douyin hard limit is 5; WeChat is 10)
        // and retry transient timeout/network failures before failing a bundle load.
        const MAX_CDN_CONCURRENCY = {{maxCdnConcurrency}};
        let activeCdnDownloads = 0;
        const pendingCdnQueue = [];
        function drainCdnQueue() {
          while (activeCdnDownloads < MAX_CDN_CONCURRENCY && pendingCdnQueue.length > 0) {
            const job = pendingCdnQueue.shift();
            activeCdnDownloads++;
            (function runJob(j) {
              {{api}}.downloadFile({
                url: j.url,
                success: function (res) {
                  activeCdnDownloads--;
                  drainCdnQueue();
                  if (res && res.statusCode === 200) { j.resolve(res.tempFilePath); return; }
                  j.reject(res || { statusCode: 0 });
                },
                fail: function (err) {
                  activeCdnDownloads--;
                  drainCdnQueue();
                  j.reject(err);
                }
              });
            })(job);
          }
        }
        function queuedDownloadFile(url) {
          return new Promise(function (resolve, reject) {
            pendingCdnQueue.push({ url: url, resolve: resolve, reject: reject });
            drainCdnQueue();
          });
        }
        function downloadCdn(url, destRel, attempt) {
          const tries = attempt || 0;
          return queuedDownloadFile(url).then(function (tempPath) {
            if (!destRel)
              return tempPath;
            try {
              fs.copyFileSync(tempPath, destRel);
              return destRel;
            } catch (_) {
              return tempPath;
            }
          }).catch(function (err) {
            const code = err && typeof err.statusCode === 'number' ? err.statusCode : 0;
            if (tries < 2 && (code === 0 || code >= 500)) {
              return new Promise(function (resolve) { setTimeout(resolve, 250 * (tries + 1)); })
                .then(function () { return downloadCdn(url, destRel, tries + 1); });
            }
            throw err;
          });
        }
        function deliverDownloadToWasm(requestId, statusCode, arrayBuffer) {
          var m = globalThis.Module || (typeof Module !== 'undefined' ? Module : null);
          if (!m || typeof m._xengine_host_download_complete !== 'function')
            return;
          if (!arrayBuffer || !arrayBuffer.byteLength) {
            m._xengine_host_download_complete(requestId | 0, statusCode | 0, 0, 0);
            return;
          }
          var u8 = arrayBuffer instanceof ArrayBuffer
            ? new Uint8Array(arrayBuffer)
            : new Uint8Array(arrayBuffer.buffer, arrayBuffer.byteOffset || 0, arrayBuffer.byteLength);
          var ptr = typeof m._xengine_host_alloc === 'function' ? m._xengine_host_alloc(u8.byteLength | 0) : 0;
          if (!ptr || !m.HEAPU8) {
            m._xengine_host_download_complete(requestId | 0, 500, 0, 0);
            return;
          }
          try {
            m.HEAPU8.set(u8, ptr);
            m._xengine_host_download_complete(requestId | 0, statusCode | 0, ptr, u8.byteLength | 0);
          } finally {
            if (typeof m._xengine_host_free === 'function')
              m._xengine_host_free(ptr);
          }
        }
        let imeKeyboardOpen = false;
        function installNativeHostBridge() {
          globalThis.__xengineHostBridge = {
            readPackageFile: function (rel) {
              try {
                if (!packageFileExists(rel))
                  return null;
                return fs.readFileSync(rel);
              } catch (_) {
                return null;
              }
            },
            readAllStorage: function (prefix) {
              if (typeof {{api}}.getStorageInfoSync !== 'function' || typeof {{api}}.getStorageSync !== 'function')
                return encodeUtf8Bytes('{}');
              try {
                var info = {{api}}.getStorageInfoSync();
                var keys = (info && info.keys) || [];
                var out = {};
                for (var i = 0; i < keys.length; i++) {
                  var k = keys[i];
                  if (typeof k !== 'string')
                    continue;
                  if (prefix && k.indexOf(prefix) !== 0)
                    continue;
                  try {
                    var v = {{api}}.getStorageSync(k);
                    if (typeof v === 'string')
                      out[k] = v;
                  } catch (_) { /* ignore unreadable key */ }
                }
                return encodeUtf8Bytes(JSON.stringify(out));
              } catch (e) {
                console.warn('[XEngine] {{label}} readAllStorage failed:', e);
                return encodeUtf8Bytes('{}');
              }
            },
            startDownload: function (requestId, url, cacheKey) {
              var cachedPath = (cacheKey && ensureCacheDir()) ? (cacheRoot + '/' + sanitizeCacheKey(cacheKey)) : '';
              if (cachedPath && packageFileExists(cachedPath)) {
                try {
                  var cached = fs.readFileSync(cachedPath);
                  Promise.resolve().then(function () {
                    deliverDownloadToWasm(requestId, 200, cached);
                  });
                  return true;
                } catch (_) { /* fall through to network download */ }
              }
              downloadCdn(url, cachedPath || '').then(function (filePath) {
                var data = fs.readFileSync(filePath);
                deliverDownloadToWasm(requestId, 200, data);
              }).catch(function (err) {
                var code = (err && err.statusCode) ? err.statusCode : 0;
                deliverDownloadToWasm(requestId, code, null);
              });
              return true;
            },
            dispatchCommand: function (kind, payload) {
              if (kind === 'audio') { applyInnerAudio(payload); return true; }
              if (kind === 'storage.set') {
                var nl = payload.indexOf('\n');
                if (nl > 0) {
                  try {
                    {{api}}.setStorageSync(payload.slice(0, nl), payload.slice(nl + 1));
                    return true;
                  } catch (e) {
                    console.warn('[XEngine] {{label}} setStorageSync failed:', e);
                    return false;
                  }
                }
                return false;
              }
              if (kind === 'storage.remove' && typeof {{api}}.removeStorageSync === 'function') {
                try { {{api}}.removeStorageSync(payload); return true; } catch (_) { return false; }
              }
              if (kind === 'storage.clear' && typeof {{api}}.getStorageInfoSync === 'function' && typeof {{api}}.removeStorageSync === 'function') {
                try {
                  var info = {{api}}.getStorageInfoSync();
                  var keys = (info && info.keys) || [];
                  for (var ki = 0; ki < keys.length; ki++) {
                    if (!payload || keys[ki].indexOf(payload) === 0)
                      {{api}}.removeStorageSync(keys[ki]);
                  }
                  return true;
                } catch (_) { return false; }
              }
              if (kind === 'vibrate.short' && typeof {{api}}.vibrateShort === 'function') {
                {{api}}.vibrateShort({ type: payload || 'medium' });
                return true;
              }
              if (kind === 'vibrate.long' && typeof {{api}}.vibrateLong === 'function') {
                {{api}}.vibrateLong({});
                return true;
              }
              if (kind === 'keepScreenOn' && typeof {{api}}.setKeepScreenOn === 'function') {
                {{api}}.setKeepScreenOn({ keepScreenOn: payload === '1' || payload === 'true' });
                return true;
              }
              if (kind === 'clipboard.set' && typeof {{api}}.setClipboardData === 'function') {
                {{api}}.setClipboardData({ data: payload });
                return true;
              }
              if (kind === 'ime.show' && typeof {{api}}.showKeyboard === 'function') {
                try {
                  {{api}}.showKeyboard({
                    defaultValue: payload || '',
                    maxLength: 256,
                    multiple: false,
                    confirmHold: false,
                    confirmType: 'done',
                    success: function () { imeKeyboardOpen = true; },
                    fail: function (err) {
                      imeKeyboardOpen = false;
                      console.warn('[XEngine] {{label}} showKeyboard failed:', err);
                    }
                  });
                  return true;
                } catch (e) {
                  console.warn('[XEngine] {{label}} showKeyboard threw:', e);
                  return false;
                }
              }
              if (kind === 'ime.hide' && typeof {{api}}.hideKeyboard === 'function') {
                imeKeyboardOpen = false;
                try { {{api}}.hideKeyboard({ fail: function () {} }); } catch (_) {}
                return true;
              }
              if (kind === 'cache.clear') {
                if (!cacheRoot) return false;
                try { fs.rmdirSync(cacheRoot, true); return true; } catch (_) { return false; }
              }
              if (kind === 'app.checkUpdate' && typeof {{api}}.getUpdateManager === 'function') {
                try {
                  var mgr = {{api}}.getUpdateManager();
                  if (mgr && typeof mgr.onUpdateReady === 'function') {
                    mgr.onUpdateReady(function () {
                      if (typeof mgr.applyUpdate === 'function') mgr.applyUpdate();
                    });
                  }
                  return true;
                } catch (_) { return false; }
              }
              return false;
            }
          };
        }
        installNativeHostBridge();

        function loadCdnSubpackage() {
          if (typeof {{api}}.loadSubpackage !== 'function')
            return;
          try {
            {{api}}.loadSubpackage({
              name: 'cdn',
              success: function () { console.log('[XEngine] {{label}} subpackage cdn ready'); },
              fail: function (err) { console.warn('[XEngine] {{label}} subpackage cdn skipped:', err); }
            });
          } catch (e) {
            console.warn('[XEngine] {{label}} subpackage cdn skipped:', e);
          }
        }

        function instantiateRuntime(path, imports) {
          if (typeof path !== 'string' || !path)
            throw new Error('{{wasmApi}} path must be a non-empty package-relative string');
          if (/^https?:\/\//i.test(path) || path.indexOf('://') >= 0)
            throw new Error('{{wasmApi}} path must be package-relative; do not fetch runtime wasm');
          const rel = path.replace(/^\/+/, '');
          const result = {{wasmApi}}.instantiate(rel, imports || {});
          if (result && typeof result.then === 'function')
            return result;
          return Promise.resolve(result);
        }
        globalThis.__xengineInstantiateWasm = instantiateRuntime;

        function resolveNativeWasmPath() {
          const candidates = ['wasm/dotnet.native.wasm.br', 'wasm/dotnet.native.wasm'];
          for (let i = 0; i < candidates.length; i++) {
            if (packageFileExists(candidates[i]))
              return candidates[i];
          }
          return null;
        }

        function wasmSourceToPackagePath(source) {
          if (typeof source === 'string') {
            const rel = source.replace(/^\/+/, '');
            if (/^https?:\/\//i.test(rel) || rel.indexOf('://') >= 0)
              throw new Error('{{wasmApi}} path must be package-relative; do not fetch runtime wasm');
            return rel;
          }
          if (source && typeof source === 'object' && typeof source.__xengineWasmPath === 'string')
            return source.__xengineWasmPath;
          const nativePath = resolveNativeWasmPath();
          if (!nativePath)
            throw new Error('missing wasm/dotnet.native.wasm.br for {{wasmApi}}.instantiate');
          return nativePath;
        }

        function wasmBytesHaveMagic(source) {
          try {
            const u8 = source instanceof ArrayBuffer
              ? new Uint8Array(source)
              : (source && source.buffer ? new Uint8Array(source.buffer, source.byteOffset || 0, source.byteLength) : null);
            return !!(u8 && u8.length >= 4 && u8[0] === 0 && u8[1] === 97 && u8[2] === 115 && u8[3] === 109);
          } catch (_) {
            return false;
          }
        }

        function installWebAssemblyShim() {
          if (typeof {{wasmApi}} !== 'object' || !{{wasmApi}})
            return;
          if (globalThis.WebAssembly && globalThis.WebAssembly.__xengineMiniGameShim)
            return;
          function compileWasm(source) {
            return Promise.resolve(new WasmModule(source));
          }
          function instantiateWasmModule(source, imports) {
            return Promise.resolve({{wasmApi}}.instantiate(wasmSourceToPackagePath(source), imports || {}));
          }
          function validateWasm(source) {
            if (typeof source === 'string' && typeof {{wasmApi}}.validate === 'function')
              return {{wasmApi}}.validate(source);
            if (typeof {{wasmApi}}.validate === 'function') {
              try { return !!{{wasmApi}}.validate(source); } catch (_) { /* path-only */ }
            }
            if (!wasmBytesHaveMagic(source))
              return false;
            const u8 = source instanceof ArrayBuffer
              ? new Uint8Array(source)
              : new Uint8Array(source.buffer, source.byteOffset || 0, source.byteLength);
            for (let i = 0; i < u8.length; i++) {
              {{validateSimdLine}}
            }
            return false;
          }
          function WasmModule(source) {
            this.__xengineWasmPath = wasmSourceToPackagePath(source);
          }
          globalThis.WebAssembly = {
            __xengineMiniGameShim: true,
            __xengineWeChatShim: true,
            compile: compileWasm,
            instantiate: instantiateWasmModule,
            validate: validateWasm,
            Module: WasmModule,
            Memory: {{wasmApi}}.Memory,
            Table: {{wasmApi}}.Table,
            Global: {{wasmApi}}.Global,
            CompileError: {{wasmApi}}.CompileError || Error,
            LinkError: {{wasmApi}}.LinkError || Error,
            RuntimeError: {{wasmApi}}.RuntimeError || Error
          };
        }

        function readUtf8PackageFile(rel) {
          const raw = fs.readFileSync(rel, 'utf8');
          return typeof raw === 'string' ? raw : new TextDecoder('utf-8').decode(raw);
        }

        function listDotnetSubpackages() {
          const names = [];
          const roots = [];
          function collectFromList(list) {
            if (!Array.isArray(list))
              return;
            for (let i = 0; i < list.length; i++) {
              const name = list[i] && list[i].name;
              if (typeof name === 'string' && name.indexOf('dotnet') === 0 && names.indexOf(name) < 0) {
                names.push(name);
                roots.push((list[i].root || (name + '/')).replace(/\\/g, '/'));
              }
            }
          }
          // Prefer assembly-map.json: Douyin strips game.json from the runtime filesystem,
          // while assembly-map.json stays readable via getFileSystemManager() on all platforms.
          try {
            const mapDoc = JSON.parse(readUtf8PackageFile('assembly-map.json'));
            collectFromList(mapDoc && mapDoc.subpackages);
          } catch (_) { /* generate-time empty pack */ }
          if (names.length === 0) {
            try {
              const cfg = JSON.parse(readUtf8PackageFile('game.json'));
              collectFromList(cfg && cfg.subpackages);
            } catch (_) { /* game.json unavailable on Douyin runtime */ }
          }
          if (names.length === 0) {
            names.push('dotnet');
            roots.push('dotnet/');
          }
          return { names: names, roots: roots };
        }

        let assemblyMapCache = null;
        function loadAssemblyMap() {
          if (assemblyMapCache)
            return assemblyMapCache;
          assemblyMapCache = {};
          try {
            const parsed = JSON.parse(readUtf8PackageFile('assembly-map.json'));
            const files = (parsed && parsed.files) || {};
            for (const key in files)
              assemblyMapCache[key] = files[key];
          } catch (_) { /* generate-time empty pack */ }
          return assemblyMapCache;
        }

        function stripAssemblyFingerprint(base) {
          const m = /^(.+)\.([A-Za-z0-9]{8,12})\.(wasm)$/i.exec(base);
          return m ? (m[1] + '.' + m[3]) : '';
        }

        function resolveFetchedPackagePath(url) {
          let s = String(url || '');
          s = s.replace(/^https:\/\/xengine\.local\//, '');
          s = s.replace(/[?#].*$/, '');
          s = s.replace(/^\/+/, '');
          if (/dotnet\.native(\.[^/]+)?\.wasm(\.br)?$/.test(s))
            return resolveNativeWasmPath() || s;
          if (/dotnet\.native(\.[^/]+)?\.js$/.test(s))
            s = 'dotnet/dotnet.native.js';
          else if (/dotnet\.runtime(\.[^/]+)?\.js$/.test(s))
            s = 'dotnet/dotnet.runtime.js';
          else if (/dotnet\.[^/]+\.js$/.test(s) && s.indexOf('dotnet.boot') < 0 && s.indexOf('dotnet.diagnostics') < 0)
            s = 'dotnet/dotnet.js';
          const base = s.split('/').pop();
          const map = loadAssemblyMap();
          if (map[base])
            return map[base];
          const unhashed = stripAssemblyFingerprint(base);
          if (unhashed && map[unhashed])
            return map[unhashed];
          if (packageFileExists(s))
            return s;
          const packs = listDotnetSubpackages().roots;
          const names = [base];
          if (unhashed && unhashed !== base)
            names.push(unhashed);
          for (let n = 0; n < names.length; n++) {
            for (let i = 0; i < packs.length; i++) {
              const candidate = packs[i] + names[n];
              if (packageFileExists(candidate))
                return candidate;
            }
            if (packageFileExists('wasm/' + names[n]))
              return 'wasm/' + names[n];
          }
          return s;
        }

        function loadOneSubpackage(name) {
          return new Promise(function (resolve) {
            let done = false;
            function finish(kind, err) {
              if (done)
                return;
              done = true;
              if (err)
                console.warn('[XEngine] {{label}} subpackage ' + name + ' ' + kind + ':', err);
              else
                console.warn('[XEngine] {{label}} subpackage ' + name + ' ' + kind);
              resolve();
            }
            if (typeof {{api}}.loadSubpackage !== 'function') {
              finish('skipped-no-api');
              return;
            }
            const timer = setTimeout(function () { finish('timeout'); }, 8000);
            try {
              {{api}}.loadSubpackage({
                name: name,
                success: function () { clearTimeout(timer); finish('ready'); },
                fail: function (err) { clearTimeout(timer); finish('skipped', err); }
              });
            } catch (e) {
              clearTimeout(timer);
              finish('skipped', e);
            }
          });
        }

        function loadCodeSubpackages() {
          const names = listDotnetSubpackages().names;
          console.warn('[XEngine] {{label}} loading code subpackages', names.join(','));
          const tasks = [];
          for (let i = 0; i < names.length; i++)
            tasks.push(loadOneSubpackage(names[i]));
          return tasks.length ? Promise.all(tasks) : Promise.resolve();
        }

        function exportKeySummary(value, depth) {
          if (!value || typeof value !== 'object' || depth < 0)
            return typeof value;
          const keys = Object.keys(value);
          if (depth === 0)
            return keys;
          const out = {};
          for (let i = 0; i < keys.length && i < 24; i++)
            out[keys[i]] = exportKeySummary(value[keys[i]], depth - 1);
          return out;
        }

        function findBrowserPlayer(exports) {
          if (!exports || typeof exports !== 'object')
            return null;
          const nested = exports.XEngine && exports.XEngine.Generated && exports.XEngine.Generated.Web
            ? exports.XEngine.Generated.Web.BrowserPlayer
            : null;
          if (nested && typeof nested.SetAssetBase === 'function')
            return nested;
          if (typeof exports.SetAssetBase === 'function' && typeof exports.AttachCanvas === 'function')
            return exports;
          const keys = Object.keys(exports);
          for (let i = 0; i < keys.length; i++) {
            const child = exports[keys[i]];
            if (child && typeof child === 'object') {
              const found = findBrowserPlayer(child);
              if (found)
                return found;
            }
          }
          return null;
        }

        function resolveMainAssemblyName(api) {
          const cfg = api && api.getConfig ? api.getConfig() : null;
          const fromConfig = cfg && cfg.mainAssemblyName;
          return fromConfig || 'My_Game.Web';
        }

        function loadPlayerExports(api) {
          const main = resolveMainAssemblyName(api);
          const names = [main];
          if (main.indexOf('.dll') < 0)
            names.push(main + '.dll');
          let chain = Promise.resolve(null);
          for (let i = 0; i < names.length; i++) {
            (function (name) {
              chain = chain.then(function (found) {
                if (found)
                  return found;
                return api.getAssemblyExports(name).then(function (exports) {
                  console.warn('[XEngine] {{label}} assembly exports', name, JSON.stringify(exportKeySummary(exports, 2)));
                  return findBrowserPlayer(exports);
                }).catch(function () {
                  return null;
                });
              });
            })(names[i]);
          }
          return chain.then(function (player) {
            if (!player)
              console.warn('[XEngine] {{label}} JSExport missing; self-host attach');
            return player;
          });
        }

        function reportInitialSafeArea() {
          var m = typeof Module !== 'undefined' ? Module : null;
          if (!m || typeof m._xengine_host_safe_area !== 'function')
            return;
          var sa = initialInfo && initialInfo.safeArea;
          if (!sa) return;
          var left = Math.max(0, Math.round((sa.left || 0) * viewportDpr));
          var top = Math.max(0, Math.round((sa.top || 0) * viewportDpr));
          var right = Math.max(0, Math.round((viewportCssW - (sa.right || viewportCssW)) * viewportDpr));
          var bottom = Math.max(0, Math.round((viewportCssH - (sa.bottom || viewportCssH)) * viewportDpr));
          m._xengine_host_safe_area(left, top, right, bottom, canvas.width, canvas.height);
        }

        function bootMonoRuntime() {
          installHostShims();
          console.warn('[XEngine] {{label}} requiring ./dotnet/dotnet.js');
          let loader = null;
          try {
            loader = require('./dotnet/dotnet.js');
          } catch (e) {
            console.warn('[XEngine] {{label}} CommonJS Mono loader missing; empty-import instantiate fallback:', e);
            return bootEmptyImportWasm();
          }
          const host = loader.dotnet || (loader.default && loader.default.dotnet) || loader;
          if (!host || typeof host.create !== 'function') {
            console.warn('[XEngine] {{label}} loader has no dotnet.create; empty-import instantiate fallback.');
            return bootEmptyImportWasm();
          }
          const nativePath = resolveNativeWasmPath();
          console.warn('[XEngine] {{label}} dotnet.create', nativePath);
          return host
            .withModuleConfig({
              canvas: canvas,
              instantiateWasm: function (imports, successCallback) {
                if (!nativePath)
                  throw new Error('missing wasm/dotnet.native.wasm.br for {{wasmApi}}.instantiate');
                console.warn('[XEngine] {{label}} instantiateWasm', nativePath);
                instantiateRuntime(nativePath, imports).then(function (result) {
                  const instance = result && result.instance ? result.instance : result;
                  const wasmModule = result && result.module;
                  console.warn('[XEngine] {{label}} instantiateWasm resolved');
                  successCallback(instance, wasmModule);
                }).catch(function (err) {
                  console.warn('[XEngine] {{label}} instantiateWasm failed:', err);
                  globalThis.__xengineWasmError = String(err);
                });
                return {};
              }
            })
            .withConfig({
              environmentVariables: {
                DOTNET_SYSTEM_GLOBALIZATION_INVARIANT: '1',
                XENGINE_CANVAS_WIDTH: String(canvas.width),
                XENGINE_CANVAS_HEIGHT: String(canvas.height),
                XENGINE_MINIGAME_PLATFORM: '{{label}}',
                XENGINE_CDN_BASE_URL: String(globalThis.__xengineCdnBaseUrl || ''),
                XENGINE_PERF_LOG: String(globalThis.__xenginePerfLog || '0')
              },
              disableIntegrityCheck: true,
              globalizationMode: 'invariant'
            })
            .create()
            .then(function (api) {
              globalThis.__xengineDotnet = api;
              if (api && api.Module) {
                api.Module.canvas = api.Module.canvas || canvas;
                globalThis.Module = api.Module;
              }
              if (typeof api.setModuleImports === 'function') {
                api.setModuleImports('xengine', {
                  log: function (msg) { console.warn('[XEngine] {{label}} C#', msg); }
                });
              }
              const main = resolveMainAssemblyName(api);
              silenceNativeMagentaPump();
              console.warn('[XEngine] {{label}} runMain', main);
              const run = api.runMain ? api.runMain(main, []) : Promise.resolve();
              return run.then(function (code) {
                console.warn('[XEngine] {{label}} runMain done', code);
                reportInitialSafeArea();
                return loadPlayerExports(api);
              }).then(function (player) {
                if (player) {
                  player.SetAssetBase('package:');
                  bindPlayerHooks(player);
                }
                globalThis.__xengineMonoReady = true;
                silenceNativeMagentaPump();
                console.warn('[XEngine] {{label}} Mono path boot ok');
                if (!player && typeof Module !== 'undefined' && typeof Module._xengine_webgl2_clear_rgba8 === 'function')
                  console.warn('[XEngine] {{label}} present fallback');
                return api;
              });
            })
            .catch(function (err) {
              console.warn('[XEngine] {{label}} Mono path boot failed:', err);
              globalThis.__xengineWasmError = String(err);
              return null;
            });
        }

        function bootEmptyImportWasm() {
          const runtimePath = resolveNativeWasmPath();
          if (!runtimePath) {
            console.warn('[XEngine] {{label}} package has no wasm/dotnet.native.wasm.br; instantiate deferred until publish copies it.');
            return Promise.resolve(null);
          }
          return instantiateRuntime(runtimePath, {}).then(function (result) {
            globalThis.__xengineWasmModule = result;
            console.log('[XEngine] {{wasmApi}}.instantiate ok', runtimePath);
            return result;
          }).catch(function (err) {
            console.warn('[XEngine] {{wasmApi}}.instantiate failed (Mono import object / native bridge boot still incomplete):', err);
            globalThis.__xengineWasmError = String(err);
            return null;
          });
        }

        function bootNativeWasm() {
          console.warn('[XEngine] {{label}} boot start');
          return loadCodeSubpackages().then(function () {
            return bootMonoRuntime();
          }).catch(function (err) {
            console.warn('[XEngine] {{label}} bootNativeWasm failed:', err);
            globalThis.__xengineWasmError = String(err);
            return null;
          });
        }

        function bindPlayerHooks(player) {
          if (!player)
            return;
          globalThis.__xengineOnVisibility = function (visible) { player.OnVisibility(visible); };
          globalThis.__xengineOnAnimationFrame = function (t) { player.OnAnimationFrame(t); };
          globalThis.__xengineOnTouch = function (kind, id, x, y, w, h, buttons, pressure) {
            player.OnPointer(kind, id, x, y, w, h, buttons, pressure, 1);
          };
          globalThis.__xengineTakeInnerAudio = function () { return player.TakePendingInnerAudio(); };
          globalThis.__xengineTakeStorage = function () { return player.TakePendingStorageWrite(); };
          try {
            const info = initialInfo || {};
            player.ConfigurePlatform(info.language || 'zh', true);
            player.InitializeAudio('inner');
            player.AttachCanvas(canvas.width, canvas.height, {{attachGpuArg}});
          } catch (e) {
            console.warn('[XEngine] {{label}} player attach skipped:', e);
          }
        }

        let loopRunning = false;
        let rafId = 0;
        let lastFrameMs = 0;
        function isNativeHostReady() {
          var m = typeof Module !== 'undefined' ? Module : null;
          return !!(m && typeof m._xengine_host_is_ready === 'function' && m._xengine_host_is_ready());
        }
        function drainHost() {
          if (globalThis.__xengineTakeInnerAudio)
            applyInnerAudio(globalThis.__xengineTakeInnerAudio());
          const packed = globalThis.__xengineTakeStorage && globalThis.__xengineTakeStorage();
          if (typeof packed === 'string') {
            const i = packed.indexOf('\n');
            if (i > 0)
              setSettings(packed.slice(0, i), packed.slice(i + 1));
          }
        }
        function scheduleFrame(cb) {
          // Yield a short macrotask while CDN downloads are active so heavy WebGL2 frames
          // on single-threaded no-SIMD WASM do not starve mini-game downloadFile IPC callbacks.
          if (activeCdnDownloads > 0)
            return setTimeout(function () { cb(Date.now()); }, 20);
          if (canvas && typeof canvas.requestAnimationFrame === 'function')
            return canvas.requestAnimationFrame(cb);
          if (typeof requestAnimationFrame === 'function')
            return requestAnimationFrame(cb);
          return setTimeout(function () { cb(Date.now()); }, 16);
        }
        function silenceNativeMagentaPump() {
          var m = typeof Module !== 'undefined' ? Module : null;
          if (!m || typeof m._xengine_webgl2_on_native_frame !== 'function' || m.__xengineNoMagenta)
            return;
          m.__xengineNoMagenta = true;
          m._xengine_webgl2_on_native_frame = function () {
            if (typeof globalThis.__xengineManagedTick === 'function')
              globalThis.__xengineManagedTick();
          };
          console.warn('[XEngine] {{label}} native magenta pump silenced');
        }
        function presentFallback() {
          if (globalThis.__xengineMonoReady)
            return;
          var m = typeof Module !== 'undefined' ? Module : null;
          if (m && typeof m._xengine_webgl2_clear_rgba8 === 'function')
            m._xengine_webgl2_clear_rgba8(255, 0, 255, 255);
        }
        function loop(timeMs) {
          if (!loopRunning)
            return;
          silenceNativeMagentaPump();
          const now = typeof timeMs === 'number' && timeMs > 0 ? timeMs : Date.now();
          const dtMs = lastFrameMs > 0 ? Math.max(0, Math.min(250, now - lastFrameMs)) : 16.6667;
          lastFrameMs = now;
          if (isNativeHostReady() && typeof Module._xengine_host_tick === 'function')
            Module._xengine_host_tick(dtMs);
          else if (globalThis.__xengineOnAnimationFrame)
            globalThis.__xengineOnAnimationFrame(now);
          else
            presentFallback();
          drainHost();
          rafId = scheduleFrame(loop);
        }
        function startLoop() {
          if (loopRunning)
            return;
          loopRunning = true;
          lastFrameMs = 0;
          rafId = scheduleFrame(loop);
        }
        function stopLoop() {
          loopRunning = false;
          if (typeof cancelAnimationFrame === 'function' && rafId)
            cancelAnimationFrame(rafId);
          rafId = 0;
        }

        {{api}}.onShow(function () {
          if (isNativeHostReady() && typeof Module._xengine_host_visibility === 'function')
            Module._xengine_host_visibility(1);
          else if (globalThis.__xengineOnVisibility)
            globalThis.__xengineOnVisibility(true);
          applyInnerAudio('resume');
          startLoop();
        });
        {{api}}.onHide(function () {
          stopLoop();
          if (isNativeHostReady() && typeof Module._xengine_host_visibility === 'function')
            Module._xengine_host_visibility(0);
          else if (globalThis.__xengineOnVisibility)
            globalThis.__xengineOnVisibility(false);
          innerAudio.pause();
          applyInnerAudio('pause');
        });
        if (typeof {{api}}.onWindowResize === 'function') {
          {{api}}.onWindowResize(function (res) {
            if (res && res.windowWidth && res.windowHeight) {
              viewportCssW = Math.max(1, res.windowWidth);
              viewportCssH = Math.max(1, res.windowHeight);
              canvas.width = Math.max(1, Math.floor(viewportCssW * viewportDpr));
              canvas.height = Math.max(1, Math.floor(viewportCssH * viewportDpr));
            } else {
              sizeCanvasToWindow();
            }
            if (isNativeHostReady() && typeof Module._xengine_host_resize === 'function')
              Module._xengine_host_resize(canvas.width, canvas.height);
          });
        }
        if (typeof {{api}}.onMemoryWarning === 'function') {
          {{api}}.onMemoryWarning(function (res) {
            const level = (res && typeof res.level === 'number') ? res.level : 0;
            console.warn('[XEngine] {{label}} memory warning level', level);
            if (isNativeHostReady() && typeof Module._xengine_host_memory_warning === 'function')
              Module._xengine_host_memory_warning(level);
          });
        }
        if (typeof {{api}}.onAudioInterruptionBegin === 'function') {
          {{api}}.onAudioInterruptionBegin(function () { applyInnerAudio('pause'); });
        }
        if (typeof {{api}}.onAudioInterruptionEnd === 'function') {
          {{api}}.onAudioInterruptionEnd(function () { applyInnerAudio('resume'); });
        }

        function forwardTouch(kind, e) {
          const list = (e && (e.changedTouches || e.touches)) || [];
          const w = viewportCssW;
          const h = viewportCssH;
          const nativeReady = isNativeHostReady() && typeof Module._xengine_host_pointer === 'function';
          const jsFn = globalThis.__xengineOnTouch;
          if (!nativeReady && !jsFn)
            return;
          for (let i = 0; i < list.length; i++) {
            const t = list[i];
            const id = t.identifier | 0;
            const x = t.clientX || 0;
            const y = t.clientY || 0;
            const force = t.force || 1;
            if (nativeReady)
              Module._xengine_host_pointer(kind, id, x, y, w, h, 1, force, 1);
            else
              jsFn(kind, id, x, y, w, h, 1, force);
          }
        }
        {{api}}.onTouchStart(e => forwardTouch(0, e));
        {{api}}.onTouchMove(e => forwardTouch(1, e));
        {{api}}.onTouchEnd(e => forwardTouch(2, e));
        {{api}}.onTouchCancel(e => forwardTouch(3, e));

        function encodeUtf8Bytes(str) {
          if (typeof TextEncoder === 'function')
            return new TextEncoder().encode(str);
          const out = [];
          for (let i = 0; i < str.length; i++) {
            let c = str.charCodeAt(i);
            if (c < 0x80) {
              out.push(c);
            } else if (c < 0x800) {
              out.push(0xc0 | (c >> 6), 0x80 | (c & 0x3f));
            } else if ((c & 0xfc00) === 0xd800 && i + 1 < str.length && (str.charCodeAt(i + 1) & 0xfc00) === 0xdc00) {
              c = 0x10000 + ((c & 0x3ff) << 10) + (str.charCodeAt(++i) & 0x3ff);
              out.push(0xf0 | (c >> 18), 0x80 | ((c >> 12) & 0x3f), 0x80 | ((c >> 6) & 0x3f), 0x80 | (c & 0x3f));
            } else {
              out.push(0xe0 | (c >> 12), 0x80 | ((c >> 6) & 0x3f), 0x80 | (c & 0x3f));
            }
          }
          return new Uint8Array(out);
        }
        function forwardImeInput(value, confirmed) {
          var m = globalThis.Module || (typeof Module !== 'undefined' ? Module : null);
          if (!isNativeHostReady() || !m || typeof m._xengine_host_ime_input !== 'function')
            return;
          var text = typeof value === 'string' ? value : '';
          var bytes = encodeUtf8Bytes(text);
          if (bytes.byteLength === 0) {
            m._xengine_host_ime_input(0, 0, confirmed ? 1 : 0);
            return;
          }
          var ptr = typeof m._xengine_host_alloc === 'function' ? m._xengine_host_alloc(bytes.byteLength | 0) : 0;
          if (!ptr || !m.HEAPU8)
            return;
          try {
            m.HEAPU8.set(bytes, ptr);
            m._xengine_host_ime_input(ptr, bytes.byteLength | 0, confirmed ? 1 : 0);
          } finally {
            if (typeof m._xengine_host_free === 'function')
              m._xengine_host_free(ptr);
          }
        }
        if (typeof {{api}}.onKeyboardInput === 'function') {
          {{api}}.onKeyboardInput(function (res) {
            forwardImeInput(res && res.value, false);
          });
        }
        if (typeof {{api}}.onKeyboardConfirm === 'function') {
          {{api}}.onKeyboardConfirm(function (res) {
            imeKeyboardOpen = false;
            forwardImeInput(res && res.value, true);
          });
        }
        if (typeof {{api}}.onKeyboardComplete === 'function') {
          {{api}}.onKeyboardComplete(function (res) {
            imeKeyboardOpen = false;
            forwardImeInput(res && res.value, true);
          });
        }

        loadCdnSubpackage();
        bootNativeWasm();
        startLoop();

        module.exports = {
          instantiateRuntime,
          bootNativeWasm,
          canvas,
          innerAudio,
          setSettings,
          getSettings,
          readPackageFile,
          downloadCdn,
          bindPlayerHooks,
          startLoop,
          stopLoop
        };
        """;
    }

    private static string Xml(string value)
    {
        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
    }
}
