using System;
using System.Collections.Generic;
using System.Drawing;
using XEngine.Editor.GUI;
using XEngine.OrigamiUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Editor.Importers;
using XEngine.Editor.Prefabs;
using RectTransform = XEngine.Vector.RectTransform;

namespace XEngine.Editor.Theming;

/// <summary>Unity7 HierarchyView colors, measured from its live resolved style and native pixels.</summary>
internal static class EditorHierarchyStyle
{
    private static readonly OrigamiHierarchyStyle Fallback = new(
        Color.FromArgb(50, 50, 50), Color.FromArgb(40, 40, 40), Color.FromArgb(35, 35, 35),
        Color.FromArgb(50, 50, 50), Color.FromArgb(20, 20, 20), Color.FromArgb(15, 255, 255, 255),
        Color.FromArgb(125, 160, 255), Color.FromArgb(255, 191, 191));

    private static OrigamiHierarchyStyle Current => Origami.Current.Hierarchy ?? Fallback;

    // The separate scene row occupies collection row zero; the first object is the alternate row.
    internal static Color FirstObjectRow => Current.FirstObjectRow;
    internal static Color NextObjectRow => Current.NextObjectRow;
    internal static Color SceneRow => Current.SceneRow;
    internal static Color ColumnHeader => Current.ColumnHeader;
    internal static Color HeaderDivider => Current.HeaderDivider;
    internal static Color HoverRow => Current.HoverRow;
    internal static Color PrefabText => Current.PrefabText;
    internal static Color MissingPrefabText => Current.MissingPrefabText;
}

internal enum HierarchyPrefabKind { None, Regular, Variant, Model, Missing }

internal readonly record struct HierarchyPrefabStyle(HierarchyPrefabKind Kind, bool IsRoot)
{
    // Unity checks broken roots before user icons; valid roots still allow assigned icons.
    internal bool UseAssignedIcon => !IsRoot || Kind != HierarchyPrefabKind.Missing;
    internal bool ShowNavigation => IsRoot && (Kind == HierarchyPrefabKind.Regular || Kind == HierarchyPrefabKind.Variant);
    internal Color TextColor(bool enabled)
    {
        Color color = Kind == HierarchyPrefabKind.Missing ? EditorHierarchyStyle.MissingPrefabText
            : Kind != HierarchyPrefabKind.None ? EditorHierarchyStyle.PrefabText : EditorTheme.Ink500;
        return enabled ? color : Color.FromArgb(128, color);
    }
}

/// <summary>Small, fixed icon catalog. Every glyph is an original XEngine vector (IP-A3.5b) served
/// by <see cref="HierarchyGlyphIcons"/>; the loader delegate receives the glyph key, which tests
/// use to observe which glyph each row routes to, and may answer a stand-in icon.</summary>
internal sealed class EditorHierarchyIcons
{
    internal static readonly EditorHierarchyIcons Instance = new(HierarchyGlyphIcons.For,
        static guid => EditorAssetBackend.Instance?.GetEntry(guid));
    private readonly Func<string, IOrigamiIcon?> _load;
    private readonly Func<Guid, AssetEntry?>? _findEntry;
    private IOrigamiIcon? _create;

    internal EditorHierarchyIcons(Func<string, IOrigamiIcon?> load, Func<Guid, AssetEntry?>? findEntry = null)
    { _load = load; _findEntry = findEntry; }

    // The loader (test seam) answers first; the static vector catalog is the final word, so the
    // row glyphs always exist even when a test loader returns null.
    private IOrigamiIcon? Resolve(string key) => _load(key) ?? HierarchyGlyphIcons.For(key);

    internal IOrigamiIcon Scene => Resolve(HierarchyGlyphIcons.SceneAsset) ?? EditorIcons.Shapes_I;
    internal IOrigamiIcon Create => _create ??= Resolve(HierarchyGlyphIcons.AddMore) ?? EditorIcons.Plus_I;
    internal IOrigamiIcon Visibility(bool hidden, bool hovered)
        => Resolve(hidden ? HierarchyGlyphIcons.SceneVisHidden : hovered
            ? HierarchyGlyphIcons.SceneVisVisibleHover : HierarchyGlyphIcons.SceneVisVisible)
            ?? EditorIcons.Eye_I;
    internal IOrigamiIcon Picking(bool pickable, bool hovered)
        => Resolve(!pickable ? HierarchyGlyphIcons.ScenePickingNotPickable : hovered
            ? HierarchyGlyphIcons.ScenePickingPickableHover : HierarchyGlyphIcons.ScenePickingPickable)
            ?? EditorIcons.Hand_I;

    private readonly Dictionary<Guid, (long Ticks, bool IsVariant)> _variantCache = new();

