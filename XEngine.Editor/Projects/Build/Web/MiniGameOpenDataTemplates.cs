// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Text;

namespace XEngine.Editor.Build.Web;

/// <summary>
/// Generates the clean-room lightweight Canvas 2D OpenDataContext (<c>openDataContext/index.js</c>)
/// scaffold for mini-game containers that support social/leaderboard sub-contexts (WeChat, Douyin,
/// Baidu, QQ). Zero external dependencies.
/// </summary>
internal static class MiniGameOpenDataTemplates
{
    internal const string DirectoryName = "openDataContext";
    internal const string EntryRelativePath = "openDataContext/index.js";

    internal static void WriteScaffold(string miniGameDirectory, MiniGamePlatformDescriptor descriptor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(miniGameDirectory);
        ArgumentNullException.ThrowIfNull(descriptor);
        if (!descriptor.SupportsOpenDataContext)
            return;

        string dir = Path.Combine(miniGameDirectory, DirectoryName);
        Directory.CreateDirectory(dir);
        File.WriteAllText(
            Path.Combine(dir, "index.js"),
            CreateOpenDataIndexJs(descriptor).Replace("\r\n", "\n"),
            new UTF8Encoding(false));
    }

    internal static string CreateOpenDataIndexJs(MiniGamePlatformDescriptor descriptor)
    {
        string api = string.IsNullOrWhiteSpace(descriptor.GlobalApiName) ? "wx" : descriptor.GlobalApiName;
        return $$"""
            // XEngine clean-room OpenDataContext Canvas 2D renderer ({{descriptor.DisplayName}}).
            // Renders social/leaderboard cards into sharedCanvas without third-party UI dependencies.

            const host = typeof {{api}} !== 'undefined' ? {{api}} : globalThis;
            const sharedCanvas = typeof host.getSharedCanvas === 'function' ? host.getSharedCanvas() : null;
            const ctx = sharedCanvas && typeof sharedCanvas.getContext === 'function'
              ? sharedCanvas.getContext('2d')
              : null;

            function clearCanvas() {
              if (!ctx || !sharedCanvas) return;
              ctx.clearRect(0, 0, sharedCanvas.width || 1, sharedCanvas.height || 1);
            }

            function renderLeaderboard(payload) {
              if (!ctx || !sharedCanvas) return;
              const w = Math.max(1, sharedCanvas.width || 514);
              const h = Math.max(1, sharedCanvas.height || 514);
              ctx.clearRect(0, 0, w, h);

              ctx.fillStyle = 'rgba(16, 22, 30, 0.92)';
              ctx.fillRect(0, 0, w, h);

              const title = (payload && payload.title) || 'Leaderboard';
              ctx.fillStyle = '#E6F4F9';
              ctx.font = 'bold 28px sans-serif';
              ctx.fillText(String(title), 28, 48);

              const items = (payload && Array.isArray(payload.items)) ? payload.items : [];
              let y = 92;
              for (let i = 0; i < items.length && y < h - 36; i++) {
                const row = items[i] || {};
                ctx.fillStyle = i % 2 === 0 ? 'rgba(255, 255, 255, 0.06)' : 'rgba(255, 255, 255, 0.02)';
                ctx.fillRect(20, y - 26, w - 40, 44);
                ctx.fillStyle = '#3DC5DE';
                ctx.font = 'bold 22px sans-serif';
                ctx.fillText('#' + (i + 1), 32, y + 4);
                ctx.fillStyle = '#FFFFFF';
                ctx.font = '22px sans-serif';
                ctx.fillText(String(row.name || 'Player'), 92, y + 4);
                ctx.fillStyle = '#B8D4E3';
                ctx.fillText(String(row.score != null ? row.score : 0), Math.max(220, w - 140), y + 4);
                y += 52;
              }
            }

            function handleMessage(msg) {
              if (!msg || typeof msg !== 'object') return;
              if (msg.type === 'viewport' && sharedCanvas) {
                if (msg.width > 0) sharedCanvas.width = msg.width | 0;
                if (msg.height > 0) sharedCanvas.height = msg.height | 0;
                return;
              }
              if (msg.type === 'clear') {
                clearCanvas();
                return;
              }
              if (msg.type === 'leaderboard') {
                let parsed = msg;
                if (typeof msg.data === 'string' && msg.data.length > 0) {
                  try { parsed = JSON.parse(msg.data); } catch (_) { parsed = msg; }
                }
                renderLeaderboard(parsed);
              }
            }

            if (typeof host.onMessage === 'function') {
              host.onMessage(handleMessage);
            }

            module.exports = { handleMessage: handleMessage, clearCanvas: clearCanvas };
            """;
    }
}
