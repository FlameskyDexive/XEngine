// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// 2D renderer (M22). StandardRenderPipeline enqueues the same 7 built-in events as
/// Forward; this type owns Light2D accumulation, per-light 2D shadow volumes, and sprite-lit globals.
/// Does not use LightBVH or the 3D shadow atlas.
/// </summary>
public static class Renderer2D
{
    public const string LightTextureName = "_LightTexture2D";
    public const string ShadowMaskName = "_ShadowMask2D";

    private static Material? s_lightMaterial;
    private static Material? s_directionalMaterial;
    private static Material? s_shadowMaterial;
    private static Texture2D? s_white;
    private static readonly PropertyState s_instance = new();
    private static int[] s_order = [];

    internal static void EnsureResources()
    {
        if (s_white.IsNotValid())
            s_white = Texture2D.LoadDefault(DefaultTexture.White);
        if (s_lightMaterial.IsNotValid())
            s_lightMaterial = new Material(Shader.LoadDefault(DefaultShader.Light2D));
    }

    internal static void DisposeResources()
    {
        s_lightMaterial?.Dispose();
        s_lightMaterial = null;
        s_directionalMaterial?.Dispose();
        s_directionalMaterial = null;
        s_shadowMaterial?.Dispose();
        s_shadowMaterial = null;
        s_white = null;
        s_batch.ReleaseBindings();
        s_shadows.Finish();
        s_instance.Clear();
    }

    private static readonly ShadowBatch2D s_shadows = new();
    private static readonly SpriteBatchRenderable s_batch = new(0, 0, [], default, null, 0, 0);
    private static readonly List<IRenderable> s_draw = [s_batch];

