// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace FairyGUI
{
    /// <summary>
    /// XEngine <see cref="IOverlayRenderLayer"/> that draws all FairyGUI
    /// <see cref="RenderMode.ScreenSpaceOverlay"/> display trees (<see cref="GRoot.inst"/> and
    /// overlay <see cref="UIPanel"/> hosts) after scene cameras and post-processing.
    /// </summary>
    public sealed class FairyOverlayLayer : IOverlayRenderLayer
    {
        public static FairyOverlayLayer Instance { get; } = new();

        private readonly List<FairyDrawEntry> _draws = new(64);
        private readonly List<Container> _overlayRoots = new(8);

        public int Priority => 100;

        [ModuleInitializer]
        [OnAssemblyLoad(Order = -850)]
        internal static void RegisterLayer()
        {
            OverlayRenderRegistry.Register(Instance);
        }

        internal static void EnsureRegistered()
        {
            OverlayRenderRegistry.Register(Instance);
        }

        internal static void ResetForTests()
        {
            Instance._draws.Clear();
            Instance._overlayRoots.Clear();
            OverlayRenderRegistry.Register(Instance);
        }

        public void RegisterOverlayRoot(Container container)
        {
            if (container == null)
                return;
            for (int i = 0; i < _overlayRoots.Count; i++)
            {
                if (ReferenceEquals(_overlayRoots[i], container))
                    return;
            }
            _overlayRoots.Add(container);
        }

        public void UnregisterOverlayRoot(Container container)
        {
            _overlayRoots.Remove(container);
        }

        public void RenderOverlay(in OverlayRenderContext context)
        {
            if (context.SkipUI || context.IsSceneView)
                return;
            if (!Stage.HasInstance && _overlayRoots.Count == 0)
                return;

            uint vpWidth = context.ViewportWidth;
            uint vpHeight = context.ViewportHeight;
            if (vpWidth == 0 || vpHeight == 0)
                return;

            Stage stage = Stage.inst;
            stage.InternalUpdate((int)vpWidth, (int)vpHeight);

            _draws.Clear();
            CollectOverlayDraws(stage, _draws);

            // Also include any standalone ScreenSpaceOverlay containers not parented under Stage.inst.
            for (int i = _overlayRoots.Count - 1; i >= 0; i--)
            {
                Container root = _overlayRoots[i];
                if (root.isDisposed)
                {
                    _overlayRoots.RemoveAt(i);
                    continue;
                }
                if (root.parent != null || root.renderMode != RenderMode.ScreenSpaceOverlay || !root.visible)
                    continue;

                CollectOverlayContainerDraws(root, _draws);
            }

            if (_draws.Count == 0)
                return;

            _draws.Sort(static (a, b) => a.SortingOrder.CompareTo(b.SortingOrder));

            // Match XEngine's UISurface.Overlay Y-orientation convention:
            // In FairyGUI local space, top is y = 0 and bottom is y = -vpHeight (+Y is up).
            Float4x4 uiProjection = context.IsPresentation
                ? Float4x4.CreateOrthoOffCenter(0f, vpWidth, -(float)vpHeight, 0f, -1000f, 1000f)
                : Float4x4.CreateOrthoOffCenter(0f, vpWidth, 0f, -(float)vpHeight, -1000f, 1000f);

            context.SetCameraMatrices(Float4x4.Identity, uiProjection);

            CommandBuffer cmd = Graphics.GetCommandBuffer("FairyGUI_Overlay");
            if (context.Target != null)
                cmd.SetRenderTarget(context.Target.frameBuffer);
            else
                cmd.SetRenderTarget(null);
            cmd.SetViewport(context.ViewportX, context.ViewportY, vpWidth, vpHeight);

            if (RequiresStencilClear(_draws))
                cmd.ClearRenderTarget(ClearFlags.Stencil, new XEngine.Vector.Color(0f, 0f, 0f, 0f), 1f, 0);

            for (int i = 0; i < _draws.Count; i++)
            {
                FairyDrawEntry draw = _draws[i];
                if (draw.Mesh == null || draw.Mesh.IsDisposed || draw.Mesh.VertexCount == 0
                    || draw.Material == null || draw.Material.IsDisposed)
                {
                    continue;
                }

                cmd.DrawMesh(draw.Mesh, draw.Material, 0, draw.LocalToWorld, instanceProperties: draw.PropertyBlock);
            }

            Graphics.Submit(cmd);
        }

        private static void CollectOverlayDraws(Stage stage, List<FairyDrawEntry> output)
        {
            if (!stage.visible || stage.isDisposed)
                return;

            int count = stage.numChildren;
            for (int i = 0; i < count; i++)
            {
                DisplayObject child = stage.GetChildAt(i);
                if (child is Container c && c.renderMode != RenderMode.ScreenSpaceOverlay)
                    continue;
                CollectOverlayRecursive(child, output);
            }
        }

        private static void CollectOverlayContainerDraws(Container container, List<FairyDrawEntry> output)
        {
            if (!container.visible || container.isDisposed)
                return;
            CollectOverlayRecursive(container, output);
        }

        private static void CollectOverlayRecursive(DisplayObject obj, List<FairyDrawEntry> output)
        {
            if (!obj.visible || obj.isDisposed)
                return;

            if (obj.paintingMode && obj.paintingGraphics != null)
            {
                AppendGraphics(obj.paintingGraphics, output);
                return;
            }

            if (obj.graphics != null)
                AppendGraphics(obj.graphics, output);

            if (obj is Container container)
            {
                int count = container.numChildren;
                for (int i = 0; i < count; i++)
                {
                    DisplayObject child = container.GetChildAt(i);
                    if (child is Container sub && sub.renderMode != RenderMode.ScreenSpaceOverlay)
                        continue;
                    CollectOverlayRecursive(child, output);
                }
            }
        }

        private static void AppendGraphics(NGraphics g, List<FairyDrawEntry> output)
        {
            if (g.enabled && g.mesh != null && !g.mesh.IsDisposed && g.mesh.VertexCount > 0 && g.meshRenderer.SharedMaterial != null)
            {
                output.Add(new FairyDrawEntry(
                    g.mesh,
                    g.meshRenderer.SharedMaterial,
                    g.gameObject.Transform.LocalToWorldMatrix,
                    g.meshRenderer.SortingOrder,
                    g.meshRenderer.PropertyBlockState));
            }

            if (g._stencilEraser != null && g._stencilEraser.enabled
                && g._stencilEraser.meshRenderer.Mesh != null
                && g._stencilEraser.meshRenderer.SharedMaterial != null
                && g._stencilEraser.meshRenderer.Mesh.VertexCount > 0)
            {
                output.Add(new FairyDrawEntry(
                    g._stencilEraser.meshRenderer.Mesh,
                    g._stencilEraser.meshRenderer.SharedMaterial,
                    g._stencilEraser.gameObject.Transform.LocalToWorldMatrix,
                    g._stencilEraser.meshRenderer.SortingOrder,
                    null));
            }

            if (g.subInstances != null)
            {
                for (int i = 0; i < g.subInstances.Count; i++)
                    AppendGraphics(g.subInstances[i], output);
            }
        }

        private static bool RequiresStencilClear(List<FairyDrawEntry> draws)
        {
            for (int i = 0; i < draws.Count; i++)
            {
                Material mat = draws[i].Material;
                if (mat == null || mat.IsDisposed)
                    continue;
                if (mat.HasProperty("_StencilComp") && mat._properties.GetFloat("_StencilComp", 8f) != 8f)
                    return true;
                if (mat.HasProperty("_StencilOp") && mat._properties.GetFloat("_StencilOp", 0f) != 0f)
                    return true;
            }
            return false;
        }
    }
}
