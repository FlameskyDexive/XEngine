// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Editor.Build.Web;

/// <summary>
/// Generates the platform-agnostic mini-game runtime boot core (<c>xengine-minigame-boot.js</c>)
/// and the thin per-platform <c>game.js</c> entry. All container APIs flow through
/// <c>globalThis.__xenginePal</c> produced by <see cref="MiniGamePalTemplates"/>.
/// </summary>
internal static class MiniGameBootTemplate
{
    internal const string BootRelativePath = "xengine-minigame-boot.js";

    internal static string CreateEntryGameJs(MiniGamePlatformDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        string label = descriptor.DisplayName;
        return $$"""
            // {{label}} mini-game entry (PAL + shared boot core).
            console.warn('[XEngine] {{label}} game.js start');
            const pal = require('./pal/xengine-pal.js');
            const boot = require('./xengine-minigame-boot.js');
            let activeBoot = null;
            pal.scheduleBoot(function () {
              activeBoot = boot.start(pal);
              globalThis.__xengineBoot = activeBoot;
            });
            module.exports = activeBoot || boot;
            """;
    }

    internal static string CreateSharedBootJs() =>
        WebHostTemplates.PrepareWebGpu + "\n" + """
        // XEngine shared mini-game runtime boot core.
        // Platform-agnostic: communicates with the container exclusively via pal (pal/xengine-pal.js).
        // Runtime wasm MUST be instantiated from a code-package path; never fetch runtime wasm.

        function start(pal) {
          const P = pal || globalThis.__xenginePal || require('./pal/xengine-pal.js');
          const label = P.platformLabel || 'MiniGame';
          const wasmApiName = P.wasmApiName || 'WebAssembly';

          const canvas = P.createCanvas();
          P.installGpuShim();

          let viewportCssW = 1;
          let viewportCssH = 1;
          let viewportDpr = 1;
          let initialInfo = {};
          function sizeCanvasToWindow(overrideW, overrideH) {
            const sized = P.sizeCanvas(canvas, overrideW, overrideH);
            viewportCssW = sized.cssWidth;
            viewportCssH = sized.cssHeight;
            viewportDpr = sized.dpr;
            initialInfo = sized.info || {};
            return initialInfo;
          }
          sizeCanvasToWindow();
          console.warn('[XEngine] ' + label + ' canvas', canvas.width, 'x', canvas.height, 'css', viewportCssW, 'x', viewportCssH, 'dpr', viewportDpr);

          // Optional zero-dependency WebGL2/WebGL1 first-screen splash (auto-bypasses when WebGPU is active).
          let splash = null;
          try {
            if (P.fileExists('first-screen.js')) {
              const firstScreenMod = require('./first-screen.js');
              if (firstScreenMod && typeof firstScreenMod.start === 'function')
                splash = firstScreenMod.start(canvas, P);
            }
          } catch (e) {
            console.warn('[XEngine] ' + label + ' first-screen skipped:', e);
            splash = null;
          }
          globalThis.__xengineFirstScreen = splash;
          function reportSplashProgress(value, stage) {
            if (splash && typeof splash.setProgress === 'function')
              splash.setProgress(value, stage);
          }
          function endSplash() {
            if (splash && typeof splash.end === 'function')
              splash.end();
          }
          reportSplashProgress(0.05, 'boot');

          globalThis.Module = globalThis.Module || {};
          Module.canvas = canvas;
          Module.onAbort = function (what) {
            globalThis.__xengineWasmError = String(what);
            console.error('[XEngine] ' + label + ' wasm abort', what);
          };
          Module.printErr = function (text) {
            console.error('[XEngine] ' + label + ' printErr', text);
          };
          globalThis.__xengineCanvas = canvas;
          globalThis.__xengineCdnBaseUrl = P.cdnBaseUrl || '';

          const innerAudio = P.createInnerAudioContext();
          globalThis.__xengineInnerAudio = innerAudio;
          const webAudioSfxCtx = (typeof P.createWebAudioContext === 'function') ? P.createWebAudioContext() : null;
          let maxAudioChannels = 10;
          let obeyMuteSwitch = true;
          let masterAudioVolume = 1;
          let audioStolenCount = 0;
          let audioPlaySeq = 0;
          const innerAudioPool = [];
          function syncAudioStats() {
            let activeVoices = 0;
            for (let i = 0; i < innerAudioPool.length; i++) {
              if (!innerAudioPool[i].__idle) activeVoices++;
            }
            globalThis.__xengineAudioStats = {
              maxChannels: maxAudioChannels,
              poolSize: innerAudioPool.length,
              activeVoices: activeVoices,
              stolenCount: audioStolenCount,
              obeyMuteSwitch: obeyMuteSwitch,
              hasWebAudioSfx: !!webAudioSfxCtx
            };
          }
          function applyMuteSwitchFlag(ctx) {
            if (!ctx) return;
            try { ctx.obeyMuteSwitch = obeyMuteSwitch; } catch (_) {}
          }
          applyMuteSwitchFlag(innerAudio);
          if (typeof P.setInnerAudioOption === 'function')
            P.setInnerAudioOption({ obeyMuteSwitch: obeyMuteSwitch });

          function acquireInnerAudio() {
            for (let i = 0; i < innerAudioPool.length; i++) {
              if (innerAudioPool[i].__idle)
                return innerAudioPool[i];
            }
            if (innerAudioPool.length < maxAudioChannels) {
              const ctx = P.createInnerAudioContext();
              ctx.__idle = false;
              ctx.__startedSeq = 0;
              ctx.volume = masterAudioVolume;
              applyMuteSwitchFlag(ctx);
              ctx.onEnded(function () { ctx.__idle = true; syncAudioStats(); });
              ctx.onStop(function () { ctx.__idle = true; syncAudioStats(); });
              ctx.onError(function () { ctx.__idle = true; syncAudioStats(); });
              innerAudioPool.push(ctx);
              return ctx;
            }
            // LRU voice stealing: reclaim the oldest playing SFX channel to avoid iOS AVAudioSession exhaustion.
            let victim = innerAudioPool[0] || innerAudio;
            for (let i = 1; i < innerAudioPool.length; i++) {
              if ((innerAudioPool[i].__startedSeq || 0) < (victim.__startedSeq || 0))
                victim = innerAudioPool[i];
            }
            try { victim.stop(); } catch (_) {}
            audioStolenCount++;
            return victim;
          }
          function applyInnerAudio(cmd) {
            if (!cmd) return;
            if (cmd.indexOf('play|') === 0) {
              applyMuteSwitchFlag(innerAudio);
              innerAudio.src = cmd.slice(5);
              innerAudio.play();
            } else if (cmd.indexOf('oneshot|') === 0) {
              const ctx = acquireInnerAudio();
              ctx.__idle = false;
              ctx.__startedSeq = ++audioPlaySeq;
              ctx.volume = masterAudioVolume;
              applyMuteSwitchFlag(ctx);
              ctx.src = cmd.slice(8);
              ctx.play();
            } else if (cmd.indexOf('volume|') === 0) {
              const v = Math.max(0, Math.min(1, parseFloat(cmd.slice(7)) || 1));
              masterAudioVolume = v;
              innerAudio.volume = v;
              for (let i = 0; i < innerAudioPool.length; i++)
                innerAudioPool[i].volume = v;
            } else if (cmd.indexOf('loop|') === 0) {
              innerAudio.loop = cmd.slice(5) === '1';
            } else if (cmd.indexOf('maxChannels|') === 0) {
              const cap = parseInt(cmd.slice(12), 10);
              if (cap > 0) {
                maxAudioChannels = Math.max(1, Math.min(32, cap));
                while (innerAudioPool.length > maxAudioChannels) {
                  const extra = innerAudioPool.pop();
                  try { extra.stop(); } catch (_) {}
                }
              }
            } else if (cmd.indexOf('obeyMuteSwitch|') === 0) {
              obeyMuteSwitch = cmd.slice(15) !== '0';
              applyMuteSwitchFlag(innerAudio);
              for (let i = 0; i < innerAudioPool.length; i++)
                applyMuteSwitchFlag(innerAudioPool[i]);
              if (typeof P.setInnerAudioOption === 'function')
                P.setInnerAudioOption({ obeyMuteSwitch: obeyMuteSwitch });
            } else if (cmd === 'pause') {
              innerAudio.pause();
              for (let i = 0; i < innerAudioPool.length; i++)
                innerAudioPool[i].pause();
            } else if (cmd === 'resume') {
              if (innerAudio.src) innerAudio.play();
            } else if (cmd === 'stop') {
              innerAudio.stop();
              for (let i = 0; i < innerAudioPool.length; i++) {
                innerAudioPool[i].__idle = true;
                innerAudioPool[i].stop();
              }
            }
            syncAudioStats();
          }
          syncAudioStats();
          globalThis.__xengineApplyInnerAudio = applyInnerAudio;

          // Load dedicated download scheduler + USER_DATA_PATH LRU disk cache manager.
          let cacheMgr = null;
          try {
            const cacheMod = require('./xengine-cache-manager.js');
            if (cacheMod && typeof cacheMod.createManager === 'function')
              cacheMgr = cacheMod.createManager(P, { maxConcurrency: P.maxCdnConcurrency || 6 });
          } catch (e) {
            console.warn('[XEngine] ' + label + ' cache manager unavailable:', e);
            cacheMgr = null;
          }
          globalThis.__xengineCacheManager = cacheMgr;

          const userDataRoot = P.userDataPath || '';
          const cacheRoot = (cacheMgr && cacheMgr.cacheRoot) || (userDataRoot ? (userDataRoot + '/xengine-cache') : '');
          function ensureCacheDir() {
            if (!cacheRoot) return false;
            if (P.fileExists(cacheRoot)) return true;
            try { P.mkdirSync(cacheRoot, true); return true; } catch (_) { return false; }
          }
          function sanitizeCacheKey(key) {
            return String(key || '').replace(/[^A-Za-z0-9._-]/g, '_');
          }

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

          const startupBundles = Object.create(null);
          function packageFileExists(rel) {
            if (startupBundles[rel]) return true;
            return P.fileExists(rel);
          }
          function readPackageFile(rel) {
            return P.readFileSync(startupBundles[rel] || rel);
          }
          function readUtf8PackageFile(rel) {
            const raw = P.readFileSync(rel, 'utf8');
            return typeof raw === 'string' ? raw : new TextDecoder('utf-8').decode(raw);
          }

          const SETTINGS_PREFIX = 'xengine.settings.';
          function setSettings(key, value) {
            if (typeof key !== 'string' || key.indexOf(SETTINGS_PREFIX) !== 0)
              throw new Error('v1 storage is settings keys only');
            if (typeof value === 'string' && value.length > 1024)
              throw new Error('settings value too large');
            P.setStorageSync(key, value);
          }
          function getSettings(key) {
            try { return P.getStorageSync(key); } catch (_) { return ''; }
          }

          // Enforce platform downloadFile concurrency cap and retry transient network errors.
          const MAX_CDN_CONCURRENCY = P.maxCdnConcurrency || 6;
          let activeCdnDownloads = 0;
          const pendingCdnQueue = [];
          function drainCdnQueue() {
            while (activeCdnDownloads < MAX_CDN_CONCURRENCY && pendingCdnQueue.length > 0) {
              const job = pendingCdnQueue.shift();
              activeCdnDownloads++;
              (function runJob(j) {
                P.downloadFile(j.url).then(function (tempPath) {
                  activeCdnDownloads--;
                  drainCdnQueue();
                  j.resolve(tempPath);
                }).catch(function (err) {
                  activeCdnDownloads--;
                  drainCdnQueue();
                  j.reject(err || { statusCode: 0 });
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
            if (cacheMgr) {
              return cacheMgr.enqueueDownload(url, 0).then(function (tempPath) {
                if (!destRel)
                  return tempPath;
                try {
                  P.copyFileSync(tempPath, destRel);
                  return destRel;
                } catch (_) {
                  return tempPath;
                }
              });
            }
            const tries = attempt || 0;
            return queuedDownloadFile(url).then(function (tempPath) {
              if (!destRel)
                return tempPath;
              try {
                P.copyFileSync(tempPath, destRel);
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
                if (rel === '__xengine_cache_stats__') {
                  var snapshot = cacheMgr
                    ? cacheMgr.getStats()
                    : { totalBytes: 0, maxCacheBytes: 0, entryCount: 0 };
                  return encodeUtf8Bytes(JSON.stringify(snapshot));
                }
                try {
                  if (!packageFileExists(rel))
                    return null;
                  return readPackageFile(rel);
                } catch (_) {
                  return null;
                }
              },
              readAllStorage: function (prefix) {
                try {
                  var info = P.getStorageInfoSync();
                  var keys = (info && info.keys) || [];
                  var out = {};
                  for (var i = 0; i < keys.length; i++) {
                    var k = keys[i];
                    if (typeof k !== 'string')
                      continue;
                    if (prefix && k.indexOf(prefix) !== 0)
                      continue;
                    try {
                      var v = P.getStorageSync(k);
                      if (typeof v === 'string')
                        out[k] = v;
                    } catch (_) { /* ignore unreadable key */ }
                  }
                  return encodeUtf8Bytes(JSON.stringify(out));
                } catch (e) {
                  console.warn('[XEngine] ' + label + ' readAllStorage failed:', e);
                  return encodeUtf8Bytes('{}');
                }
              },
              startDownload: function (requestId, url, cacheKey) {
                if (typeof url === 'string' && url.indexOf('subpackage://') === 0) {
                  var subName = url.slice('subpackage://'.length).replace(/^\/+|\/+$/g, '');
                  ensureSubpackageLoaded(subName).then(function (ok) {
                    deliverDownloadToWasm(requestId, ok ? 200 : 500, encodeUtf8Bytes(ok ? 'ready' : 'failed'));
                  });
                  return true;
                }
                if (cacheMgr) {
                  var hitPath = cacheKey ? cacheMgr.getCachedPath(cacheKey, url) : '';
                  if (hitPath) {
                    try {
                      var hitData = readPackageFile(hitPath);
                      Promise.resolve().then(function () {
                        deliverDownloadToWasm(requestId, 200, hitData);
                      });
                      return true;
                    } catch (_) { /* fall through to network download */ }
                  }
                  cacheMgr.downloadWithCache(url, cacheKey || '').then(function (res) {
                    var data = readPackageFile(res.filePath);
                    deliverDownloadToWasm(requestId, 200, data);
                  }).catch(function (err) {
                    var code = (err && err.statusCode) ? err.statusCode : 0;
                    deliverDownloadToWasm(requestId, code, null);
                  });
                  return true;
                }
                var cachedPath = (cacheKey && ensureCacheDir()) ? (cacheRoot + '/' + sanitizeCacheKey(cacheKey)) : '';
                if (cachedPath && packageFileExists(cachedPath)) {
                  try {
                    var cached = readPackageFile(cachedPath);
                    Promise.resolve().then(function () {
                      deliverDownloadToWasm(requestId, 200, cached);
                    });
                    return true;
                  } catch (_) { /* fall through to network download */ }
                }
                downloadCdn(url, cachedPath || '').then(function (filePath) {
                  var data = readPackageFile(filePath);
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
                      P.setStorageSync(payload.slice(0, nl), payload.slice(nl + 1));
                      return true;
                    } catch (e) {
                      console.warn('[XEngine] ' + label + ' setStorageSync failed:', e);
                      return false;
                    }
                  }
                  return false;
                }
                if (kind === 'storage.remove') {
                  try { P.removeStorageSync(payload); return true; } catch (_) { return false; }
                }
                if (kind === 'storage.clear') {
                  try {
                    var info = P.getStorageInfoSync();
                    var keys = (info && info.keys) || [];
                    for (var ki = 0; ki < keys.length; ki++) {
                      if (!payload || keys[ki].indexOf(payload) === 0)
                        P.removeStorageSync(keys[ki]);
                    }
                    return true;
                  } catch (_) { return false; }
                }
                if (kind === 'vibrate.short')
                  return P.vibrateShort(payload || 'medium');
                if (kind === 'vibrate.long')
                  return P.vibrateLong();
                if (kind === 'keepScreenOn')
                  return P.setKeepScreenOn(payload === '1' || payload === 'true');
                if (kind === 'clipboard.set')
                  return P.setClipboardData(payload);
                if (kind === 'ime.show') {
                  try {
                    return P.showKeyboard({
                      defaultValue: payload || '',
                      maxLength: 256,
                      multiple: false,
                      confirmHold: false,
                      confirmType: 'done',
                      success: function () { imeKeyboardOpen = true; },
                      fail: function (err) {
                        imeKeyboardOpen = false;
                        console.warn('[XEngine] ' + label + ' showKeyboard failed:', err);
                      }
                    });
                  } catch (e) {
                    console.warn('[XEngine] ' + label + ' showKeyboard threw:', e);
                    return false;
                  }
                }
                if (kind === 'ime.hide') {
                  imeKeyboardOpen = false;
                  try { return P.hideKeyboard({ fail: function () {} }); } catch (_) { return true; }
                }
                if (kind === 'cache.clear') {
                  if (cacheMgr) return cacheMgr.clearAll();
                  if (!cacheRoot) return false;
                  try { P.rmdirSync(cacheRoot, true); return true; } catch (_) { return false; }
                }
                if (kind === 'cache.lru') {
                  if (!cacheMgr) return false;
                  var freeTarget = parseInt(payload, 10) || 0;
                  cacheMgr.clearLRU(freeTarget, { immediate: false });
                  return true;
                }
                if (kind === 'memory.trim') {
                  if (cacheMgr) cacheMgr.flushIndexSync();
                  return true;
                }
                if (kind === 'app.checkUpdate')
                  return P.checkUpdate();
                if (kind === 'subpackage.load') {
                  if (!payload) return false;
                  ensureSubpackageLoaded(payload);
                  return true;
                }
                if (kind === 'opendata.viewport') {
                  var parts = String(payload || '').split(',');
                  var ow = parseInt(parts[0], 10) || 514;
                  var oh = parseInt(parts[1], 10) || 514;
                  if (P.platformId === 'wechat' || P.platformId === 'wechat-miniprogram') {
                    var minSide = Math.min(ow, oh);
                    if (minSide < 514) {
                      var scale = 514 / Math.max(1, minSide);
                      ow = Math.max(514, Math.ceil(ow * scale));
                      oh = Math.max(514, Math.ceil(oh * scale));
                    }
                  }
                  var odc = typeof P.getOpenDataContext === 'function' ? P.getOpenDataContext() : null;
                  if (odc && odc.canvas) {
                    odc.canvas.width = ow;
                    odc.canvas.height = oh;
                  }
                  return typeof P.postOpenDataMessage === 'function'
                    ? P.postOpenDataMessage({ type: 'viewport', width: ow, height: oh })
                    : false;
                }
                if (kind === 'opendata.post') {
                  var msg = { type: 'message', data: payload || '' };
                  try {
                    var parsedMsg = JSON.parse(payload);
                    if (parsedMsg && typeof parsedMsg === 'object')
                      msg = parsedMsg;
                  } catch (_) {}
                  return typeof P.postOpenDataMessage === 'function'
                    ? P.postOpenDataMessage(msg)
                    : false;
                }
                if (kind === 'splash.progress') {
                  var p = parseFloat(payload);
                  if (!isNaN(p))
                    reportSplashProgress(p, 'scene');
                  return true;
                }
                if (kind === 'splash.end') {
                  reportSplashProgress(1, 'ready');
                  endSplash();
                  return true;
                }
                return false;
              }
            };
          }
          installNativeHostBridge();

          function instantiateRuntime(path, imports) {
            return P.instantiateWasm(path, imports);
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
                throw new Error(wasmApiName + ' path must be package-relative; do not fetch runtime wasm');
              return rel;
            }
            if (source && typeof source === 'object' && typeof source.__xengineWasmPath === 'string')
              return source.__xengineWasmPath;
            const nativePath = resolveNativeWasmPath();
            if (!nativePath)
              throw new Error('missing wasm/dotnet.native.wasm.br for ' + wasmApiName + '.instantiate');
            return nativePath;
          }

          function installWebAssemblyShim() {
            const wasmApi = P.wasmApi;
            if (typeof wasmApi !== 'object' || !wasmApi)
              return;
            if (globalThis.WebAssembly && globalThis.WebAssembly.__xengineMiniGameShim)
              return;
            function compileWasm(source) {
              return Promise.resolve(new WasmModule(source));
            }
            function instantiateWasmModule(source, imports) {
              return P.instantiateWasm(wasmSourceToPackagePath(source), imports || {});
            }
            function validateWasm(source) {
              return P.validateWasmBytes(source);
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
              Memory: wasmApi.Memory,
              Table: wasmApi.Table,
              Global: wasmApi.Global,
              CompileError: wasmApi.CompileError || Error,
              LinkError: wasmApi.LinkError || Error,
              RuntimeError: wasmApi.RuntimeError || Error
            };
          }

          function listDotnetSubpackages() {
            const names = [];
            const roots = [];
            const allRoots = [];
            function collectFromList(list) {
              if (!Array.isArray(list))
                return;
              for (let i = 0; i < list.length; i++) {
                const entry = list[i];
                const name = entry && entry.name;
                if (typeof name !== 'string' || name.indexOf('dotnet') !== 0)
                  continue;
                const root = (entry.root || (name + '/')).replace(/\\/g, '/');
                if (allRoots.indexOf(root) < 0)
                  allRoots.push(root);
                // Deferred code subpackages (dotnet-lazy* or boot === false) are loaded on demand via LoadSubpackageAsync.
                const isDeferred = entry.boot === false || entry.deferred === true || name.indexOf('dotnet-lazy') === 0;
                if (!isDeferred && names.indexOf(name) < 0) {
                  names.push(name);
                  roots.push(root);
                }
              }
            }
            // Prefer assembly-map.json: some containers strip game.json from runtime FS,
            // while assembly-map.json stays readable via getFileSystemManager().
            try {
              const mapDoc = JSON.parse(readUtf8PackageFile('assembly-map.json'));
              collectFromList(mapDoc && mapDoc.subpackages);
            } catch (_) { /* generate-time empty pack */ }
            if (names.length === 0) {
              try {
                const cfg = JSON.parse(readUtf8PackageFile('game.json'));
                collectFromList(cfg && cfg.subpackages);
              } catch (_) { /* game.json unavailable on runtime FS */ }
            }
            if (names.length === 0) {
              names.push('dotnet');
              roots.push('dotnet/');
              allRoots.push('dotnet/');
            }
            return { names: names, roots: allRoots.length ? allRoots : roots };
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
                return P.requestAnimationFrame(cb, canvasOf());
              };
            }
            if (typeof globalThis.cancelAnimationFrame !== 'function') {
              globalThis.cancelAnimationFrame = function (id) {
                return P.cancelAnimationFrame(id, canvasOf());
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
              globalThis.navigator.userAgent = 'XEngine-' + label;
            globalThis.fetch = function packageRead(url) {
              const rel = resolveFetchedPackagePath(url);
              if (typeof rel !== 'string' || !rel)
                throw new Error('package-relative read only');
              if (/^https?:\/\//i.test(rel) || rel.indexOf('://') >= 0)
                throw new Error('package-relative read only; do not download runtime wasm');
              const data = readPackageFile(rel);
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

          const loadedSubpackages = {};
          const inFlightSubpackages = {};
          function loadOneSubpackage(name, onProgress) {
            return P.loadSubpackage(name, onProgress).then(function (res) {
              if (res && res.ok)
                loadedSubpackages[name] = true;
              return res;
            });
          }
          function ensureSubpackageLoaded(name) {
            if (!name) return Promise.resolve(false);
            if (loadedSubpackages[name]) return Promise.resolve(true);
            if (inFlightSubpackages[name]) return inFlightSubpackages[name];
            const p = loadOneSubpackage(name).then(function (res) {
              delete inFlightSubpackages[name];
              return !!(res && res.ok);
            }).catch(function () {
              delete inFlightSubpackages[name];
              return false;
            });
            inFlightSubpackages[name] = p;
            return p;
          }

          function loadBootAssetSubpackages() {
            const bootAssetPacks = ['cdn'];
            try {
              if (packageFileExists('subpackage-map.json')) {
                const mapDoc = JSON.parse(readUtf8PackageFile('subpackage-map.json'));
                const list = (mapDoc && mapDoc.bootSubpackages) || [];
                for (let i = 0; i < list.length; i++) {
                  if (typeof list[i] === 'string' && list[i] && bootAssetPacks.indexOf(list[i]) < 0)
                    bootAssetPacks.push(list[i]);
                }
              }
            } catch (_) { /* optional four-tier subpackage map */ }
            const tasks = [];
            for (let i = 0; i < bootAssetPacks.length; i++)
              tasks.push(ensureSubpackageLoaded(bootAssetPacks[i]));
            return Promise.all(tasks);
          }

          function loadCodeSubpackages() {
            const names = listDotnetSubpackages().names;
            console.warn('[XEngine] ' + label + ' loading code subpackages', names.join(','));
            const perPack = {};
            const total = Math.max(1, names.length);
            function updateSubpackageProgress() {
              let sum = 0;
              for (let i = 0; i < names.length; i++)
                sum += perPack[names[i]] || 0;
              reportSplashProgress(0.05 + 0.40 * (sum / total), 'subpackages');
            }
            const tasks = [];
            for (let i = 0; i < names.length; i++) {
              (function (pkgName) {
                perPack[pkgName] = 0;
                tasks.push(loadOneSubpackage(pkgName, function (res) {
                  const pct = (res && typeof res.progress === 'number')
                    ? Math.max(0, Math.min(1, res.progress / 100))
                    : 0;
                  if (pct > perPack[pkgName]) {
                    perPack[pkgName] = pct;
                    updateSubpackageProgress();
                  }
                }).then(function (result) {
                  perPack[pkgName] = 1;
                  updateSubpackageProgress();
                  return result;
                }));
              })(names[i]);
            }
            return tasks.length ? Promise.all(tasks) : Promise.resolve();
          }

          function loadCdnSubpackage() {
            return loadBootAssetSubpackages().then(function () {
              if (!P.cdnBaseUrl || !packageFileExists('cdn/package-index.json'))
                return;
              const index = JSON.parse(readUtf8PackageFile('cdn/package-index.json'));
              if (index.deliveryMode !== 'HybridFirstSceneAndCdn')
                return;
              // Startup bundles include procedural Resources.Load dependencies that are
              // not serialized in the initial scene. Make them available to synchronous
              // player reads before entering Main. Other groups remain demand-loaded.
              const root = P.cdnBaseUrl.replace(/\/+$/, '') + '/';
              const tasks = [];
              for (const path of index.files || []) {
                if (!/(?:_Startup_.*\.bundle|\.xenginepak)$/i.test(path)) continue;
                const url = root + path.split('/').map(encodeURIComponent).join('/');
                tasks.push(downloadCdn(url, null, 0).then(function (local) {
                  startupBundles['cdn/' + path] = local;
                }));
              }
              return Promise.all(tasks);
            });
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
                    console.warn('[XEngine] ' + label + ' assembly exports', name, JSON.stringify(exportKeySummary(exports, 2)));
                    return findBrowserPlayer(exports);
                  }).catch(function () {
                    return null;
                  });
                });
              })(names[i]);
            }
            return chain.then(function (player) {
              if (!player)
                console.warn('[XEngine] ' + label + ' JSExport missing; self-host attach');
              return player;
            });
          }

          function reportSafeArea(info) {
            var m = globalThis.Module || (typeof Module !== 'undefined' ? Module : null);
            if (!m || typeof m._xengine_host_safe_area !== 'function')
              return;
            var sa = info && info.safeArea;
            if (!sa) return;
            var cssW = (info && info.windowWidth) || viewportCssW;
            var cssH = (info && info.windowHeight) || viewportCssH;
            var dpr = (info && info.pixelRatio) || viewportDpr;
            var left = Math.max(0, Math.round((sa.left || 0) * dpr));
            var top = Math.max(0, Math.round((sa.top || 0) * dpr));
            var right = Math.max(0, Math.round((cssW - (sa.right || cssW)) * dpr));
            var bottom = Math.max(0, Math.round((cssH - (sa.bottom || cssH)) * dpr));
            m._xengine_host_safe_area(left, top, right, bottom, canvas.width, canvas.height);
          }

          function reportInitialSafeArea() {
            reportSafeArea(initialInfo);
          }

          function bootMonoRuntime() {
            installHostShims();
            console.warn('[XEngine] ' + label + ' requiring ./dotnet/dotnet.js');
            let loader = null;
            try {
              loader = require('./dotnet/dotnet.js');
            } catch (e) {
              console.warn('[XEngine] ' + label + ' CommonJS Mono loader missing; empty-import instantiate fallback:', e);
              return bootEmptyImportWasm();
            }
            const host = loader.dotnet || (loader.default && loader.default.dotnet) || loader;
            if (!host || typeof host.create !== 'function') {
              console.warn('[XEngine] ' + label + ' loader has no dotnet.create; empty-import instantiate fallback.');
              return bootEmptyImportWasm();
            }
            const nativePath = resolveNativeWasmPath();
            console.warn('[XEngine] ' + label + ' dotnet.create', nativePath);
            return host
              .withModuleConfig({
                canvas: canvas,
                instantiateWasm: function (imports, successCallback) {
                  if (!nativePath)
                    throw new Error('missing wasm/dotnet.native.wasm.br for ' + wasmApiName + '.instantiate');
                  console.warn('[XEngine] ' + label + ' instantiateWasm', nativePath);
                  reportSplashProgress(0.48, 'wasm-compile');
                  instantiateRuntime(nativePath, imports).then(function (result) {
                    const instance = result && result.instance ? result.instance : result;
                    const wasmModule = result && result.module;
                    console.warn('[XEngine] ' + label + ' instantiateWasm resolved');
                    reportSplashProgress(0.65, 'wasm-ready');
                    successCallback(instance, wasmModule);
                  }).catch(function (err) {
                    console.warn('[XEngine] ' + label + ' instantiateWasm failed:', err);
                    globalThis.__xengineWasmError = String(err);
                    endSplash();
                  });
                  return {};
                }
              })
              .withConfig({
                environmentVariables: {
                  DOTNET_SYSTEM_GLOBALIZATION_INVARIANT: '1',
                  XENGINE_WEBGPU_READY: globalThis.__xengineHasWebGpu ? "1" : "0",
                  XENGINE_WEBGPU_ETC2: xengineEnabledTexture('texture-compression-etc2'),
                  XENGINE_WEBGPU_ASTC: xengineEnabledTexture('texture-compression-astc'),
                  XENGINE_CANVAS_WIDTH: String(canvas.width),
                  XENGINE_CANVAS_HEIGHT: String(canvas.height),
                  XENGINE_MINIGAME_PLATFORM: label,
                  XENGINE_HOST_OS: P.getHostOs(),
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
                    log: function (msg) { console.warn('[XEngine] ' + label + ' C#', msg); }
                  });
                }
                const main = resolveMainAssemblyName(api);
                silenceNativeMagentaPump();
                console.warn('[XEngine] ' + label + ' runMain', main);
                reportSplashProgress(0.68, 'runtime-init');
                const run = api.runMain ? api.runMain(main, []) : Promise.resolve();
                return run.then(function (code) {
                  console.warn('[XEngine] ' + label + ' runMain done', code);
                  reportSplashProgress(0.80, 'runtime-ready');
                  reportInitialSafeArea();
                  return loadPlayerExports(api);
                }).then(function (player) {
                  if (player) {
                    // Main installed the package provider before creating the renderer.
                    // Replacing it here disposes the live shader and bundle providers.
                    bindPlayerHooks(player);
                  }
                  globalThis.__xengineMonoReady = true;
                  silenceNativeMagentaPump();
                  console.warn('[XEngine] ' + label + ' Mono path boot ok');
                  if (!player && typeof Module !== 'undefined' && typeof Module._xengine_webgl2_clear_rgba8 === 'function')
                    console.warn('[XEngine] ' + label + ' present fallback');
                  return api;
                });
              })
              .catch(function (err) {
                console.warn('[XEngine] ' + label + ' Mono path boot failed:', err);
                globalThis.__xengineWasmError = String(err);
                endSplash();
                return null;
              });
          }

          function bootEmptyImportWasm() {
            const runtimePath = resolveNativeWasmPath();
            if (!runtimePath) {
              console.warn('[XEngine] ' + label + ' package has no wasm/dotnet.native.wasm.br; instantiate deferred until publish copies it.');
              return Promise.resolve(null);
            }
            return instantiateRuntime(runtimePath, {}).then(function (result) {
              globalThis.__xengineWasmModule = result;
              console.log('[XEngine] ' + wasmApiName + '.instantiate ok', runtimePath);
              return result;
            }).catch(function (err) {
              console.warn('[XEngine] ' + wasmApiName + '.instantiate failed (Mono import object / native bridge boot still incomplete):', err);
              globalThis.__xengineWasmError = String(err);
              return null;
            });
          }

          function bootNativeWasm() {
            console.warn('[XEngine] ' + label + ' boot start');
            const gpu = P.allowWebGpu && globalThis.__xengineHasWebGpu && globalThis.navigator ? globalThis.navigator.gpu : null;
            if (P.allowWebGpu && !gpu)
              console.warn('[XEngine] ' + label + ' WebGPU not exposed, using WebGL2');
            return Promise.all([loadCodeSubpackages(), loadCdnSubpackage(), xenginePrepareWebGpu(gpu)]).then(function () {
              return bootMonoRuntime();
            }).catch(function (err) {
              console.warn('[XEngine] ' + label + ' bootNativeWasm failed:', err);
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
              const gpuArg = (P.allowWebGpu && globalThis.__xengineHasWebGpu) ? 1 : 0;
              player.AttachCanvas(canvas.width, canvas.height, gpuArg);
            } catch (e) {
              globalThis.__xengineWasmError = String(e);
              console.error('[XEngine] ' + label + ' player attach failed:', e);
              throw e;
            }
          }

          let loopRunning = false;
          let rafId = 0;
          let lastFrameMs = 0;
          function isNativeHostReady() {
            var m = globalThis.Module || (typeof Module !== 'undefined' ? Module : null);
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
            if (activeCdnDownloads > 0 || (cacheMgr && cacheMgr.getActiveDownloadCount() > 0))
              return setTimeout(function () { cb(Date.now()); }, 20);
            return P.requestAnimationFrame(cb, canvas);
          }
          function silenceNativeMagentaPump() {
            var m = globalThis.Module || (typeof Module !== 'undefined' ? Module : null);
            if (!m || typeof m._xengine_webgl2_on_native_frame !== 'function' || m.__xengineNoMagenta)
              return;
            m.__xengineNoMagenta = true;
            m._xengine_webgl2_on_native_frame = function () {
              if (typeof globalThis.__xengineManagedTick === 'function')
                globalThis.__xengineManagedTick();
            };
            console.warn('[XEngine] ' + label + ' native magenta pump silenced');
          }
          function presentFallback() {
            if (globalThis.__xengineMonoReady)
              return;
            if (splash && splash.isActive())
              return;
            var m = globalThis.Module || (typeof Module !== 'undefined' ? Module : null);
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
            P.cancelAnimationFrame(rafId, canvas);
            rafId = 0;
          }

          P.onShow(function () {
            if (isNativeHostReady() && typeof Module._xengine_host_visibility === 'function')
              Module._xengine_host_visibility(1);
            else if (globalThis.__xengineOnVisibility)
              globalThis.__xengineOnVisibility(true);
            applyInnerAudio('resume');
            startLoop();
          });
          P.onHide(function () {
            stopLoop();
            if (cacheMgr) cacheMgr.flushIndexSync();
            if (isNativeHostReady() && typeof Module._xengine_host_visibility === 'function')
              Module._xengine_host_visibility(0);
            else if (globalThis.__xengineOnVisibility)
              globalThis.__xengineOnVisibility(false);
            innerAudio.pause();
            applyInnerAudio('pause');
          });
          P.onWindowResize(function (res) {
            if (res && res.windowWidth && res.windowHeight)
              sizeCanvasToWindow(res.windowWidth, res.windowHeight);
            else
              sizeCanvasToWindow();
            if (isNativeHostReady() && typeof Module._xengine_host_resize === 'function')
              Module._xengine_host_resize(canvas.width, canvas.height);
            try {
              var latestInfo = (res && res.safeArea) ? res
                : (typeof P.getSystemInfoSync === 'function' ? P.getSystemInfoSync() : initialInfo);
              reportSafeArea(latestInfo);
            } catch (_) { }
          });
          P.onMemoryWarning(function (res) {
            const level = (res && typeof res.level === 'number') ? res.level : 0;
            console.warn('[XEngine] ' + label + ' memory warning level', level);
            if (isNativeHostReady() && typeof Module._xengine_host_memory_warning === 'function')
              Module._xengine_host_memory_warning(level);
          });
          P.onAudioInterruptionBegin(function () { applyInnerAudio('pause'); });
          P.onAudioInterruptionEnd(function () { applyInnerAudio('resume'); });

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
          P.onTouchStart(function (e) { forwardTouch(0, e); });
          P.onTouchMove(function (e) { forwardTouch(1, e); });
          P.onTouchEnd(function (e) { forwardTouch(2, e); });
          P.onTouchCancel(function (e) { forwardTouch(3, e); });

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
          P.onKeyboardInput(function (res) {
            forwardImeInput(res && res.value, false);
          });
          P.onKeyboardConfirm(function (res) {
            imeKeyboardOpen = false;
            forwardImeInput(res && res.value, true);
          });
          P.onKeyboardComplete(function (res) {
            imeKeyboardOpen = false;
            forwardImeInput(res && res.value, true);
          });

          bootNativeWasm();
          startLoop();

          return {
            pal: P,
            splash: splash,
            cacheManager: cacheMgr,
            ensureSubpackageLoaded: ensureSubpackageLoaded,
            instantiateRuntime: instantiateRuntime,
            bootNativeWasm: bootNativeWasm,
            canvas: canvas,
            innerAudio: innerAudio,
            setSettings: setSettings,
            getSettings: getSettings,
            readPackageFile: readPackageFile,
            downloadCdn: downloadCdn,
            bindPlayerHooks: bindPlayerHooks,
            startLoop: startLoop,
            stopLoop: stopLoop
          };
        }

        module.exports = { start: start };
        """;
}
