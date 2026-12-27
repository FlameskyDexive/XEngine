// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using XEngine.Editor.Projects.Build;

namespace XEngine.Editor.Build.Web;

/// <summary>
/// Generates and updates platform-specific project manifests across all supported Tier-1 mini-game
/// channels (WeChat, Douyin, Alipay, Baidu, Taobao, Kuaishou, QQ, and WeChat MiniProgram).
/// Respects each container's exact schema (e.g. Alipay <c>screenOrientation</c>/<c>download</c>,
/// Baidu <c>project.swan.json</c>, Taobao <c>mini.project.json</c>, and WeChat MiniProgram WXML pages).
/// </summary>
internal static class MiniGameManifestGenerator
{
    private static readonly UTF8Encoding s_utf8NoBom = new(false);
    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = true };

    internal static void WriteInitialProjectFiles(
        string miniGameDirectory,
        MiniGamePlatformDescriptor descriptor,
        string applicationLabel,
        string? appId,
        string deviceOrientation,
        bool enableIosHighPerf,
        int downloadTimeoutMs,
        bool enableOpenDataContext = false,
        QuickGameSigningOptions? quickGameSigning = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(miniGameDirectory);
        ArgumentNullException.ThrowIfNull(descriptor);

        Directory.CreateDirectory(miniGameDirectory);
        Directory.CreateDirectory(Path.Combine(miniGameDirectory, "cdn"));
        Directory.CreateDirectory(Path.Combine(miniGameDirectory, "dotnet"));
        Directory.CreateDirectory(Path.Combine(miniGameDirectory, "wasm"));

        string orientation = string.IsNullOrWhiteSpace(deviceOrientation) ? "landscape" : deviceOrientation.Trim();
        int timeoutMs = downloadTimeoutMs > 0 ? downloadTimeoutMs : descriptor.DefaultDownloadTimeoutMs;
        string effectiveAppId = string.IsNullOrWhiteSpace(appId) ? descriptor.DefaultAppId : appId.Trim();

        switch (descriptor.ManifestSchema)
        {
            case MiniGameManifestSchema.WeChatGameJson:
                WriteText(
                    Path.Combine(miniGameDirectory, "game.json"),
                    WebHostTemplates.CreateWeChatGameJson(orientation, enableIosHighPerf, timeoutMs));
                WriteText(
                    Path.Combine(miniGameDirectory, "project.config.json"),
                    descriptor.SubTarget == WebSubTarget.WeChat
                        ? WebHostTemplates.CreateWeChatProjectConfig(applicationLabel, effectiveAppId)
                        : CreateGenericProjectConfig(descriptor.DisplayName, applicationLabel, effectiveAppId, "game"));
                break;

            case MiniGameManifestSchema.DouyinGameJson:
                WriteText(
                    Path.Combine(miniGameDirectory, "game.json"),
                    WebHostTemplates.CreateDouyinGameJson(orientation, enableIosHighPerf, timeoutMs));
                WriteText(
                    Path.Combine(miniGameDirectory, "project.config.json"),
                    WebHostTemplates.CreateDouyinProjectConfig(applicationLabel, effectiveAppId));
                break;

            case MiniGameManifestSchema.AlipayGameJson:
                WriteText(
                    Path.Combine(miniGameDirectory, "game.json"),
                    CreateAlipayGameJson(orientation, timeoutMs));
                WriteText(
                    Path.Combine(miniGameDirectory, "mini.project.json"),
                    CreateAlipayMiniProjectJson());
                break;

            case MiniGameManifestSchema.BaiduSwanJson:
                WriteText(
                    Path.Combine(miniGameDirectory, "game.json"),
                    CreateBaiduGameJson(orientation, timeoutMs));
                WriteText(
                    Path.Combine(miniGameDirectory, "project.swan.json"),
                    CreateBaiduProjectSwanJson(effectiveAppId));
                break;

            case MiniGameManifestSchema.TaobaoMiniJson:
                WriteText(
                    Path.Combine(miniGameDirectory, "game.json"),
                    CreateTaobaoGameJson(orientation, timeoutMs));
                WriteText(
                    Path.Combine(miniGameDirectory, "mini.project.json"),
                    CreateTaobaoMiniProjectJson());
                break;

            case MiniGameManifestSchema.WeChatMiniProgram:
                WriteWeChatMiniProgramFiles(miniGameDirectory, applicationLabel, effectiveAppId, orientation, timeoutMs);
                break;

            case MiniGameManifestSchema.QuickGameManifest:
                QuickGamePackager.WriteInitialProjectFiles(
                    miniGameDirectory,
                    descriptor,
                    applicationLabel,
                    effectiveAppId,
                    orientation,
                    quickGameSigning);
                break;
        }

        if (enableOpenDataContext && descriptor.SupportsOpenDataContext)
        {
            MiniGameOpenDataTemplates.WriteScaffold(miniGameDirectory, descriptor);
            ApplyOpenDataContextToManifest(miniGameDirectory, descriptor);
        }

        WriteText(Path.Combine(miniGameDirectory, "cdn", ".keep"), string.Empty);
        WriteText(Path.Combine(miniGameDirectory, "dotnet", ".keep"), string.Empty);
        WriteText(Path.Combine(miniGameDirectory, "wasm", ".keep"), string.Empty);
        if (descriptor.RequiresSubpackageEntryJs)
        {
            string stub = WebHostTemplates.CreateWeChatSubpackageGameJs();
            WriteText(Path.Combine(miniGameDirectory, "cdn", "game.js"), stub);
            WriteText(Path.Combine(miniGameDirectory, "dotnet", "game.js"), stub);
        }
    }

    internal static void RewriteManifestSubpackages(
        string miniGameDirectory,
        MiniGamePlatformDescriptor descriptor,
        IReadOnlyList<string> subpackageRoots,
        string deviceOrientation,
        bool enableIosHighPerf,
        int downloadTimeoutMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(miniGameDirectory);
        ArgumentNullException.ThrowIfNull(descriptor);

        string orientation = string.IsNullOrWhiteSpace(deviceOrientation) ? "landscape" : deviceOrientation.Trim();
        int timeoutMs = downloadTimeoutMs > 0 ? downloadTimeoutMs : descriptor.DefaultDownloadTimeoutMs;
        if (descriptor.ManifestSchema == MiniGameManifestSchema.QuickGameManifest)
        {
            QuickGamePackager.RewriteManifestSubpackages(
                miniGameDirectory,
                descriptor,
                subpackageRoots,
                orientation);
            return;
        }

        string manifestFile = descriptor.ManifestSchema == MiniGameManifestSchema.WeChatMiniProgram
            ? "app.json"
            : "game.json";
        string path = Path.Combine(miniGameDirectory, manifestFile);

        JsonObject root;
        if (File.Exists(path))
        {
            root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
        }
        else
        {
            string fallback = descriptor.ManifestSchema switch
            {
                MiniGameManifestSchema.DouyinGameJson => WebHostTemplates.CreateDouyinGameJson(orientation, enableIosHighPerf, timeoutMs),
                MiniGameManifestSchema.AlipayGameJson => CreateAlipayGameJson(orientation, timeoutMs),
                MiniGameManifestSchema.BaiduSwanJson => CreateBaiduGameJson(orientation, timeoutMs),
                MiniGameManifestSchema.TaobaoMiniJson => CreateTaobaoGameJson(orientation, timeoutMs),
                MiniGameManifestSchema.WeChatMiniProgram => CreateWeChatMiniProgramAppJson(orientation, timeoutMs),
                _ => WebHostTemplates.CreateWeChatGameJson(orientation, enableIosHighPerf, timeoutMs),
            };
            root = JsonNode.Parse(fallback) as JsonObject ?? new JsonObject();
        }

        if (descriptor.ManifestSchema == MiniGameManifestSchema.AlipayGameJson)
        {
            root["screenOrientation"] = orientation;
            if (root["networkTimeout"] is JsonObject alipayNet)
                alipayNet["download"] = timeoutMs;
        }
        else if (descriptor.ManifestSchema == MiniGameManifestSchema.WeChatMiniProgram)
        {
            if (root["networkTimeout"] is JsonObject mpNet)
                mpNet["downloadFile"] = timeoutMs;
        }
        else
        {
            root["deviceOrientation"] = orientation;
            if (descriptor.ManifestSchema is MiniGameManifestSchema.WeChatGameJson or MiniGameManifestSchema.DouyinGameJson)
                root["enableIOSHighPerformanceMode"] = enableIosHighPerf;
            if (root["networkTimeout"] is JsonObject netTimeout)
                netTimeout["downloadFile"] = timeoutMs;
        }

        var subpackages = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < subpackageRoots.Count; i++)
        {
            string name = subpackageRoots[i].TrimEnd('/', '\\');
            if (string.IsNullOrEmpty(name) || !seen.Add(name))
                continue;
            subpackages.Add(new JsonObject
            {
                ["name"] = name,
                ["root"] = name + "/",
            });
        }

        if (seen.Add("cdn"))
        {
            subpackages.Add(new JsonObject
            {
                ["name"] = "cdn",
                ["root"] = "cdn/",
            });
        }

        root["subpackages"] = subpackages;
        if (root["workers"] is JsonValue workers &&
            workers.TryGetValue(out string? workersPath) &&
            string.IsNullOrWhiteSpace(workersPath))
        {
            root.Remove("workers");
        }

        WriteText(path, root.ToJsonString(s_jsonOptions));
    }

    private static void ApplyOpenDataContextToManifest(string miniGameDirectory, MiniGamePlatformDescriptor descriptor)
    {
        if (descriptor.ManifestSchema is MiniGameManifestSchema.WeChatMiniProgram or MiniGameManifestSchema.QuickGameManifest)
            return;
        string path = Path.Combine(miniGameDirectory, "game.json");
        if (!File.Exists(path))
            return;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject root)
            {
                root["openDataContext"] = MiniGameOpenDataTemplates.DirectoryName;
                WriteText(path, root.ToJsonString(s_jsonOptions));
            }
        }
        catch { /* leave manifest untouched */ }
    }

    internal static string CreateAlipayGameJson(string orientation, int downloadTimeoutMs) =>
        $$"""
        {
          "screenOrientation": {{JsonSerializer.Serialize(orientation)}},
          "showStatusBar": false,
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
            "upload": 60000,
            "download": {{downloadTimeoutMs}}
          }
        }
        """;

    internal static string CreateAlipayMiniProjectJson() =>
        """
        {
          "miniprogramRoot": "./",
          "compileType": "game",
          "enableAppxNg": true
        }
        """;

    internal static string CreateBaiduGameJson(string orientation, int downloadTimeoutMs) =>
        $$"""
        {
          "deviceOrientation": {{JsonSerializer.Serialize(orientation)}},
          "openDataContext": "",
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
            "downloadFile": {{downloadTimeoutMs}}
          }
        }
        """;

    internal static string CreateBaiduProjectSwanJson(string appId) =>
        $$"""
        {
          "appid": {{JsonSerializer.Serialize(appId)}},
          "compileType": "game",
          "libVersion": "1.0.0",
          "bundle": {
            "exclude": ["node_modules"],
            "entry": "game.js",
            "compilers": [
              {
                "type": "babel"
              }
            ]
          }
        }
        """;

    internal static string CreateTaobaoGameJson(string orientation, int downloadTimeoutMs) =>
        $$"""
        {
          "deviceOrientation": {{JsonSerializer.Serialize(orientation)}},
          "window": {
            "allowsBounceVertical": "NO",
            "transparentTitle": "always",
            "enableAudioAlign": true,
            "enableMultiAudio": true
          },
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
            "downloadFile": {{downloadTimeoutMs}}
          }
        }
        """;

    internal static string CreateTaobaoMiniProjectJson() =>
        """
        {
          "miniprogramRoot": "./",
          "compileType": "minigame",
          "enableAppxNg": true
        }
        """;

    internal static string CreateGenericProjectConfig(
        string displayName,
        string applicationLabel,
        string appId,
        string compileType) =>
        $$"""
        {
          "description": {{JsonSerializer.Serialize("XEngine " + displayName + " mini-game")}},
          "setting": {
            "urlCheck": false,
            "es6": false,
            "minified": false
          },
          "compileType": {{JsonSerializer.Serialize(compileType)}},
          "appid": {{JsonSerializer.Serialize(appId)}},
          "projectname": {{JsonSerializer.Serialize(applicationLabel)}},
          "condition": {}
        }
        """;

    internal static string CreateWeChatMiniProgramAppJson(string orientation, int downloadTimeoutMs) =>
        $$"""
        {
          "pages": [
            "pages/index/index"
          ],
          "window": {
            "navigationStyle": "custom",
            "pageOrientation": {{JsonSerializer.Serialize(orientation)}}
          },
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
            "downloadFile": {{downloadTimeoutMs}}
          },
          "sitemapLocation": "sitemap.json"
        }
        """;

    internal static string CreateWeChatMiniProgramAdapterJs() =>
        """
        // XEngine WeChat MiniProgram canvas & page event adapter.
        // Bridges WXML <canvas type="webgl2"> and page touch/keyboard callbacks onto standard wx mini-game APIs
        // so pal/xengine-pal.js and xengine-minigame-boot.js run unmodified inside a MiniProgram page.
        function adaptMiniProgram(canvas, width, height, pageInstance) {
          const g = globalThis;
          g.__xengineMiniAppCanvas = canvas;
          g.__xengineMiniAppPage = pageInstance || null;
          if (typeof g.GameGlobal === 'undefined')
            g.GameGlobal = g;
          g.GameGlobal.canvas = canvas;
          if (typeof g.WXWebAssembly !== 'undefined')
            g.GameGlobal.WXWebAssembly = g.WXWebAssembly;

          let firstCanvasCall = true;
          const originalCreateCanvas = typeof wx.createCanvas === 'function' ? wx.createCanvas : null;
          wx.createCanvas = function () {
            if (firstCanvasCall) {
              firstCanvasCall = false;
              return canvas;
            }
            if (typeof wx.createOffscreenCanvas === 'function')
              return wx.createOffscreenCanvas({ type: '2d', width: width || 300, height: height || 150 });
            return originalCreateCanvas ? originalCreateCanvas() : canvas;
          };

          function normalizeTouches(ev) {
            const list = (ev && (ev.changedTouches || ev.touches)) || [];
            for (let i = 0; i < list.length; i++) {
              const t = list[i];
              if (typeof t.clientX !== 'number' && typeof t.x === 'number') t.clientX = t.x;
              if (typeof t.clientY !== 'number' && typeof t.y === 'number') t.clientY = t.y;
            }
            return ev;
          }

          const touchHandlers = { start: [], move: [], end: [], cancel: [] };
          wx.onTouchStart = function (cb) { touchHandlers.start.push(cb); };
          wx.onTouchMove = function (cb) { touchHandlers.move.push(cb); };
          wx.onTouchEnd = function (cb) { touchHandlers.end.push(cb); };
          wx.onTouchCancel = function (cb) { touchHandlers.cancel.push(cb); };

          g.__xengineDispatchMiniAppTouch = function (kind, ev) {
            const normalized = normalizeTouches(ev);
            const bucket = touchHandlers[kind] || [];
            for (let i = 0; i < bucket.length; i++)
              bucket[i](normalized);
          };

          const imeHandlers = { input: [], confirm: [], complete: [] };
          wx.onKeyboardInput = function (cb) { imeHandlers.input.push(cb); };
          wx.onKeyboardConfirm = function (cb) { imeHandlers.confirm.push(cb); };
          wx.onKeyboardComplete = function (cb) { imeHandlers.complete.push(cb); };
          wx.showKeyboard = function (opts) {
            if (pageInstance && typeof pageInstance.setData === 'function') {
              pageInstance.setData({
                showInput: true,
                inputValue: (opts && opts.defaultValue) || '',
                maxLength: (opts && opts.maxLength) || 256
              });
            }
            if (opts && typeof opts.success === 'function') opts.success();
          };
          wx.hideKeyboard = function (opts) {
            if (pageInstance && typeof pageInstance.setData === 'function')
              pageInstance.setData({ showInput: false });
            if (opts && typeof opts.success === 'function') opts.success();
          };
          g.__xengineDispatchMiniAppIme = function (kind, value) {
            const bucket = imeHandlers[kind] || [];
            for (let i = 0; i < bucket.length; i++)
              bucket[i]({ value: value || '' });
          };
        }

        module.exports = { adapt: adaptMiniProgram };
        """;

    private static void WriteWeChatMiniProgramFiles(
        string dir,
        string applicationLabel,
        string appId,
        string orientation,
        int downloadTimeoutMs)
    {
        WriteText(Path.Combine(dir, "app.json"), CreateWeChatMiniProgramAppJson(orientation, downloadTimeoutMs));
        WriteText(
            Path.Combine(dir, "app.js"),
            """
            App({
              onLaunch() {
                this.globalData = {};
              }
            });
            """);
        WriteText(
            Path.Combine(dir, "app.wxss"),
            "page { margin: 0; padding: 0; width: 100%; height: 100%; overflow: hidden; background: #000; }\n");
        WriteText(
            Path.Combine(dir, "sitemap.json"),
            """
            {
              "desc": "XEngine WeChat MiniProgram sitemap",
              "rules": [
                {
                  "action": "allow",
                  "page": "*"
                }
              ]
            }
            """);
        WriteText(
            Path.Combine(dir, "project.config.json"),
            CreateGenericProjectConfig("WeChatMiniProgram", applicationLabel, appId, "miniprogram"));
        WriteText(Path.Combine(dir, "miniapp-adapter.js"), CreateWeChatMiniProgramAdapterJs());

        string pageDir = Path.Combine(dir, "pages", "index");
        Directory.CreateDirectory(pageDir);
        WriteText(
            Path.Combine(pageDir, "index.json"),
            """
            {
              "disableScroll": true
            }
            """);
        WriteText(
            Path.Combine(pageDir, "index.wxml"),
            """
            <view class="xengine-container">
              <canvas
                id="xengine-canvas"
                type="webgl2"
                class="xengine-canvas"
                bindtouchstart="onTouchStart"
                bindtouchmove="onTouchMove"
                bindtouchend="onTouchEnd"
                bindtouchcancel="onTouchCancel">
              </canvas>
              <input
                wx:if="{{showInput}}"
                class="xengine-hidden-input"
                focus="{{showInput}}"
                value="{{inputValue}}"
                maxlength="{{maxLength}}"
                bindinput="onImeInput"
                bindconfirm="onImeConfirm"
                bindblur="onImeComplete" />
            </view>
            """);
        WriteText(
            Path.Combine(pageDir, "index.wxss"),
            """
            .xengine-container { position: relative; width: 100vw; height: 100vh; overflow: hidden; }
            .xengine-canvas { width: 100%; height: 100%; display: block; }
            .xengine-hidden-input { position: fixed; left: -9999px; top: 0; width: 1px; height: 1px; opacity: 0; }
            """);
        WriteText(
            Path.Combine(pageDir, "index.js"),
            """
            const miniappAdapter = require('../../miniapp-adapter.js');

            Page({
              data: { showInput: false, inputValue: '', maxLength: 256 },
              onReady() {
                const self = this;
                const query = wx.createSelectorQuery();
                query.select('#xengine-canvas').node().exec(function (res) {
                  const canvas = res && res[0] && res[0].node;
                  if (!canvas) {
                    console.error('[XEngine] WeChatMiniProgram canvas node not found');
                    return;
                  }
                  const info = (typeof wx.getWindowInfo === 'function' ? wx.getWindowInfo() : wx.getSystemInfoSync()) || {};
                  miniappAdapter.adapt(canvas, info.windowWidth || 375, info.windowHeight || 667, self);
                  require('../../game.js');
                });
              },
              onTouchStart(e) { if (globalThis.__xengineDispatchMiniAppTouch) globalThis.__xengineDispatchMiniAppTouch('start', e); },
              onTouchMove(e) { if (globalThis.__xengineDispatchMiniAppTouch) globalThis.__xengineDispatchMiniAppTouch('move', e); },
              onTouchEnd(e) { if (globalThis.__xengineDispatchMiniAppTouch) globalThis.__xengineDispatchMiniAppTouch('end', e); },
              onTouchCancel(e) { if (globalThis.__xengineDispatchMiniAppTouch) globalThis.__xengineDispatchMiniAppTouch('cancel', e); },
              onImeInput(e) { if (globalThis.__xengineDispatchMiniAppIme) globalThis.__xengineDispatchMiniAppIme('input', e && e.detail && e.detail.value); },
              onImeConfirm(e) { this.setData({ showInput: false }); if (globalThis.__xengineDispatchMiniAppIme) globalThis.__xengineDispatchMiniAppIme('confirm', e && e.detail && e.detail.value); },
              onImeComplete(e) { this.setData({ showInput: false }); if (globalThis.__xengineDispatchMiniAppIme) globalThis.__xengineDispatchMiniAppIme('complete', e && e.detail && e.detail.value); }
            });
            """);
    }

    private static void WriteText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content.Replace("\r\n", "\n"), s_utf8NoBom);
    }
}