    private bool IsVariantAsset(AssetEntry entry)
    {
        if (EditorAssetBackend.Instance?.GetLoadedAsset(entry.Guid) is PrefabAsset loaded)
            return loaded.IsVariant;

        if (_variantCache.TryGetValue(entry.Guid, out var cached) && cached.Ticks == entry.LastModifiedTicks)
            return cached.IsVariant;

        bool isVariant = false;
        if (EditorAssetBackend.Instance != null
            && EditorAssetBackend.Instance.TryGetSourcePath(entry.Guid, out string absPath)
            && absPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
            && System.IO.File.Exists(absPath))
        {
            try
            {
                using var reader = new System.IO.StreamReader(absPath);
                char[] buf = new char[128];
                int n = reader.Read(buf, 0, buf.Length);
                if (n > 0)
                {
                    ReadOnlySpan<char> head = buf.AsSpan(0, n);
                    isVariant = head.Contains("$prefabFormat", StringComparison.Ordinal)
                        && head.Contains("variant", StringComparison.Ordinal);
                }
            }
            catch { }
        }
        _variantCache[entry.Guid] = (entry.LastModifiedTicks, isVariant);
        return isVariant;
    }

    internal HierarchyPrefabStyle PrefabStyle(GameObject go)
    {
        if (!go.IsPrefabInstance) return default;
        var entry = _findEntry?.Invoke(go.PrefabAssetId);
        HierarchyPrefabKind kind;
        if (entry == null || entry.IsFolder)
            kind = HierarchyPrefabKind.Missing;
        else if (entry.ImporterType == nameof(EditorModelImporter))
            kind = HierarchyPrefabKind.Model;
        else if (entry.ImporterType == nameof(PrefabImporter) || entry.MainAssetType == typeof(PrefabAsset))
            kind = IsVariantAsset(entry) ? HierarchyPrefabKind.Variant : HierarchyPrefabKind.Regular;
        else
            kind = HierarchyPrefabKind.Missing;
        return new(kind, PrefabUtility.IsInstanceRoot(go));
    }

    internal (IOrigamiIcon icon, Color color) ForObject(GameObject go)
        => ForObject(go, HierarchyGameObjectIconModeState.Current);

    internal (IOrigamiIcon icon, Color color) ForObject(GameObject go, HierarchyGameObjectIconMode mode)
    {
        mode = HierarchyGameObjectIconPolicy.Normalize(mode);
        var prefab = PrefabStyle(go);
        if (prefab.IsRoot)
        {
            string key = prefab.Kind == HierarchyPrefabKind.Model ? HierarchyGlyphIcons.PrefabModel
                : prefab.Kind == HierarchyPrefabKind.Variant ? HierarchyGlyphIcons.PrefabVariant
                : prefab.Kind == HierarchyPrefabKind.Missing ? HierarchyGlyphIcons.PrefabMissingReference
                : HierarchyGlyphIcons.Prefab;
            var rootIcon = Resolve(key);
            return rootIcon != null ? (rootIcon, Color.White) : (EditorIcons.Cube_I, EditorHierarchyStyle.PrefabText);
        }

        if (!HierarchyGameObjectIconPolicy.For(mode).ShowComponentIcons)
        {
            var gameObjectIcon = Resolve(HierarchyGlyphIcons.GameObject);
            return gameObjectIcon != null ? (gameObjectIcon, Color.White) : (EditorIcons.Cube_I, EditorTheme.Ink400);
        }

        // Unity7's ComponentsAndGizmos mode uses the component immediately after its Transform.
        // XEngine stores Transform separately and RectTransform as a component, so skip that UI
        // base when another component exists, or use its own image for an otherwise empty UI node.
        MonoBehaviour? first = null;
        bool hasRectTransform = false;
        foreach (var component in go.GetComponents())
        {
            if (component is RectTransform) { hasRectTransform = true; continue; }
            first = component; break;
        }
        // Unity uses its dimmed DefaultAsset icon when the first component after Transform
        // is missing. Later missing scripts do not replace the first component's icon.
        if (first is MissingMonobehaviour)
            return (Resolve(HierarchyGlyphIcons.MissingComponent) ?? EditorIcons.Cube_I,
                Color.FromArgb(102, 255, 255, 255));
        if (first is Light and not (DirectionalLight or PointLight or SpotLight))
            return (EditorIcons.Lightbulb_I, EditorTheme.Amber400);
        string glyphKey = first switch
        {
            Camera => HierarchyGlyphIcons.Camera,
            DirectionalLight => HierarchyGlyphIcons.DirectionalLight,
            PointLight => HierarchyGlyphIcons.PointLight,
            SpotLight => HierarchyGlyphIcons.Spotlight,
            Volume => HierarchyGlyphIcons.Volume,
            SkinnedMeshRenderer => HierarchyGlyphIcons.SkinnedMeshRenderer,
            MeshRenderer => HierarchyGlyphIcons.MeshRenderer,
            AudioSource => HierarchyGlyphIcons.AudioSource,
            null => hasRectTransform ? HierarchyGlyphIcons.RectTransform : HierarchyGlyphIcons.Transform,
            _ => HierarchyGlyphIcons.Script
        };
        // Unity displays the first component's authored icon when no dedicated hierarchy bitmap
        // exists. Reuse the Inspector's ComponentIcon registry for animation, particle, UI and
        // package components so their type identity remains visible in the tree.
        if (first != null && glyphKey == HierarchyGlyphIcons.Script
            && global::XEngine.Editor.EditorRegistries.TryGetComponentIcon(first.GetType(), out var glyph))
            return (new EditorGlyphIcon(glyph), Color.White);
        var icon = Resolve(glyphKey);
        return icon != null ? (icon, Color.White) : (EditorIcons.Cube_I, EditorTheme.Ink400);
    }
}
