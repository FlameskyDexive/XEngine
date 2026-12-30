#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_shadow_views.cs -- WebGPU
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

GraphicsBackendSelection.Preferred = Enum.Parse<GraphicsBackend>(args.Length == 0 ? "WebGPU" : args[0], true);
Graphics.Initialize(debug: true);
bool saved = QualitySettings.ShadowsEnabled;
try
{
    using var system = new SceneLightSystem();
    QualitySettings.ShadowsEnabled = true;
    var sun = new Lamp(LightType.Directional, 1);
    var spot = new Lamp(LightType.Spot, 2);
    List<IRenderableLight> lights = [sun, spot];
    var batch = new Surface(ShadowCastingMode.Off);
    var caster = new Surface(ShadowCastingMode.ShadowsOnly);
    List<IRenderable> objects = [batch];
    void Validate(bool needed, int slot)
    {
        Check(system.NeedsShadowAtlas == needed, "Unexpected atlas requirement");
        Check(system.ShadowCasters.Count == (slot >= 0 ? 1 : 0), "Wrong local light count");
        var bvh = system.DynamicBVH;
        int index = bvh.GetSlot(spot);
        Check(index >= 0 && bvh.Slots[index].ShadowSlot == slot, "Stale shadow slot");
        Check(system.Directional == sun && sun.GetForwardLightData().ShadowEnabled, "GI lost solar visibility");
    }
    void Draw(bool enabled = true) => system.ReconcileView(lights, default, default, enabled, objects);
    Draw();
    Validate(false, -1);
    objects.Add(caster);
    Draw();
    Validate(true, 0);
    Draw(false);
    Validate(false, -1);
    Draw();
    Validate(true, 0);
    spot.Cast = false;
    Draw();
    Validate(true, -1);
    spot.Cast = true;
    objects.Remove(caster);
    Draw();
    Validate(false, -1);
    system.ReconcileView(lights, default, default, true, null);
    Validate(true, 0);
    QualitySettings.ShadowsEnabled = false;
    Draw();
    Validate(false, -1);
    Console.WriteLine($"PASS {Graphics.BackendDevice!.Backend} empty atlas, shadow-only caster, camera, local slots and GI light");
}
finally
{
    QualitySettings.ShadowsEnabled = saved;
    Graphics.FlushDeferredDisposes();
    Graphics.Dispose();
}

sealed class Lamp(LightType type, int id) : IRenderableLight
{
    public bool Cast = true;
    public int GetLightID() => id;
    public int GetLayer() => 0;
    public LightType GetLightType() => type;
    public Float3 GetLightPosition() => default;
    public Float3 GetLightDirection() => new(0, -1, 0);
    public bool DoCastShadows() => Cast;
    public ForwardLightData GetForwardLightData() => new()
    {
        Type = type, Range = 12, Intensity = 1, SpotAngle = 45, Direction = GetLightDirection(), ShadowEnabled = Cast,
    };
}

sealed class Surface(ShadowCastingMode mode) : IRenderable
{
    public ShadowCastingMode ShadowCastingMode => mode;
    public Material GetMaterial() => throw new NotSupportedException();
    public int GetLayer() => 0;
    public Float3 GetPosition() => default;
    public void GetCullingData(out bool isRenderable, out AABB bounds) => throw new NotSupportedException();
    public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh, out Float4x4 model,
        out InstanceData[]? instanceData) => throw new NotSupportedException();
}