    internal static void ExecuteLights(RenderPipeline pipeline, CommandBuffer cmd, ScriptableRenderContext ctx,
        RTHandleSystem handles, TextureImageFormat[] formats, TextureImageFormat[] maskFormats)
    {
        Light2DSystem lights = Light2DSystem.Instance;
        bool managed = RenderPipeline.ShouldCollectMultiScene(ctx.Camera, ctx.Snapshot.Scene, in ctx.RenderingData);
        int count = SortLights(lights, in ctx.Snapshot, managed);
        var groups = handles.GetLightGroups();
        groups.Group(ctx, s_order, count);
        if (groups.Count == 0 || ctx.RenderingData.DebugView == DebugViewMode.Unlit)
        {
            handles.ReleaseLight2D();
            LightTargets2D.BindFlat(cmd);
            cmd.SetGlobalTexture(LightTextureName, Texture2D.LoadDefault(DefaultTexture.White));
            cmd.SetGlobalTexture(ShadowMaskName, Texture2D.LoadDefault(DefaultTexture.White));
            RenderStats.RecordShadowPassSkipped();
            return;
        }
        EnsureResources();
        var white = s_white!;
        groups.Allocate(handles, formats);
        for (int g = 0; g < groups.Count; g++)
        {
            if (groups.Directional(g))
            {
                BindTarget(cmd, groups.X(g));
                cmd.ClearRenderTarget(ClearFlags.Color, Color.Black);
                BindTarget(cmd, groups.Y(g));
                cmd.ClearRenderTarget(ClearFlags.Color, Color.Black);
            }
            BindTarget(cmd, groups.Target(g));
            cmd.ClearRenderTarget(ClearFlags.Color, Color.Black);
        }
        var quad = Mesh.GetFullscreenQuad();
        var viewer = new ViewerData(ctx.Snapshot);
        int batches = 0, quads = 0, visible = 0;
        bool prepared = false;
        bool drawShadows = StandardAdditionalCameraData.ShouldRenderShadows(ctx.Camera);
        int bound = groups.Count - 1;
        for (int n = 0; n < count; n++)
        {
            Light2D light = lights[s_order[n]];
            if ((groups.Receivers & light.RenderingLayers.Mask) == 0) continue;
            visible++;
            int edges = 0;
            if (light.CastShadows && light.LightType != Light2DType.Global && light.ShadowIntensity > 0 &&
                light.ShadowLayers.Mask != 0 && drawShadows)
            {
                if (!prepared)
                {
                    s_shadows.Prepare(ctx.Snapshot.Scene, managed);
                    prepared = true;
                }
                edges = s_shadows.Project(light);
            }
            if (edges > 0)
            {
                if (s_shadowMaterial.IsNotValid()) s_shadowMaterial = new Material(Shader.LoadDefault(DefaultShader.Shadow2D));
                var shadowRt = handles.AllocShadow2D(maskFormats);
                RenderStats.BeginShadowPass();
                BindTarget(cmd, shadowRt);
                cmd.ClearRenderTarget(ClearFlags.Color, Color.White);
                var instances = s_batch.Reset(0, 0, edges, default, s_shadowMaterial, 0, 0);
                s_shadows.Quads.CopyTo(instances);
                pipeline.DrawRenderables(cmd, s_draw, "RenderOrder", "Opaque", viewer, null, false, shadowRt);
                RenderStats.EndShadowPass();
                quads += edges;
                batches++;
                bound = -1;
            }

            s_instance.Clear();
            s_instance.SetColor("_MainColor", new Color(
                light.Color.R * light.Intensity,
                light.Color.G * light.Intensity,
                light.Color.B * light.Intensity,
                1f + light.Falloff * 3f));
            s_instance.SetVector("_Tiling", new Float2(light.InnerRadius, light.OuterRadius));
            s_instance.SetVector("_Offset", new Float2((float)light.LightType, edges > 0 ? light.ShadowIntensity : 0f));
            s_instance.SetVector("_Spot", light.LightType == Light2DType.Spot ? light.SpotParams : default(Float4));

            Texture2D cookie = white;
            Float4 cookieUvRect = new(0f, 0f, 1f, 1f);
            if (light.LightType == Light2DType.Sprite)
            {
                Sprite? sprite = light.Cookie.Res;
                Texture2D? tex = sprite?.Texture.Res;
                if (sprite != null && tex != null && tex.Width > 0 && tex.Height > 0)
                {
                    cookie = tex;
                    float u0 = sprite.Rect.X / (float)tex.Width;
                    float v0 = sprite.Rect.Y / (float)tex.Height;
                    float u1 = sprite.Rect.MaxX / (float)tex.Width;
                    float v1 = sprite.Rect.MaxY / (float)tex.Height;
                    cookieUvRect = new Float4(u0, v0, u1 - u0, v1 - v0);
                }
            }

            s_instance.SetVector("_CookieUvRect", cookieUvRect);
            s_instance.SetTexture("_MainTex", cookie);

            float outer = MathF.Max(light.OuterRadius, 0.01f);
            Float4x4 model = light.LightType == Light2DType.Global ? Float4x4.Identity :
                Float4x4.CreateTRS(light.Transform.Position, light.Transform.Rotation, new Float3(outer, outer, 1f));
            for (int g = 0; g < groups.Count; g++)
            {
                if ((groups.Mask(g) & light.RenderingLayers.Mask) == 0) continue;
                if (bound != g) { BindTarget(cmd, groups.Target(g)); bound = g; }
                cmd.SetGlobalTexture(ShadowMaskName, edges > 0 ? handles.Shadow2D.RenderTexture!.MainTexture : white);
                cmd.DrawMesh(quad, s_lightMaterial!, 0, model, s_instance);
                if (!groups.Directional(g) || light.LightType == Light2DType.Global) continue;
                // Track signed per-channel light slopes separately. Reuse this light's
                // cookie and shadow mask before they are overwritten by the next light.
                if (s_directionalMaterial.IsNotValid())
                {
                    s_directionalMaterial = new Material(Shader.LoadDefault(DefaultShader.Light2D));
                    s_directionalMaterial.SetKeyword("LIGHT_NORMALS_2D", true);
                }
                BindTarget(cmd, groups.X(g));
                s_instance.SetVector("_LightAxis", Float2.UnitX);
                cmd.DrawMesh(quad, s_directionalMaterial!, 0, model, s_instance);
                BindTarget(cmd, groups.Y(g));
                s_instance.SetVector("_LightAxis", Float2.UnitY);
                cmd.DrawMesh(quad, s_directionalMaterial!, 0, model, s_instance);
                bound = -1;
            }
        }
        if (prepared) s_shadows.Finish();
        if (batches == 0)
        {
            handles.Shadow2D.Release();
            RenderStats.RecordShadowPassSkipped();
        }
        RenderStats.RecordLights2D(visible, lights.Count - visible, quads, batches, groups.Count);
        cmd.SetGlobalTexture(ShadowMaskName, white);
        groups.Bind(cmd, groups.Mask(0));
    }

    private static void BindTarget(CommandBuffer cmd, RenderTexture target)
    {
        cmd.SetRenderTarget(target.frameBuffer);
        cmd.SetViewport(0, 0, (uint)target.Width, (uint)target.Height);
    }

    private static int SortLights(Light2DSystem lights, in RenderPipeline.CameraSnapshot camera, bool managed)
    {
        if (s_order.Length < lights.Count) s_order = new int[Math.Max(lights.Count, s_order.Length * 2)];
        int n = 0;
        for (int i = 0; i < lights.Count; i++)
        {
            var light = lights[i];
            if (light.IsDisposed || !light.Enabled || !light.GameObject.EnabledInHierarchy ||
                !(managed ? light.Scene?.IsManagedBySceneManager == true : ReferenceEquals(camera.Scene, light.Scene)) ||
                !camera.CullingMask.HasLayer(light.GameObject.LayerIndex)) continue;
            light.OnValidate();
            if (light.Intensity == 0 || light.RenderingLayers.Mask == 0) continue;
            if (light.LightType != Light2DType.Global && (light.OuterRadius <= 0 ||
                !camera.WorldFrustum.Intersects(new Sphere(light.Transform.Position, light.OuterRadius)))) continue;
            s_order[n++] = i;
        }
        for (int i = 1; i < n; i++)
        {
            int key = s_order[i];
            int keyOrder = lights[key].LightOrder;
            int j = i - 1;
            while (j >= 0 && lights[s_order[j]].LightOrder > keyOrder)
            {
                s_order[j + 1] = s_order[j];
                j--;
            }

            s_order[j + 1] = key;
        }
        return n;
    }
}
