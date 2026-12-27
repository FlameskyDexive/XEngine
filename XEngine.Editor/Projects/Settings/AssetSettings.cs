using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.Projects.Settings;

/// <summary>
/// Asset pipeline settings for streaming and player loading threads.
/// </summary>
[ProjectSettings("Assets", EditorIcons.Cubes, order: 30)]
public class AssetSettings : ProjectSettingsBase
{
    /// <summary>
    /// When true, <see cref="AssetRef{T}"/> resolves asynchronously: scenes appear
    /// immediately and meshes/textures pop in as they finish loading. When false, asset
    /// access blocks until the asset is fully loaded (legacy behavior).
    /// </summary>
    public bool AsyncAssetLoading = true;
    /// <summary>Use background workers on Android, iOS and HarmonyOS. Web always loads on the frame loop.</summary>
    public bool MobileBackgroundLoading = true;
    /// <summary>Build collector-owned bundles and use their backend during Editor Play.</summary>
    public bool EditorSimulateAssetBundles;

    public override void Apply()
    {
        AssetLoadingConfig.AsyncEnabled = AsyncAssetLoading;
    }

    public override void ResetToDefaults()
    {
        AsyncAssetLoading = true;
        MobileBackgroundLoading = true;
        EditorSimulateAssetBundles = false;
    }

    public override void OnGUI(Paper paper, float width)
    {
        Origami.Header(paper, "assets_h_load", $"{EditorIcons.Cubes}  {XEngine.Rosetta.Loc.Get("settings.assets.loading")}").Underline().Show();

        Origami.Checkbox(paper, "assets_async", AsyncAssetLoading,
                v => { AsyncAssetLoading = v; AssetLoadingConfig.AsyncEnabled = v; EditorRegistries.SaveSettings(); })
            .LabelRight(XEngine.Rosetta.Loc.Get("settings.assets.async_loading")).Show();
        Origami.Checkbox(paper, "assets_mobile_background", MobileBackgroundLoading,
                v => { MobileBackgroundLoading = v; EditorRegistries.SaveSettings(); })
            .LabelRight(XEngine.Rosetta.Loc.Get("settings.assets.mobile_background")).Show();
        Origami.Checkbox(paper, "assets_bundle_simulate", EditorSimulateAssetBundles,
                v => { EditorSimulateAssetBundles = v; EditorRegistries.SaveSettings(); })
            .LabelRight(XEngine.Rosetta.Loc.Get("settings.assets.bundle_simulate")).Show();
    }
}
