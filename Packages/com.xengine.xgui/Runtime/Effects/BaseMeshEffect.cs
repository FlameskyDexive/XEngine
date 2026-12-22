using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Runtime.UI;

namespace XEngine.Runtime.UI;

/// <summary>
/// UGUI-compatible base class for UI mesh modifiers (<see cref="Shadow"/>, <see cref="Outline"/>,
/// <see cref="Gradient"/>, <see cref="PositionAsUV1"/>). Automatically notifies sibling
/// <see cref="Graphic"/> and <see cref="TextComponent"/> drawables whenever the modifier is
/// added, removed, enabled, disabled, or mutated.
/// </summary>
public abstract class BaseMeshEffect : UIBehaviour, IMeshModifier
{
    public override bool IsRaycastCandidate => false;

    public abstract void ModifyMesh(VertexHelper vh);

    public override void GenerateMesh(UIMeshBuilder builder, in UIContext context) { }

    public override void OnEnable()
    {
        base.OnEnable();
        NotifySiblingGraphics();
    }

    public override void OnDisable()
    {
        base.OnDisable();
        NotifySiblingGraphics();
    }

    public override void OnAddedToScene()
    {
        base.OnAddedToScene();
        NotifySiblingGraphics();
    }

    public override void OnRemovedFromScene()
    {
        base.OnRemovedFromScene();
        NotifySiblingGraphics();
    }

    public override void OnValidate()
    {
        base.OnValidate();
        NotifySiblingGraphics();
    }

    protected bool SetEffectField<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        NotifySiblingGraphics();
        return true;
    }

    protected void NotifySiblingGraphics()
    {
        if (GameObject == null) return;
        foreach (UIBehaviour ui in GameObject.GetComponents<UIBehaviour>())
        {
            if (ReferenceEquals(ui, this) || !ui.IsGraphic) continue;
            ui.NotifyModifiersChanged();
        }
    }
}
