// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Globalization;
using System.IO;
using System.Text.Json;

using XEngine.Editor.Projects.Build;

namespace XEngine.Editor.Build.Web;

internal sealed record MiniGameSplashOptions(
    bool Enabled = true,
    string BackgroundHex = "#10161E",
    string ProgressColorHex = "#3DC5DE",
    string ProgressTrackHex = "#243242",
    string LogoRelativePath = "",
    string BackgroundRelativePath = "",
    WebSplashFitMode BackgroundFit = WebSplashFitMode.Cover)
{
    internal static MiniGameSplashOptions Default { get; } = new();

    internal static MiniGameSplashOptions FromProfile(WebBuildProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new MiniGameSplashOptions(
            Enabled: profile.EnableFirstScreenSplash,
            BackgroundHex: string.IsNullOrWhiteSpace(profile.SplashBackgroundHex) ? "#10161E" : profile.SplashBackgroundHex.Trim(),
            ProgressColorHex: string.IsNullOrWhiteSpace(profile.SplashProgressColorHex) ? "#3DC5DE" : profile.SplashProgressColorHex.Trim(),
            ProgressTrackHex: "#243242",
            LogoRelativePath: profile.SplashLogoAssetPath ?? string.Empty,
            BackgroundRelativePath: profile.SplashBackgroundAssetPath ?? string.Empty,
            BackgroundFit: profile.SplashBackgroundFit);
    }
}

/// <summary>
/// Generates a zero-dependency clean-room WebGL2/WebGL1 first-screen splash renderer
/// (<c>first-screen.js</c>) for mini-game cold starts. Draws a configurable background,
/// optional logo, and smooth multi-stage progress bar while subpackages and Mono-WASM
/// initialize, then releases every GL resource and restores bindings cleanly before engine handoff.
/// Automatically bypasses WebGL initialization when WebGPU is active on the canvas.
/// </summary>
internal static class MiniGameFirstScreenTemplate
{
    internal const string FirstScreenRelativePath = "first-screen.js";

    /// <summary>
    /// Copies optional user-configured splash logo/background images from <paramref name="projectRoot"/>
    /// into <c>splash/</c> inside <paramref name="miniGameDirectory"/> and returns updated options with
    /// package-relative image paths.
    /// </summary>
    internal static MiniGameSplashOptions StageSplashAssets(
        string miniGameDirectory,
        string? projectRoot,
        MiniGameSplashOptions? options)
    {
        MiniGameSplashOptions effective = options ?? MiniGameSplashOptions.Default;
        if (!effective.Enabled)
            return effective;

        string logoRel = CopySplashAssetIfFound(miniGameDirectory, projectRoot, effective.LogoRelativePath, "logo");
        string bgRel = CopySplashAssetIfFound(miniGameDirectory, projectRoot, effective.BackgroundRelativePath, "bg");
        if (logoRel == effective.LogoRelativePath && bgRel == effective.BackgroundRelativePath)
            return effective;

        return effective with
        {
            LogoRelativePath = logoRel,
            BackgroundRelativePath = bgRel,
        };
    }

    internal static (float R, float G, float B, float A) ParseHexColor(string? hex, float fallbackR, float fallbackG, float fallbackB)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return (fallbackR, fallbackG, fallbackB, 1f);

        string s = hex.Trim();
        if (s.StartsWith('#'))
            s = s[1..];

        if (s.Length == 3)
            s = new string([s[0], s[0], s[1], s[1], s[2], s[2]]);

