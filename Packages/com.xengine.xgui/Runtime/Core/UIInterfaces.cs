using XEngine.Runtime.Resources;

namespace XEngine.Runtime.UI;

public interface IMeshModifier : IUIMeshModifierHost
{
    void ModifyMesh(VertexHelper vh);

    void IUIMeshModifierHost.ModifyUIMesh(UIMeshBuilder builder)
        => ModifyMesh(new VertexHelper(builder));
}

public interface IMaterialModifier : IUIMaterialModifierHost
{
    Material? GetModifiedMaterial(Material baseMaterial);

    Material? IUIMaterialModifierHost.GetModifiedUIMaterial(Material baseMaterial)
        => GetModifiedMaterial(baseMaterial);
}

public interface ILayoutController { }
public interface ILayoutGroup : ILayoutController, global::XEngine.Runtime.UI.ILayoutGroupHost { }
public interface ILayoutSelfController : ILayoutController { }
