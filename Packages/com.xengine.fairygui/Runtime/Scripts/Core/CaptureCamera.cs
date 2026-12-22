// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace FairyGUI
{
    /// <summary>
    /// Offscreen capture utility and optional component for PaintingMode, <see cref="BlurFilter"/>,
    /// and <see cref="UIPainter"/>. Renders a FairyGUI <see cref="DisplayObject"/> subtree directly
    /// into a <see cref="RenderTexture"/> via XEngine's <see cref="CommandBuffer"/>.
    /// </summary>
    public class CaptureCamera : MonoBehaviour
    {
        [NonSerialized]
        public Transform? cachedTransform;

        [NonSerialized]
        public Camera? cachedCamera;

        [NonSerialized]
        private static CaptureCamera? _main;

        [NonSerialized]
        private static int _layer = -1;

        [NonSerialized]
        private static int _hiddenLayer = -1;

        private static readonly List<FairyDrawEntry> s_captureDraws = new(32);

        public const string Name = "Capture Camera";
        public const string LayerName = "VUI";
        public const string HiddenLayerName = "Hidden VUI";

        [OnAssemblyUnload]
        internal static void ResetForTests()
        {
            _main = null;
            _layer = -1;
            _hiddenLayer = -1;
            s_captureDraws.Clear();
        }

        public override void OnEnable()
        {
            cachedCamera = GameObject.GetComponent<Camera>();
            cachedTransform = Transform;
            if (string.Equals(GameObject.Name, Name, StringComparison.Ordinal))
                _main = this;
        }

        public override void OnDispose()
        {
            if (ReferenceEquals(_main, this))
                _main = null;
            base.OnDispose();
        }

        public static void CheckMain()
        {
            if (_main != null && !_main.IsDisposed)
                return;

            Scene? scene = Scene.Current;
            if (scene == null)
                return;

            foreach (GameObject existing in scene.AllObjects)
            {
                if (string.Equals(existing.Name, Name, StringComparison.Ordinal))
                {
                    _main = existing.GetComponent<CaptureCamera>() ?? existing.AddComponent<CaptureCamera>();
                    return;
                }
            }

            GameObject cameraObject = new(Name);
            scene.Add(cameraObject);
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.Depth = 0;
            LayerMask mask = LayerMask.Nothing;
            mask.SetLayer(layer);
            camera.CullingMask = mask;
            camera.ClearFlags = CameraClearFlags.SolidColor;
            camera.ClearColor = new XEngine.Vector.Color(0f, 0f, 0f, 0f);
            camera.ProjectionMode = Camera.ProjectionType.Orthographic;
            camera.OrthographicSize = 5f;
            camera.NearClipPlane = -30f;
            camera.FarClipPlane = 30f;
            camera.Enabled = false;
            camera.HDR = false;

            _main = cameraObject.AddComponent<CaptureCamera>();
        }

        public static int layer
        {
            get
            {
                if (_layer == -1)
                {
                    _layer = TagLayerManager.GetLayerIndex(LayerName);
                    if (_layer < 0)
                        _layer = 30;
                }
                return _layer;
            }
        }

        public static int hiddenLayer
        {
            get
            {
                if (_hiddenLayer == -1)
                {
                    _hiddenLayer = TagLayerManager.GetLayerIndex(HiddenLayerName);
                    if (_hiddenLayer < 0)
                        _hiddenLayer = 31;
                }
                return _hiddenLayer;
            }
        }

        public static RenderTexture CreateRenderTexture(int width, int height, bool stencilSupport)
        {
            int w = Math.Max(1, width);
            int h = Math.Max(1, height);
            // FairyGUI shaders declare dynamic Stencil state; D3D12 requires a depth/stencil attachment
            // whenever a pipeline binds stencil state, so always allocate Depth24Stencil8.
            return new RenderTexture(
                w,
                h,
                true,
                [TextureImageFormat.Color4b],
                1,
                TextureImageFormat.Depth24Stencil8);
        }

        /// <summary>
        /// Renders <paramref name="target"/> into <paramref name="texture"/> with a top-left
        /// orthographic projection covering <paramref name="contentHeight"/> (and proportional width)
        /// shifted by <paramref name="offset"/>.
        /// </summary>
        public static void Capture(DisplayObject target, RenderTexture? texture, float contentHeight, Vector2 offset)
        {
            if (target == null || texture == null || texture.IsDisposed || Graphics.Device == null)
                return;

            if (contentHeight <= 0f)
                contentHeight = texture.Height;
            float aspect = texture.Height > 0 ? (float)texture.Width / texture.Height : 1f;
            float contentWidth = contentHeight * aspect;
            if (contentWidth <= 0f)
                contentWidth = texture.Width;

            s_captureDraws.Clear();
            CollectSubtreeIgnoringRootPainting(target, s_captureDraws);
            if (s_captureDraws.Count == 0)
                return;

            s_captureDraws.Sort(static (a, b) => a.SortingOrder.CompareTo(b.SortingOrder));

            // Map target local space so sampling the captured RenderTexture with standard V=1-top UVs is upright.
            Float4x4 invRoot = target.cachedTransform.LocalToWorldMatrix.Invert();
            float left = -offset.x;
            float right = contentWidth - offset.x;
            float bottom = -contentHeight + offset.y;
            float top = offset.y;
            bool flipForSampling = (Graphics.BackendDevice?.Backend ?? XEngine.Runtime.RHI.GraphicsBackend.Null)
                != XEngine.Runtime.RHI.GraphicsBackend.OpenGL;
            Float4x4 ortho = flipForSampling
                ? CreateTopLeftOrtho(left, right, top, bottom)
                : CreateTopLeftOrtho(left, right, bottom, top);

            Float4x4 viewProj = ortho * invRoot;
            GlobalUniforms.SetMatrixV(invRoot);
            GlobalUniforms.SetMatrixIV(target.cachedTransform.LocalToWorldMatrix);
            GlobalUniforms.SetMatrixP(ortho);
            GlobalUniforms.SetMatrixVP(viewProj);
            GlobalUniforms.SetMatrixIP(ortho.Invert());
            GlobalUniforms.SetMatrixIVP(viewProj.Invert());
            GlobalUniforms.Upload();

            CommandBuffer cmd = Graphics.GetCommandBuffer("FairyGUI_Capture");
            cmd.SetRenderTarget(texture.frameBuffer);
            cmd.SetViewport(0, 0, (uint)texture.Width, (uint)texture.Height);
            ClearFlags clearFlags = ClearFlags.Color;
            if (texture.InternalDepth != null)
                clearFlags |= ClearFlags.Depth | ClearFlags.Stencil;
            cmd.ClearRenderTarget(clearFlags, new XEngine.Vector.Color(0f, 0f, 0f, 0f), 1f, 0);

            for (int i = 0; i < s_captureDraws.Count; i++)
            {
                FairyDrawEntry draw = s_captureDraws[i];
                if (draw.Mesh == null || draw.Mesh.IsDisposed || draw.Mesh.VertexCount == 0
                    || draw.Material == null || draw.Material.IsDisposed)
                {
                    continue;
                }

                cmd.DrawMesh(draw.Mesh, draw.Material, 0, draw.LocalToWorld, instanceProperties: draw.PropertyBlock);
            }

            Graphics.Submit(cmd);
        }

        private static Float4x4 CreateTopLeftOrtho(float left, float right, float bottom, float top)
        {
            float invW = right != left ? 1f / (right - left) : 1f;
            float invH = top != bottom ? 1f / (top - bottom) : 1f;
            return new Float4x4(
                2f * invW, 0f, 0f, -(right + left) * invW,
                0f, 2f * invH, 0f, -(top + bottom) * invH,
                0f, 0f, 1f, 0f,
                0f, 0f, 0f, 1f);
        }

        private static void CollectSubtreeIgnoringRootPainting(DisplayObject root, List<FairyDrawEntry> output)
        {
            if (root.isDisposed || !root.visible)
                return;

            if (root.graphics != null)
                AppendGraphics(root.graphics, output);

            if (root is Container container)
            {
                int count = container.numChildren;
                for (int i = 0; i < count; i++)
                {
                    DisplayObject child = container.GetChildAt(i);
                    CollectRecursive(child, output);
                }
            }
        }

        private static void CollectRecursive(DisplayObject obj, List<FairyDrawEntry> output)
        {
            if (obj.isDisposed || !obj.visible)
                return;

            if (obj.paintingMode && obj.paintingGraphics != null)
            {
                AppendGraphics(obj.paintingGraphics, output);
                return;
            }

            if (obj.graphics != null)
                AppendGraphics(obj.graphics, output);

            if (obj is Container c)
            {
                int count = c.numChildren;
                for (int i = 0; i < count; i++)
                    CollectRecursive(c.GetChildAt(i), output);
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
    }
}