        if (s.Length is 6 or 8 &&
            byte.TryParse(s.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
            byte.TryParse(s.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
            byte.TryParse(s.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            byte a = 255;
            if (s.Length == 8)
                byte.TryParse(s.AsSpan(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a);
            return (r / 255f, g / 255f, b / 255f, a / 255f);
        }

        return (fallbackR, fallbackG, fallbackB, 1f);
    }

    internal static string CreateFirstScreenJs(MiniGameSplashOptions? options = null)
    {
        MiniGameSplashOptions cfg = options ?? MiniGameSplashOptions.Default;
        var bg = ParseHexColor(cfg.BackgroundHex, 16f / 255f, 22f / 255f, 30f / 255f);
        var bar = ParseHexColor(cfg.ProgressColorHex, 61f / 255f, 197f / 255f, 222f / 255f);
        var track = ParseHexColor(cfg.ProgressTrackHex, 36f / 255f, 50f / 255f, 66f / 255f);

        string bgVec = FormatVec4(bg);
        string barVec = FormatVec4(bar);
        string trackVec = FormatVec4(track);
        string logoPathLiteral = JsonSerializer.Serialize(NormalizeRelative(cfg.LogoRelativePath));
        string bgPathLiteral = JsonSerializer.Serialize(NormalizeRelative(cfg.BackgroundRelativePath));
        string fitLiteral = JsonSerializer.Serialize(cfg.BackgroundFit.ToString());

        return $$"""
            // XEngine zero-dependency WebGL2/WebGL1 first-screen splash renderer.
            // Clean-room implementation: platform-agnostic, delegates image/rAF hooks to __xenginePal.
            // Cleans up all GL shaders, buffers, VAOs, textures, and bindings on end() before handoff.

            const DEFAULT_CONFIG = {
              bgColor: {{bgVec}},
              barColor: {{barVec}},
              trackColor: {{trackVec}},
              logoPath: {{logoPathLiteral}},
              bgPath: {{bgPathLiteral}},
              bgFit: {{fitLiteral}}
            };

            const COLOR_VS =
              'attribute vec2 aPos;\n' +
              'uniform vec4 uRect;\n' +
              'void main() {\n' +
              '  vec2 p = mix(uRect.xy, uRect.zw, aPos);\n' +
              '  gl_Position = vec4(p, 0.0, 1.0);\n' +
              '}\n';

            const COLOR_FS =
              'precision mediump float;\n' +
              'uniform vec4 uColor;\n' +
              'void main() {\n' +
              '  gl_FragColor = uColor;\n' +
              '}\n';

            const TEX_VS =
              'attribute vec2 aPos;\n' +
              'uniform vec4 uRect;\n' +
              'varying vec2 vUv;\n' +
              'void main() {\n' +
              '  vec2 p = mix(uRect.xy, uRect.zw, aPos);\n' +
              '  vUv = vec2(aPos.x, 1.0 - aPos.y);\n' +
              '  gl_Position = vec4(p, 0.0, 1.0);\n' +
              '}\n';

            const TEX_FS =
              'precision mediump float;\n' +
              'varying vec2 vUv;\n' +
              'uniform sampler2D uTex;\n' +
              'uniform float uAlpha;\n' +
              'void main() {\n' +
              '  vec4 c = texture2D(uTex, vUv);\n' +
              '  gl_FragColor = vec4(c.rgb, c.a * uAlpha);\n' +
              '}\n';

            function compileShader(gl, type, src) {
              const sh = gl.createShader(type);
              if (!sh) return null;
              gl.shaderSource(sh, src);
              gl.compileShader(sh);
              if (gl.getShaderParameter && !gl.getShaderParameter(sh, gl.COMPILE_STATUS)) {
                gl.deleteShader(sh);
                return null;
              }
              return sh;
            }

            function linkProgram(gl, vsSrc, fsSrc) {
              const vs = compileShader(gl, gl.VERTEX_SHADER, vsSrc);
              const fs = compileShader(gl, gl.FRAGMENT_SHADER, fsSrc);
              if (!vs || !fs) {
                if (vs) gl.deleteShader(vs);
                if (fs) gl.deleteShader(fs);
                return null;
              }
              const prog = gl.createProgram();
              if (!prog) {
                gl.deleteShader(vs);
                gl.deleteShader(fs);
                return null;
              }
              gl.attachShader(prog, vs);
              gl.attachShader(prog, fs);
              if (gl.bindAttribLocation) gl.bindAttribLocation(prog, 0, 'aPos');
              gl.linkProgram(prog);
              gl.deleteShader(vs);
              gl.deleteShader(fs);
              if (gl.getProgramParameter && !gl.getProgramParameter(prog, gl.LINK_STATUS)) {
                gl.deleteProgram(prog);
                return null;
              }
              return prog;
            }

            function computeFitRect(canvasW, canvasH, imgW, imgH, mode, maxFraction) {
              const cw = Math.max(1, canvasW || 1);
              const ch = Math.max(1, canvasH || 1);
              const iw = Math.max(1, imgW || 1);
              const ih = Math.max(1, imgH || 1);
              const canvasAspect = cw / ch;
              const imgAspect = iw / ih;
              let sx = 1;
              let sy = 1;
              if (mode === 'Cover') {
                if (imgAspect > canvasAspect) sx = imgAspect / canvasAspect;
                else sy = canvasAspect / imgAspect;
              } else if (mode === 'FitWidth') {
                sy = canvasAspect / imgAspect;
              } else if (mode === 'FitHeight') {
                sx = imgAspect / canvasAspect;
              } else {
                // Contain
                if (imgAspect > canvasAspect) sy = canvasAspect / imgAspect;
                else sx = imgAspect / canvasAspect;
              }
              const scale = typeof maxFraction === 'number' && maxFraction > 0 ? maxFraction : 1;
              const hx = sx * scale;
              const hy = sy * scale;
              return [-hx, -hy, hx, hy];
            }

            function start(canvas, pal, overrideConfig) {
              const P = pal || globalThis.__xenginePal || null;
              const cfg = {};
              for (const k in DEFAULT_CONFIG) cfg[k] = DEFAULT_CONFIG[k];
              if (overrideConfig && typeof overrideConfig === 'object') {
                for (const k in overrideConfig) cfg[k] = overrideConfig[k];
              }

              const state = {
                active: false,
                ended: false,
                bypassedForWebGpu: false,
                hasGl: false,
                progress: 0,
                displayedProgress: 0,
                stage: 'init',
                framesRendered: 0,
                glCleanedUp: false
              };
              globalThis.__xengineFirstScreenState = state;

              // WebGPU safety guard: never acquire a WebGL context on a WebGPU canvas.
              if (P && P.allowWebGpu && globalThis.__xengineHasWebGpu) {
                state.bypassedForWebGpu = true;
                const noopController = {
                  setProgress: function (v, stage) {
                    const c = Math.max(0, Math.min(1, Number(v) || 0));
                    if (c > state.progress) state.progress = c;
                    if (stage) state.stage = String(stage);
                  },
                  end: function () {
                    state.active = false;
                    state.ended = true;
                  },
                  isActive: function () { return false; },
                  getState: function () { return state; }
                };
                return noopController;
              }

              state.active = true;
              let gl = null;
              if (canvas && typeof canvas.getContext === 'function') {
                const attrs = { alpha: false, antialias: false, depth: false, stencil: false, preserveDrawingBuffer: false };
                try { gl = canvas.getContext('webgl2', attrs) || canvas.getContext('webgl', attrs); } catch (_) { gl = null; }
              }

              let colorProg = null;
              let texProg = null;
              let quadBuf = null;
              let vao = null;
              let bgTex = null;
              let logoTex = null;
              let bgSize = null;
              let logoSize = null;
              let uColorRect = null;
              let uColorVal = null;
              let uTexRect = null;
              let uTexSampler = null;
              let uTexAlpha = null;

              if (gl) {
                colorProg = linkProgram(gl, COLOR_VS, COLOR_FS);
                texProg = linkProgram(gl, TEX_VS, TEX_FS);
                if (colorProg) {
                  state.hasGl = true;
                  quadBuf = gl.createBuffer();
                  const verts = new Float32Array([0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 0, 1]);
                  if (typeof gl.createVertexArray === 'function') {
                    vao = gl.createVertexArray();
                    gl.bindVertexArray(vao);
                  }
                  gl.bindBuffer(gl.ARRAY_BUFFER, quadBuf);
                  gl.bufferData(gl.ARRAY_BUFFER, verts, gl.STATIC_DRAW);
                  gl.enableVertexAttribArray(0);
                  gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
                  if (vao && typeof gl.bindVertexArray === 'function') gl.bindVertexArray(null);
                  gl.bindBuffer(gl.ARRAY_BUFFER, null);
                  gl.disableVertexAttribArray(0);

                  uColorRect = gl.getUniformLocation(colorProg, 'uRect');
                  uColorVal = gl.getUniformLocation(colorProg, 'uColor');
                  if (texProg) {
                    uTexRect = gl.getUniformLocation(texProg, 'uRect');
                    uTexSampler = gl.getUniformLocation(texProg, 'uTex');
                    uTexAlpha = gl.getUniformLocation(texProg, 'uAlpha');
                  }
                }
              }

              function uploadImageTexture(img) {
                if (!gl || !state.active || !img) return null;
                const tex = gl.createTexture();
                if (!tex) return null;
                gl.bindTexture(gl.TEXTURE_2D, tex);
                gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
                gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
                gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
                gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
                gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, img);
                gl.bindTexture(gl.TEXTURE_2D, null);
                return tex;
              }

              function loadImageAsync(relPath, onReady) {
                if (!relPath || !P || typeof P.createImage !== 'function') return;
                if (typeof P.fileExists === 'function' && !P.fileExists(relPath)) return;
                try {
                  const img = P.createImage();
                  if (!img) return;
                  img.onload = function () {
                    if (!state.active) return;
                    onReady(img);
                  };
                  img.onerror = function () {};
                  img.src = relPath;
                } catch (_) { /* ignore optional image */ }
              }

              if (state.hasGl && texProg) {
                if (cfg.bgPath) {
                  loadImageAsync(cfg.bgPath, function (img) {
                    bgTex = uploadImageTexture(img);
                    bgSize = { w: img.width || 1, h: img.height || 1 };
                  });
                }
                if (cfg.logoPath) {
                  loadImageAsync(cfg.logoPath, function (img) {
                    logoTex = uploadImageTexture(img);
                    logoSize = { w: img.width || 1, h: img.height || 1 };
                  });
                }
              }

              function drawColorQuad(rect, rgba) {
                gl.useProgram(colorProg);
                gl.uniform4f(uColorRect, rect[0], rect[1], rect[2], rect[3]);
                gl.uniform4f(uColorVal, rgba[0], rgba[1], rgba[2], rgba[3]);
                gl.drawArrays(gl.TRIANGLES, 0, 6);
              }

              function drawTexturedQuad(rect, tex, alpha) {
                if (!texProg || !tex) return;
                gl.useProgram(texProg);
                gl.activeTexture(gl.TEXTURE0);
                gl.bindTexture(gl.TEXTURE_2D, tex);
                gl.uniform1i(uTexSampler, 0);
                gl.uniform4f(uTexRect, rect[0], rect[1], rect[2], rect[3]);
                gl.uniform1f(uTexAlpha, alpha);
                gl.drawArrays(gl.TRIANGLES, 0, 6);
                gl.bindTexture(gl.TEXTURE_2D, null);
              }

              function renderFrame() {
                if (!state.active) return;
                state.displayedProgress += (state.progress - state.displayedProgress) * 0.25;
                if (Math.abs(state.progress - state.displayedProgress) < 0.002)
                  state.displayedProgress = state.progress;
                state.framesRendered++;

                if (!gl || !state.hasGl || !colorProg || !quadBuf) return;
                const w = Math.max(1, (canvas && canvas.width) || 1);
                const h = Math.max(1, (canvas && canvas.height) || 1);
                gl.viewport(0, 0, w, h);
                gl.disable(gl.DEPTH_TEST);
                gl.disable(gl.CULL_FACE);
                gl.enable(gl.BLEND);
                gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
                gl.clearColor(cfg.bgColor[0], cfg.bgColor[1], cfg.bgColor[2], 1.0);
                gl.clear(gl.COLOR_BUFFER_BIT);

                if (vao && typeof gl.bindVertexArray === 'function') {
                  gl.bindVertexArray(vao);
                } else {
                  gl.bindBuffer(gl.ARRAY_BUFFER, quadBuf);
                  gl.enableVertexAttribArray(0);
                  gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
                }

                if (bgTex && bgSize) {
                  drawTexturedQuad(computeFitRect(w, h, bgSize.w, bgSize.h, cfg.bgFit, 1.0), bgTex, 1.0);
                }
                if (logoTex && logoSize) {
                  drawTexturedQuad(computeFitRect(w, h, logoSize.w, logoSize.h, 'Contain', 0.34), logoTex, 1.0);
                } else {
                  // Minimal geometric placeholder emblem when no custom logo image is supplied.
                  const aspect = w / h;
                  const eh = 0.09;
                  const ew = eh / Math.max(0.5, aspect);
                  drawColorQuad([-ew, -eh + 0.08, ew, eh + 0.08], [cfg.barColor[0], cfg.barColor[1], cfg.barColor[2], 0.22]);
                  drawColorQuad([-ew * 0.52, -eh * 0.52 + 0.08, ew * 0.52, eh * 0.52 + 0.08], [cfg.barColor[0], cfg.barColor[1], cfg.barColor[2], 0.85]);
                }

                // Bottom progress track and bar.
                const barLeft = -0.58;
                const barRight = 0.58;
                const barBottom = -0.78;
                const barTop = -0.745;
                drawColorQuad([barLeft, barBottom, barRight, barTop], cfg.trackColor);
                const clamped = Math.max(0, Math.min(1, state.displayedProgress));
                if (clamped > 0.001) {
                  const fillRight = barLeft + (barRight - barLeft) * clamped;
                  drawColorQuad([barLeft, barBottom, fillRight, barTop], cfg.barColor);
                }

                // Restore GL bindings after every splash frame to avoid polluting engine state.
                if (vao && typeof gl.bindVertexArray === 'function') gl.bindVertexArray(null);
                gl.useProgram(null);
                gl.bindBuffer(gl.ARRAY_BUFFER, null);
                gl.bindTexture(gl.TEXTURE_2D, null);
                gl.disable(gl.BLEND);
                gl.disableVertexAttribArray(0);
              }

              let rafId = 0;
              function scheduleNext() {
                if (!state.active) return;
                const req = P && typeof P.requestAnimationFrame === 'function'
                  ? function (cb) { return P.requestAnimationFrame(cb, canvas); }
                  : function (cb) { return setTimeout(cb, 16); };
                rafId = req(function () {
                  if (!state.active) return;
                  renderFrame();
                  scheduleNext();
                });
              }

              renderFrame();
              scheduleNext();

              function setProgress(value, stage) {
                const clamped = Math.max(0, Math.min(1, Number(value) || 0));
                if (clamped > state.progress) state.progress = clamped;
                if (stage) state.stage = String(stage);
                if (typeof globalThis.__xengineOnSplashProgress === 'function') {
                  try { globalThis.__xengineOnSplashProgress(state.progress, state.stage); } catch (_) {}
                }
              }

              function end() {
                if (state.ended) return;
                state.active = false;
                state.ended = true;
                if (rafId) {
                  if (P && typeof P.cancelAnimationFrame === 'function') P.cancelAnimationFrame(rafId, canvas);
                  else clearTimeout(rafId);
                  rafId = 0;
                }
                if (gl) {
                  try {
                    if (vao && typeof gl.bindVertexArray === 'function') gl.bindVertexArray(null);
                    gl.useProgram(null);
                    gl.bindBuffer(gl.ARRAY_BUFFER, null);
                    gl.bindTexture(gl.TEXTURE_2D, null);
                    gl.disable(gl.BLEND);
                    gl.disableVertexAttribArray(0);
                    gl.disableVertexAttribArray(1);
                    if (quadBuf) { gl.deleteBuffer(quadBuf); quadBuf = null; }
                    if (bgTex) { gl.deleteTexture(bgTex); bgTex = null; }
                    if (logoTex) { gl.deleteTexture(logoTex); logoTex = null; }
                    if (vao && typeof gl.deleteVertexArray === 'function') { gl.deleteVertexArray(vao); vao = null; }
                    if (colorProg) { gl.deleteProgram(colorProg); colorProg = null; }
                    if (texProg) { gl.deleteProgram(texProg); texProg = null; }
                    state.glCleanedUp = true;
                  } catch (_) {
                    state.glCleanedUp = false;
                  }
                } else {
                  state.glCleanedUp = true;
                }
              }

              return {
                setProgress: setProgress,
                end: end,
                isActive: function () { return state.active; },
                getState: function () { return state; }
              };
            }

            module.exports = {
              start: start,
              DEFAULT_CONFIG: DEFAULT_CONFIG
            };
            """;
    }

    private static string FormatVec4((float R, float G, float B, float A) c) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"[{c.R:0.####}, {c.G:0.####}, {c.B:0.####}, {c.A:0.####}]");

    private static string NormalizeRelative(string? rel)
    {
        if (string.IsNullOrWhiteSpace(rel))
            return string.Empty;
        return rel.Replace('\\', '/').TrimStart('/');
    }

    private static string CopySplashAssetIfFound(
        string miniGameDirectory,
        string? projectRoot,
        string? configuredPath,
        string slotName)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
            return string.Empty;

        string trimmed = configuredPath.Trim();
        string? source = null;
        if (Path.IsPathRooted(trimmed) && File.Exists(trimmed))
        {
            source = trimmed;
        }
        else if (!string.IsNullOrWhiteSpace(projectRoot))
        {
            string candidate = Path.Combine(projectRoot, trimmed);
            if (File.Exists(candidate))
                source = candidate;
            else
            {
                string assetsCandidate = Path.Combine(projectRoot, "Assets", trimmed);
                if (File.Exists(assetsCandidate))
                    source = assetsCandidate;
            }
        }

        if (source == null)
            return NormalizeRelative(trimmed);

        string ext = Path.GetExtension(source);
        if (string.IsNullOrWhiteSpace(ext))
            ext = ".png";
        string relDest = "splash/" + slotName + ext.ToLowerInvariant();
        string fullDest = Path.Combine(miniGameDirectory, "splash", slotName + ext.ToLowerInvariant());
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest)!);
        File.Copy(source, fullDest, overwrite: true);
        return relDest;
    }
}
