using System;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>Retained view-local headlight; never registered in the authored scene.</summary>
internal sealed class SceneDefaultLighting
{
    private static readonly float Front = Decode(.769f);
    private static readonly Scene.AmbientLightParams Ambient = new()
    {
        Mode = Scene.AmbientLightParams.AmbientMode.Uniform,
        Strength = 1f,
        Color = new Float4(Decode(.114f), Decode(.125f), Decode(.133f), 1f),
    };
    private readonly Headlight _light;
    private readonly IRenderableLight[] _lights;

    internal SceneDefaultLighting(int cameraId)
    {
        _light = new Headlight(-cameraId);
        _lights = [_light];
    }

    internal void Apply(Camera camera, ref RenderingData data)
    {
        // Engine light directions point from the surface toward the source (L),
        // whereas the camera's forward points from the viewer toward the surface.
        _light.Direction = -camera.Transform.Forward;
        data.SceneViewLights = _lights;
        data.SceneViewAmbient = Ambient;
    }

    private static float Decode(float value)
        => value <= .04045f ? value / 12.92f : MathF.Pow((value + .055f) / 1.055f, 2.4f);

    private sealed class Headlight(int id) : IRenderableLight
    {
        internal Float3 Direction;
        public int GetLightID() => id;
        public int GetLayer() => 0;
        public LightType GetLightType() => LightType.Directional;
        public Float3 GetLightPosition() => Float3.Zero;
        public Float3 GetLightDirection() => Direction;
        public bool DoCastShadows() => false;
        public ForwardLightData GetForwardLightData() => new()
        {
            Type = LightType.Directional,
            Direction = Direction,
            Color = new Float3(Front, Front, Front),
            Intensity = 1f,
            RenderingLayerMask = RenderingLayerMask.Everything.Mask,
        };
    }
}
