using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Runtime.Resources;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Opt-in shader uniform convention: a float named TextureName_SrgbDecode is one
/// when that bound texture still needs shader-side RGB decoding, otherwise zero.
/// Alpha is never decoded. Names are compiled once, never composed per draw.
/// </summary>
internal static class TextureSamplingMetadata
{
    internal const string Suffix = "_SrgbDecode";
    private static readonly ConditionalWeakTable<CompiledShaderBytecode, string[]> s_companions = new();

    internal static string[] GetCompanionTextureNames(CompiledShaderBytecode? bytecode) => bytecode == null
        ? Array.Empty<string>()
        : s_companions.GetValue(bytecode, static code =>
        {
            var buffers = code.BindingLayout?.Buffers;
            if (buffers == null)
                return Array.Empty<string>();
            List<string>? names = null;
            for (int i = 0; i < buffers.Length; i++)
            {
                var fields = buffers[i].UniformFields;
                for (int j = 0; j < fields.Length; j++)
                {
                    if (!IsCompanion(fields[j]))
                        continue;
                    if (TryGetTextureName(fields[j].Name, out string texName))
                    {
                        names ??= new List<string>(2);
                        if (!names.Contains(texName))
                            names.Add(texName);
                        // Modern backends alias an absent _Lightmap to _MainTex (RefreshModernAliases),
                        // so a shader declaring _Lightmap_SrgbDecode also depends on _MainTex overrides.
                        if (string.Equals(texName, "_Lightmap", StringComparison.Ordinal) && !names.Contains("_MainTex"))
                            names.Add("_MainTex");
                    }
                }
            }
            return names != null ? names.ToArray() : Array.Empty<string>();
        });

    internal static bool HasUniforms(CompiledShaderBytecode? bytecode)
        => GetCompanionTextureNames(bytecode).Length > 0;

