using System;
using System.IO;

using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

internal enum TextureInspectorFilterMode
{
    Point,
    Bilinear,
    Trilinear,
    Custom,
}

/// <summary>
/// A texture's import settings in the order of Unity's <c>TextureImporterInspector</c>: the texture type
/// and the rows that type shows, an Advanced foldout with the rest of that type's rows, the wrap and
/// filter modes, the platform group, and Apply / Revert. Only the settings the importer consumes are
/// drawn; the preview is the Inspector's.
/// </summary>
[CustomAssetEditor(typeof(Texture2D))]
public partial class TextureAssetEditor : AssetImporterEditor
{
    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true,
        HasImporterSettings: true,
        SupportsSubAssets: true,
        SupportsMultiEdit: true,
        SupportsPreview: true,
        PreviewKind: AssetPreviewKind.Texture2D,
        ThumbnailKind: AssetPreviewKind.Texture2D);

    /// <summary>Unity indents the rows a foldout or a popup reveals under it.</summary>
    private const float Indent = 15f;

    // Unity's names, in Unity's order.
    private static readonly TextureImportType[] Types =
    [
        TextureImportType.Default, TextureImportType.NormalMap, TextureImportType.Sprite, TextureImportType.Cursor,
        TextureImportType.Lightmap, TextureImportType.DirectionalLightmap, TextureImportType.Shadowmask, TextureImportType.SingleChannel,
    ];
    private static readonly string[] TypeNames =
        ["Default", "Normal map", "Sprite (2D and UI)", "Cursor", "Lightmap", "Directional Lightmap", "Shadowmask", "Single Channel"];
    private static readonly string[] ShapeNames = ["2D", "Cube"];
    private static readonly string[] CubemapMappingNames = ["Auto", "Latitude-Longitude (Equirectangular)", "Horizontal Strip", "Vertical Strip", "Horizontal Cross", "Vertical Cross"];
    private static readonly string[] CubemapConvolutionNames = ["None", "Specular (Glossy Reflection)", "Diffuse (Irradiance)"];
    private static readonly int[] CubemapFaceSizes = [32, 64, 128, 256, 512, 1024];
    private static readonly string[] CubemapFaceSizeNames = ["32", "64", "128", "256", "512", "1024"];
    private static readonly string[] AlphaSourceNames = ["None", "Input Texture Alpha", "From Gray Scale"];
    private static readonly string[] NpotNames = ["None", "ToNearest", "ToLarger", "ToSmaller"];
    private static readonly string[] FilterModeNames = ["Point (no filter)", "Bilinear", "Trilinear", "Custom (XEngine)"];
    // Unity's Clamp is what the engine calls clamping to the edge; Mirror Once has no sampler mode here.
    private static readonly TextureWrap[] WrapModes = [TextureWrap.Repeat, TextureWrap.ClampToEdge, TextureWrap.MirroredRepeat];
    private static readonly string[] WrapModeNames = ["Repeat", "Clamp", "Mirror"];
    private static readonly int[] MaxSizes = [32, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384];
    private static readonly string[] ResizeAlgorithmNames = ["Mitchell", "Bilinear", "Nearest"];
    private static readonly string[] SpriteModeNames = ["Single", "Multiple"];
    private static readonly string[] MeshTypeNames = ["Full Rect", "Tight"];
    private static readonly string[] PivotNames =
        ["Center", "Top Left", "Top", "Top Right", "Left", "Right", "Bottom Left", "Bottom", "Bottom Right"];

    // The draft: the meta's settings with this Inspector's edits, until Apply or Revert.
    private EchoObject? _settings;
    private Guid _settingsGuid;
    private Project? _settingsProject;
    private string? _loadedMetaHash;
    private string? _conflictMessage;
    private bool _dirty;

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (Project.Current == null || !Project.Current.TryGetEditableAssetPath(entry.Path, out string sourcePath)) return;
        string metaPath = MetaFile.GetMetaPath(sourcePath);
        if (!File.Exists(metaPath)) return;
        Load(entry, metaPath);

        EchoObject settings = _settings!;
        SpriteEditTarget sprite = SpriteEditRegistry.Get(entry.Guid);
        TextureImportType type = TextureImporter.ResolveImportType(settings);
        bool dirty = _dirty || sprite.Dirty;
        id = $"{id}_{entry.Guid:N}";

        EditorGUI.Row(paper, $"{id}_type", "Texture Type", () => Popup(paper, $"{id}_type_v", TypeNames, Array.IndexOf(Types, type), chosen =>
        {
            TextureImportDefaults.Apply(settings, Types[chosen]);
            // A sprite has a sprite mode: one that had none starts with several, as Unity's does; a mode
            // the texture already had stays.
            if (Types[chosen] == TextureImportType.Sprite && sprite.Settings.Mode == SpriteMode.None)
            {
                sprite.Settings.Mode = SpriteMode.Multiple;
                sprite.Dirty = true;
            }
            Changed();
        }), "What will this texture be used for?");
        TextureShape shape = TextureImporter.ResolveTextureShape(settings);
        EditorGUI.Row(paper, $"{id}_shape", "Texture Shape", () =>
            Popup(paper, $"{id}_shape_v", ShapeNames, (int)shape, chosen =>
            {
                settings["textureShape"] = new EchoObject(chosen);
                Changed();
            }), "What shape is this texture?");
        if (shape == TextureShape.Cube)
        {
            Indented(paper, $"{id}_cube_opts", () =>
            {
                EditorGUI.Row(paper, $"{id}_cube_map", "Mapping", () =>
                    Popup(paper, $"{id}_cube_map_v", CubemapMappingNames, (int)TextureImporter.ResolveCubemapLayout(settings),
                        v => Set(settings, "cubemapMapping", v)), "Source layout of the cubemap image.");
                EditorGUI.Row(paper, $"{id}_cube_conv", "Convolution Type", () =>
                    Popup(paper, $"{id}_cube_conv_v", CubemapConvolutionNames, (int)TextureImporter.ResolveCubemapConvolution(settings),
                        v => Set(settings, "cubemapConvolution", v)), "How mip levels are prefiltered.");
                int curFace = (int)TextureImporter.ResolveCubemapFaceSize(settings);
                int faceIdx = Array.IndexOf(CubemapFaceSizes, curFace);
                if (faceIdx < 0) faceIdx = 3; // 256
                EditorGUI.Row(paper, $"{id}_cube_size", "Face Size", () =>
                    Popup(paper, $"{id}_cube_size_v", CubemapFaceSizeNames, faceIdx,
                        v => Set(settings, "cubemapFaceSize", CubemapFaceSizes[v])), "Edge resolution per cubemap face.");
            });
        }
        DrawImportedData(paper, id, asset);
        Space(paper, $"{id}_space1");

        // What the type shows outside Advanced, in Unity's order.
        if (type == TextureImportType.Default)
        {
            DrawSrgb(paper, id, settings);
            DrawAlphaSource(paper, id, settings);
            DrawAlphaIsTransparency(paper, id, settings);
        }
        else if (type == TextureImportType.Sprite)
        {
            DrawSprite(paper, id, sprite);
        }

        // Every type has an Advanced foldout with the rest of its rows, indented under it.
        Origami.Foldout(paper, $"{id}_advanced", "Advanced").DefaultExpanded(false).AnimateExpansion(false).Body(() =>
        {
            using (paper.Column($"{id}_advanced_body").Height(UnitValue.Auto).Margin(Indent, 0, 0, 0).Enter())
            {
                // What each type keeps in Advanced, in Unity's order: sRGB, then the alpha rows, then
                // Non-Power of 2 and the mip maps. A normal map and the lightmap types have no colour
                // rows at all, and a sprite has no Non-Power of 2.
                if (type == TextureImportType.Sprite)
                {
                    DrawSrgb(paper, id, settings);
                    DrawAlphaSource(paper, id, settings);
                    DrawAlphaIsTransparency(paper, id, settings);
                }
                else if (type == TextureImportType.Cursor)
                {
                    DrawAlphaSource(paper, id, settings);
                    DrawAlphaIsTransparency(paper, id, settings);
                }
                if (type != TextureImportType.Sprite) DrawNpot(paper, id, settings, sourcePath);
                DrawMipMaps(paper, id, settings);
                DrawCustomFilters(paper, id, settings);
                DrawSamplerAdvanced(paper, id, settings);
            }
        });
        Space(paper, $"{id}_space2");

        DrawWrapMode(paper, id, settings);
        DrawFilterMode(paper, id, settings);
        Space(paper, $"{id}_space3", 10f);
        DrawPlatformGroup(paper, id, settings);
        DrawConflictBanner(paper, id, _conflictMessage, () =>
        {
            _settings = null;
            _dirty = false;
            _conflictMessage = null;
            SpriteEditRegistry.Reload(entry.Guid);
        });

        ImporterFooter.Draw(paper, id, dirty && !Origami.IsReadOnly,
            () =>
            {
                // Drop this texture's importer draft and its shared Sprite Editor draft: re-reading the
                // .meta keeps every other stored field and never writes disk.
                _settings = null;
                _dirty = false;
                _conflictMessage = null;
                SpriteEditRegistry.Reload(entry.Guid);
            },
            () =>
            {
                if (!VerifyMetaUnchanged(metaPath, _loadedMetaHash, out string? conflict))
                {
                    _conflictMessage = conflict;
                    return;
                }
                TextureSpriteMeta.WriteInto(settings, sprite.Settings);
                var meta = MetaFile.Read(metaPath);
                meta.Settings = settings;
                MetaFile.Write(metaPath, meta);
                sprite.SavedSpriteHash = TextureSpriteMeta.ComputeSpriteHash(settings);
                _settings = null;
                _dirty = false;
                _conflictMessage = null;
                SpriteEditRegistry.ClearDirty(entry.Guid);
                EditorAssetBackend.Instance?.Reimport(entry.Guid);
            });
    }

    internal static void ApplySpriteChanges(SpriteEditTarget sprite)
    {
        Guid guid = sprite.TextureGuid;
        string path = MetaFile.GetMetaPath(TextureSpriteMeta.AbsolutePath(guid));
        var inspector = EditorRegistries.GetAssetEditor(typeof(Texture2D)) as TextureAssetEditor;
        string? previousHash = ComputeFileHash(path);
        var saved = TextureSpriteMeta.Write(guid, sprite.Settings, path, sprite);

        // Advance only drafts based on the file we just updated. Unrelated Inspector edits stay pending.
        if (inspector != null && previousHash != null)
            inspector.SpriteSaved(guid, previousHash, ComputeFileHash(path), saved);

        TextureSpriteMeta.Reimport(guid);
        sprite.Dirty = false;
    }

    private void SpriteSaved(Guid guid, string previousHash, string? currentHash, EchoObject saved)
    {
        if (currentHash == null) return;
        if (_settings != null && _settingsGuid == guid && ReferenceEquals(_settingsProject, Project.Current)
            && _loadedMetaHash == previousHash)
        {
            _loadedMetaHash = currentHash;
            _conflictMessage = null;
            if (_dirty)
            {
                _settings["sprite"] = saved["sprite"].Clone();
                AddDefaults(saved);
                _dirty = !_settings.Equals(saved);
            }
            if (!_dirty) _settings = null;
        }

        if (_multiSession != null && ReferenceEquals(_multiSession.Project, Project.Current))
            foreach (var target in _multiSession.Targets)
                if (target.Guid == guid && target.LoadedMetaHash == previousHash)
                    target.LoadedMetaHash = currentHash;
    }

    private void Load(AssetEntry entry, string metaPath)
    {
        if (_settings != null && _settingsGuid == entry.Guid && ReferenceEquals(_settingsProject, Project.Current)) return;
        _loadedMetaHash = ComputeFileHash(metaPath);
        _conflictMessage = null;
        var meta = MetaFile.Read(metaPath);
        _settings = meta.Settings ?? EchoObject.NewCompound();
        AddDefaults(_settings);

        _dirty = false;
        _settingsGuid = entry.Guid;
        _settingsProject = Project.Current;
    }

    private static void AddDefaults(EchoObject settings)
    {
        var defaults = new TextureImporter().DefaultSettings();
        if (defaults != null)
            foreach (var kvp in defaults.Tags)
                if (!settings.TryGet(kvp.Key, out _))
                    settings[kvp.Key] = kvp.Value.Clone();
    }

    private void Changed() => _dirty = true;

    private void Set(EchoObject settings, string key, int value)
    {
        settings[key] = new EchoObject(value);
        Changed();
    }

    private static void Space(Paper paper, string id, float height = 8f)
        => paper.Box(id).Height(height).IsNotInteractable();

    /// <summary>
    /// Shows facts from the imported runtime texture without inventing importer controls.  XEngine's
    /// image importer currently owns the effective format, mip chain and sampler state; CPU read/write
    /// access and per-platform compression overrides are not runtime settings, so they are reported as
    /// explicit read-only facts instead of painted as dead Unity fields.
    /// </summary>
    private static void DrawImportedData(Paper paper, string id, EngineObject? asset)
    {
        if (asset is not Texture2D texture || texture.IsDisposed) return;

        Origami.Foldout(paper, $"{id}_imported", "Imported Data")
            .DefaultExpanded(false).AnimateExpansion(false).Body(() =>
            {
                using (Origami.BeginReadOnlyScope())
                {
                    ImportedValueRow(paper, $"{id}_imported_size", "Size",
                        $"{texture.Width} × {texture.Height}");
                    ImportedValueRow(paper, $"{id}_imported_format", "Format",
                        texture.ImageFormat.ToString());
                    ImportedValueRow(paper, $"{id}_imported_mips", "Mip Maps",
                        texture.IsMipmapped ? "Generated" : "None");
                    ImportedValueRow(paper, $"{id}_imported_readwrite", "Read/Write",
                        "GPU only (CPU readback unavailable)");
                    ImportedValueRow(paper, $"{id}_imported_compression", "Compression",
                        Texture.IsCompressedFormat(texture.ImageFormat) ? "Runtime compressed" : "Uncompressed");
                }
            });
    }

    private static void ImportedValueRow(Paper paper, string id, string label, string value)
        => EditorGUI.Row(paper, id, label, () =>
            paper.Box($"{id}_value").Height(EditorTheme.RowHeight).IsNotInteractable()
                .Text(value, EditorTheme.DefaultFont!).TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft)
                .Wrap(XEngine.Scribe.TextWrapMode.Wrap));

    /// <summary>The control of a row: a popup over <paramref name="names"/>.</summary>
    private static void Popup(Paper paper, string id, string[] names, int index, Action<int> set)
    {
        var options = new int[names.Length];
        for (int i = 0; i < options.Length; i++) options[i] = i;
        Origami.Dropdown<int>(paper, id, index < 0 ? 0 : index, set, options)
            .Display(i => names[i])
            .PopupListStyle(EditorTheme.UnityInspectorPopupList)
            .Show();
    }

    private static bool IsTrue(EchoObject settings, string key)
        => settings.TryGet(key, out EchoObject? tag) && tag != null && tag.TagType == EchoType.Bool && tag.BoolValue;

    /// <summary>The rows under a popup or a foldout, indented as Unity indents them.</summary>
    private static void Indented(Paper paper, string id, Action draw)
    {
        using (paper.Column($"{id}_indent").Height(UnitValue.Auto).Margin(Indent, 0, 0, 0).Enter())
            draw();
    }

    // ---- Rows -------------------------------------------------------------------------------------

    private void DrawSrgb(Paper paper, string id, EchoObject settings)
        => EditorGUI.SettingsToggle(paper, $"{id}_srgb", "sRGB (Color Texture)", settings["sRGB"].BoolValue,
            v => { settings["sRGB"] = new EchoObject(v); Changed(); },
            "Texture content is stored in gamma space. Non-HDR color textures should enable this flag (except if used for IMGUI).",
            separator: false);

    private void DrawAlphaSource(Paper paper, string id, EchoObject settings)
        => EditorGUI.Row(paper, $"{id}_alpha", "Alpha Source", () => Popup(paper, $"{id}_alpha_v", AlphaSourceNames,
            (int)TextureImporter.ResolveAlphaSource(settings), v => Set(settings, "alphaSource", v)),
            "How is the alpha generated for the imported texture.");

    private void DrawAlphaIsTransparency(Paper paper, string id, EchoObject settings)
    {
        bool enabled = TextureImporter.ResolveAlphaSource(settings) != TextureAlphaSource.None;
        using (Origami.BeginReadOnlyScope(!enabled))
            EditorGUI.SettingsToggle(paper, $"{id}_ait", "Alpha Is Transparency", IsTrue(settings, "alphaIsTransparency"),
                v => { settings["alphaIsTransparency"] = new EchoObject(v); Changed(); },
                "If the alpha channel of your texture represents transparency, enable this property to dilate the color channels "
                + "of visible texels into fully transparent areas. This effectively adds padding around transparent areas that "
                + "prevents filtering artifacts from forming on their edges.",
                separator: false);
    }

    /// <summary>Unity's Non-Power of 2 popup: disabled while the source image is already powers of two.</summary>
    private void DrawNpot(Paper paper, string id, EchoObject settings, string sourcePath)
    {
        var size = TextureSourceSize.Read(sourcePath);
        bool powerOfTwo = size is { } source && TextureSourceSize.IsPowerOfTwo(source.Width, source.Height);
        using (Origami.BeginReadOnlyScope(powerOfTwo))
            EditorGUI.Row(paper, $"{id}_npot", "Non-Power of 2", () => Popup(paper, $"{id}_npot_v", NpotNames,
                (int)TextureImporter.ResolveNPOTScale(settings), v => Set(settings, "npotScale", v)),
                "How non-power-of-two textures are scaled on import.");
    }

    private void DrawMipMaps(Paper paper, string id, EchoObject settings)
        => EditorGUI.SettingsToggle(paper, $"{id}_mips", "Generate Mip Maps", settings["generateMipmaps"].BoolValue,
            v => { settings["generateMipmaps"] = new EchoObject(v); Changed(); },
            "Create progressively smaller versions of the texture, for reduced texture shimmering and better GPU performance "
            + "when the texture is viewed at a distance.",
            separator: false);

    /// <summary>Unity's sprite rows: the mode, what a sprite is built from under it, and the Sprite Editor
    /// under those, for a single sprite as for several. The slicing itself is the Sprite Editor's.</summary>
    private static readonly (string Slot, string Suffix)[] MapNames =
    [
        ("_NormalMap", "_Normal"), ("_NormalMap", "_NormalMap"), ("_NormalMap", "_N"),
        ("_EmissionMap", "_Emission"), ("_EmissionMap", "_EmissionMap"), ("_EmissionMap", "_E"),
        ("_MaskMap", "_Mask"), ("_MaskMap", "_MaskMap"), ("_MaskMap", "_M")
    ];

    /// <summary>Fill empty slots from imported siblings. The caller owns Apply, Revert and reimport.</summary>
    public static int FindMissingMaps(Guid texture, SpriteImportSettings settings)
    {
        var db = EditorAssetBackend.Instance;
        if (db?.GetEntry(texture) is not { } entry) return 0;
        string ext = Path.GetExtension(entry.Path);
        string stem = entry.Path[..^ext.Length];
        int added = 0;
        foreach (var (slot, suffix) in MapNames)
        {
            if (settings.SecondaryTextures.TryGetValue(slot, out var current) && !current.IsExplicitNull) continue;
            var map = db.GetEntry(stem + suffix + ext);
            if (map?.MainAssetType != typeof(Texture2D) || map.Guid == texture) continue;
            settings.SecondaryTextures[slot] = new AssetRef<Texture2D>(map.Guid);
            added++;
        }
        return added;
    }

    private void DrawSprite(Paper paper, string id, SpriteEditTarget sprite)
    {
        SpriteImportSettings s = sprite.Settings;
        EditorGUI.Row(paper, $"{id}_sprite_mode", "Sprite Mode", () => Popup(paper, $"{id}_sprite_mode_v", SpriteModeNames,
            s.Mode == SpriteMode.Multiple ? 1 : 0, v => { s.Mode = v == 1 ? SpriteMode.Multiple : SpriteMode.Single; sprite.Dirty = true; }));
        Indented(paper, $"{id}_sprite", () =>
        {
            EditorGUI.Row(paper, $"{id}_sprite_ppu", "Pixels Per Unit", () =>
                Origami.NumericField<float>(paper, $"{id}_sprite_ppu_v", s.PixelsPerUnit,
                    v => { s.PixelsPerUnit = v; sprite.Dirty = true; }).Show(),
                "How many pixels in the sprite correspond to one unit in the world.");
            EditorGUI.Row(paper, $"{id}_sprite_mesh", "Mesh Type", () => Popup(paper, $"{id}_sprite_mesh_v", MeshTypeNames,
                s.GenerateTightMesh ? 1 : 0, v => { s.GenerateTightMesh = v == 1; sprite.Dirty = true; }),
                "Type of sprite mesh to generate.");
            if (s.Mode == SpriteMode.Single)
            {
                SpriteAlignment pivot = s.Slices.Count > 0 ? s.Slices[0].Alignment : s.GeneratedPivot;
                EditorGUI.Row(paper, $"{id}_sprite_pivot", "Pivot", () =>
                    Origami.Dropdown(paper, $"{id}_sprite_pivot_v", (int)pivot, v =>
                    {
                        if (s.Slices.Count > 0) s.Slices[0].Alignment = (SpriteAlignment)v;
                        else s.GeneratedPivot = (SpriteAlignment)v;
                        sprite.Dirty = true;
                    }, PivotNames).Placeholder("Custom").PopupListStyle(EditorTheme.UnityInspectorPopupList).Show(),
                    "Choose a pivot preset or set exact X and Y coordinates in Sprite Editor.");
            }
        });
        Origami.Button(paper, $"{id}_match_maps", "Find Missing Sprite Maps", () =>
        {
            if (FindMissingMaps(sprite.TextureGuid, s) > 0) sprite.Dirty = true;
        }).Show();
        Map("_NormalMap", "Normal Map");
        Map("_EmissionMap", "Emission Map");
        Map("_MaskMap", "Mask Map");
        void Map(string slot, string label)
        {
            s.SecondaryTextures.TryGetValue(slot, out var current);
            PropertyGridUtils.DrawField(paper, id + slot, label, typeof(AssetRef<Texture2D>), current, v =>
            {
                if (v is AssetRef<Texture2D> value && !value.IsExplicitNull)
                {
                    if (value.AssetID == sprite.TextureGuid) return;
                    s.SecondaryTextures[slot] = value;
                }
                else s.SecondaryTextures.Remove(slot);
                sprite.Dirty = true;
            }, 0);
        }

        Origami.Button(paper, $"{id}_sprite_editor", $"{EditorIcons.PenToSquare}  Sprite Editor",
            () => SpriteEditorWindow.OpenFor(sprite.TextureGuid)).Width(UnitValue.Stretch()).Show();
    }

    /// <summary>Unity's three filter modes are exact pairs of the engine's filters. Any other pair is the
    /// engine's own, and its two dropdowns live in Advanced.</summary>
    private void DrawCustomFilters(Paper paper, string id, EchoObject settings)
    {
        var min = (TextureMin)settings["minFilter"].IntValue;
        var mag = (TextureMag)settings["magFilter"].IntValue;
        if (ResolveFilterMode(min, mag, settings["generateMipmaps"].BoolValue) != TextureInspectorFilterMode.Custom) return;

        EditorGUI.Row(paper, $"{id}_min", "Min Filter", () =>
            Origami.EnumDropdown(paper, $"{id}_min_v", min, v => Set(settings, "minFilter", (int)v)).Show());
        EditorGUI.Row(paper, $"{id}_mag", "Mag Filter", () =>
            Origami.EnumDropdown(paper, $"{id}_mag_v", mag, v => Set(settings, "magFilter", (int)v)).Show());
    }

    /// <summary>Unity's sampler controls under Advanced. These are real importer fields: the
    /// importer resolves them into the runtime texture sampler for every graphics backend.</summary>
    private void DrawSamplerAdvanced(Paper paper, string id, EchoObject settings)
    {
        EditorGUI.IntSliderRow(paper, $"{id}_aniso", "Aniso Level",
            TextureImporter.ResolveAnisoLevel(settings), 1, 16,
            v => Set(settings, "anisoLevel", v));
        EditorGUI.SliderRow(paper, $"{id}_mip_bias", "Mip Bias",
            TextureImporter.ResolveMipBias(settings), -16f, 16f,
            v => { settings["mipBias"] = new EchoObject(Math.Clamp(v, -16f, 16f)); Changed(); }, "F2", bipolar: true);
        bool srgbEnabled = !settings.TryGet("sRGB", out var srgbTag) || srgbTag.BoolValue;
        using (Origami.BeginReadOnlyScope(!srgbEnabled))
            EditorGUI.SettingsToggle(paper, $"{id}_hw_srgb_sampling", "Hardware sRGB Sampling",
                IsTrue(settings, "sRGBSampling"),
                v => { settings["sRGBSampling"] = new EchoObject(v); Changed(); },
                "Upload sRGB color textures as hardware sRGB (Color4bSrgb) so shaders sample linear RGB directly.",
                separator: false);
    }

    private void DrawWrapMode(Paper paper, string id, EchoObject settings)
    {
        int stored = settings["wrapMode"].IntValue;
        // Both of the engine's clamp modes are Unity's Clamp.
        int current = stored == (int)TextureWrap.ClampToBorder ? 1 : Array.FindIndex(WrapModes, mode => (int)mode == stored);
        EditorGUI.Row(paper, $"{id}_wrap", "Wrap Mode", () => Popup(paper, $"{id}_wrap_v", WrapModeNames, current,
            v => Set(settings, "wrapMode", (int)WrapModes[v])));
    }

    private void DrawFilterMode(Paper paper, string id, EchoObject settings)
    {
        var min = (TextureMin)settings["minFilter"].IntValue;
        var mag = (TextureMag)settings["magFilter"].IntValue;
        var current = ResolveFilterMode(min, mag, settings["generateMipmaps"].BoolValue);
        EditorGUI.Row(paper, $"{id}_filter_mode", "Filter Mode", () => Popup(paper, $"{id}_filter_mode_v", FilterModeNames, (int)current,
            v => { if (TrySetFilterMode(settings, (TextureInspectorFilterMode)v)) Changed(); }));
    }

    /// <summary>Unity's platform group: a tab strip over a frame with the rows that may differ per
    /// platform, the tab and the frame inside one outline. XEngine's importer has the default settings
    /// only, so the strip is the one tab.</summary>
    private void DrawPlatformGroup(Paper paper, string id, EchoObject settings)
    {
        var m = Origami.Current.Metrics;
        using (paper.Column($"{id}_platform").Height(UnitValue.Auto)
            .BorderColor(EditorTheme.Glass).BorderWidth(1).Enter())
        {
            paper.Box($"{id}_platform_tab").Height(20)
                .Text("Default", EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink400)
                .Alignment(TextAlignment.MiddleCenter).IsNotInteractable();
            using (paper.Column($"{id}_platform_rows").Height(UnitValue.Auto)
                .Padding(m.PaddingSmall, m.PaddingSmall, m.SpacingMedium, m.SpacingMedium).Enter())
            {
                var sizes = Array.ConvertAll(MaxSizes, static size => size.ToString());
                EditorGUI.Row(paper, $"{id}_max_size", "Max Size", () => Popup(paper, $"{id}_max_size_v", sizes,
                    Array.IndexOf(MaxSizes, TextureImporter.ResolveMaxSize(settings)), v => Set(settings, "maxTextureSize", MaxSizes[v])),
                    "Textures larger than this will be scaled down.");
                int algorithm = settings.TryGet("resizeAlgorithm", out EchoObject? stored) ? stored.IntValue : 0;
                EditorGUI.Row(paper, $"{id}_resize", "Resize Algorithm", () => Popup(paper, $"{id}_resize_v", ResizeAlgorithmNames,
                    algorithm is >= 0 and < 3 ? algorithm : 0, v => Set(settings, "resizeAlgorithm", v)),
                    "Select algorithm to apply for textures when scaled down.");
            }
        }
    }

    internal static TextureInspectorFilterMode ResolveFilterMode(TextureMin min, TextureMag mag, bool generateMipmaps)
        => (min, mag) switch
        {
            (TextureMin.NearestMipmapNearest, TextureMag.Nearest) => TextureInspectorFilterMode.Point,
            (TextureMin.Nearest, TextureMag.Nearest) when !generateMipmaps => TextureInspectorFilterMode.Point,
            (TextureMin.Linear, TextureMag.Linear) when !generateMipmaps => TextureInspectorFilterMode.Bilinear,
            (TextureMin.LinearMipmapNearest, TextureMag.Linear) => TextureInspectorFilterMode.Bilinear,
            (TextureMin.LinearMipmapLinear, TextureMag.Linear) => TextureInspectorFilterMode.Trilinear,
            _ => TextureInspectorFilterMode.Custom,
        };

    internal static bool TrySetFilterMode(EchoObject settings, TextureInspectorFilterMode mode)
    {
        if (!TryGetFilterSettings(mode, out var min, out var mag))
            return false;

        settings["minFilter"] = new EchoObject((int)min);
        settings["magFilter"] = new EchoObject((int)mag);
        return true;
    }

    internal static bool TryGetFilterSettings(TextureInspectorFilterMode mode, out TextureMin min, out TextureMag mag)
    {
        (min, mag) = mode switch
        {
            TextureInspectorFilterMode.Point => (TextureMin.NearestMipmapNearest, TextureMag.Nearest),
            TextureInspectorFilterMode.Bilinear => (TextureMin.LinearMipmapNearest, TextureMag.Linear),
            TextureInspectorFilterMode.Trilinear => (TextureMin.LinearMipmapLinear, TextureMag.Linear),
            _ => default,
        };

        return mode is TextureInspectorFilterMode.Point
            or TextureInspectorFilterMode.Bilinear
            or TextureInspectorFilterMode.Trilinear;
    }
}
