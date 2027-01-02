// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

public partial class TextureAssetEditor
{
    private sealed class MultiTextureTarget
    {
        internal required Guid Guid;
        internal required string AssetPath;
        internal required string MetaPath;
        internal required EchoObject Settings;
        internal required string? LoadedMetaHash;
        internal required bool SourceIsPowerOfTwo;
    }

    private sealed class MultiTextureSession
    {
        internal required Project Project;
        internal required Guid[] SelectionKey;
        internal required List<MultiTextureTarget> Targets;
        internal readonly HashSet<string> TouchedKeys = new(StringComparer.Ordinal);
        internal bool Dirty;
        internal string? MapStatus;
        internal string? ConflictMessage;

        internal bool Matches(Project project, IReadOnlyList<EngineObject> assets)
        {
            if (!ReferenceEquals(Project, project) || SelectionKey.Length != assets.Count) return false;
            for (int i = 0; i < assets.Count; i++)
                if (SelectionKey[i] != assets[i].AssetID) return false;
            return true;
        }
    }

    private MultiTextureSession? _multiSession;

    public override bool EditsTogether(IReadOnlyList<ContentItem> items, IReadOnlyList<EngineObject> assets)
    {
        if (GetType() != typeof(TextureAssetEditor) || items.Count != assets.Count || assets.Count < 2)
            return false;
        var db = EditorAssetBackend.Instance;
        var project = Project.Current;
        if (db == null || project == null) return false;

        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is not { IsFolder: false, IsSubAsset: false } || assets[i] is not Texture2D texture)
                return false;
            AssetEntry? entry = db.GetEntry(texture.AssetID) ?? db.GetEntry(items[i].RelativePath);
            if (entry == null || entry.MainAssetType != typeof(Texture2D)) return false;
            if (!project.TryGetEditableAssetPath(entry.Path, out string sourcePath)) return false;
            string metaPath = MetaFile.GetMetaPath(sourcePath);
            if (!File.Exists(metaPath)) return false;
        }
        return true;
    }

    public override void OnMultiInspectorGUI(Paper paper, string id, AssetEntry entry, IReadOnlyList<EngineObject> assets,
        in AssetInspectorContext context)
    {
        var project = Project.Current;
        var db = EditorAssetBackend.Instance;
        if (project == null || db == null || assets.Count < 2) return;

        MultiTextureSession? session = EnsureMultiSession(project, db, assets);
        if (session == null || session.Targets.Count < 2) return;

        id = $"{id}_multi_tex_{session.Targets.Count}";
        DrawMultiHeader(paper, id, session.Targets.Count);

        bool typeMixed = IsMixed(session, static s => TextureImporter.ResolveImportType(s), out TextureImportType firstType);
        EditorGUI.Row(paper, $"{id}_type", "Texture Type", () => MultiPopup(
            paper, $"{id}_type_v", TypeNames, Array.IndexOf(Types, firstType), typeMixed, chosen =>
            {
                TextureImportType nextType = Types[chosen];
                ApplyMultiTextureType(session, nextType);
            }), "What will these textures be used for?");

        EditorGUI.Row(paper, $"{id}_shape", "Texture Shape", () =>
        {
            using (Origami.BeginReadOnlyScope())
                Popup(paper, $"{id}_shape_v", ["2D"], 0, static _ => { });
        }, "What shape are these textures?");
        Space(paper, $"{id}_space1");

        if (!typeMixed && firstType == TextureImportType.Sprite)
        {
            Origami.Button(paper, $"{id}_match_maps", "Find Missing Sprite Maps", () =>
            {
                int added = 0;
                for (int i = 0; i < session.Targets.Count; i++)
                {
                    var target = session.Targets[i];
                    var sprites = TextureSpriteMeta.ReadFrom(target.Settings);
                    int count = FindMissingMaps(target.Guid, sprites);
                    if (count == 0) continue;
                    TextureSpriteMeta.WriteInto(target.Settings, sprites);
                    added += count;
                    session.TouchedKeys.Add("sprite");
                    session.Dirty = true;
                }
                session.MapStatus = $"Matched {added} maps. Apply to reimport.";
            }).Show();
            if (session.MapStatus != null) Origami.Label(paper, $"{id}_matches", session.MapStatus).Show();
        }

        // When all selected textures agree on Default, show its top-level color/alpha rows.
        bool showTopColorRows = !typeMixed && firstType == TextureImportType.Default;
        if (showTopColorRows)
        {
            DrawMultiSrgb(paper, id, session);
            DrawMultiAlphaSource(paper, id, session);
            DrawMultiAlphaIsTransparency(paper, id, session);
        }

        Origami.Foldout(paper, $"{id}_advanced", "Advanced").DefaultExpanded(false).AnimateExpansion(false).Body(() =>
        {
            using (paper.Column($"{id}_advanced_body").Height(UnitValue.Auto).Margin(Indent, 0, 0, 0).Enter())
            {
                if (!showTopColorRows)
                {
                    DrawMultiSrgb(paper, id, session);
                    DrawMultiAlphaSource(paper, id, session);
                    DrawMultiAlphaIsTransparency(paper, id, session);
                }

                bool allPot = AllPowerOfTwo(session);
                bool npotMixed = IsMixed(session, static s => TextureImporter.ResolveNPOTScale(s), out var firstNpot);
                using (Origami.BeginReadOnlyScope(allPot))
                    EditorGUI.Row(paper, $"{id}_npot", "Non-Power of 2", () => MultiPopup(
                        paper, $"{id}_npot_v", NpotNames, (int)firstNpot, npotMixed,
                        v => SetMultiInt(session, "npotScale", v)),
                        "How non-power-of-two textures are scaled on import.");

                bool mipsMixed = IsMixed(session, static s => IsTrue(s, "generateMipmaps"), out bool firstMips);
                DrawMultiToggle(paper, $"{id}_mips", "Generate Mip Maps", firstMips, mipsMixed,
                    v => SetMultiBool(session, "generateMipmaps", v),
                    "Create progressively smaller versions of the texture.");

                bool anisoMixed = IsMixed(session, static s => TextureImporter.ResolveAnisoLevel(s), out int firstAniso);
                EditorGUI.Row(paper, $"{id}_aniso", "Aniso Level", () =>
                    Origami.NumericField<int>(paper, $"{id}_aniso_v", firstAniso,
                        v => SetMultiInt(session, "anisoLevel", Math.Clamp(v, 1, 16)))
                        .Min(1).Max(16).MixedValue(anisoMixed).Width(UnitValue.Stretch()).Show());

                bool biasMixed = IsMixed(session, static s => TextureImporter.ResolveMipBias(s), out float firstBias);
                EditorGUI.Row(paper, $"{id}_mip_bias", "Mip Bias", () =>
                    Origami.NumericField<float>(paper, $"{id}_mip_bias_v", firstBias,
                        v => SetMultiFloat(session, "mipBias", Math.Clamp(v, -16f, 16f)))
                        .Min(-16f).Max(16f).Format("F2").MixedValue(biasMixed).Width(UnitValue.Stretch()).Show());
            }
        });
        Space(paper, $"{id}_space2");

        bool wrapMixed = IsMixed(session, static s => ResolveWrapIndex(s), out int firstWrap);
        EditorGUI.Row(paper, $"{id}_wrap", "Wrap Mode", () => MultiPopup(
            paper, $"{id}_wrap_v", WrapModeNames, firstWrap, wrapMixed,
            v => SetMultiInt(session, "wrapMode", (int)WrapModes[v])));

        bool filterMixed = IsMixed(session, static s => ResolveFilterMode(
            (TextureMin)s["minFilter"].IntValue, (TextureMag)s["magFilter"].IntValue, IsTrue(s, "generateMipmaps")),
            out TextureInspectorFilterMode firstFilter);
        EditorGUI.Row(paper, $"{id}_filter_mode", "Filter Mode", () => MultiPopup(
            paper, $"{id}_filter_mode_v", FilterModeNames, (int)firstFilter, filterMixed,
            v => SetMultiFilterMode(session, (TextureInspectorFilterMode)v)));

        Space(paper, $"{id}_space3", 10f);
        DrawMultiPlatformGroup(paper, id, session);

        DrawConflictBanner(paper, id, session.ConflictMessage, () => _multiSession = null);

        ImporterFooter.Draw(paper, id, session.Dirty && !Origami.IsReadOnly,
            () => _multiSession = null,
            () => ApplyMultiSession(session));
    }

    private MultiTextureSession? EnsureMultiSession(Project project, EditorAssetBackend db, IReadOnlyList<EngineObject> assets)
    {
        if (_multiSession != null && _multiSession.Matches(project, assets))
            return _multiSession;

        var defaults = new TextureImporter().DefaultSettings();
        var targets = new List<MultiTextureTarget>(assets.Count);
        var key = new Guid[assets.Count];

        for (int i = 0; i < assets.Count; i++)
        {
            if (assets[i] is not Texture2D tex) return null;
            AssetEntry? e = db.GetEntry(tex.AssetID);
            if (e == null) return null;
            if (!project.TryGetEditableAssetPath(e.Path, out string absPath)) return null;
            string metaPath = MetaFile.GetMetaPath(absPath);
            if (!File.Exists(metaPath)) return null;

            string? hash = ComputeFileHash(metaPath);
            var meta = MetaFile.Read(metaPath);
            EchoObject settings = meta.Settings ?? EchoObject.NewCompound();
            if (defaults != null)
                foreach (var kvp in defaults.Tags)
                    if (!settings.TryGet(kvp.Key, out _))
                        settings[kvp.Key] = kvp.Value.Clone();

            var srcSize = TextureSourceSize.Read(absPath);
            bool isPot = srcSize is { } s && TextureSourceSize.IsPowerOfTwo(s.Width, s.Height);

            key[i] = tex.AssetID;
            targets.Add(new MultiTextureTarget
            {
                Guid = tex.AssetID,
                AssetPath = e.Path,
                MetaPath = metaPath,
                Settings = settings,
                LoadedMetaHash = hash,
                SourceIsPowerOfTwo = isPot,
            });
        }

        _multiSession = new MultiTextureSession
        {
            Project = project,
            SelectionKey = key,
            Targets = targets,
        };
        return _multiSession;
    }

    private static void DrawMultiHeader(Paper paper, string id, int count)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        using (paper.Row($"{id}_hdr").Height(40).Padding(4, 0, 4, 4).RowBetween(8).Enter())
        {
            paper.Box($"{id}_hdr_icon").Width(32).Height(32)
                .BackgroundColor(EditorTheme.Hover).Rounded(6)
                .Text(EditorIcons.Image, font).TextColor(EditorTheme.Purple400)
                .FontSize(18f).Alignment(TextAlignment.MiddleCenter).IsNotInteractable();
            paper.Box($"{id}_hdr_title").Width(UnitValue.Stretch()).Height(32)
                .Text($"{count} Textures (Texture 2D) Import Settings", font)
                .TextColor(EditorTheme.Ink500).FontSize(EditorTheme.FontSize)
                .Alignment(TextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
        }
        paper.Box($"{id}_hdr_sep").Height(1).BackgroundColor(EditorTheme.BorderSoft)
            .Margin(0, 0, 2, 6).IsNotInteractable();
    }

    private static void DrawMultiSrgb(Paper paper, string id, MultiTextureSession session)
    {
        bool mixed = IsMixed(session, static s => IsTrue(s, "sRGB"), out bool first);
        DrawMultiToggle(paper, $"{id}_srgb", "sRGB (Color Texture)", first, mixed,
            v => SetMultiBool(session, "sRGB", v),
            "Texture content is stored in gamma space.");
    }

    private static void DrawMultiAlphaSource(Paper paper, string id, MultiTextureSession session)
    {
        bool mixed = IsMixed(session, static s => TextureImporter.ResolveAlphaSource(s), out var first);
        EditorGUI.Row(paper, $"{id}_alpha", "Alpha Source", () => MultiPopup(
            paper, $"{id}_alpha_v", AlphaSourceNames, (int)first, mixed,
            v => SetMultiInt(session, "alphaSource", v)),
            "How is the alpha generated for the imported textures.");
    }

    private static void DrawMultiAlphaIsTransparency(Paper paper, string id, MultiTextureSession session)
    {
        bool anyEnabled = false;
        for (int i = 0; i < session.Targets.Count; i++)
            if (TextureImporter.ResolveAlphaSource(session.Targets[i].Settings) != TextureAlphaSource.None)
            { anyEnabled = true; break; }

        bool mixed = IsMixed(session, static s => IsTrue(s, "alphaIsTransparency"), out bool first);
        using (Origami.BeginReadOnlyScope(!anyEnabled))
            DrawMultiToggle(paper, $"{id}_ait", "Alpha Is Transparency", first, mixed,
                v => SetMultiBool(session, "alphaIsTransparency", v),
                "Dilate visible colors into fully transparent texels to prevent dark mip edges.");
    }

    private static void DrawMultiPlatformGroup(Paper paper, string id, MultiTextureSession session)
    {
        var m = Origami.Current.Metrics;
        using (paper.Column($"{id}_platform").Height(UnitValue.Auto)
            .BorderColor(EditorTheme.Glass).BorderWidth(1).Enter())
        {
            paper.Box($"{id}_platform_tab").Height(20)
                .Text("Default", EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.Ink400).Alignment(TextAlignment.MiddleCenter).IsNotInteractable();
            using (paper.Column($"{id}_platform_rows").Height(UnitValue.Auto)
                .Padding(m.PaddingSmall, m.PaddingSmall, m.SpacingMedium, m.SpacingMedium).Enter())
            {
                var sizes = Array.ConvertAll(MaxSizes, static size => size.ToString());
                bool maxMixed = IsMixed(session, static s => TextureImporter.ResolveMaxSize(s), out int firstMax);
                EditorGUI.Row(paper, $"{id}_max_size", "Max Size", () => MultiPopup(
                    paper, $"{id}_max_size_v", sizes, Array.IndexOf(MaxSizes, firstMax), maxMixed,
                    v => SetMultiInt(session, "maxTextureSize", MaxSizes[v])),
                    "Textures larger than this will be scaled down.");

                bool algoMixed = IsMixed(session, static s => s.TryGet("resizeAlgorithm", out EchoObject? st) ? st.IntValue : 0, out int firstAlgo);
                EditorGUI.Row(paper, $"{id}_resize", "Resize Algorithm", () => MultiPopup(
                    paper, $"{id}_resize_v", ResizeAlgorithmNames, firstAlgo is >= 0 and < 3 ? firstAlgo : 0, algoMixed,
                    v => SetMultiInt(session, "resizeAlgorithm", v)),
                    "Select algorithm to apply for textures when scaled down.");
            }
        }
    }

    private static void DrawMultiToggle(Paper paper, string id, string label, bool value, bool mixed,
        Action<bool> onSet, string tooltip)
    {
        EditorGUI.Row(paper, id, label, () =>
            Origami.Checkbox(paper, $"{id}_v", value, onSet).Indeterminate(mixed).NoLabel().Show(),
            tooltip, separator: false);
    }

    private static void MultiPopup(Paper paper, string id, string[] names, int index, bool mixed, Action<int> set)
    {
        var options = new int[names.Length];
        for (int i = 0; i < options.Length; i++) options[i] = i;
        int safeIndex = index >= 0 && index < names.Length ? index : 0;
        var dropdown = Origami.Dropdown<int>(paper, id, safeIndex, set, options)
            .Display(i => names[i])
            .PopupListStyle(EditorTheme.UnityInspectorPopupList);
        if (mixed) dropdown.TriggerText("—");
        dropdown.Show();
    }

    private static bool IsMixed<T>(MultiTextureSession session, Func<EchoObject, T> selector, out T first)
    {
        first = selector(session.Targets[0].Settings);
        var comparer = EqualityComparer<T>.Default;
        for (int i = 1; i < session.Targets.Count; i++)
            if (!comparer.Equals(first, selector(session.Targets[i].Settings)))
                return true;
        return false;
    }

    private static bool AllPowerOfTwo(MultiTextureSession session)
    {
        for (int i = 0; i < session.Targets.Count; i++)
            if (!session.Targets[i].SourceIsPowerOfTwo) return false;
        return true;
    }

    private static int ResolveWrapIndex(EchoObject settings)
    {
        int stored = settings["wrapMode"].IntValue;
        if (stored == (int)TextureWrap.ClampToBorder) return 1;
        int idx = Array.FindIndex(WrapModes, mode => (int)mode == stored);
        return idx >= 0 ? idx : 0;
    }

    private static void ApplyMultiTextureType(MultiTextureSession session, TextureImportType type)
    {
        // Track every key TextureImportDefaults.Apply writes across all targets.
        for (int i = 0; i < session.Targets.Count; i++)
        {
            EchoObject target = session.Targets[i].Settings;
            var before = new Dictionary<string, EchoObject>(StringComparer.Ordinal);
            foreach (var kvp in target.Tags) before[kvp.Key] = kvp.Value.Clone();

            TextureImportDefaults.Apply(target, type);

            foreach (var kvp in target.Tags)
                if (!before.TryGetValue(kvp.Key, out var prev) || !EchoEquals(prev, kvp.Value))
                    session.TouchedKeys.Add(kvp.Key);
            session.TouchedKeys.Add("textureType");
        }
        session.Dirty = true;
    }

    private static void SetMultiBool(MultiTextureSession session, string key, bool value)
    {
        for (int i = 0; i < session.Targets.Count; i++)
            session.Targets[i].Settings[key] = new EchoObject(value);
        session.TouchedKeys.Add(key);
        session.Dirty = true;
    }

    private static void SetMultiInt(MultiTextureSession session, string key, int value)
    {
        for (int i = 0; i < session.Targets.Count; i++)
            session.Targets[i].Settings[key] = new EchoObject(value);
        session.TouchedKeys.Add(key);
        session.Dirty = true;
    }

    private static void SetMultiFloat(MultiTextureSession session, string key, float value)
    {
        for (int i = 0; i < session.Targets.Count; i++)
            session.Targets[i].Settings[key] = new EchoObject(value);
        session.TouchedKeys.Add(key);
        session.Dirty = true;
    }

    private static void SetMultiFilterMode(MultiTextureSession session, TextureInspectorFilterMode mode)
    {
        if (!TryGetFilterSettings(mode, out var min, out var mag)) return;
        for (int i = 0; i < session.Targets.Count; i++)
        {
            session.Targets[i].Settings["minFilter"] = new EchoObject((int)min);
            session.Targets[i].Settings["magFilter"] = new EchoObject((int)mag);
        }
        session.TouchedKeys.Add("minFilter");
        session.TouchedKeys.Add("magFilter");
        session.Dirty = true;
    }

    private void ApplyMultiSession(MultiTextureSession session)
    {
        // Atomic conflict pre-check: reject before mutating any file if any target's .meta changed on disk.
        for (int i = 0; i < session.Targets.Count; i++)
        {
            var target = session.Targets[i];
            if (!VerifyMetaUnchanged(target.MetaPath, target.LoadedMetaHash, out string? conflict))
            {
                session.ConflictMessage = $"{Path.GetFileName(target.AssetPath)}: {conflict}";
                return;
            }
        }

        for (int i = 0; i < session.Targets.Count; i++)
        {
            var target = session.Targets[i];
            var meta = MetaFile.Read(target.MetaPath);
            meta.Settings ??= EchoObject.NewCompound();
            foreach (string key in session.TouchedKeys)
            {
                if (target.Settings.TryGet(key, out EchoObject? value) && value != null)
                    meta.Settings[key] = value.Clone();
            }
            MetaFile.Write(target.MetaPath, meta);
            EditorAssetBackend.Instance?.Reimport(target.Guid);
        }

        _multiSession = null;
    }

    internal static void DrawConflictBanner(Paper paper, string id, string? message, Action onReload)
    {
        if (string.IsNullOrEmpty(message)) return;
        using (paper.Column($"{id}_conflict").Height(UnitValue.Auto)
            .BackgroundColor(System.Drawing.Color.FromArgb(48, 220, 140, 40))
            .BorderColor(System.Drawing.Color.FromArgb(180, 220, 140, 40)).BorderWidth(1)
            .Rounded(3).Padding(8, 8, 6, 6).Margin(0, 0, 6, 4).ColBetween(4).Enter())
        {
            paper.Box($"{id}_conflict_msg").Height(UnitValue.Auto).IsNotInteractable()
                .Text(message, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.Ink500).Wrap(XEngine.Scribe.TextWrapMode.Wrap);
            Origami.Button(paper, $"{id}_conflict_reload", "Reload from Disk", onReload)
                .Height(20).Show();
        }
    }

    internal static string? ComputeFileHash(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            return Convert.ToHexString(SHA256.HashData(bytes));
        }
        catch
        {
            return null;
        }
    }

    internal static bool VerifyMetaUnchanged(string metaPath, string? loadedHash, out string? conflictMessage)
    {
        conflictMessage = null;
        if (loadedHash == null) return true;
        string? currentHash = ComputeFileHash(metaPath);
        if (currentHash == null)
        {
            conflictMessage = "Import metadata file was removed on disk. Reload before applying.";
            return false;
        }
        if (!string.Equals(loadedHash, currentHash, StringComparison.Ordinal))
        {
            conflictMessage = "Import metadata changed externally on disk. Reload from disk to avoid overwriting external edits.";
            return false;
        }
        return true;
    }

    private static bool EchoEquals(EchoObject a, EchoObject b)
    {
        if (a.TagType != b.TagType) return false;
        return a.TagType switch
        {
            EchoType.Bool => a.BoolValue == b.BoolValue,
            EchoType.Int => a.IntValue == b.IntValue,
            EchoType.Float => a.FloatValue == b.FloatValue,
            EchoType.String => string.Equals(a.StringValue, b.StringValue, StringComparison.Ordinal),
            _ => string.Equals(a.WriteToString(), b.WriteToString(), StringComparison.Ordinal),
        };
    }
}
