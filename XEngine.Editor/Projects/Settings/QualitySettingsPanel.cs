using System;
using System.IO;
using XEngine.Editor.Build.Profiles;

using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;

using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Popups;
using XEngine.Editor.Inspector;

namespace XEngine.Editor.Projects.Settings;

/// <summary>
/// Per-quality-tier settings (Unity 6.7 QualitySettings customRenderPipeline). Each tier may
/// override the render pipeline asset; an empty reference falls back to the Graphics default
/// (tier override → Graphics default → engine built-in, resolved by StandardPipelineAssignment).
/// </summary>
[ProjectSettings("Quality", EditorIcons.Gauge, order: 30)]
public sealed class QualitySettingsPanel : ProjectSettingsBase
{
    /// <summary>Pipeline override for the Preview tier (editor Scene/Game preview). Empty = Graphics default.</summary>
    public AssetRef<StandardRenderPipelineAsset> PreviewPipeline;

    /// <summary>Pipeline override for the Full tier (play mode / player). Empty = Graphics default.</summary>
    public AssetRef<StandardRenderPipelineAsset> FullPipeline;

    /// <summary>Global anisotropic texture filtering policy (Unity AnisotropicFiltering parity).</summary>
    public QualitySettings.AnisotropicFilteringMode AnisotropicFiltering = QualitySettings.AnisotropicFilteringMode.Enable;

    public override void Apply()
    {
        QualitySettings.AnisotropicFiltering = AnisotropicFiltering;
        ApplyPipelineOverrides();

        // Re-resolve the assignment chain; the Graphics settings may apply before or after this
        // panel depending on load order, and GraphicsSettings.ApplyPipeline is idempotent.
        EditorRegistries.GetSettings<GraphicsSettings>().ApplyPipeline();
    }

    internal void ApplyPipelineOverrides()
    {
        bool ready = !Runtime.Application.IsEditor || Runtime.AssetDatabase.Current != null;
        QualitySettings.SetPipelineOverride(QualitySettings.QualityTier.Preview, ready ? Resolve(PreviewPipeline) : null);
        QualitySettings.SetPipelineOverride(QualitySettings.QualityTier.Full, ready ? Resolve(FullPipeline) : null);
    }

    public override void ResetToDefaults()
    {
        PreviewPipeline = default;
        FullPipeline = default;
        AnisotropicFiltering = QualitySettings.AnisotropicFilteringMode.Enable;
    }

    public override void OnGUI(Paper paper, float width)
    {
        Origami.Header(paper, "quality_h_pipeline", $"{EditorIcons.Gauge}  {XEngine.Rosetta.Loc.Get("settings.quality.pipeline_per_level")}")
            .Underline().Show();
        DrawTierPipeline(paper, "quality_preview", XEngine.Rosetta.Loc.Get("settings.quality.preview_tier"),
            () => PreviewPipeline, value => PreviewPipeline = value);
        DrawTierPipeline(paper, "quality_full", XEngine.Rosetta.Loc.Get("settings.quality.full_tier"),
            () => FullPipeline, value => FullPipeline = value);
        EditorGUI.SettingsRow(paper, "quality_aniso", "Anisotropic Textures", () =>
            Origami.EnumDropdown(paper, "quality_aniso_v", AnisotropicFiltering, value =>
            {
                AnisotropicFiltering = value;
                EditorRegistries.SaveSettings();
                Apply();
            }).Show());
        var active = BuildProfileRegistry.GetActive(EditorRegistries.GetSettings<BuildSettings>());
        var reference = FullPipeline;
        if (active != null)
        {
            Origami.Label(paper, "quality_profile", "Build Profile: " + active.Value.Profile.DisplayName).Show();
            foreach (var setting in active.Value.Profile.SettingOverrides)
                if (setting.Enabled && setting.SettingsName == "Quality" && setting.FieldPath == "FullPipeline" &&
                    Guid.TryParse(setting.Value.Trim('"'), out var guid))
                    reference = new AssetRef<StandardRenderPipelineAsset>(guid);
        }
        var pipeline = Resolve(reference) ?? Resolve(EditorRegistries.GetSettings<GraphicsSettings>().DefaultPipeline);
        if (pipeline != null) DrawPlayerQuality(paper, pipeline);
    }

    private enum ShadowResolution { R512 = 512, R1024 = 1024, R2048 = 2048, R4096 = 4096, R8192 = 8192 }

