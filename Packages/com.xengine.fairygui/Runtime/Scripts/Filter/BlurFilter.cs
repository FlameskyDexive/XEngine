// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace FairyGUI
{
    /// <summary>
    /// 4-tap multi-pass blur filter running on XEngine's <see cref="RenderTexture"/> and
    /// <c>FairyGUI/BlurFilter</c> shader via <see cref="CommandBuffer"/> blits.
    /// </summary>
    public class BlurFilter : IFilter
    {
        public float blurSize;

        private DisplayObject? _target;
        private Material? _blitMaterial;
        private Mesh? _quadMesh;

        public BlurFilter()
        {
            blurSize = 1f;
        }

        public DisplayObject? target
        {
            get => _target;
            set
            {
                _target = value;
                if (_target == null)
                    return;

                _target.EnterPaintingMode(1, null);
                _target.onPaint += OnRenderImage;

                Shader shader = ShaderConfig.GetShader(ShaderConfig.blurFilterShader);
                _blitMaterial = new Material(shader);
            }
        }

        public void Dispose()
        {
            if (_target != null)
            {
                if (!_target.isDisposed)
                    _target.LeavePaintingMode(1);
                _target.onPaint -= OnRenderImage;
                _target = null;
            }

            if (_blitMaterial != null && !_blitMaterial.IsDisposed)
                _blitMaterial.Dispose();
            _blitMaterial = null;

            if (_quadMesh != null && !_quadMesh.IsDisposed)
                _quadMesh.Dispose();
            _quadMesh = null;
        }

        public void Update()
        {
        }

        /// <summary>
        /// Blurs <paramref name="sourceTexture"/> in-place using a downsampled 4-tap cone ping-pong pass.
        /// Can also be invoked directly by tests or offscreen pipelines.
        /// </summary>
        public void ApplyBlurToRenderTexture(RenderTexture sourceTexture, CommandBuffer cmd)
        {
            if (blurSize < 0.01f || sourceTexture == null || Graphics.Device == null)
                return;

            _blitMaterial ??= new Material(ShaderConfig.GetShader(ShaderConfig.blurFilterShader));
            EnsureFullscreenQuad();

            int rtW = Math.Max(1, sourceTexture.Width / 4);
            int rtH = Math.Max(1, sourceTexture.Height / 4);

            RenderTexture bufferA = RenderTexture.GetTemporaryRT(rtW, rtH, false, [TextureImageFormat.Color4b]);
            RenderTexture bufferB = RenderTexture.GetTemporaryRT(rtW, rtH, false, [TextureImageFormat.Color4b]);

            try
            {
                // Downsample 4-tap pass
                BlitPass(cmd, sourceTexture.MainTexture, sourceTexture.Width, sourceTexture.Height, bufferA, 1f);

                // Two cone blur iterations
                RenderTexture curSrc = bufferA;
                RenderTexture curDst = bufferB;
                for (int i = 0; i < 2; i++)
                {
                    float off = blurSize * i + 0.5f;
                    BlitPass(cmd, curSrc.MainTexture, rtW, rtH, curDst, off);
                    (curSrc, curDst) = (curDst, curSrc);
                }

                // Upsample back to sourceTexture
                BlitPass(cmd, curSrc.MainTexture, rtW, rtH, sourceTexture, 0.5f);
            }
            finally
            {
                RenderTexture.ReleaseTemporaryRT(bufferA);
                RenderTexture.ReleaseTemporaryRT(bufferB);
            }
        }

        private void OnRenderImage()
        {
            if (blurSize < 0.01f || _target?.paintingGraphics?.texture == null || Graphics.Device == null)
                return;

            RenderTexture? sourceTexture = _target.paintingGraphics.texture.renderTexture;
            if (sourceTexture == null)
                return;

            using CommandBuffer cmd = Graphics.GetCommandBuffer("FairyGUI.BlurFilter");
            ApplyBlurToRenderTexture(sourceTexture, cmd);
            Graphics.Submit(cmd);
        }

        private void BlitPass(CommandBuffer cmd, Texture2D srcTex, int srcW, int srcH, RenderTexture dest, float offset)
        {
            if (_blitMaterial == null || _quadMesh == null)
                return;

            _blitMaterial.SetTexture("_MainTex", srcTex);
            _blitMaterial.SetVector("_MainTex_TexelSize", new Float4(1f / Math.Max(1, srcW), 1f / Math.Max(1, srcH), srcW, srcH));
            _blitMaterial.SetVector("_BlurOffsets", new Float4(offset, offset, 0f, 0f));

            cmd.SetRenderTarget(dest.frameBuffer);
            cmd.SetViewport(0, 0, (uint)dest.Width, (uint)dest.Height);
            cmd.DrawMesh(_quadMesh, _blitMaterial, model: Float4x4.Identity);
        }

        private void EnsureFullscreenQuad()
        {
            if (_quadMesh != null && !_quadMesh.IsDisposed)
                return;

            _quadMesh = new Mesh { Name = "FairyGUI_BlurQuad" };
            Float3[] verts =
            [
                new(-1f, -1f, 0f),
                new(-1f,  1f, 0f),
                new( 1f,  1f, 0f),
                new( 1f, -1f, 0f),
            ];
            Float2[] uvs =
            [
                new(0f, 0f),
                new(0f, 1f),
                new(1f, 1f),
                new(1f, 0f),
            ];
            XEngine.Vector.Color32[] cols =
            [
                new(255, 255, 255, 255),
                new(255, 255, 255, 255),
                new(255, 255, 255, 255),
                new(255, 255, 255, 255),
            ];
            uint[] indices = [0, 1, 2, 2, 3, 0];
            _quadMesh.AssignStreams(verts, uvs, cols, indices);
            _quadMesh.RecalculateBounds();
            _quadMesh.Upload();
        }
    }
}
