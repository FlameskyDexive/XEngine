// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

using FairyGUI.Utils;
using XEngine.Runtime.Resources;

namespace FairyGUI
{
    /// <summary>
    /// Traverses the FairyGUI display tree each frame, tracking clipping rects, stencil mask
    /// reference values, rendering order, alpha, and grayed state.
    /// </summary>
    public class UpdateContext
    {
        public struct ClipInfo
        {
            public Rect rect;
            public Vector4 clipBox;
            public bool soft;
            public Vector4 softness; // left-top-right-bottom
            public uint clipId;
            public int rectMaskDepth;
            public int referenceValue;
            public bool reversed;
        }

        private readonly Stack<ClipInfo> _clipStack;

        public bool clipped;
        public ClipInfo clipInfo;

        public int renderingOrder;
        public int batchingDepth;
        public int rectMaskDepth;
        public int stencilReferenceValue;
        public int stencilCompareValue;

        public float alpha;
        public bool grayed;
        public bool isOverlay;

        public static UpdateContext? current;
        public static bool working;

        public static event Action? OnBegin;
        public static event Action? OnEnd;

        private static Action? _tmpBegin;

        public UpdateContext()
        {
            _clipStack = new Stack<ClipInfo>();
        }

        public void Begin()
        {
            current = this;

            renderingOrder = 0;
            batchingDepth = 0;
            rectMaskDepth = 0;
            stencilReferenceValue = 0;
            stencilCompareValue = 0;
            alpha = 1f;
            grayed = false;
            isOverlay = true;

            clipped = false;
            clipInfo = default;
            _clipStack.Clear();

            Stats.ObjectCount = 0;
            Stats.GraphicsCount = 0;

            _tmpBegin = OnBegin;
            OnBegin = null;

            while (_tmpBegin != null)
            {
                _tmpBegin.Invoke();
                _tmpBegin = OnBegin;
                OnBegin = null;
            }

            working = true;
        }

        public void End()
        {
            working = false;

            if (OnEnd != null)
            {
                Action end = OnEnd;
                OnEnd = null;
                end.Invoke();
            }
        }

        public void EnterClipping(uint clipId, Rect clipRect, Vector4? softness)
        {
            _clipStack.Push(clipInfo);

            if (rectMaskDepth > 0)
                clipRect = ToolSet.Intersection(ref clipInfo.rect, ref clipRect);

            clipped = true;
            clipInfo.rectMaskDepth = ++rectMaskDepth;
            clipInfo.rect = clipRect;

            clipRect.x = clipRect.x + clipRect.width * 0.5f;
            clipRect.y = clipRect.y + clipRect.height * 0.5f;
            clipRect.width *= 0.5f;
            clipRect.height *= 0.5f;
            if (clipRect.width == 0f || clipRect.height == 0f)
                clipInfo.clipBox = new Vector4(-2f, -2f, 0f, 0f);
            else
                clipInfo.clipBox = new Vector4(-clipRect.x / clipRect.width, -clipRect.y / clipRect.height,
                    1.0f / clipRect.width, 1.0f / clipRect.height);

            clipInfo.clipId = clipId;
            clipInfo.soft = softness != null;
            if (clipInfo.soft)
            {
                clipInfo.softness = softness!.Value;
                float vx = clipInfo.rect.width * FairyScreen.height * 0.25f;
                float vy = clipInfo.rect.height * FairyScreen.height * 0.25f;

                clipInfo.softness.x = clipInfo.softness.x > 0f ? vx / clipInfo.softness.x : 10000f;
                clipInfo.softness.y = clipInfo.softness.y > 0f ? vy / clipInfo.softness.y : 10000f;
                clipInfo.softness.z = clipInfo.softness.z > 0f ? vx / clipInfo.softness.z : 10000f;
                clipInfo.softness.w = clipInfo.softness.w > 0f ? vy / clipInfo.softness.w : 10000f;
            }
        }

        public void EnterClipping(uint clipId, bool reversedMask)
        {
            _clipStack.Push(clipInfo);

            if (stencilReferenceValue == 0)
                stencilReferenceValue = 1;
            else
                stencilReferenceValue <<= 1;

            if (reversedMask)
            {
                if (clipInfo.reversed)
                    stencilCompareValue = (stencilReferenceValue >> 1) - 1;
                else
                    stencilCompareValue = stencilReferenceValue - 1;
            }
            else
            {
                stencilCompareValue = (stencilReferenceValue << 1) - 1;
            }

            clipInfo.clipId = clipId;
            clipInfo.referenceValue = stencilReferenceValue;
            clipInfo.reversed = reversedMask;
            clipped = true;
        }

        public void LeaveClipping()
        {
            clipInfo = _clipStack.Pop();
            stencilReferenceValue = clipInfo.referenceValue;
            rectMaskDepth = clipInfo.rectMaskDepth;
            clipped = stencilReferenceValue != 0 || rectMaskDepth != 0;
        }

        public void EnterPaintingMode()
        {
            _clipStack.Push(clipInfo);

            clipInfo.rectMaskDepth = 0;
            clipInfo.referenceValue = 0;
            clipInfo.reversed = false;
            rectMaskDepth = 0;
            stencilReferenceValue = 0;
            clipped = false;
        }