    private void DrawPlayerQuality(Paper paper, StandardRenderPipelineAsset pipeline)
    {
        Origami.Header(paper, "quality_player_h", XEngine.Rosetta.Loc.Get("settings.quality.player_render_quality")).Underline().Show();
        Origami.Label(paper, "quality_player_asset", "Pipeline: " + pipeline.Name).Show();
        EditorGUI.SettingsToggle(paper, "quality_shadows", XEngine.Rosetta.Loc.Get("settings.quality.shadows"), pipeline.ShadowsEnabled,
            value => { pipeline.ShadowsEnabled = value; SavePipeline(pipeline); });
        EditorGUI.SettingsRow(paper, "quality_atlas", XEngine.Rosetta.Loc.Get("settings.quality.shadow_atlas_size"), () =>
            Origami.EnumDropdown(paper, "quality_atlas_v", (ShadowResolution)pipeline.ShadowAtlasSize,
                value => { pipeline.ShadowAtlasSize = (int)value; SavePipeline(pipeline); }).Show());
        EditorGUI.SettingsRow(paper, "quality_soft", XEngine.Rosetta.Loc.Get("settings.quality.soft_shadow_quality"), () =>
            Origami.EnumDropdown(paper, "quality_soft_v", pipeline.SoftShadowQuality,
                value => { pipeline.SoftShadowQuality = value; SavePipeline(pipeline); }).Show());
        EditorGUI.SettingsRow(paper, "quality_cascades", XEngine.Rosetta.Loc.Get("settings.quality.max_shadow_cascades"), () =>
            Origami.EnumDropdown(paper, "quality_cascades_v", (DirectionalLight.CascadeCount)pipeline.MaxShadowCascades,
                value => { pipeline.MaxShadowCascades = (int)value; SavePipeline(pipeline); }).Show());
        EditorGUI.SettingsRow(paper, "quality_distance", XEngine.Rosetta.Loc.Get("settings.quality.shadow_distance"), () =>
            Origami.NumericField<float>(paper, "quality_distance_v", pipeline.ShadowDistance,
                value => { pipeline.ShadowDistance = Math.Clamp(value, 1f, 1000f); SavePipeline(pipeline); }).Min(1).Max(1000).Show());
        EditorGUI.SettingsRow(paper, "quality_scale", XEngine.Rosetta.Loc.Get("settings.quality.render_scale"), () =>
            Origami.NumericField<float>(paper, "quality_scale_v", pipeline.RenderScale,
                value => { pipeline.RenderScale = Math.Clamp(value, .25f, 2f); SavePipeline(pipeline); }).Min(.25f).Max(2f).Show());
        EditorGUI.SettingsToggle(paper, "quality_hdr", "HDR", pipeline.Hdr,
            value => { pipeline.Hdr = value; SavePipeline(pipeline); });
    }

    private void SavePipeline(StandardRenderPipelineAsset pipeline)
    {
        var entry = EditorAssetBackend.Instance?.GetEntry(pipeline.AssetID);
        if (entry == null || Projects.Project.Current == null) return;
        var echo = ScriptableObjectAssetEditor.SerializeFullAsset(pipeline);
        File.WriteAllText(Path.Combine(Projects.Project.Current.AssetsPath, entry.Path), echo.WriteToString());
        EditorAssetBackend.Instance!.Reimport(entry.Guid);
        Apply();
    }

    private static StandardRenderPipelineAsset? Resolve(AssetRef<StandardRenderPipelineAsset> reference)
    {
        if (reference.AssetID == Guid.Empty)
            return null;
        reference.EnsureLoaded();
        return reference.Res;
    }

    private void DrawTierPipeline(Paper paper, string id, string label,
        Func<AssetRef<StandardRenderPipelineAsset>> get, Action<AssetRef<StandardRenderPipelineAsset>> set)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null)
            return;

        StandardRenderPipelineAsset current = get().Res;
        string name = current != null ? current.Name : "None (Graphics default)";

        EditorGUI.SettingsRow(paper, id, label, () =>
        {
            using (paper.Row(id + "_row").Height(20).Enter())
            {
                paper.Box(id + "_name")
                    .Width(UnitValue.Stretch()).Height(20).Clip().IsNotInteractable()
                    .Text(name, font)
                    .TextColor(current != null ? EditorTheme.Ink500 : EditorTheme.Ink200)
                    .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft);

                paper.Box(id + "_pick")
                    .Width(18).Height(18).Rounded(4)
                    .Text(EditorIcons.CircleDot, font).TextColor(EditorTheme.Ink200)
                    .FontSize(12f).Alignment(TextAlignment.MiddleCenter)
                    .Hovered.BackgroundColor(EditorTheme.Hover).End()
                    .OnClick((object)null, (_, e) =>
                    {
                        e.StopPropagation();
                        SelectorModal.Open("Select Pipeline Asset", typeof(StandardRenderPipelineAsset), SelectorTabs.Assets,
                            asset =>
                            {
                                set(new AssetRef<StandardRenderPipelineAsset>(asset as StandardRenderPipelineAsset));
                                EditorRegistries.SaveSettings();
                                Apply();
                            });
                    });

                if (current != null)
                {
                    paper.Box(id + "_clear")
                        .Width(18).Height(18).Rounded(4)
                        .Text(EditorIcons.X, font).TextColor(EditorTheme.Ink200)
                        .FontSize(12f).Alignment(TextAlignment.MiddleCenter)
                        .Hovered.BackgroundColor(EditorTheme.Hover).End()
                        .OnClick((object)null, (_, e) =>
                        {
                            e.StopPropagation();
                            set(default);
                            EditorRegistries.SaveSettings();
                            Apply();
                        });
                }
            }
        });
    }
}
