using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Scribe;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.Hudmesh;

/// <summary>
/// Floating damage number (UnityHUD HUDNumberMesh port): a dynamic widget with a style, a
/// lifetime driven by the style's curves, camera-space spawn offset, and two glyph modes —
/// digit-atlas art or SDF text. Not attached to the stack; expiring sets IsValid false and
/// the owning <see cref="HudObject"/> recycles it.
/// </summary>
[Pool]
internal sealed class HudNumberWidget : HudWidget
{
    private const float PixelsPerUnit = HudManager.DefaultPixelsPerUnit;

    private HudNumberStyle? _style;
    private readonly HudQuad[] _digitQuads = new HudQuad[24]; // optional prefix + sign + up to 20 digits
    private readonly int[] _digitSlots = new int[24];
    private int _digitCount;

    // SDF mode state
    private TextLayout? _layout;
    private HudFontRenderer? _renderer;
    private float _blockW;
    private float _blockH;

    private float _startTime;
    private float _endTime;
    private float _alpha = 1f;
    private Float2 _startOffset;

    private static readonly Color32 Color32White = new(255, 255, 255, 255);

    public void Push(HudNumberStyle style, int number, HudSpriteTable sprites,
        Float3 spawnPos, Float3 roleOffset, float now)
    {
        _style = style;
        Anchor = spawnPos;
        RoleOffset = roleOffset;
        _startTime = now;
        _endTime = now + style.Lifetime;
        _alpha = 1f;
        _startOffset = Float2.Zero;
        Offset = _startOffset;
        Scale = 1f;

        string text = BuildNumberText(style, number);
        if (style.Mode == HudNumberMode.DigitAtlas)
        {
            _layout = null;
            WriteDigits(text, sprites);
        }
        else
        {
            BuildTextLayout(text, style);
        }

        IsValid = true;
    }

    private static string BuildNumberText(HudNumberStyle style, int number)
    {
        if (style.Sign && number > 0)
            return "+" + number.ToString();
        if (!style.Sign && number < 0)
            return (-number).ToString();
        return number.ToString();
    }

    public override void Tick(float now)
    {
        if (!IsValid || _style is null)
            return;
        if (now >= _endTime)
        {
            IsValid = false;
            return;
        }

        float d = now - _startTime;
        _alpha = _style.AlphaCurve.Keys.Count > 0 ? _style.AlphaCurve.Evaluate(d) : 1f;
        Scale = _style.ScaleCurve.Keys.Count > 0 ? _style.ScaleCurve.Evaluate(d) : 1f;
        float moveX = _style.MoveXCurve.Keys.Count > 0 ? _style.MoveXCurve.Evaluate(d) : 0f;
        float moveY = _style.MoveCurve.Keys.Count > 0 ? _style.MoveCurve.Evaluate(d) : 0f;
        Offset = new Float2(_startOffset.X + moveX * PixelsPerUnit, _startOffset.Y + moveY * PixelsPerUnit);
    }

    public override void Fill(List<HudMeshData?> targets, in HudFillContext context)
    {
        if (_style is null)
            return;

        if (_style.Mode == HudNumberMode.DigitAtlas)
        {
            Color32 topColor = MultiplyAlpha(_style.Color, _alpha);
            Color32 bottomColor = _style.BottomColor.A > 0f
                ? MultiplyAlpha(_style.BottomColor, _alpha)
                : topColor;
            for (int i = 0; i < _digitCount; i++)
            {
                int slot = _digitSlots[i];
                if (slot < 0 || slot >= targets.Count)
                    continue;
                HudMeshData? target = targets[slot];
                if (target is null)
                    continue;
                // Quad colors are per-frame state, so writing the tinted color directly is safe.
                ref HudQuad q = ref _digitQuads[i];
                q.ColorBL = bottomColor; q.ColorBR = bottomColor; q.ColorTR = topColor; q.ColorTL = topColor;
                target.AppendQuad(Anchor, context.RightStep, context.UpStep, q, Offset.X, Offset.Y, Scale);
            }
        }
        else if (_layout is not null)
        {
            _renderer ??= new HudFontRenderer();
            if (targets.Count == 0 || targets[0] is not HudMeshData fontTarget)
                return;

            float a = float.Clamp(_alpha, 0f, 1f);
            Color fillColor = new(_style.Color.R, _style.Color.G, _style.Color.B, _style.Color.A * a);
            FontColor color = new(fillColor.R, fillColor.G, fillColor.B, fillColor.A);
            float shift = HudTextWidget.AlignShift(_style.Align);

            if (_style.OutlineWidth > 0f)
            {
                Color outlinePassColor = new(_style.OutlineColor.R, _style.OutlineColor.G,
                    _style.OutlineColor.B, _style.OutlineColor.A * a);
                FontColor outline = new(outlinePassColor.R, outlinePassColor.G,
                    outlinePassColor.B, outlinePassColor.A);
                EmitPass(fontTarget, context, shift, outlinePassColor, outline, -_style.OutlineWidth, -_style.OutlineWidth);
                EmitPass(fontTarget, context, shift, outlinePassColor, outline, -_style.OutlineWidth, _style.OutlineWidth);
                EmitPass(fontTarget, context, shift, outlinePassColor, outline, _style.OutlineWidth, -_style.OutlineWidth);
                EmitPass(fontTarget, context, shift, outlinePassColor, outline, _style.OutlineWidth, _style.OutlineWidth);
            }
            EmitPass(fontTarget, context, shift, fillColor, color, 0f, 0f);
        }
    }

