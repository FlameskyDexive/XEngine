// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using XEngine.Runtime.Resources;

namespace FairyGUI
{
    public enum BlendMode
    {
        Normal,
        None,
        Add,
        Multiply,
        Screen,
        Erase,
        Mask,
        Below,
        Off,
        One_OneMinusSrcAlpha,
        Custom1,
        Custom2,
        Custom3
    }

    public class BlendModeUtils
    {
        public class BlendFactor
        {
            public NativeBlendMode srcFactor;
            public NativeBlendMode dstFactor;
            public bool pma;

            public BlendFactor(NativeBlendMode srcFactor, NativeBlendMode dstFactor, bool pma = false)
            {
                this.srcFactor = srcFactor;
                this.dstFactor = dstFactor;
                this.pma = pma;
            }
        }

        // Source is the fragment color, Destination is the framebuffer color.
        // Blended = Source * srcFactor + Destination * dstFactor
        public static BlendFactor[] Factors = new BlendFactor[]
        {
            // Normal
            new BlendFactor(NativeBlendMode.SrcAlpha, NativeBlendMode.OneMinusSrcAlpha),
            // None
            new BlendFactor(NativeBlendMode.One, NativeBlendMode.One),
            // Add
            new BlendFactor(NativeBlendMode.SrcAlpha, NativeBlendMode.One),
            // Multiply
            new BlendFactor(NativeBlendMode.DstColor, NativeBlendMode.OneMinusSrcAlpha, true),
            // Screen
            new BlendFactor(NativeBlendMode.One, NativeBlendMode.OneMinusSrcColor, true),
            // Erase
            new BlendFactor(NativeBlendMode.Zero, NativeBlendMode.OneMinusSrcAlpha),
            // Mask
            new BlendFactor(NativeBlendMode.Zero, NativeBlendMode.SrcAlpha),
            // Below
            new BlendFactor(NativeBlendMode.OneMinusDstAlpha, NativeBlendMode.DstAlpha),
            // Off
            new BlendFactor(NativeBlendMode.One, NativeBlendMode.Zero),
            // One_OneMinusSrcAlpha
            new BlendFactor(NativeBlendMode.One, NativeBlendMode.OneMinusSrcAlpha),
            // Custom1
            new BlendFactor(NativeBlendMode.SrcAlpha, NativeBlendMode.OneMinusSrcAlpha),
            // Custom2
            new BlendFactor(NativeBlendMode.SrcAlpha, NativeBlendMode.OneMinusSrcAlpha),
            // Custom3
            new BlendFactor(NativeBlendMode.SrcAlpha, NativeBlendMode.OneMinusSrcAlpha)
        };

        public static void Apply(Material mat, BlendMode blendMode)
        {
            BlendFactor bf = Factors[(int)blendMode];
            mat.SetFloat(ShaderConfig.ID_BlendSrcFactor, (float)bf.srcFactor);
            mat.SetFloat(ShaderConfig.ID_BlendDstFactor, (float)bf.dstFactor);
            mat.SetFloat(ShaderConfig.ID_ColorOption, bf.pma ? 1f : 0f);
        }

        public static void Override(BlendMode blendMode, NativeBlendMode srcFactor, NativeBlendMode dstFactor)
        {
            BlendFactor bf = Factors[(int)blendMode];
            bf.srcFactor = srcFactor;
            bf.dstFactor = dstFactor;
        }
    }
}
