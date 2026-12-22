using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using XEngine.Animation;
using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimatorWindow
{
    private sealed class BehaviourDraft(StateMachineBehaviour value, Type type, EchoObject? sourceFields,
        EchoObject? payloadSnapshot, FieldInfo[] fields)
    {
        internal readonly StateMachineBehaviour Value = value;
        internal readonly Type Type = type;
        internal readonly FieldInfo[] Fields = fields;
        internal EchoObject? SourceFields = sourceFields;
        internal EchoObject? PayloadSnapshot = payloadSnapshot;
    }

    private sealed class BehaviourFoldoutState { internal bool Expanded = true; }

    private readonly ConditionalWeakTable<StateMachineBehaviourSlot, BehaviourDraft> _behaviourDrafts = new();
    private readonly ConditionalWeakTable<StateMachineBehaviourSlot, BehaviourFoldoutState> _behaviourFoldouts = new();
    private CustomDrawModal? _behaviourPickerModal;
    private readonly List<Type> _behaviourPickerResults = new();
    private string _behaviourPickerSearch = string.Empty;
    private bool _behaviourPickerNeedsFocus;

    private void DrawStateBehaviours(Paper paper, float width, StateInspectorTarget target)
    {
        Origami.Label(paper, "anim_ins_bh", "Behaviours").Show();
        StateMachineBehaviourSlot[] snapshot = target.State.Behaviours.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
            DrawStateBehaviour(paper, width, target, snapshot, i, snapshot[i]);

        using (paper.Row("anim_ins_bh_add_row").Width(width).Height(28).RowBetween(0).Enter())
        {
            paper.Box("anim_ins_bh_add_left").Width(UnitValue.Stretch()).Height(1).IsNotInteractable();
            Origami.Button(paper, "anim_ins_bha", "Add Behaviour", () => OpenBehaviourPicker(paper, target, snapshot))
                .Width(MathF.Min(230, MathF.Max(1, width))).Height(22).Show();
            paper.Box("anim_ins_bh_add_right").Width(UnitValue.Stretch()).Height(1).IsNotInteractable();
        }
    }

    private void DrawStateBehaviour(Paper paper, float width, StateInspectorTarget target,
        StateMachineBehaviourSlot[] snapshot, int index, StateMachineBehaviourSlot slot)
    {
        string identity = string.IsNullOrWhiteSpace(slot.Id) ? $"legacy_{index}" : slot.Id;
        string id = "anim_ins_beh_" + identity;
        Type? type = ResolveBehaviourType(slot.TypeName);
        bool missing = type == null;
        BehaviourFoldoutState foldout = _behaviourFoldouts.GetValue(slot, static _ => new BehaviourFoldoutState());
        bool expanded = missing || foldout.Expanded;
        string title = missing ? "Missing (StateMachineBehaviour)" : ShortBehaviourName(slot.TypeName);

        using (paper.Column(id).Width(width).Height(UnitValue.Auto).Margin(0, 0, 4, 0).Enter())
        {
            using (paper.Row(id + "_header").Width(UnitValue.Stretch()).Height(22)
                .BackgroundColor(Color.FromArgb(62, 62, 62)).BorderColor(Color.FromArgb(44, 44, 44))
                .BorderWidth(1).RowBetween(2).Enter())
            {
                Origami.Button(paper, id + "_toggle", (expanded ? "▾  " : "▸  ") + title, () =>
                {
                    if (!missing && IsBehaviourTargetCurrent(target, snapshot, slot, slot.TypeName))
                        foldout.Expanded = !foldout.Expanded;
                }).Width(UnitValue.Stretch()).Height(20).Ghost().Show();
                Origami.Button(paper, id + "_remove", "×", () =>
                {
                    if (!IsBehaviourTargetCurrent(target, snapshot, slot, slot.TypeName)
                        || Origami.IsReadOnly || Application.IsPlaying) return;
                    int currentIndex = target.State.Behaviours.IndexOf(slot);
                    if (currentIndex < 0) return;
                    target.Change(() => target.State.Behaviours.RemoveAt(currentIndex));
                }).Width(22).Height(20).Danger().Ghost().Tooltip("Remove Behaviour").Show();
            }

            if (!expanded) return;
            using (paper.Column(id + "_body").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                .Padding(8, 4, 4, 2).Enter())
            {
                if (missing)
                {
                    Origami.Label(paper, id + "_missing", "The script for this behaviour could not be loaded.")
                        .TextColor(Color.FromArgb(220, 170, 72)).Show();
                    Origami.Label(paper, id + "_missing_type", slot.TypeName)
                        .TextColor(EditorTheme.Ink300).Show();
                    return;
                }

                if (!TryGetBehaviourDraft(slot, type!, out BehaviourDraft? draft))
                {
                    Origami.Label(paper, id + "_create_error", "Could not create this StateMachineBehaviour.")
                        .TextColor(Color.FromArgb(220, 170, 72)).Show();
                    Origami.Label(paper, id + "_create_type", slot.TypeName)
                        .TextColor(EditorTheme.Ink300).Show();
                    return;
                }

                using var inspectorStyle = EditorGUI.PushInspectorStyleProfile(EditorGUI.InspectorStyleProfile.Unity7);
                for (int f = 0; f < draft.Fields.Length; f++)
                {
                    FieldInfo field = draft.Fields[f];
                    PropertyGridUtils.DrawField(paper, id + "_field_" + field.Name,
                        PropertyGridUtils.NicifyName(field.Name), field.FieldType, field.GetValue(draft.Value),
                        value => CommitBehaviourField(target, snapshot, slot, slot.TypeName, draft, field, value));
                }
            }
        }
    }

    private bool IsBehaviourTargetCurrent(StateInspectorTarget target, StateMachineBehaviourSlot[] snapshot,
        StateMachineBehaviourSlot slot, string typeName)
        => target.IsCurrent && !Origami.IsReadOnly && !Application.IsPlaying
            && BehaviourListMatches(target.State, snapshot)
            && snapshot.Length > 0
            && target.State.Behaviours.Contains(slot)
            && string.Equals(slot.TypeName, typeName, StringComparison.Ordinal);

    private static Type? ResolveBehaviourType(string typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName)) return null;
        Type? type = RuntimeUtils.FindType(typeName);
        return type != null && type.IsClass && !type.IsAbstract
            && type != typeof(StateMachineBehaviour)
            && typeof(StateMachineBehaviour).IsAssignableFrom(type) ? type : null;
    }

    private static FieldInfo[] SerializableBehaviourFields(Type type)
    {
        FieldInfo[] fields = PropertyGridUtils.GetSerializableFields(type);
        var serializable = new List<FieldInfo>(fields.Length);
        for (int i = 0; i < fields.Length; i++)
        {
            FieldInfo field = fields[i];
            if (field.IsPublic || field.GetCustomAttribute<SerializeFieldAttribute>() != null)
                serializable.Add(field);
        }
        return serializable.ToArray();
    }

    private bool TryGetBehaviourDraft(StateMachineBehaviourSlot slot, Type type, out BehaviourDraft? draft)
    {
        draft = null;
        if (type.IsAbstract || type.IsInterface) return false;
        // The per-window cache is weakly keyed by the slot. Payload identity and an immutable value
        // snapshot also detect in-place external edits and Undo restoration.
        if (_behaviourDrafts.TryGetValue(slot, out BehaviourDraft? cached)
            && cached.Type == type && ReferenceEquals(cached.SourceFields, slot.Fields)
            && PayloadMatches(cached.PayloadSnapshot, slot.Fields))
        {
            draft = cached;
            return true;
        }

        StateMachineBehaviour? instance;
        try { instance = Activator.CreateInstance(type) as StateMachineBehaviour; }
        catch { return false; }
        if (instance == null) return false;

        FieldInfo[] fields = SerializableBehaviourFields(type);
        if (slot.Fields is { TagType: EchoType.Compound } payload)
        {
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                if (!payload.TryGet(field.Name, out EchoObject? value)) continue;
                try
                {
                    object? restored = Serializer.Deserialize(value, field.FieldType);
                    if (restored != null || !field.FieldType.IsValueType)
                        field.SetValue(instance, restored);
                }
                catch
                {
                    // Keep this field's constructor default; other known and unknown payload fields
                    // remain visible/preserved independently.
                }
            }
        }

        draft = new BehaviourDraft(instance, type, slot.Fields, slot.Fields?.Clone(), fields);
        _behaviourDrafts.Remove(slot);
        _behaviourDrafts.Add(slot, draft);
        return true;
    }

    private static bool PayloadMatches(EchoObject? snapshot, EchoObject? current)
        => snapshot == null ? current == null : snapshot.Equals(current);

    private static void CommitBehaviourField(StateInspectorTarget target, StateMachineBehaviourSlot[] slots,
        StateMachineBehaviourSlot slot, string typeName, BehaviourDraft draft, FieldInfo field, object? value)
    {
        if (!target.IsCurrent || Modal.IsOpen || Origami.IsReadOnly || Application.IsPlaying
            || !BehaviourListMatches(target.State, slots)
            || !target.State.Behaviours.Contains(slot)
            || !ReferenceEquals(slot.Fields, draft.SourceFields)
            || !PayloadMatches(draft.PayloadSnapshot, slot.Fields)
            || !string.Equals(slot.TypeName, typeName, StringComparison.Ordinal)
            || field.IsStatic || !field.DeclaringType!.IsAssignableFrom(draft.Type)) return;

        object? oldValue = field.GetValue(draft.Value);
        if (Equals(oldValue, value)) return;

        try { field.SetValue(draft.Value, value); }
        catch { return; }

        StateMachineBehaviourSlot captured;
        try { captured = StateMachineBehaviourSlot.Capture(draft.Value); }
        catch
        {
            field.SetValue(draft.Value, oldValue);
            return;
        }

        if (!target.IsCurrent || Modal.IsOpen || Origami.IsReadOnly || Application.IsPlaying
            || !BehaviourListMatches(target.State, slots) || !target.State.Behaviours.Contains(slot)
            || !ReferenceEquals(slot.Fields, draft.SourceFields) || !PayloadMatches(draft.PayloadSnapshot, slot.Fields))
        {
            field.SetValue(draft.Value, oldValue);
            return;
        }

        EchoObject merged = MergeKnownFields(slot.Fields, captured.Fields, draft.Fields);
        List<StateMachineBehaviourAssetDependency> dependencies = MergeDependencies(slot.Dependencies, captured.Dependencies);
        target.Change(() =>
        {
            slot.Fields = merged;
            slot.Dependencies = dependencies;
            draft.SourceFields = merged;
            draft.PayloadSnapshot = merged.Clone();
        });
    }

    private static EchoObject MergeKnownFields(EchoObject? original, EchoObject serialized,
        FieldInfo[] fields)
    {
        EchoObject result = original is { TagType: EchoType.Compound } ? original.Clone() : EchoObject.NewCompound();
        for (int i = 0; i < fields.Length; i++)
            if (serialized.TryGet(fields[i].Name, out EchoObject? value)) result[fields[i].Name] = value.Clone();
        return result;
    }

    private static List<StateMachineBehaviourAssetDependency> MergeDependencies(
        List<StateMachineBehaviourAssetDependency> existing, List<StateMachineBehaviourAssetDependency> captured)
    {
        var result = new List<StateMachineBehaviourAssetDependency>(existing.Count + captured.Count);
        for (int pass = 0; pass < 2; pass++)
        {
            List<StateMachineBehaviourAssetDependency> source = pass == 0 ? existing : captured;
            for (int i = 0; i < source.Count; i++)
            {
                StateMachineBehaviourAssetDependency item = source[i];
                if (item.AssetId == Guid.Empty || string.IsNullOrWhiteSpace(item.Role)) continue;
                bool found = false;
                for (int j = 0; j < result.Count; j++)
                    if (result[j].AssetId == item.AssetId && result[j].Role == item.Role) { found = true; break; }
                if (!found) result.Add(new StateMachineBehaviourAssetDependency { AssetId = item.AssetId, Role = item.Role });
            }
        }
        result.Sort(static (left, right) =>
        {
            int guid = left.AssetId.CompareTo(right.AssetId);
            return guid != 0 ? guid : string.CompareOrdinal(left.Role, right.Role);
        });
        return result;
    }

    private void OpenBehaviourPicker(Paper paper, StateInspectorTarget target, StateMachineBehaviourSlot[] slots)
    {
        if (!target.IsCurrent || Modal.IsOpen || Origami.IsReadOnly || Application.IsPlaying) return;
        CloseBehaviourPicker();
        EnsureBehaviourTypes();
        _behaviourPickerSearch = string.Empty;
        _behaviourPickerNeedsFocus = true;
        _behaviourPicker = true;
        _behaviourPickerState = target.State;
        _behaviourPickerController = target.Controller;
        RebuildBehaviourPickerResults();

        CustomDrawModal? modal = null;
        modal = new CustomDrawModal((p, layer, _) => DrawBehaviourPicker(p, layer, modal!, target, slots))
        {
            BackdropAlpha = 0,
            BackdropFocusable = false,
            CloseOnBackdrop = true,
            CloseOnEscape = true,
            Closed = () => ClearBehaviourPicker(modal),
        };
        _behaviourPickerModal = modal;
        Modal.Push(modal, paper);
    }

    private void DrawBehaviourPicker(Paper paper, int layer, CustomDrawModal modal,
        StateInspectorTarget target, StateMachineBehaviourSlot[] slots)
    {
        if (!Modal.IsTopmost(modal, paper) || !target.IsCurrent || !BehaviourListMatches(target.State, slots)
            || !ReferenceEquals(_behaviourPickerState, target.State)
            || !ReferenceEquals(_behaviourPickerController, target.Controller))
        {
            Modal.Remove(modal);
            ClearBehaviourPicker(modal);
            return;
        }

        float width = MathF.Min(230, MathF.Max(1, paper.Width - 8));
        float height = MathF.Min(MathF.Max(112, 50 + _behaviourPickerResults.Count * 20), MathF.Min(300, MathF.Max(1, paper.Height - 8)));
        float x = MathF.Max(4, (paper.Width - width) * .5f);
        float y = MathF.Max(4, (paper.Height - height) * .5f);
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        paper.CaptureKeyboard();
        using (paper.Column("anim_behaviour_picker").PositionType(PositionType.SelfDirected).Position(x, y)
            .Size(width, height).BackgroundColor(Color.FromArgb(56, 56, 56))
            .BorderColor(Color.FromArgb(28, 28, 28)).BorderWidth(1).Layer(layer).StopEventPropagation().Enter())
        {
            using (paper.Row("anim_behaviour_picker_title").Height(24).Padding(6, 4, 0, 0)
                .BackgroundColor(Color.FromArgb(69, 69, 69)).Enter())
                paper.Box("anim_behaviour_picker_title_text").Width(UnitValue.Stretch()).Height(20).IsNotInteractable()
                    .Text("Add StateMachine Behaviour", font).FontSize(12).TextColor(Color.FromArgb(220, 220, 220))
                    .Alignment(TextAlignment.MiddleLeft);

            using (paper.Row("anim_behaviour_picker_search_row").Height(22).Padding(5, 4, 3, 2).Enter())
            {
                using (paper.Row("anim_behaviour_picker_search").Height(16).Width(UnitValue.Stretch()).TabIndex(0)
                    .BackgroundColor(Color.FromArgb(38, 38, 38)).Rounded(3).Padding(4, 4, 0, 0).Enter())
                {
                    if (_behaviourPickerNeedsFocus)
                    {
                        paper.SetFocus(paper.CurrentParent);
                        _behaviourPickerNeedsFocus = false;
                    }
                    paper.Box("anim_behaviour_picker_search_icon").Size(18, 16).IsNotInteractable()
                        .Text(EditorIcons.MagnifyingGlass, font).FontSize(10).TextColor(EditorTheme.Ink300)
                        .Alignment(TextAlignment.MiddleCenter);
                    paper.Box("anim_behaviour_picker_search_input").Height(16).Width(UnitValue.Stretch())
                        .HookToParent().IsNotInteractable().FontSize(12).Alignment(TextAlignment.MiddleLeft)
                        .TextField(_behaviourPickerSearch, font, onChange: value =>
                        {
                            _behaviourPickerSearch = value ?? string.Empty;
                            RebuildBehaviourPickerResults();
                        }, textColor: EditorTheme.Ink500, placeholder: "Search", placeholderColor: EditorTheme.Ink300);
                }
            }

            int oldHighlight = _behaviourPickerHighlight;
            if (paper.IsKeyPressed(PaperKey.Down)) _behaviourPickerHighlight = Math.Min(_behaviourPickerResults.Count - 1, _behaviourPickerHighlight + 1);
            if (paper.IsKeyPressed(PaperKey.Up)) _behaviourPickerHighlight = Math.Max(0, _behaviourPickerHighlight - 1);
            if (_behaviourPickerResults.Count == 0) _behaviourPickerHighlight = -1;
            else _behaviourPickerHighlight = Math.Clamp(_behaviourPickerHighlight, 0, _behaviourPickerResults.Count - 1);
            if (_behaviourPickerHighlight != oldHighlight)
                Origami.ScrollTo("anim_behaviour_picker_results", new Float2(0, MathF.Max(0, _behaviourPickerHighlight * 20 - (height - 50) * .5f)));
            if (_behaviourPickerHighlight >= 0 && paper.IsKeyPressed(PaperKey.Enter))
                SelectBehaviourFromPicker(paper, modal, target, slots, _behaviourPickerResults[_behaviourPickerHighlight]);
            if (!Modal.Contains(modal)) return;

            Origami.ScrollView(paper, "anim_behaviour_picker_results", width - 2, MathF.Max(1, height - 48))
                .SmoothScroll(false).Body(() =>
                {
                    for (int i = 0; i < _behaviourPickerResults.Count; i++)
                    {
                        Type type = _behaviourPickerResults[i];
                        bool selected = i == _behaviourPickerHighlight;
                        string assembly = type.Assembly.GetName().Name ?? string.Empty;
                        string label = type.Name;
                        for (int j = 0; j < _behaviourPickerResults.Count; j++)
                            if (j != i && _behaviourPickerResults[j].Name == type.Name)
                            {
                                label = (type.FullName ?? type.Name) + " (" + assembly + ")";
                                break;
                            }
                        var row = paper.Row($"anim_behaviour_picker_item_{i}").Height(20).Padding(5, 5, 0, 0)
                            .BackgroundColor(selected ? Color.FromArgb(62, 95, 150) : Color.Transparent);
                        row.OnHover(i, (index, e) => { if (e.Source.Owner.IsPointerMoving) _behaviourPickerHighlight = index; });
                        using (row.Enter())
                            Origami.Button(paper, $"anim_behaviour_picker_button_{i}", label,
                                () => SelectBehaviourFromPicker(paper, modal, target, slots, type))
                                .Width(UnitValue.Stretch()).Height(19).Ghost().Tooltip(type.AssemblyQualifiedName ?? type.FullName ?? type.Name).Show();
                    }
                    if (_behaviourPickerResults.Count == 0)
                        paper.Box("anim_behaviour_picker_empty").Height(24).Text("No matching behaviours", font)
                            .FontSize(12).TextColor(Color.FromArgb(128, 128, 128)).Alignment(TextAlignment.MiddleCenter);
                });
        }
    }

    private int _behaviourPickerHighlight = -1;

    private void RebuildBehaviourPickerResults()
    {
        EnsureBehaviourTypes();
        _behaviourPickerResults.Clear();
        string query = _behaviourPickerSearch.Trim();
        List<Type> types = _behaviourTypes!;
        for (int i = 0; i < types.Count; i++)
        {
            Type type = types[i];
            string fullName = type.FullName ?? type.Name;
            string assemblyName = type.Assembly.GetName().Name ?? string.Empty;
            string assemblyQualified = type.AssemblyQualifiedName ?? fullName;
            if (query.Length > 0 && type.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                && fullName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                && assemblyName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                && assemblyQualified.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
            _behaviourPickerResults.Add(type);
        }
        _behaviourPickerHighlight = _behaviourPickerResults.Count == 0 ? -1 : Math.Clamp(_behaviourPickerHighlight, 0, _behaviourPickerResults.Count - 1);
    }

    private void SelectBehaviourFromPicker(Paper paper, CustomDrawModal modal, StateInspectorTarget target,
        StateMachineBehaviourSlot[] slots, Type type)
    {
        if (!Modal.IsTopmost(modal, paper) || !target.IsCurrent || !BehaviourListMatches(target.State, slots)
            || Origami.IsReadOnly || Application.IsPlaying || !typeof(StateMachineBehaviour).IsAssignableFrom(type)
            || type.IsAbstract) return;
        Modal.Remove(modal);
        ClearBehaviourPicker(modal);
        if (!target.IsCurrent || !BehaviourListMatches(target.State, slots)) return;
        string typeName = type.AssemblyQualifiedName ?? type.FullName ?? type.Name;
        StateMachineBehaviourSlot slot;
        try { slot = StateMachineBehaviourSlot.Create(typeName); }
        catch { return; }
        target.Change(() => target.State.Behaviours.Add(slot));
    }

    private void CloseBehaviourPicker()
    {
        if (_behaviourPickerModal is { } modal) Modal.Remove(modal);
        ClearBehaviourPicker(_behaviourPickerModal);
    }

    private void ClearBehaviourPicker(CustomDrawModal? modal)
    {
        if (modal != null && !ReferenceEquals(_behaviourPickerModal, modal)) return;
        _behaviourPickerModal = null;
        _behaviourPicker = false;
        _behaviourPickerState = null;
        _behaviourPickerController = null;
        _behaviourPickerSearch = string.Empty;
        _behaviourPickerResults.Clear();
        _behaviourPickerHighlight = -1;
        _behaviourPickerNeedsFocus = false;
    }
}
