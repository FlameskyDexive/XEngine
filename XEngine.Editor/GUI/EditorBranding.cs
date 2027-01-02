// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.Theming;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>Draw the same theme and DPI-aware mark as the editor's brand menu.</summary>
internal static class EditorBranding
{
    private static DateTime s_retryAfterUtc;

    internal static void Draw(XEngine.Quill.Canvas canvas, Rect rect, byte alpha = 255)
    {
        if (s_retryAfterUtc != default && DateTime.UtcNow < s_retryAfterUtc)
            return;

        try
        {
            EditorIcons.XEngineLogo.Draw(canvas, rect, Color.FromArgb(alpha, 255, 255, 255));
            s_retryAfterUtc = default;
        }
        catch (Exception ex)
        {
            // Device loss during project open can temporarily prevent texture uploads.
            s_retryAfterUtc = DateTime.UtcNow.AddSeconds(5);
            Runtime.Debug.LogWarning($"[Branding] logo upload skipped: {ex.Message}");
        }
    }
}
