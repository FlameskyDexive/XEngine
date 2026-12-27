// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Globalization;
using System.Text.Json;

namespace XEngine.Runtime.Platforms.Browser;

/// <summary>
/// Clean-room bridge component for mini-game OpenDataContext (开放数据域) social/leaderboard rendering.
/// Synchronizes the <c>sharedCanvas</c> viewport (enforcing WeChat's <c>&gt; 513</c> minimum-side guard
/// to avoid blank sub-context textures) and posts structured JSON messages to <c>openDataContext/index.js</c>.
/// </summary>
public sealed class MiniGameSubContextView : MonoBehaviour
{
    /// <summary>
    /// WeChat mini-game containers can render a blank <c>sharedCanvas</c> when either dimension is
    /// &lt;= 513 px; clamping the shorter side to 514 while preserving aspect ratio avoids the quirk.
    /// </summary>
    public const int WeChatMinSharedCanvasSide = 514;

    public int ViewportWidth { get; set; } = 750;
    public int ViewportHeight { get; set; } = 1024;
    public bool AutoSyncOnEnable { get; set; } = true;
    public bool EnforceWeChatMinSideGuard { get; set; } = true;

    public int EffectiveWidth { get; private set; }
    public int EffectiveHeight { get; private set; }

    /// <summary>
    /// Computes the effective <c>sharedCanvas</c> pixel dimensions, applying the WeChat minimum-side
    /// guard (&gt; 513 px) while preserving aspect ratio when running on WeChat containers.
    /// </summary>
    public static (int Width, int Height) ResolveEffectiveDimensions(
        int requestedWidth,
        int requestedHeight,
        MiniGamePlatformKind platformKind,
        bool enforceWeChatGuard = true)
    {
        int w = Math.Max(1, requestedWidth);
        int h = Math.Max(1, requestedHeight);

        if (enforceWeChatGuard &&
            platformKind is MiniGamePlatformKind.WeChat or MiniGamePlatformKind.WeChatMiniProgram)
        {
            int minSide = Math.Min(w, h);
            if (minSide < WeChatMinSharedCanvasSide)
            {
                double scale = (double)WeChatMinSharedCanvasSide / minSide;
                w = Math.Max(WeChatMinSharedCanvasSide, (int)Math.Ceiling(w * scale));
                h = Math.Max(WeChatMinSharedCanvasSide, (int)Math.Ceiling(h * scale));
            }
        }

        return (w, h);
    }

    public override void OnEnable()
    {
        if (AutoSyncOnEnable)
            SyncViewport(ViewportWidth, ViewportHeight);
    }

    public bool SyncViewport(int width, int height)
    {
        ViewportWidth = Math.Max(1, width);
        ViewportHeight = Math.Max(1, height);
        (int ew, int eh) = ResolveEffectiveDimensions(
            ViewportWidth,
            ViewportHeight,
            MiniGamePlatform.Current.PlatformKind,
            EnforceWeChatMinSideGuard);
        EffectiveWidth = ew;
        EffectiveHeight = eh;

        string payload = string.Create(CultureInfo.InvariantCulture, $"{ew},{eh}");
        return MiniGameHostBridge.DispatchCommand("opendata.viewport", payload);
    }

    public bool PostMessage(string messageType, string? jsonPayload = null)
    {
        if (string.IsNullOrWhiteSpace(messageType))
            return false;

        string envelope = JsonSerializer.Serialize(new
        {
            type = messageType.Trim(),
            width = EffectiveWidth > 0 ? EffectiveWidth : ViewportWidth,
            height = EffectiveHeight > 0 ? EffectiveHeight : ViewportHeight,
            data = jsonPayload ?? string.Empty,
        });
        return MiniGameHostBridge.DispatchCommand("opendata.post", envelope);
    }

    public bool Clear() => PostMessage("clear");
}
