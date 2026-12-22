// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;

namespace FairyGUI
{
    [Flags]
    public enum MaterialFlags
    {
        Clipped = 1,
        SoftClipped = 2,
        StencilTest = 4,
        AlphaMask = 8,
        Grayed = 16,
        ColorFilter = 32
    }

    /// <summary>
    /// Every texture-shader combination owns a MaterialManager that pools material
    /// variants per keyword flag set, blend mode, and clip/mask group per frame.
    /// </summary>
    public class MaterialManager
    {
        public event Action<Material>? onCreateNewMaterial;

        public bool firstMaterialInFrame;

        private readonly NTexture _texture;
        private readonly Shader _shader;
        private List<string>? _addKeywords;
        private readonly Dictionary<int, List<MaterialRef>> _materials;
        private bool _combineTexture;

        private sealed class MaterialRef
        {
            public Material material = null!;
            public int frame;
            public BlendMode blendMode;
            public uint group;
        }

        private const int InternalKeywordsCount = 6;
        private static readonly string?[] InternalKeywords = ["CLIPPED", "SOFT_CLIPPED", null, "ALPHA_MASK", "GRAYED", "COLOR_FILTER"];

        internal MaterialManager(NTexture texture, Shader shader)
        {
            _texture = texture;
            _shader = shader;
            _materials = new Dictionary<int, List<MaterialRef>>();
            _combineTexture = texture.alphaTexture != null;
        }

        public int GetFlagsByKeywords(IList<string?> keywords)
        {
            _addKeywords ??= new List<string>();

            int flags = 0;
            for (int i = 0; i < keywords.Count; i++)
            {
                string? s = keywords[i];
                if (string.IsNullOrEmpty(s))
                    continue;
                int j = _addKeywords.IndexOf(s);
                if (j == -1)
                {
                    j = _addKeywords.Count;
                    _addKeywords.Add(s);
                }
                flags += 1 << (j + InternalKeywordsCount);
            }

            return flags;
        }

        public Material GetMaterial(int flags, BlendMode blendMode, uint group)
        {
            if (blendMode != BlendMode.Normal && BlendModeUtils.Factors[(int)blendMode].pma)
                flags |= (int)MaterialFlags.ColorFilter;

            if (!_materials.TryGetValue(flags, out List<MaterialRef>? items))
            {
                items = new List<MaterialRef>();
                _materials[flags] = items;
            }

            int frameId = FairyTime.frameCount;
            int cnt = items.Count;
            MaterialRef? result = null;
            for (int i = 0; i < cnt; i++)
            {
                MaterialRef item = items[i];

                if (item.group == group && item.blendMode == blendMode)
                {
                    if (item.frame != frameId)
                    {
                        firstMaterialInFrame = true;
                        item.frame = frameId;
                    }
                    else
                    {
                        firstMaterialInFrame = false;
                    }

                    if (_combineTexture && _texture.alphaTexture != null)
                        item.material.SetTexture(ShaderConfig.ID_AlphaTex, _texture.alphaTexture);

                    return item.material;
                }
                else if (result == null && (item.frame > frameId || item.frame < frameId - 1))
                {
                    result = item;
                }
            }

            if (result == null)
            {
                result = new MaterialRef { material = CreateMaterial(flags) };
                items.Add(result);
            }
            else if (_combineTexture && _texture.alphaTexture != null)
            {
                result.material.SetTexture(ShaderConfig.ID_AlphaTex, _texture.alphaTexture);
            }

            if (result.blendMode != blendMode)
            {
                BlendModeUtils.Apply(result.material, blendMode);
                result.blendMode = blendMode;
            }

            result.group = group;
            result.frame = frameId;
            firstMaterialInFrame = true;
            return result.material;
        }

        private Material CreateMaterial(int flags)
        {
            Material mat = new Material(_shader);

            if (_texture.nativeTexture != null)
                mat.SetTexture(ShaderConfig.ID_MainTex, _texture.nativeTexture);
            if (_texture.alphaTexture != null)
            {
                mat.EnableKeyword("COMBINED");
                mat.SetTexture(ShaderConfig.ID_AlphaTex, _texture.alphaTexture);
            }

            for (int i = 0; i < InternalKeywordsCount; i++)
            {
                if ((flags & (1 << i)) != 0)
                {
                    string? s = InternalKeywords[i];
                    if (s != null)
                        mat.EnableKeyword(s);
                }
            }
            if (_addKeywords != null)
            {
                int keywordCnt = _addKeywords.Count;
                for (int i = 0; i < keywordCnt; i++)
                {
                    if ((flags & (1 << (i + InternalKeywordsCount))) != 0)
                        mat.EnableKeyword(_addKeywords[i]);
                }
            }

            onCreateNewMaterial?.Invoke(mat);
            return mat;
        }

        public void DestroyMaterials()
        {
            foreach (KeyValuePair<int, List<MaterialRef>> kv in _materials)
            {
                List<MaterialRef> items = kv.Value;
                for (int j = 0; j < items.Count; j++)
                    FairyTransformHelpers.DestroyEngineObject(items[j].material);
                items.Clear();
            }
        }

        public void RefreshMaterials()
        {
            _combineTexture = _texture.alphaTexture != null;
            foreach (KeyValuePair<int, List<MaterialRef>> kv in _materials)
            {
                List<MaterialRef> items = kv.Value;
                for (int j = 0; j < items.Count; j++)
                {
                    Material mat = items[j].material;
                    if (_texture.nativeTexture != null)
                        mat.SetTexture(ShaderConfig.ID_MainTex, _texture.nativeTexture);
                    if (_combineTexture && _texture.alphaTexture != null)
                    {
                        mat.EnableKeyword("COMBINED");
                        mat.SetTexture(ShaderConfig.ID_AlphaTex, _texture.alphaTexture);
                    }
                }
            }
        }
    }
}
