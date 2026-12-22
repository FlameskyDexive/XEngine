using System;
using System.Collections.Generic;
using System.Drawing;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.GUI.Registries;
using XEngine.Editor.Projects.Scripting;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private readonly AnimationQueryDocument _queryDocument = new();
    private readonly QueryField _queryField = new();
    private readonly List<QueryField.Block> _queryBlocks = new();
    private readonly List<QueryField.Candidate> _queryCandidates = new(), _queryTypes = new();
    private readonly record struct QuerySource(object Track, AnimationCurve Curve, string Path, string Type, string Property,
        AnimationClipEditorModel.Channel Channel, int Component);
    private readonly List<QuerySource> _querySources = new(), _querySourceScratch = new();
    private AnimationClip? _queryClip;
    private GameObject? _queryRoot;
    private int _queryContext, _queryModeRevision = -1, _queryBlocksRevision = -1;
    private bool _queryHidden;
    private static readonly Color QueryTypeColor = Color.FromArgb(235, 208, 95), QueryPropertyColor = Color.FromArgb(120, 202, 182), QueryWordColor = Color.FromArgb(115, 156, 235);
    internal int QueryCatalogBuilds { get; private set; }
    internal IReadOnlyList<QueryField.Candidate> QueryCandidates { get { EnsureQueryCatalog(); return _queryCandidates; } }
    internal AnimationQueryDocument QueryDocument => _queryDocument;
    internal QueryField QueryControl => _queryField;

    public bool EnableQueryBuilder
    {
        get => EditorSettings.Instance.AnimationEnableQueryBuilder;
        set
        {
            var settings = EditorSettings.Instance;
            if (settings.AnimationEnableQueryBuilder == value) return;
            settings.AnimationEnableQueryBuilder = value; settings.Save(); ReconcileQueryMode();
        }
    }

    private void ReconcileQueryMode()
    {
        int revision = EditorSettings.Instance.AnimationQueryBuilderRevision;
        if (_queryModeRevision == revision) return;
        _queryModeRevision = revision; RetireQueryContext(); _hierarchySearchFocusId = 0; _model.BumpVisual();
    }

    private void RetireQueryContext()
    {
        _queryContext++; _queryField.Reset(); _queryBlocksRevision = -1;
        _queryClip = null; _queryRoot = null; _querySources.Clear(); _querySourceScratch.Clear(); _queryCandidates.Clear();
    }

    private void EnsureQueryCatalog()
    {
        ReconcileQueryMode();
        var clip = _model.Clip is { IsDisposed: false } live ? live : null;
        var root = _model.Root;
        bool hidden = ReadOnlyPropertiesHidden;
        _querySourceScratch.Clear();
        if (clip != null && !hidden)
        {
            for (int b = 0; b < clip.Bones.Count; b++)
            {
                var bone = clip.Bones[b];
                for (int ch = 0; ch < 3; ch++)
                {
                    var channel = (AnimationClipEditorModel.Channel)ch;
                    int count = AnimationClipEditorModel.FillCurves(bone, channel, _curveBuf);
                    for (int c = 0; c < count; c++) if (_curveBuf[c] is { Keys.Count: > 0 } curve)
                        _querySourceScratch.Add(new(bone, curve, bone.BoneName, "Transform", "", channel, c));
                }
            }
            for (int i = 0; i < clip.GenericCurves.Count; i++)
            {
                var track = clip.GenericCurves[i];
                if (track.Curve is { Keys.Count: > 0 } curve) _querySourceScratch.Add(new(track, curve, track.Path, track.TypeName, track.Property, AnimationClipEditorModel.Channel.Generic, 0));
            }
            for (int i = 0; i < clip.BlendShapes.Count; i++)
            {
                var track = clip.BlendShapes[i];
                if (track.Weight is { Keys.Count: > 0 } curve) _querySourceScratch.Add(new(track, curve, track.Path, "SkinnedMeshRenderer", track.ShapeName, AnimationClipEditorModel.Channel.BlendShape, 0));
            }
        }
        bool changed = !ReferenceEquals(_queryClip, clip) || !ReferenceEquals(_queryRoot, root) || _queryHidden != hidden || _querySources.Count != _querySourceScratch.Count;
        for (int i = 0; i < _querySources.Count && !changed; i++) if (_querySources[i] != _querySourceScratch[i]) changed = true;
        if (!changed) return;
        _queryContext++; _queryField.Reset(); _queryClip = clip; _queryRoot = root; _queryHidden = hidden;
        _querySources.Clear(); _querySources.AddRange(_querySourceScratch); _queryCandidates.Clear(); QueryCatalogBuilds++;
        var types = new HashSet<string>(StringComparer.Ordinal); var properties = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < _querySources.Count; i++)
        {
            var source = _querySources[i]; string type = AnimationSearchQuery.ShortType(source.Type);
            if (types.Add(type)) _queryCandidates.Add(new("Components", AnimationSearchQuery.Nicify(type), type, "type", QueryTypeColor, QueryTypeIcon(type)));
            string raw, nice;
            if (source.Channel is AnimationClipEditorModel.Channel.Position or AnimationClipEditorModel.Channel.Rotation or AnimationClipEditorModel.Channel.Scale)
            {
                raw = source.Channel switch { AnimationClipEditorModel.Channel.Position => "m_LocalPosition", AnimationClipEditorModel.Channel.Scale => "m_LocalScale", _ => "m_LocalRotation" };
                nice = AnimationClipEditorModel.ChannelLabel(source.Channel);
                AddProperty(raw, nice); AddProperty(raw + "." + "xyzw"[source.Component], nice + "." + "xyzw"[source.Component]);
            }
            else
            {
                raw = source.Channel == AnimationClipEditorModel.Channel.BlendShape ? "blendShape." + source.Property : source.Property;
                nice = AnimationSearchQuery.Nicify(raw);
                string group = AnimationSearchQuery.Group(raw); if (group != raw) AddProperty(group, AnimationSearchQuery.Nicify(group));
                AddProperty(raw, nice);
            }
            void AddProperty(string property, string label)
            {
                string value = type + "." + property;
                if (properties.Add(value)) _queryCandidates.Add(new("Properties/" + AnimationSearchQuery.Nicify(type), label, value, "property", QueryPropertyColor));
            }
        }
        _queryCandidates.Sort((a, b) => { int path = string.CompareOrdinal(a.Path, b.Path); return path != 0 ? path : string.CompareOrdinal(a.Label, b.Label); });
    }

    private void EnsureQueryTypes()
    {
        if (_queryTypes.Count != 0) return;
        var names = new HashSet<string>(StringComparer.Ordinal);
        names.Add("Transform"); _queryTypes.Add(new("Components", "Transform", "Transform", "type", QueryTypeColor, QueryTypeIcon(typeof(XEngine.Vector.Transform))));
        foreach (var type in ScriptAssemblyManager.GetAllTypes())
            if (!type.ContainsGenericParameters && typeof(EngineObject).IsAssignableFrom(type) && names.Add(type.Name))
                _queryTypes.Add(new(typeof(MonoBehaviour).IsAssignableFrom(type) ? "Components" : "", AnimationSearchQuery.Nicify(type.Name), type.Name, "type", QueryTypeColor, QueryTypeIcon(type)));
        _queryTypes.Sort((a, b) =>
        {
            int category = (a.Path.Length == 0 ? 1 : 0).CompareTo(b.Path.Length == 0 ? 1 : 0);
            return category != 0 ? category : string.CompareOrdinal(a.Label, b.Label);
        });
    }

    private void DrawQueryBuilder(Paper paper, float width)
    {
        EnsureQueryCatalog(); EnsureQueryTypes(); _queryDocument.SetRaw(HierarchySearch, _searchQuery);
        if (_queryBlocksRevision != _queryDocument.Revision)
        {
            _queryBlocksRevision = _queryDocument.Revision; _queryBlocks.Clear();
            for (int i = 0; i < _queryDocument.Blocks.Count; i++)
            {
                var block = _queryDocument.Blocks[i];
                string kind = block.Kind == AnimationSearchQuery.TermKind.Type ? "type" : block.Kind == AnimationSearchQuery.TermKind.Property ? "property" : "name";
                string label = block.Kind == AnimationSearchQuery.TermKind.Type ? AnimationSearchQuery.Nicify(block.Value) : block.Value;
                _queryBlocks.Add(new(block.Id, label, block.Value, kind, block.Kind == AnimationSearchQuery.TermKind.Type ? QueryTypeColor : block.Kind == AnimationSearchQuery.TermKind.Name ? QueryWordColor : QueryPropertyColor,
                    block.Enabled, block.Kind == AnimationSearchQuery.TermKind.Property, block.Kind == AnimationSearchQuery.TermKind.Type ? QueryTypeIcon(block.Value) : null));
            }
        }
        int context = _queryContext; var clip = _model.Clip; var root = _model.Root;
        _queryField.AddIcon = HierarchyGlyphIcons.AddMoreIcon;
        _queryField.DropdownIcon = AnimationIcons.Dropdown;
        bool Valid() => context == _queryContext && EnableQueryBuilder && _queryModeRevision == EditorSettings.Instance.AnimationQueryBuilderRevision
            && ReferenceEquals(clip, _model.Clip) && clip is { IsDisposed: false } && ReferenceEquals(root, _model.Root)
            && root is not { IsDisposed: true } && _queryHidden == ReadOnlyPropertiesHidden;
        _queryField.Draw(paper, width, context, _queryDocument.Revision, _queryBlocks, _queryDocument.Tail,
            _queryCandidates, _queryTypes, (revision, change) => Valid() && ApplyQueryChange(revision, change), Valid);
    }

    internal bool ApplyQueryChange(int revision, QueryField.Change change)
    {
        bool accepted = change.Operation switch
        {
            QueryField.Operation.Edit => _queryDocument.Edit(change.Id, change.Value, revision),
            QueryField.Operation.Remove => _queryDocument.Remove(change.Id, revision),
            QueryField.Operation.Enable => _queryDocument.SetEnabled(change.Id, change.Enabled, revision),
            QueryField.Operation.Duplicate => _queryDocument.Duplicate(change.Id, revision),
            QueryField.Operation.Insert => _queryDocument.Insert(change.Kind == "type" ? AnimationSearchQuery.TermKind.Type : change.Kind == "property" ? AnimationSearchQuery.TermKind.Property : AnimationSearchQuery.TermKind.Name, change.Value, revision),
            QueryField.Operation.Tail => _queryDocument.SetTail(change.Value, revision),
            QueryField.Operation.CommitTail => _queryDocument.CommitTail(revision),
            QueryField.Operation.Clear => _queryDocument.Clear(revision),
            _ => false
        };
        if (accepted) HierarchySearch = _queryDocument.Raw;
        return accepted;
    }

    // Query-type glyphs (IP-A3.5): a component takes the glyph its Hierarchy row and Inspector
    // header show, another engine object its asset type icon, anything unmapped the generic shapes
    // glyph. A query names a type by its short name, so the answer is resolved once per name:
    // engine objects first (every type the type list offers), then the engine's own classes
    // that are not engine objects, such as Transform.
    private static readonly Dictionary<string, IOrigamiIcon> QueryTypeIcons = new(StringComparer.Ordinal);

    private static IOrigamiIcon QueryTypeIcon(string name)
    {
        if (QueryTypeIcons.TryGetValue(name, out var cached)) return cached;
        IOrigamiIcon icon = EditorIcons.Shapes_I;
        bool resolved = false;
        for (int pass = 0; pass < 2 && !resolved; pass++)
            foreach (var type in ScriptAssemblyManager.GetAllTypes())
            {
                if (type.Name != name || typeof(EngineObject).IsAssignableFrom(type) != (pass == 0)) continue;
                icon = QueryTypeIcon(type);
                resolved = true;
                break;
            }
        QueryTypeIcons[name] = icon;
        return icon;
    }

    private static IOrigamiIcon QueryTypeIcon(Type type)
    {
        if (typeof(MonoBehaviour).IsAssignableFrom(type) || typeof(XEngine.Vector.Transform).IsAssignableFrom(type))
        {
            if (HierarchyGlyphIcons.ComponentTitleIcon(type) is { } component) return component;
            if (EditorRegistries.TryGetComponentIcon(type, out var glyph)) return new EditorGlyphIcon(glyph);
            return EditorIcons.PuzzlePiece_I;
        }
        return AssetTypeStyles.For(string.Empty, type.Name).Icon ?? EditorIcons.Shapes_I;
    }
}
