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

    // JS promises cannot resolve while Mono is synchronously attaching a canvas.
    // Resolve both asynchronous requests first, then import the native handles from emdawn.
    internal const string PrepareWebGpu = """
        function xengineHasTextureFeature(owner, name) {
          try {
            return !!(owner && owner.features && typeof owner.features.has === 'function' && owner.features.has(name));
          } catch (_) {
            return false;
          }
        }
        function xengineEnabledTexture(name) {
          const pair = globalThis.__xengineWebGpu;
          return xengineHasTextureFeature(pair && pair.device, name) ? '1' : '0';
        }
        function xenginePrepareWebGpu(gpu) {
          globalThis.__xengineHasWebGpu = false;
          globalThis.__xengineWebGpu = null;
          if (!gpu || typeof gpu.requestAdapter !== 'function')
            return Promise.resolve(false);
          return Promise.resolve().then(function () {
            return gpu.requestAdapter({ powerPreference: 'high-performance' });
          }).then(async function (adapter) {
            if (!adapter || typeof adapter.requestDevice !== 'function')
              throw new Error('No WebGPU adapter');
            const requiredFeatures = ['texture-compression-etc2', 'texture-compression-astc']
              .filter(function (name) { return xengineHasTextureFeature(adapter, name); });
            let device;
            if (requiredFeatures.length) {
              try {
                device = await adapter.requestDevice({ requiredFeatures });
              } catch (_) {
                // A failed request can consume the adapter. Keep WebGPU on
                // hosts that advertise a feature but reject the descriptor.
                adapter = await gpu.requestAdapter({ powerPreference: 'high-performance' });
                if (!adapter) throw new Error('No WebGPU adapter on retry');
                device = await adapter.requestDevice();
              }
            } else {
              device = await adapter.requestDevice();
            }
            if (!device || !device.queue)
              throw new Error('No WebGPU device');
            if (device.addEventListener)
              device.addEventListener('uncapturederror', function (event) {
                console.error('[XEngine] WebGPU validation:', event.error.message);
              });
            if (device.lost && device.lost.then)
              device.lost.then(function (info) { console.warn('[XEngine] WebGPU device lost:', info.message); });
            globalThis.__xengineWebGpu = { adapter: adapter, device: device };
            globalThis.__xengineHasWebGpu = true;
            return true;
          }).catch(function (error) {
            console.warn('[XEngine] WebGPU unavailable, using WebGL2:', error);
            return false;
          });
        }

        """;

    internal static string CreateBrowserMainJs(bool enableWebGpu = true) =>
        PrepareWebGpu + "\n" + """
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
          const ready = await xenginePrepareWebGpu(__XENGINE_WEBGPU__ ? navigator.gpu : null);
          // Keep desktop browsers distinct from mini-games and handheld browsers
          // when choosing rendering budgets. A touchscreen alone does not imply a phone.
          const handheld = navigator.userAgentData?.mobile === true ||
            /Android|iPhone|iPad|iPod|Mobile/i.test(navigator.userAgent || '') ||
            (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
          const deviceClass = handheld ? 'mobile' : 'desktop';
          const { getAssemblyExports, getConfig, runMain } = await dotnet
            .withModuleConfig({ canvas })
            .withDiagnosticTracing(false)
            .withConfig({ environmentVariables: { DOTNET_SYSTEM_GLOBALIZATION_INVARIANT: '1',
              XENGINE_WEBGPU_ETC2: xengineEnabledTexture('texture-compression-etc2'),
              XENGINE_WEBGPU_ASTC: xengineEnabledTexture('texture-compression-astc'),
              XENGINE_WEB_DEVICE_CLASS: deviceClass,
              XENGINE_WEB_MEMORY_MIB: String(Math.max(0, Math.trunc((navigator.deviceMemory || 0) * 1024))) } })
            .create();

          await runMain();
          const exports = await getAssemblyExports(getConfig().mainAssemblyName);
          const player = exports.XEngine.Generated.Web.BrowserPlayer;
          // The renderer and the scene loader open their offline data synchronously.
          // Mount the same indexed package emitted by the build before attaching the
          // canvas. Fetch asynchronously here rather than blocking the browser thread.
          const base = new URL('.', import.meta.url);
          const index = await fetch(new URL('package-index.json', base));
          if (index.ok) {
            const manifest = await index.json();
            const useMobile = handheld && Array.isArray(manifest.mobileContent);
            const selected = useMobile
              ? manifest.files.filter(p => !p.startsWith('Content/')).concat(manifest.mobileContent)
              : manifest.files;
            // The selected package index still inventories every payload. Virtual geometry and
            // texture detail are fetched by the renderer only when a view requests them.
            const files = selected.filter(p => !p.startsWith('Content/WorldPages/'));
            const pageRoot = useMobile ? new URL('mobile/', base) : base;
            player.SetAssetBase(files.length === selected.length ? 'package:' : 'package:' + pageRoot.href);
            let nextFile = 0;
            async function loadPackageFiles() {
              while (nextFile < files.length) {
                const path = files[nextFile++];
                const source = useMobile && path.startsWith('Content/') ? 'mobile/' + path : path;
                const url = new URL(source.split('/').map(encodeURIComponent).join('/'), base);
                const response = await fetch(url);
                if (!response.ok)
                  throw new Error('Failed to fetch ' + path + ' (' + response.status + ')');
                const bytes = new Uint8Array(await response.arrayBuffer());
                if (bytes.length < 1024 * 1024 || typeof player.BeginPackageFile !== 'function') {
                  player.InstallPackageFile(path, bytes);
                  continue;
                }
                // All awaits precede the borrow. Parallel fetches must never
                // overlap a live memory view or publish a partial asset.
                const view = player.BeginPackageFile(bytes.length);
                let copied = false;
                try {
                  view.set(bytes);
                  copied = true;
                } finally {
                  try { view.dispose(); }
                  finally { player.EndPackageFile(copied ? path : ''); }
                }
              }
            }
            await Promise.all(Array.from({ length: Math.min(4, files.length) }, loadPackageFiles));
          } else if (index.status === 404) {
            player.SetAssetBase(base.href);
          } else {
            throw new Error('Failed to load package-index.json (' + index.status + ')');
          }
          player.ConfigurePlatform(navigator.language || 'en', navigator.onLine !== false);
          player.InitializeAudio('webaudio');
          player.AttachCanvas(canvas.width, canvas.height, ready ? 1 : 0);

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
        """.Replace("__XENGINE_WEBGPU__", enableWebGpu ? "true" : "false", StringComparison.Ordinal);

    internal static string CreateWeChatGameJson(
        string deviceOrientation = "landscape",
        bool enableIOSHighPerformanceMode = true,
        int downloadTimeoutMs = MiniGamePlatformRegistry.DefaultMiniGameDownloadTimeoutMs)
    {
        int effectiveDownloadTimeout = downloadTimeoutMs > 0
            ? downloadTimeoutMs
            : MiniGamePlatformRegistry.DefaultMiniGameDownloadTimeoutMs;
        return $$"""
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
            "downloadFile": {{effectiveDownloadTimeout}}
          }
        }
        """;
    }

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
        // Mini-game subpackage root entry. Boot stays in the main package.
        module.exports = {};
        """;

    internal static string CreateWeChatGameJs(string? cdnBaseUrl = null)
    {
        _ = cdnBaseUrl;
        return MiniGameBootTemplate.CreateEntryGameJs(MiniGamePlatformRegistry.WeChat);
    }

    internal static string CreateDouyinGameJson(
        string deviceOrientation = "landscape",
        bool enableIOSHighPerformanceMode = true,
        int downloadTimeoutMs = MiniGamePlatformRegistry.DefaultMiniGameDownloadTimeoutMs)
    {
        int effectiveDownloadTimeout = downloadTimeoutMs > 0
            ? downloadTimeoutMs
            : MiniGamePlatformRegistry.DefaultMiniGameDownloadTimeoutMs;
        return $$"""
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
            "downloadFile": {{effectiveDownloadTimeout}}
          }
        }
        """;
    }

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

    internal static string CreateDouyinGameJs(string? cdnBaseUrl = null)
    {
        _ = cdnBaseUrl;
        return MiniGameBootTemplate.CreateEntryGameJs(MiniGamePlatformRegistry.Douyin);
    }

    /// <summary>
    /// Writes the modular mini-game host files (<c>game.js</c>, <c>pal/xengine-pal.js</c>,
    /// <c>xengine-cache-manager.js</c>, <c>xengine-minigame-boot.js</c>, and optional
    /// <c>first-screen.js</c>) into <paramref name="miniGameDirectory"/>.
    /// </summary>
    internal static void WriteMiniGameHostFiles(
        string miniGameDirectory,
        MiniGamePlatformDescriptor descriptor,
        string? cdnBaseUrl = null,
        float maxDpr = 0f,
        MiniGameSplashOptions? splash = null,
        string? projectRoot = null,
        long maxLocalCacheBytes = MiniGameCacheAndDownloaderTemplate.DefaultMaxLocalCacheBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(miniGameDirectory);
        ArgumentNullException.ThrowIfNull(descriptor);

        var utf8NoBom = new System.Text.UTF8Encoding(false);
        string palPath = System.IO.Path.Combine(miniGameDirectory, "pal", "xengine-pal.js");
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(palPath)!);
        System.IO.File.WriteAllText(
            palPath,
            MiniGamePalTemplates.CreatePalJs(descriptor, cdnBaseUrl, maxDpr).Replace("\r\n", "\n"),
            utf8NoBom);
        System.IO.File.WriteAllText(
            System.IO.Path.Combine(miniGameDirectory, MiniGameCacheAndDownloaderTemplate.CacheManagerRelativePath),
            MiniGameCacheAndDownloaderTemplate.CreateCacheManagerJs(maxLocalCacheBytes).Replace("\r\n", "\n"),
            utf8NoBom);
        System.IO.File.WriteAllText(
            System.IO.Path.Combine(miniGameDirectory, MiniGameBootTemplate.BootRelativePath),
            MiniGameBootTemplate.CreateSharedBootJs().Replace("\r\n", "\n"),
            utf8NoBom);
        System.IO.File.WriteAllText(
            System.IO.Path.Combine(miniGameDirectory, "game.js"),
            MiniGameBootTemplate.CreateEntryGameJs(descriptor).Replace("\r\n", "\n"),
            utf8NoBom);

        string firstScreenPath = System.IO.Path.Combine(miniGameDirectory, MiniGameFirstScreenTemplate.FirstScreenRelativePath);
        MiniGameSplashOptions effectiveSplash = MiniGameFirstScreenTemplate.StageSplashAssets(
            miniGameDirectory,
            projectRoot,
            splash);
        if (effectiveSplash.Enabled)
        {
            System.IO.File.WriteAllText(
                firstScreenPath,
                MiniGameFirstScreenTemplate.CreateFirstScreenJs(effectiveSplash).Replace("\r\n", "\n"),
                utf8NoBom);
        }
        else if (System.IO.File.Exists(firstScreenPath))
        {
            System.IO.File.Delete(firstScreenPath);
        }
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
