// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Text;
using System.Text.RegularExpressions;

namespace XEngine.Runtime.Backends.WebGL2;

public enum WebGL2GlslHost
{
    DesktopCore,
    Browser,
}

public enum WebGL2GlslStage
{
    Vertex,
    Fragment,
}

/// <summary>
/// Rewrites Slang GLSL ES artifacts for the active WebGL2 host. Desktop Core 4.1 cannot
/// consume <c>#version 300 es</c> or precision qualifiers; WebGL2 cannot consume
/// <c>layout(binding=…)</c>.
/// </summary>
public static class WebGL2Glsl
{
    private static readonly Regex s_versionLine = new(
        @"^[ \t]*#[ \t]*version[ \t]+[^\r\n]*",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex s_precisionLine = new(
        @"^[ \t]*precision[ \t]+(?:highp|mediump|lowp)[ \t]+[A-Za-z_][A-Za-z0-9_]*[ \t]*;[ \t]*\r?\n?",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex s_precisionQualifier = new(
        @"\b(?:highp|mediump|lowp)[ \t]+",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_desktopExtensionLine = new(
        @"^[ \t]*#[ \t]*extension[ \t]+GL_(?:ARB|NV|AMD|KHR|GOOGLE|EXT_scalar_block_layout|EXT_shader_explicit_arithmetic_types|EXT_nonuniform_qualifier|EXT_samplerless_texture_functions|EXT_control_flow_attributes)[A-Za-z0-9_]*[ \t]*:[^\r\n]*\r?\n?",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex s_controlFlowAttr = new(
        @"\[\[[ \t]*(?:dont_unroll|unroll|flatten|branch|dont_flatten)[ \t]*\]\][ \t]*",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_fmaCall = new(
        @"\bfma[ \t]*\(",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_braceArrayInit = new(
        @"\b((?:const[ \t]+)?)([A-Za-z_][A-Za-z0-9_]*)[ \t]+([A-Za-z_][A-Za-z0-9_]*)[ \t]*\[[ \t]*(\d+)[ \t]*\][ \t]*=[ \t]*\{([^;{}]*)\}[ \t]*;",
        RegexOptions.CultureInvariant);

    // GLSL ES 3.00 forbids C-style brace-enclosed struct initializers emitted by Slang
    // (e.g. `StandardLightSample_0 _S64 = { ... };`); rewrite to constructor syntax.
    private static readonly Regex s_braceStructInit = new(
        @"(^[ \t]*)((?:const[ \t]+)?)([A-Za-z_][A-Za-z0-9_]*)[ \t]+([A-Za-z_][A-Za-z0-9_]*)[ \t]*=[ \t]*\{([^;{}]*)\}[ \t]*;",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex s_localVarDecl = new(
        @"\b(uint|float|vec2|uvec2|ivec2|int)[ \t]+([A-Za-z_][A-Za-z0-9_]*)[ \t]*(?:\[[^\]]*\])?[ \t]*;",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_textureSizeAssign = new(
        @"\(\(([A-Za-z_][A-Za-z0-9_]*)(?:\[\d+\])?\)[ \t]*=[ \t]*(textureSize[ \t]*\([ \t]*(?:\([A-Za-z0-9_]+\)|[A-Za-z0-9_]+)[ \t]*,[ \t]*[^)]+\)\.[xyzw])\)",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_vertOutLayout = new(
        @"layout[ \t]*\(([^)]*)\)(\s*(?:(?:flat|smooth|centroid|noperspective)\s+)*\bout\b)",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_fragInLayout = new(
        @"layout[ \t]*\(([^)]*)\)(\s*(?:(?:flat|smooth|centroid|noperspective)\s+)*\bin\b)",
        RegexOptions.CultureInvariant);

    // Slang names vertex outputs `entryPointParam_main_<name>` and fragment inputs `input_<name>`,
    // relying on layout(location = N) which GLSL ES 3.00 forbids on varyings. Rename both to `xvar_<name>`
    // so WebGL2 links inter-stage varyings by name.
    private static readonly Regex s_slangVertVarying = new(
        @"\bentryPointParam_main_([A-Za-z][A-Za-z0-9_]*)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_slangFragVarying = new(
        @"\binput_([A-Za-z][A-Za-z0-9_]*)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_glVertexIndex = new(@"\bgl_VertexIndex\b", RegexOptions.CultureInvariant);
    private static readonly Regex s_glBaseVertex = new(@"\bgl_BaseVertex\b", RegexOptions.CultureInvariant);
    private static readonly Regex s_glInstanceIndex = new(@"\bgl_InstanceIndex\b", RegexOptions.CultureInvariant);

    private static readonly Regex s_bufferLayoutLine = new(
        @"^[ \t]*layout[ \t]*\([^)]*(?:row_major|column_major)[^)]*\)[ \t]*buffer[ \t]*;[ \t]*\r?\n?",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex s_interpBeforeLayout = new(
        @"\b(flat|smooth|centroid|noperspective)[ \t]+(layout[ \t]*\([^)]*\))",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_separateSamplerDecl = new(
        @"^[ \t]*uniform[ \t]+sampler(?:Shadow)?[ \t]+([A-Za-z_][A-Za-z0-9_]*)[ \t]*;[ \t]*\r?\n?",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex s_samplerParam = new(
        @"\bsampler(?:Shadow)?[ \t]+([A-Za-z_][A-Za-z0-9_]*)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_separateTextureDecl = new(
        @"\buniform[ \t]+(i|u)?texture(2D|3D|Cube|2DArray)([ \t]+)([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_combinedSamplerCtor = new(
        @"\b((?:i|u)?sampler(?:2D|3D|Cube|2DArray)(?:Shadow)?)[ \t]*\([ \t]*([A-Za-z_][A-Za-z0-9_]*)[ \t]*,[ \t]*[A-Za-z_][A-Za-z0-9_]*[ \t]*\)",
        RegexOptions.CultureInvariant);

    // GLSL ES 3.00 §4.5.4 gives default precision ONLY to sampler2D and samplerCube in fragment shaders.
    // All other sampler types + int must have an explicit precision qualifier or WebGL2 rejects compilation.
    private static readonly string[] s_esSamplerTypesNeedingPrecision =
    [
        "sampler2DShadow",
        "sampler2DArray",
        "sampler2DArrayShadow",
        "sampler3D",
        "samplerCubeShadow",
        "isampler2D",
        "usampler2D",
        "isampler3D",
        "usampler3D",
        "isampler2DArray",
        "usampler2DArray",
        "isamplerCube",
        "usamplerCube",
    ];

    public static string Prepare(string source, WebGL2GlslStage stage, WebGL2GlslHost host)
    {
        ArgumentNullException.ThrowIfNull(source);

        // The desktop preview receives the same Slang output as the browser. Neither
        // target accepts Vulkan-style separate textures, samplers or vertex builtins.
        string portable = LowerPortableGlsl(StripBindingLayouts(source), stage);
        return host == WebGL2GlslHost.Browser
            ? PrepareBrowser(portable, stage)
            : PrepareDesktop(portable);
    }

    private static readonly Regex s_vertInLocation = new(
        @"layout[ \t]*\([ \t]*location[ \t]*=[ \t]*(\d+)[ \t]*\)(\s*in\b)",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Slang assigns sequential GLSL vertex input locations (0, 1, 2, 3, ...), while
    /// <c>OpenGLVertexArrayOperations</c> binds each attribute at <see cref="VertexFormat.VertexSemantic"/>
    /// (Position=0, TexCoord0=1, TexCoord1=2, Normal=3, Color=4, Tangent=5, ...).
    /// Remaps each <c>layout(location = N) in</c> using the shader's reflected vertex layout.
    /// </summary>
    internal static string RemapVertexInputLocations(
        string vertexSource,
        XEngine.Runtime.RHI.ShaderVertexInputLayout? layout)
    {
        if (layout?.Inputs == null || layout.Inputs.Length == 0)
            return vertexSource;

        var remap = new System.Collections.Generic.Dictionary<uint, uint>(layout.Inputs.Length);
        for (int i = 0; i < layout.Inputs.Length; i++)
        {
            var slot = layout.Inputs[i];
            // Slang emits inputs in declaration order (0..Count-1) when HLSL locations aren't preserved.
            uint slangLoc = (uint)i;
            remap[slangLoc] = slot.Semantic;
        }

        return s_vertInLocation.Replace(vertexSource, match =>
        {
            if (uint.TryParse(match.Groups[1].Value, out uint loc) &&
                remap.TryGetValue(loc, out uint semantic))
            {
                return $"layout(location = {semantic}){match.Groups[2].Value}";
            }
            return match.Value;
        });
    }

    internal static string StripBindingLayouts(string source)
    {
        var output = new StringBuilder(source.Length);
        int i = 0;
        while (i < source.Length)
        {
            if (TryMatchLayout(source, i, out int afterKeyword))
            {
                int paren = SkipWhitespace(source, afterKeyword);
                if (paren < source.Length && source[paren] == '(')
                {
                    int close = FindMatchingParen(source, paren);
                    if (close > paren)
                    {
                        string inner = source.Substring(paren + 1, close - paren - 1);
                        string stripped = StripSetAndBindingClauses(inner);
                        if (!string.IsNullOrWhiteSpace(stripped))
                        {
                            output.Append("layout(");
                            output.Append(stripped.Trim());
                            output.Append(')');
                        }

                        i = close + 1;
                        continue;
                    }
                }
            }

            output.Append(source[i]);
            i++;
        }

        return output.ToString();
    }

    private static string PrepareDesktop(string source)
    {
        string withoutPrecisionLines = s_precisionLine.Replace(source, string.Empty);
        string withoutQualifiers = s_precisionQualifier.Replace(withoutPrecisionLines, string.Empty);
        return ReplaceOrPrependVersion(withoutQualifiers, "#version 330");
    }

    private static string LowerPortableGlsl(string source, WebGL2GlslStage stage)
    {
        string cleaned = s_desktopExtensionLine.Replace(source, string.Empty);
        cleaned = s_controlFlowAttr.Replace(cleaned, string.Empty);
        cleaned = s_bufferLayoutLine.Replace(cleaned, string.Empty);
        cleaned = s_interpBeforeLayout.Replace(cleaned, "$2 $1");
        cleaned = LinkSlangVaryings(cleaned, stage);
        cleaned = StripVaryingLocations(cleaned, stage);
        cleaned = stage == WebGL2GlslStage.Vertex
            ? s_slangVertVarying.Replace(cleaned, "xvar_$1")
            : s_slangFragVarying.Replace(cleaned, "xvar_$1");
        if (stage == WebGL2GlslStage.Vertex)
        {
            // Slang may emit Vulkan/SPIR-V vertex builtins which GLSL ES 3.00 does not declare.
            cleaned = s_glVertexIndex.Replace(cleaned, "gl_VertexID");
            cleaned = s_glBaseVertex.Replace(cleaned, "0");
            cleaned = s_glInstanceIndex.Replace(cleaned, "gl_InstanceID");
        }
        cleaned = LowerSeparateTexturesAndSamplers(cleaned);
        cleaned = CastTextureSizeAssignments(cleaned);
        return LowerBraceArrayInitializers(cleaned);
    }

    private static string PrepareBrowser(string portable, WebGL2GlslStage stage)
    {
        string versioned = ReplaceOrPrependVersion(portable, "#version 300 es");

        var precisionBlock = new StringBuilder();
        if (stage == WebGL2GlslStage.Fragment)
        {
            if (!versioned.Contains("precision highp float", StringComparison.Ordinal))
                precisionBlock.Append("precision highp float;\n");
            if (!versioned.Contains("precision highp int", StringComparison.Ordinal))
                precisionBlock.Append("precision highp int;\n");
        }

        for (int i = 0; i < s_esSamplerTypesNeedingPrecision.Length; i++)
        {
            string samplerType = s_esSamplerTypesNeedingPrecision[i];
            if (ContainsWholeWord(versioned, samplerType) &&
                !versioned.Contains("precision highp " + samplerType, StringComparison.Ordinal))
            {
                precisionBlock.Append("precision highp ");
                precisionBlock.Append(samplerType);
                precisionBlock.Append(";\n");
            }
        }

        // GLSL ES 3.00 has no built-in fma(); emit inline overloads only when used.
        if (s_fmaCall.IsMatch(versioned))
        {
            precisionBlock.Append("float fma(float a, float b, float c) { return a * b + c; }\n");
            precisionBlock.Append("vec2 fma(vec2 a, vec2 b, vec2 c) { return a * b + c; }\n");
            precisionBlock.Append("vec3 fma(vec3 a, vec3 b, vec3 c) { return a * b + c; }\n");
            precisionBlock.Append("vec4 fma(vec4 a, vec4 b, vec4 c) { return a * b + c; }\n");
        }

        if (precisionBlock.Length == 0)
            return versioned;

        string declarations = precisionBlock.ToString().TrimEnd('\n');
        Match version = s_versionLine.Match(versioned);
        if (!version.Success)
            return declarations + "\n" + versioned;

        int insertAt = version.Index + version.Length;
        string suffix = versioned[insertAt..];
        string newline = suffix.StartsWith("\r\n", StringComparison.Ordinal)
            ? "\r\n"
            : suffix.StartsWith('\n') ? "\n" : "\n";
        string separator = suffix.StartsWith('\r') || suffix.StartsWith('\n') ? string.Empty : newline;
        return versioned[..insertAt] + newline + declarations + separator + suffix;
    }

    private static bool ContainsWholeWord(string source, string word)
    {
        int index = 0;
        while ((index = source.IndexOf(word, index, StringComparison.Ordinal)) >= 0)
        {
            bool leftOk = index == 0 || !IsIdentChar(source[index - 1]);
            int end = index + word.Length;
            bool rightOk = end >= source.Length || !IsIdentChar(source[end]);
            if (leftOk && rightOk)
                return true;
            index = end;
        }
        return false;
    }

    private static string ReplaceOrPrependVersion(string source, string versionLine)
    {
        Match match = s_versionLine.Match(source);
        if (!match.Success)
            return versionLine + "\n" + source;

        return source[..match.Index] + versionLine + source[(match.Index + match.Length)..];
    }

    private static bool TryMatchLayout(string source, int index, out int afterKeyword)
    {
        afterKeyword = index;
        const string keyword = "layout";
        if (index + keyword.Length > source.Length)
            return false;
        if (index > 0 && IsIdentChar(source[index - 1]))
            return false;
        if (!source.AsSpan(index, keyword.Length).Equals(keyword, StringComparison.Ordinal))
            return false;
        int next = index + keyword.Length;
        if (next < source.Length && IsIdentChar(source[next]))
            return false;
        afterKeyword = next;
        return true;
    }

    private static string StripSetAndBindingClauses(string inner)
    {
        if (string.IsNullOrWhiteSpace(inner))
            return string.Empty;

        string[] parts = inner.Split(',');
        var kept = new StringBuilder(inner.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i].Trim();
            if (part.Length == 0)
                continue;
            if (IsSetOrBindingClause(part))
                continue;
            if (kept.Length > 0)
                kept.Append(", ");
            kept.Append(part);
        }

        return kept.ToString();
    }

    // Slang links vertex outputs and fragment parameters by location. Its fragment
    // prefix is the user-selected parameter name (not necessarily "input"). Translate
    // matching locations to matching names before GLSL ES drops those qualifiers.
    private static readonly Regex s_linkVarying = new(
        @"layout\s*\([^)]*\blocation\s*=\s*(\d+)[^)]*\)\s*(?:(?:flat|smooth|centroid|noperspective)\s+)*(in|out)\s+(?:(?:lowp|mediump|highp)\s+)?\w+\s+([A-Za-z_]\w*)\s*(?=\[|;)",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_variableName = new(
        @"(?<![.\w])[A-Za-z_]\w*",
        RegexOptions.CultureInvariant);

    private static string LinkSlangVaryings(string source, WebGL2GlslStage stage)
    {
        if (!source.Contains("entryPointParam_main_", StringComparison.Ordinal))
            return source;
        var names = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
        string direction = stage == WebGL2GlslStage.Vertex ? "out" : "in";
        foreach (Match match in s_linkVarying.Matches(source))
            if (match.Groups[2].Value == direction)
                names[match.Groups[3].Value] = "xvarying_" + match.Groups[1].Value;
        if (names.Count == 0) return source;
        return s_variableName.Replace(source, m => names.TryGetValue(m.Value, out string? mapped) ? mapped : m.Value);
    }

    private static string StripVaryingLocations(string source, WebGL2GlslStage stage)
    {
        // GLSL ES 3.00 §4.4.1 forbids layout(location = N) on vertex `out` and fragment `in`.
        Regex target = stage == WebGL2GlslStage.Vertex ? s_vertOutLayout : s_fragInLayout;
        return target.Replace(source, match =>
        {
            string inner = match.Groups[1].Value;
            string tail = match.Groups[2].Value;
            string[] parts = inner.Split(',');
            var kept = new StringBuilder(inner.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Length == 0 || IsNamedLayoutClause(part, "location"))
                    continue;
                if (kept.Length > 0)
                    kept.Append(", ");
                kept.Append(part);
            }
            return kept.Length > 0 ? $"layout({kept}){tail}" : tail.TrimStart();
        });
    }

    private static string CastTextureSizeAssignments(string source)
    {
        if (!source.Contains("textureSize", StringComparison.Ordinal))
            return source;

        var types = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match decl in s_localVarDecl.Matches(source))
            types[decl.Groups[2].Value] = decl.Groups[1].Value;

        return s_textureSizeAssign.Replace(source, match =>
        {
            string varName = match.Groups[1].Value;
            if (!types.TryGetValue(varName, out string? type))
                return match.Value;
            string expr = match.Groups[2].Value;
            if (type == "uint")
                return match.Value.Replace(expr, "uint(" + expr + ")", StringComparison.Ordinal);
            if (type is "float" or "vec2")
                return match.Value.Replace(expr, "float(" + expr + ")", StringComparison.Ordinal);
            return match.Value;
        });
    }

    private static string LowerBraceArrayInitializers(string source)
    {
        if (!source.Contains("= {", StringComparison.Ordinal))
            return source;
        string lowered = s_braceArrayInit.Replace(source, "$1$2 $3[$4] = $2[$4]($5);");
        return s_braceStructInit.Replace(lowered, match =>
        {
            string typeName = match.Groups[3].Value;
            if (typeName is "return" or "if" or "else" or "for" or "while" or "do" or "struct" or "uniform" or "in" or "out")
                return match.Value;
            return $"{match.Groups[1].Value}{match.Groups[2].Value}{typeName} {match.Groups[4].Value} = {typeName}({match.Groups[5].Value});";
        });
    }

    private static bool IsNamedLayoutClause(string part, string clauseName)
    {
        if (!part.StartsWith(clauseName, StringComparison.Ordinal))
            return false;
        int equals = part.IndexOf('=');
        return equals > 0 && part[..equals].Trim().Equals(clauseName, StringComparison.Ordinal);
    }

    private static string LowerSeparateTexturesAndSamplers(string source)
    {
        if (!source.Contains("uniform sampler", StringComparison.Ordinal) &&
            !source.Contains("uniform texture", StringComparison.Ordinal) &&
            !source.Contains("uniform itexture", StringComparison.Ordinal) &&
            !source.Contains("uniform utexture", StringComparison.Ordinal))
        {
            return source;
        }

        System.Collections.Generic.Dictionary<string, string>? shadowSamplerTypes = null;
        string replacedCtors = s_combinedSamplerCtor.Replace(source, match =>
        {
            string samplerType = match.Groups[1].Value;
            string textureName = match.Groups[2].Value;
            if (samplerType.EndsWith("Shadow", StringComparison.Ordinal))
            {
                shadowSamplerTypes ??= new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
                shadowSamplerTypes[textureName] = samplerType;
            }
            return textureName;
        });

        System.Collections.Generic.HashSet<string>? samplerNames = null;
        string withoutSeparateSamplers = s_separateSamplerDecl.Replace(replacedCtors, match =>
        {
            samplerNames ??= new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            samplerNames.Add(match.Groups[1].Value);
            return string.Empty;
        });

        // Lower helper-function `sampler`/`samplerShadow` parameters (e.g. StandardSampleShadowPcf_0(sampler _S8, ...))
        // and any remaining sampler call arguments to dummy `int` / `0` (already decoupled from textures above).
        withoutSeparateSamplers = s_samplerParam.Replace(withoutSeparateSamplers, "int $1");
        if (samplerNames != null && samplerNames.Count > 0)
        {
            foreach (string samplerName in samplerNames)
            {
                if (ContainsWholeWord(withoutSeparateSamplers, samplerName))
                    withoutSeparateSamplers = Regex.Replace(withoutSeparateSamplers, @"\b" + Regex.Escape(samplerName) + @"\b", "0");
            }
        }

        return s_separateTextureDecl.Replace(withoutSeparateSamplers, match =>
        {
            string prefix = match.Groups[1].Value;
            string dim = match.Groups[2].Value;
            string ws = match.Groups[3].Value;
            string name = match.Groups[4].Value;
            string combinedType = shadowSamplerTypes != null && shadowSamplerTypes.TryGetValue(name, out string? shadowType)
                ? shadowType
                : prefix + "sampler" + dim;
            return "uniform " + combinedType + ws + name;
        });
    }

    private static bool IsSetOrBindingClause(string part)
    {
        if (part.StartsWith("set", StringComparison.Ordinal) ||
            part.StartsWith("binding", StringComparison.Ordinal) ||
            part.StartsWith("offset", StringComparison.Ordinal))
        {
            int equals = part.IndexOf('=');
            if (equals <= 0)
                return false;
            string name = part[..equals].Trim();
            return name is "set" or "binding" or "offset";
        }

        return false;
    }

    private static int FindMatchingParen(string source, int openIndex)
    {
        int depth = 0;
        for (int i = openIndex; i < source.Length; i++)
        {
            char c = source[i];
            if (c == '(')
                depth++;
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                    return i;
            }
        }

        return -1;
    }

    private static int SkipWhitespace(string source, int index)
    {
        while (index < source.Length && char.IsWhiteSpace(source[index]))
            index++;
        return index;
    }

    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
