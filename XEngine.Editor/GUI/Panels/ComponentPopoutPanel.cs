using System;
using System.Linq;
using System.Text.Json.Nodes;

using XEngine.OrigamiUI;
using XEngine.Editor.Inspector;
using XEngine.PaperUI;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
namespace XEngine.Editor.GUI.Panels;

/// <summary>
/// A floating panel that displays a single component editor.
/// Tracks the component by GameObject Identifier + Component Identifier,
/// so it persists across scene changes, play mode, and editor restarts.
/// </summary>
public class ComponentPopoutPanel : DockPanel
{
    private Guid _goIdentifier;
    private Guid _compIdentifier;
    private string _compTypeName;
    private string _displayTitle;
    private bool _collapsed;

    public override string Title => _displayTitle;
    public override string Icon => EditorIcons.ArrowUpRightFromSquare;
    public override XEngine.Vector.Float2 MinimumSize => new(320f, 260f);

    public ComponentPopoutPanel(Guid goIdentifier, Guid compIdentifier, string compTypeName)
    {
        _goIdentifier = goIdentifier;
        _compIdentifier = compIdentifier;
        _compTypeName = compTypeName;
        _displayTitle = compTypeName;
    }

    // Dock layout restoration creates panels without constructor arguments; RestoreState supplies the target.
    public ComponentPopoutPanel() : this(Guid.Empty, Guid.Empty, "Component") { }

    public override bool SerializeState(JsonObject state)
    {
        state["gameObjectIdentifier"] = _goIdentifier.ToString("D");
        state["componentIdentifier"] = _compIdentifier.ToString("D");
        state["componentTypeName"] = _compTypeName;
        state["collapsed"] = _collapsed;
        return true;
    }

    public override void RestoreState(JsonObject state)
    {
        if (TryReadGuid(state, "gameObjectIdentifier", out Guid goIdentifier))
            _goIdentifier = goIdentifier;
        if (TryReadGuid(state, "componentIdentifier", out Guid compIdentifier))
            _compIdentifier = compIdentifier;
        if (state["componentTypeName"] is JsonValue value
            && value.TryGetValue<string>(out string? typeName)
            && !string.IsNullOrWhiteSpace(typeName))
        {
            _compTypeName = typeName;
            _displayTitle = typeName;
        }
        if (state["collapsed"] is JsonValue collapsed && collapsed.TryGetValue(out bool isCollapsed))
            _collapsed = isCollapsed;
    }

    private static bool TryReadGuid(JsonObject state, string key, out Guid identifier)
    {
        identifier = Guid.Empty;
        return state[key] is JsonValue value
            && value.TryGetValue<string>(out string? text)
            && Guid.TryParse(text, out identifier);
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        // Find the component in the current scene
        var (go, comp) = FindComponent();

        if (comp == null)
        {
            using (paper.Column($"cpop_missing").Size(width, height).Enter())
            {
                paper.Box("cpop_missing_spacer");
                paper.Box("cpop_missing_text")
                    .Height(40)
                    .Text(Loc.Get("component.not_found"), font)
                    .TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSize)
                    .Alignment(TextAlignment.MiddleCenter);

                paper.Box("cpop_missing_info")
                    .Height(24)
                    .Text(Loc.Get("component.looking_for", new { name = _compTypeName }), font)
                    .TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleCenter);

                paper.Box("cpop_missing_spacer2");
            }
            return;
        }

        // Update title with GO name
        _displayTitle = $"{comp.GetType().Name} ({go!.Name})";

        Origami.ScrollView(paper, "cpop_scroll", width, height).Body(() =>
        {
            // Component header
            string compName = comp.GetType().Name;
            var attr = comp.GetType().GetCustomAttributes(typeof(AddComponentMenuAttribute), false)
                .FirstOrDefault() as AddComponentMenuAttribute;
            string icon = attr?.Icon ?? EditorIcons.Cube;

            using (paper.Row("cpop_header").Height(30).ChildLeft(8).RowBetween(6)
                .BackgroundColor(EditorTheme.Glass).BorderColor(EditorTheme.BorderSoft).BorderWidth(1).Rounded(4).Enter())
            {
                paper.Box("cpop_icon")
                    .Width(20).Height(28)
                    .Text(icon, font).TextColor(EditorTheme.Purple400)
                    .FontSize(14f).Alignment(TextAlignment.MiddleCenter);

                paper.Box("cpop_name")
                    .Height(28)
                    .Text(compName, font).TextColor(EditorTheme.Ink500)
                    .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft);

                paper.Box("cpop_go")
                    .Height(28).ChildRight(8)
                    .Text(Loc.Get("component.on", new { name = go.Name }), font).TextColor(EditorTheme.Ink400)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleRight);

                Origami.IconButton(paper, "cpop_collapse", _collapsed ? EditorIcons.ChevronRight : EditorIcons.ChevronDown,
                    () => _collapsed = !_collapsed)
                    .Width(24).Height(24).Tooltip(_collapsed ? "Expand component" : "Collapse component").Show();
            }

            Origami.Separator(paper, "cpop_sep").Show();

            if (_collapsed)
                return;

            // Draw the component editor
            string compId = $"cpop_{comp.Identifier}";
            var customEditor = EditorRegistries.GetCustomEditor(comp.GetType());
            if (customEditor != null)
            {
                customEditor.OnGUI(paper, compId, comp);
            }
            else
            {
                PropertyGridUtils.Draw(paper, compId, comp);
            }

            // Draw [Button] methods
            GameObjectInspector.DrawButtonMethods(paper, $"{compId}_btns", comp);
        });
    }

    private (GameObject? go, MonoBehaviour? comp) FindComponent()
    {
        var scene = Scene.Current;
        if (scene == null) return (null, null);

        foreach (var go in scene.AllObjects)
        {
            if (go.Identifier != _goIdentifier) continue;

            foreach (var comp in go.GetComponents<MonoBehaviour>())
            {
                if (comp.Identifier == _compIdentifier)
                    return (go, comp);
            }
            break; // Found the GO but not the component
        }

        return (null, null);
    }

    /// <summary>
    /// Create and open a popout panel for the given component as a floating window.
    /// </summary>
    public static void PopOut(GameObject go, MonoBehaviour comp)
    {
        var panel = new ComponentPopoutPanel(go.Identifier, comp.Identifier, comp.GetType().Name);
        EditorApplication.Instance?.OpenPanelInstance(panel, 350, 400);
    }
}
