using System;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Spine38;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Spine38.Editor;

/// <summary>Shared inspector preview surface for SkeletonDataAsset and scene components.</summary>
internal sealed class SpineInspectorPreview : IDisposable
{
    public const float DefaultHeight = 276f;
    private const float TransportHeight = 52f;
    private const float FrameStepSeconds = 1f / 30f;

    private PreviewRenderer? _preview;
    private Guid _assetId;
    private string _animationName = "";
    private string _skinName = "";
    private bool _playing = true;
    private float _speed = 1f;
    private bool _disposed;

    ~SpineInspectorPreview() => Dispose();

    public void Draw(Paper paper, string id, SkeletonDataAsset? asset, string? animationName, string? skinName,
        float width = 0f, float height = DefaultHeight)
    {
        using (paper.Column($"{id}_wrap").Width(UnitValue.Stretch()).Height(height).Margin(0, 0, 8, 8).Enter())
        {
            if (asset == null || Graphics.IsHeadless)
            {
                Origami.Label(paper, $"{id}_empty", "Assign a Skeleton Data Asset to preview.").Show();
                return;
            }

            float viewH = MathF.Max(32f, height - TransportHeight);
            float w = width > 8f ? width : 360f;
            _preview ??= new PreviewRenderer((int)Math.Max(8, w), (int)Math.Max(8, viewH));
            string anim = animationName ?? "";
            string skin = skinName ?? "";
            if (_assetId != asset.AssetID || !string.Equals(_animationName, anim, StringComparison.Ordinal)
                || !string.Equals(_skinName, skin, StringComparison.Ordinal))
            {
                SpinePreview.Apply(_preview, asset, string.IsNullOrEmpty(anim) ? null : anim,
                    string.IsNullOrEmpty(skin) ? null : skin);
                _assetId = asset.AssetID;
                _animationName = anim;
                _skinName = skin;
            }
            else if (_playing && !string.IsNullOrEmpty(anim))
            {
                SpinePreview.Tick(_preview, EditDelta() * _speed);
                EditorApplication.Instance?.FrameScheduler.RegisterAnimation(Time.UnscaledTotalTime + 0.25);
            }

            _preview.Resize((int)Math.Max(8, w), (int)Math.Max(8, viewH));
            _preview.MarkPreviewDirty();
            _preview.Render();

            Texture? tex = _preview.Result?.MainTexture;
            paper.Box($"{id}_rt")
                .Width(UnitValue.Stretch())
                .Height(viewH)
                .BackgroundColor(Color.FromArgb(255, 38, 38, 42))
                .Rounded(4)
                .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, r) =>
                {
                    float rx = (float)r.Min.X;
                    float ry = (float)r.Min.Y;
                    float rw = (float)r.Size.X;
                    float rh = (float)r.Size.Y;
                    if (tex == null || rw < 2f || rh < 2f)
                        return;
                    canvas.SetBrushTexture(tex);
                    canvas.SetBrushTextureTransform(
                        XEngine.Vector.Spatial.Transform2D.CreateTranslation(rx, ry + rh) *
                        XEngine.Vector.Spatial.Transform2D.CreateScale(rw, -rh));
                    canvas.RoundedRectFilled(rx, ry, rw, rh, 4, 4, 4, 4, new Color32(255, 255, 255, 255));
                    canvas.ClearBrushTexture();
                }));

            DrawTransport(paper, id, !string.IsNullOrEmpty(anim));
        }
    }

    private void DrawTransport(Paper paper, string id, bool hasAnim)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null || _preview == null) return;

        float time = 0f;
        float dur = 0f;
        if (hasAnim)
            SpinePreview.TryGetPlaybackInfo(_preview, out time, out dur);

        using (paper.Column($"{id}_tr").Width(UnitValue.Stretch()).Height(TransportHeight).Padding(4, 4, 2, 2).Enter())
        {
            using (paper.Row($"{id}_tr1").Width(UnitValue.Stretch()).Height(24).RowBetween(4).Enter())
            {
                paper.Box($"{id}_tr_play").Width(22).Height(22).Rounded(5)
                    .Hovered.BackgroundColor(EditorTheme.Hover).End()
                    .Text(_playing ? EditorIcons.Pause : EditorIcons.CirclePlay, font)
                    .TextColor(_playing ? EditorTheme.Accent : EditorTheme.Ink300)
                    .FontSize(12f).Alignment(TextAlignment.MiddleCenter)
                    .OnClick(0, (_, _) => _playing = !_playing);

                paper.Box($"{id}_tr_prev").Width(20).Height(22).Rounded(5)
                    .Hovered.BackgroundColor(EditorTheme.Hover).End()
                    .Text(EditorIcons.BackwardStep, font).TextColor(EditorTheme.Ink400)
                    .FontSize(11f).Alignment(TextAlignment.MiddleCenter)
                    .OnClick(0, (_, _) => { if (!hasAnim) return; _playing = false; SpinePreview.StepFrame(_preview, -FrameStepSeconds); });

                paper.Box($"{id}_tr_next").Width(20).Height(22).Rounded(5)
                    .Hovered.BackgroundColor(EditorTheme.Hover).End()
                    .Text(EditorIcons.ForwardStep, font).TextColor(EditorTheme.Ink400)
                    .FontSize(11f).Alignment(TextAlignment.MiddleCenter)
                    .OnClick(0, (_, _) => { if (!hasAnim) return; _playing = false; SpinePreview.StepFrame(_preview, FrameStepSeconds); });

                float maxT = dur > 1e-4f ? dur : 1f;
                Origami.Slider(paper, $"{id}_tr_scrub", dur > 1e-4f ? Math.Clamp(time, 0f, dur) : 0f, v =>
                {
                    if (!hasAnim || dur <= 1e-4f) return;
                    _playing = false;
                    SpinePreview.SetTime(_preview, v);
                }, 0f, maxT).Width(UnitValue.Stretch()).Show();
            }

            using (paper.Row($"{id}_tr2").Width(UnitValue.Stretch()).Height(24).RowBetween(4).Enter())
            {
                paper.Box($"{id}_tr_slbl").Width(38).Height(22).IsNotInteractable()
                    .Text("Speed", font).TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);

                Origami.Slider(paper, $"{id}_tr_spd", _speed, v => _speed = Math.Clamp(v, 0.01f, 2f), 0.01f, 2f)
                    .Width(UnitValue.Stretch()).Show();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _preview?.Dispose();
        _preview = null;
        _assetId = Guid.Empty;
        GC.SuppressFinalize(this);
    }

    private static float EditDelta()
    {
        float dt = (float)Time.UnscaledDeltaTime;
        return dt > 0f ? Math.Min(dt, 0.05f) : 1f / 60f;
    }
}
