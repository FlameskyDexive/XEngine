// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace FairyGUI
{
    public static class ShaderConfig
    {
        public delegate Shader? GetFunction(string name);

        public static GetFunction Get = DefaultGetShader;

        public static string imageShader = "FairyGUI/Image";
        public static string textShader = "FairyGUI/Text";
        public static string bmFontShader = "FairyGUI/BMFont";
        public static string TMPFontShader = "FairyGUI/TMP";
        public static string blurFilterShader = "FairyGUI/BlurFilter";

        public const string ID_MainTex = "_MainTex";
        public const string ID_ClipBox = "_ClipBox";
        public const string ID_ClipSoftness = "_ClipSoftness";
        public const string ID_AlphaTex = "_AlphaTex";
        public const string ID_StencilComp = "_StencilComp";
        public const string ID_Stencil = "_Stencil";
        public const string ID_StencilOp = "_StencilOp";
        public const string ID_StencilReadMask = "_StencilReadMask";
        public const string ID_StencilWriteMask = "_StencilWriteMask";
        public const string ID_ColorMask = "_ColorMask";
        public const string ID_ColorMatrix = "_ColorMatrix";
        public const string ID_ColorOffset = "_ColorOffset";
        public const string ID_BlendSrcFactor = "_BlendSrcFactor";
        public const string ID_BlendDstFactor = "_BlendDstFactor";
        public const string ID_ColorOption = "_ColorOption";
        public const string ID_Stencil2 = "_StencilRef";

        internal static Shader? DefaultGetShader(string name)
        {
            string? builtInPath = name switch
            {
                "FairyGUI/Image" => "$Default:Shader/FairyImage",
                "FairyGUI/Text" => "$Default:Shader/FairyText",
                "FairyGUI/BMFont" => "$Default:Shader/FairyBMFont",
                "FairyGUI/BlurFilter" => "$Default:Shader/FairyBlurFilter",
                _ => null,
            };

            if (builtInPath != null && BuiltInAssets.Get(BuiltInAssets.DeterministicGuid(builtInPath)) is Shader registered)
                return registered;

            return Shader.LoadDefault(DefaultShader.Unlit);
        }

        public static Shader GetShader(string name)
        {
            Shader? shader = Get?.Invoke(name);
            if (shader == null)
            {
                Debug.LogWarning("FairyGUI: shader not found: " + name);
                shader = Shader.LoadDefault(DefaultShader.Unlit);
            }

            return shader;
        }
    }
}