    [HotPath]
    internal static bool IsCompanionTexture(CompiledShaderBytecode? bytecode, string textureName)
    {
        string[] companions = GetCompanionTextureNames(bytecode);
        for (int i = 0; i < companions.Length; i++)
        {
            if (string.Equals(companions[i], textureName, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    [HotPath]
    internal static bool HasCompanionTextureOverride(CompiledShaderBytecode? bytecode, PropertyState? instance)
    {
        if (instance == null || instance._textures.Count == 0)
            return false;
        string[] companions = GetCompanionTextureNames(bytecode);
        for (int i = 0; i < companions.Length; i++)
        {
            if (instance._textures.ContainsKey(companions[i]))
                return true;
        }
        return false;
    }

    internal static bool IsCompanion(ShaderUniformField field) =>
        field.ScalarType == ShaderScalarType.Float32 && field.Rows == 1 &&
        field.Columns == 1 && field.ElementCount <= 1 && field.Size == 4 &&
        field.Name.IndexOf('.') < 0 && field.Name.IndexOf('[') < 0 &&
        field.Name.Length > Suffix.Length && field.Name.EndsWith(Suffix, StringComparison.Ordinal);

    internal static bool TryGetTextureName(string uniform, out string textureName)
    {
        textureName = string.Empty;
        if (uniform.Length <= Suffix.Length || !uniform.EndsWith(Suffix, StringComparison.Ordinal))
            return false;
        textureName = uniform[..^Suffix.Length];
        return true;
    }

    internal static float GetDecode(Texture2D? texture)
        => GetDecode(texture, texture?.GetLiveHandle());

    internal static float GetDecode(Texture2D? texture, GraphicsTexture? handle)
        => QualitySettings.ColorSpace != ColorSpace.Gamma && handle != null &&
            texture is { Srgb: true } && !IsHardwareSrgb(handle.ImageFormat) ? 1f : 0f;

    internal static bool IsHardwareSrgb(TextureImageFormat format) => format is
        TextureImageFormat.Color4bSrgb or TextureImageFormat.Etc2Rgb8Srgb or
        TextureImageFormat.Etc2Rgba8Srgb or TextureImageFormat.Astc4x4Srgb;

    // Modern backends can skip explicit-null overrides or bind a device fallback.
    // Match the chosen RHI object before using metadata from a property snapshot.
    // Direct commands keep their own captured intent and bypass this resolver.
    [HotPath]
    internal static float ResolveBound(string textureName, GraphicsTexture? bound,
        PropertyState? properties, Shader? shader, PropertyState? instance = null)
    {
        if (bound == null)
            return 0f;
        if (TryMatch(instance, textureName, bound, out float decode) ||
            TryMatch(properties, textureName, bound, out decode))
            return decode;
        if (shader != null)
        {
            ShaderProperty[] declarations = shader.PropertyArray;
            for (int i = 0; i < declarations.Length; i++)
            {
                ShaderProperty declaration = declarations[i];
                Texture2D? texture = declaration.Texture2DValue;
                if (declaration.Name == textureName && declaration.PropertyType == ShaderPropertyType.Texture2D &&
                    ReferenceEquals(texture?.GetLiveHandle(), bound))
                    return GetDecode(texture, bound);
            }
        }
        if (PropertyState.s_globalTextures.TryGetValue(textureName, out Texture2D? global) &&
            ReferenceEquals(global.GetLiveHandle(), bound))
            return GetDecode(global, bound);
        return 0f;
    }

    [HotPath]
    private static bool TryMatch(PropertyState? state, string name, GraphicsTexture bound, out float decode)
    {
        decode = 0f;
        return state != null && ReferenceEquals(
            state.ResolveTextureHandle(state._textures, TextureType.Texture2D, name), bound) &&
            state.TryGetTextureSrgbDecode(name, out decode);
    }

    // TryGetBoundTexture on modern backends aliases an absent _Lightmap to
    // _MainTex before consulting globals/device white. Resolve at packing time
    // so later direct/global commands carry their captured intent through it.
    [HotPath]
    internal static void RefreshModernAliases(Dictionary<string, GraphicsTexture> textures,
        Dictionary<string, float> metadata, PropertyState? properties, Shader? shader,
        PropertyState? instance = null)
    {
        if (!metadata.ContainsKey("_Lightmap") ||
            (textures.TryGetValue("_Lightmap", out GraphicsTexture? lightmap) && lightmap.Handle != 0))
            return;
        float decode = 0f;
        if (textures.TryGetValue("_MainTex", out GraphicsTexture? main) && main.Handle != 0)
            decode = metadata.TryGetValue("_MainTex", out float captured) ? captured :
                ResolveBound("_MainTex", main, properties, shader, instance);
        else if (PropertyState.s_globalTextures.TryGetValue("_Lightmap", out Texture2D? global) &&
            global.GetLiveHandle() is { Handle: not 0 } handle)
            decode = GetDecode(global, handle);
        metadata["_Lightmap"] = decode;
    }

    [HotPath]
    internal static float Resolve(string textureName, PropertyState? properties, Shader? shader,
        PropertyState? instance = null, Dictionary<string, float>? direct = null)
    {
        if (direct != null && direct.TryGetValue(textureName, out float explicitDecode))
            return explicitDecode;
        if (instance != null && instance.TryGetTextureSrgbDecode(textureName, out float instanceDecode))
            return instanceDecode;
        if (properties != null && properties.TryGetTextureSrgbDecode(textureName, out float materialDecode))
            return materialDecode;
        if (shader != null)
        {
            ShaderProperty[] declarations = shader.PropertyArray;
            for (int i = 0; i < declarations.Length; i++)
                if (declarations[i].Name == textureName && declarations[i].PropertyType == ShaderPropertyType.Texture2D)
                    return GetDecode(declarations[i].Texture2DValue);
        }
        return PropertyState.s_globalTextures.TryGetValue(textureName, out Texture2D? global) ? GetDecode(global) : 0f;
    }
}