    private void EmitPass(HudMeshData target, in HudFillContext context, float shift,
        in Color passColor, in FontColor color, float passOffsetX, float passOffsetY)
    {
        _renderer!.Begin(target, Anchor, context, Offset.X + passOffsetX, Offset.Y + passOffsetY,
            Scale, shift, _blockW, _blockH, passColor,
            Color32White, Color32White, Color32White, Color32White);
        UIFontSystem.Default.System.DrawLayout(_layout, Float2.Zero, color, _renderer);
    }

    private void WriteDigits(string digits, HudSpriteTable table)
    {
        _digitCount = 0;

        float width = 0f;
        float height = 0f;

        if (!string.IsNullOrEmpty(_style!.PrefixGlyph))
        {
            HudSpriteInfo? prefixInfo = table.Get(_style.PrefixGlyph);
            if (prefixInfo is not null && _digitCount < _digitQuads.Length)
                AppendGlyphQuad(prefixInfo, ref width, ref height);
        }

        for (int i = 0; i < digits.Length && _digitCount < _digitQuads.Length; i++)
        {
            HudSpriteInfo? info = table.Get(string.Concat(_style.Prefix, digits[i]));
            if (info is null)
                continue;
            AppendGlyphQuad(info, ref width, ref height);
        }

        if (_digitCount > 0)
            width -= _style.Gap;
        float shift = HudTextWidget.AlignShift(_style.Align) * width;
        for (int i = 0; i < _digitCount; i++)
        {
            ref HudQuad q = ref _digitQuads[i];
            float yAlign = (height - (q.OffsetTR.Y - q.OffsetBL.Y)) * 0.5f;
            q.OffsetBL = new Float2(q.OffsetBL.X - shift, q.OffsetBL.Y + yAlign);
            q.OffsetBR = new Float2(q.OffsetBR.X - shift, q.OffsetBR.Y + yAlign);
            q.OffsetTR = new Float2(q.OffsetTR.X - shift, q.OffsetTR.Y + yAlign);
            q.OffsetTL = new Float2(q.OffsetTL.X - shift, q.OffsetTL.Y + yAlign);
        }
        Size = new Float2(width, height);
    }

    private void AppendGlyphQuad(HudSpriteInfo info, ref float width, ref float height)
    {
        int idx = _digitCount++;
        _digitSlots[idx] = info.MaterialSlot;
        ref HudQuad q = ref _digitQuads[idx];
        q.OffsetBL = new Float2(width, 0f);
        q.OffsetBR = new Float2(width + info.Width, 0f);
        q.OffsetTR = new Float2(width + info.Width, info.Height);
        q.OffsetTL = new Float2(width, info.Height);
        q.UvBL = info.UvMin;
        q.UvBR = new Float2(info.UvMax.X, info.UvMin.Y);
        q.UvTR = info.UvMax;
        q.UvTL = new Float2(info.UvMin.X, info.UvMax.Y);
        q.ColorBL = Color32White;
        q.ColorBR = Color32White;
        q.ColorTR = Color32White;
        q.ColorTL = Color32White;

        width += info.Width + _style!.Gap;
        height = float.Max(height, info.Height);
    }

    private void BuildTextLayout(string text, HudNumberStyle style)
    {
        FontAsset font = FontAsset.LoadDefault();
        if (font.FontFile is null)
        {
            _layout = null;
            return;
        }
        var settings = new TextLayoutSettings
        {
            Font = font.FontFile,
            PixelSize = Maths.Max(1, style.FontSize),
            Alignment = Scribe.TextAlignment.Left,
            WrapMode = TextWrapMode.NoWrap,
            LineHeight = 1.0f,
        };
        _layout = UIFontSystem.Default.System.CreateLayout(text, settings);
        _blockW = _layout.Size.X;
        _blockH = _layout.Size.Y;
        Size = new Float2(_blockW, _blockH);
    }

    internal static Color32 MultiplyAlpha(in Color color, float alpha)
    {
        float a = float.Clamp(alpha, 0f, 1f);
        return new Color32(
            (byte)Math.Clamp((int)MathF.Round(color.R * 255f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(color.G * 255f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(color.B * 255f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(color.A * a * 255f), 0, 255));
    }

    public override void Release()
    {
        base.Release();
        _style = null;
        _digitCount = 0;
        _layout = null;
        _alpha = 1f;
    }
}