        public void LeavePaintingMode()
        {
            clipInfo = _clipStack.Pop();
            stencilReferenceValue = clipInfo.referenceValue;
            rectMaskDepth = clipInfo.rectMaskDepth;
            clipped = stencilReferenceValue != 0 || rectMaskDepth != 0;
        }

        public void ApplyClippingProperties(Material mat, bool isStdMaterial)
        {
            if (rectMaskDepth > 0)
            {
                mat.SetVector(ShaderConfig.ID_ClipBox, clipInfo.clipBox);
                if (clipInfo.soft)
                    mat.SetVector(ShaderConfig.ID_ClipSoftness, clipInfo.softness);
            }

            // Note: XEngine's ShaderPass.ResolveState reads bound render-state properties via
            // PropertyState.GetFloat, so we write all stencil/colormask properties with SetFloat.
            if (stencilReferenceValue > 0)
            {
                mat.SetFloat(ShaderConfig.ID_StencilComp, (float)CompareFunction.Equal);
                mat.SetFloat(ShaderConfig.ID_Stencil, stencilCompareValue);
                mat.SetFloat(ShaderConfig.ID_Stencil2, stencilCompareValue);
                mat.SetFloat(ShaderConfig.ID_StencilOp, (float)StencilOp.Keep);
                mat.SetFloat(ShaderConfig.ID_StencilReadMask, stencilReferenceValue | (stencilReferenceValue - 1));
                mat.SetFloat(ShaderConfig.ID_ColorMask, 15f);
            }
            else
            {
                mat.SetFloat(ShaderConfig.ID_StencilComp, (float)CompareFunction.Always);
                mat.SetFloat(ShaderConfig.ID_Stencil, 0f);
                mat.SetFloat(ShaderConfig.ID_Stencil2, 0f);
                mat.SetFloat(ShaderConfig.ID_StencilOp, (float)StencilOp.Keep);
                mat.SetFloat(ShaderConfig.ID_StencilReadMask, 255f);
                mat.SetFloat(ShaderConfig.ID_ColorMask, 15f);
            }

            if (!isStdMaterial)
            {
                if (rectMaskDepth > 0)
                {
                    if (clipInfo.soft)
                        mat.EnableKeyword("SOFT_CLIPPED");
                    else
                        mat.EnableKeyword("CLIPPED");
                }
                else
                {
                    mat.DisableKeyword("CLIPPED");
                    mat.DisableKeyword("SOFT_CLIPPED");
                }
            }
        }

        public void ApplyAlphaMaskProperties(Material mat, bool erasing)
        {
            if (!erasing)
            {
                if (stencilReferenceValue == 1)
                {
                    mat.SetFloat(ShaderConfig.ID_StencilComp, (float)CompareFunction.Always);
                    mat.SetFloat(ShaderConfig.ID_Stencil, 1f);
                    mat.SetFloat(ShaderConfig.ID_StencilOp, (float)StencilOp.Replace);
                    mat.SetFloat(ShaderConfig.ID_StencilReadMask, 255f);
                    mat.SetFloat(ShaderConfig.ID_ColorMask, 0f);
                }
                else
                {
                    bool parentReversed = stencilReferenceValue != 0 && _clipStack.Count > 0 && _clipStack.Peek().reversed;
                    mat.SetFloat(ShaderConfig.ID_StencilComp,
                        (float)(parentReversed ? CompareFunction.NotEqual : CompareFunction.Equal));
                    mat.SetFloat(ShaderConfig.ID_Stencil, stencilReferenceValue | (stencilReferenceValue - 1));
                    mat.SetFloat(ShaderConfig.ID_StencilOp, (float)StencilOp.Replace);
                    mat.SetFloat(ShaderConfig.ID_StencilReadMask, stencilReferenceValue - 1);
                    mat.SetFloat(ShaderConfig.ID_ColorMask, 0f);
                }
            }
            else
            {
                bool parentReversed = stencilReferenceValue != 0 && _clipStack.Count > 0 && _clipStack.Peek().reversed;
                if (parentReversed)
                {
                    int refValue = stencilReferenceValue | (stencilReferenceValue - 1);
                    mat.SetFloat(ShaderConfig.ID_StencilComp, (float)CompareFunction.Equal);
                    mat.SetFloat(ShaderConfig.ID_Stencil, refValue);
                    mat.SetFloat(ShaderConfig.ID_StencilOp, (float)StencilOp.Zero);
                    mat.SetFloat(ShaderConfig.ID_StencilReadMask, refValue);
                    mat.SetFloat(ShaderConfig.ID_ColorMask, 0f);
                }
                else
                {
                    int refValue = stencilReferenceValue - 1;
                    mat.SetFloat(ShaderConfig.ID_StencilComp, (float)CompareFunction.Equal);
                    mat.SetFloat(ShaderConfig.ID_Stencil, refValue);
                    mat.SetFloat(ShaderConfig.ID_StencilOp, (float)StencilOp.Replace);
                    mat.SetFloat(ShaderConfig.ID_StencilReadMask, refValue);
                    mat.SetFloat(ShaderConfig.ID_ColorMask, 0f);
                }
            }
        }

        internal static void ResetStatics()
        {
            OnBegin = null;
            OnEnd = null;
            current = null;
            working = false;
        }
    }
}
