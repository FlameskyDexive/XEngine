using System;
using System.Collections.Generic;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using FontFile = XEngine.Scribe.FontFile;

namespace XEngine.Editor.GUI;

/// <summary>Tag/Layer's external label and the shared MiniPopup field.</summary>
internal static class InspectorHeaderDropdown
{
    private const string SnapshotKey = "inspector.header.choices";

    private sealed class Choices
    {
        internal readonly string Owner;
        internal readonly Project? Project = Projects.Project.Current;
        internal readonly string[] Names;
        internal readonly int[] Indices;
        internal readonly int[] Values;
        internal readonly string[] Captions;
        internal readonly string? Footer;
        internal readonly bool Numbered;
        internal Choices(string owner, string[] names, IReadOnlyList<int>? values, string? footer, bool numbered)
        {
            Owner = owner; Footer = footer; Numbered = values != null && numbered; Names = (string[])names.Clone();
            Indices = new int[names.Length + (footer == null ? 0 : 1)]; Values = new int[names.Length];
            Captions = new string[Indices.Length];
            for (int i = 0; i < names.Length; i++)
            {
                Indices[i] = i; Values[i] = values?[i] ?? i;
                Captions[i] = !Numbered ? names[i] : $"{Values[i]}: {names[i]}";
            }
            if (footer != null) { Indices[names.Length] = names.Length; Captions[names.Length] = footer; }
        }
        internal bool Matches(string owner, string[] names, IReadOnlyList<int>? values, string? footer, bool numbered)
        {
            if (Owner != owner || Footer != footer || !ReferenceEquals(Project, Projects.Project.Current)
                || Names.Length != names.Length || Numbered != (values != null && numbered)) return false;
            for (int i = 0; i < names.Length; i++) if (Names[i] != names[i] || Values[i] != (values?[i] ?? i)) return false;
            return true;
        }
    }

    internal static void Draw(Paper paper, FontFile font, string id, string owner, string? label,
        string value, string[] options, int current, Action<int> onSelect, UnitValue width, IReadOnlyList<int>? optionValues = null,
        string? settingsCaption = null, Action? openSettings = null, bool numberOptions = true)
    {
        if (openSettings == null) settingsCaption = null;
        using (paper.Row(id).Width(width).Height(20).RowBetween(4).Enter())
        {
            var row = paper.CurrentParent;
            int rowId = row.Data.ID;
            var choices = paper.GetElementStorage<Choices?>(row, SnapshotKey, null);
            if (choices == null || !choices.Matches(owner, options, optionValues, settingsCaption, numberOptions))
            {
                choices = new Choices(owner, options, optionValues, settingsCaption, numberOptions);
                paper.SetElementStorage(row, SnapshotKey, choices);
            }
            var snapshot = choices;
            if (!string.IsNullOrEmpty(label))
                paper.Box(UiId.Underscore(id, "lbl")).Width(UnitValue.Auto).Height(18).IsNotInteractable()
                    .Text(label, font).TextColor(EditorTheme.Ink300).FontSize(12).Alignment(TextAlignment.MiddleLeft);

            Origami.Dropdown(paper, UiId.Underscore(id, owner), current, index =>
                {
                    var live = paper.FindElementByID(rowId);
                    if (live.IsValid && ReferenceEquals(snapshot.Project, Project.Current)
                        && ReferenceEquals(paper.GetElementStorage<Choices?>(live, SnapshotKey, null), snapshot)
                        && (uint)index < (uint)snapshot.Indices.Length)
                    {
                        if (snapshot.Footer != null && index == snapshot.Names.Length) openSettings?.Invoke();
                        else onSelect(index);
                    }
                }, snapshot.Indices)
                .Display(index => snapshot.Captions[index]).TriggerText(value)
                .SeparatorBefore(index => snapshot.Footer != null && index == snapshot.Names.Length)
                .Width(UnitValue.Stretch()).Height(18).PopoverWidth(182).Show();
        }
    }
}
