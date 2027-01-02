// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Utils;
using XEngine.Vector;

using XEngine.Runtime.Resources;

using Shader = XEngine.Runtime.Resources.Shader;
using Cubemap = XEngine.Runtime.Resources.Cubemap;
using Texture2D = XEngine.Runtime.Resources.Texture2D;
using Texture2DArray = XEngine.Runtime.Resources.Texture2DArray;
using Texture3D = XEngine.Runtime.Resources.Texture3D;

namespace XEngine.Runtime.AssetImporting;

public static class ShaderParser
{
    public enum ShaderStages { Vertex, Geometry, Fragment, Compute }

    public enum ShaderToken
    {
        None,
        Identifier,
        OpenSquareBrace,
        CloseSquareBrace,
        OpenCurlBrace,
        CloseCurlBrace,
        OpenParen,
        CloseParen,
        Equals,
        Comma,
        Quote
    }

    static Dictionary<char, Func<Tokenizer, ShaderToken>> symbolHandlers = new()
    {
        {'{', (ctx) => HandleSingleCharToken(ctx, ShaderToken.OpenCurlBrace)},
        {'}', (ctx) => HandleSingleCharToken(ctx, ShaderToken.CloseCurlBrace)},
        {'[', (ctx) => HandleSingleCharToken(ctx, ShaderToken.OpenSquareBrace)},
        {']', (ctx) => HandleSingleCharToken(ctx, ShaderToken.CloseSquareBrace)},
        {'(', (ctx) => HandleSingleCharToken(ctx, ShaderToken.OpenParen)},
        {')', (ctx) => HandleSingleCharToken(ctx, ShaderToken.CloseParen)},
        {'=', (ctx) => HandleSingleCharToken(ctx, ShaderToken.Equals)},
        {',', (ctx) => HandleSingleCharToken(ctx, ShaderToken.Comma)},
    };

    private static string StripComments(string input)
    {
        StringBuilder result = new StringBuilder(input.Length);
        int i = 0;
        bool inString = false;
        bool escapeNext = false;

        while (i < input.Length)
        {
            char c = input[i];

            // Handle string literals
            if (c == '"' && !escapeNext)
            {
                inString = !inString;
                result.Append(c);
                i++;
                continue;
            }

            // Handle escape sequences
            if (c == '\\' && !escapeNext)
            {
                escapeNext = true;
                result.Append(c);
                i++;
                continue;
            }

            escapeNext = false;

            // Don't strip comments inside strings
            if (inString)
            {
                result.Append(c);
                i++;
                continue;
            }

            // Check for single-line comment: //
            if (i + 1 < input.Length && input[i] == '/' && input[i + 1] == '/')
            {
                // Skip everything until end of line
                i += 2;
                while (i < input.Length && input[i] != '\n' && input[i] != '\r')
                {
                    i++;
                }

                // Preserve the newline
                if (i < input.Length && input[i] == '\r')
                {
                    result.Append('\r');
                    i++;
                }
                if (i < input.Length && input[i] == '\n')
                {
                    result.Append('\n');
                    i++;
                }
                continue;
            }

            // Check for multi-line comment: /* */
            if (i + 1 < input.Length && input[i] == '/' && input[i + 1] == '*')
            {
                // Skip everything until we find */
                i += 2;

                while (i + 1 < input.Length)
                {
                    // Preserve newlines to maintain line numbers
                    if (input[i] == '\n')
                    {
                        result.Append('\n');
                        i++;
                        continue;
                    }
                    if (input[i] == '\r')
                    {
                        result.Append('\r');
                        i++;
                        continue;
                    }

                    // Check for closing */
                    if (input[i] == '*' && input[i + 1] == '/')
                    {
                        i += 2;
                        break;
                    }

                    i++;
                }
                continue;
            }

            // Regular character - keep it
            result.Append(c);
            i++;
        }

        return result.ToString();
    }

    private static Tokenizer<ShaderToken> CreateTokenizer(string input)
    {
        return new(
            input.AsMemory(),
            symbolHandlers,
            "{}()=,[]".Contains,
            ShaderToken.Identifier,
            ShaderToken.None,
            HandleCommentWhitespace
        );
    }

    /// <summary>Read authoring identity without parsing passes, includes or creating a Shader.</summary>
    internal static bool TryReadDeclaredName(string input, out string name)
    {
        name = string.Empty;
        try
        {
            var tokenizer = CreateTokenizer(StripComments(RemoveBom(input)));
            if (!tokenizer.MoveNext() || !tokenizer.Token.ToString().Equals("Shader", StringComparison.Ordinal))
                return false;
            if (!tokenizer.MoveNext()) return false;
            name = tokenizer.ParseQuotedStringValue();
            return !string.IsNullOrWhiteSpace(name);
        }
        catch (Exception)
        {
            // Bad/incomplete authoring files remain inspectable; do not trigger an import here.
            name = string.Empty;
            return false;
        }
    }

    public static bool ParseShader(string sourceFilePath, string input, out Shader? shader) =>
        ParseShader(sourceFilePath, input, null, out shader);

    public static bool ParseShader(string sourceFilePath, string input, Func<string, string?>? includeResolver, out Shader? shader)
    {
        shader = null;

        // Strip BOM and comments before tokenization
        input = RemoveBom(input);
        input = StripComments(input);

        Tokenizer<ShaderToken> tokenizer = CreateTokenizer(input);

        string name = "";

        List<ShaderProperty>? properties = null;
        List<ParsedPass> parsedPasses = [];
        (string[] Keys, string[] Keywords)? offlineVariants = null;

        string? fallback = null;

        try
        {
            tokenizer.MoveNext();

            if (!tokenizer.Token.ToString().Equals("Shader", StringComparison.Ordinal))
                throw new ParseException("shader", $"expected top-level 'Shader' declaration, found '{tokenizer.Token}'");

            tokenizer.MoveNext(); // Move to string

            name = tokenizer.ParseQuotedStringValue();

            while (tokenizer.MoveNext())
            {
                switch (tokenizer.Token.ToString())
                {
                    case "Properties":
                        EnsureUndef(properties, "Properties block");
                        properties = ParseProperties(tokenizer);
                        break;

                    case "Pass":
                        parsedPasses.Add(ParsePass(tokenizer));
                        break;

                    case "Variants":
                        EnsureUndef(offlineVariants, "Variants block");
                        offlineVariants = ParseVariants(tokenizer);
                        break;

                    case "Fallback":
                        tokenizer.MoveNext(); // Move to string
                        fallback = tokenizer.ParseQuotedStringValue();
                        break;

                    default:
                        throw new ParseException("shader", $"unknown shader token: {tokenizer.Token} On line {tokenizer.CurrentLine} column {tokenizer.CurrentColumn}");
                }
            }
        }
        catch (Exception ex) when (ex is ParseException || ex is InvalidDataException || ex is EndOfStreamException)
        {
            LogCompilationError(sourceFilePath, ex.Message, tokenizer.CurrentLine, tokenizer.CurrentColumn);
            return false;
        }

        ShaderPass[] passes = new ShaderPass[parsedPasses.Count];

        for (int i = 0; i < passes.Length; i++)
        {
            ParsedPass parsedPass = parsedPasses[i];

            string vertexShader = "";
            string fragmentShader = "";
            string hlslVertexShader = "";
            string hlslFragmentShader = "";
            string hlslComputeShader = "";
            string glslComputeShader = "";

            if (!string.IsNullOrEmpty(parsedPass.GlslProgram))
            {
                if (!TryBuildStageSources(sourceFilePath, parsedPass.GlslProgram!, parsedPass.GlslProgramStartLine,
                        parsedPass.Line, parsedPass.Name, ".glsl", includeResolver,
                        out vertexShader, out fragmentShader, out glslComputeShader))
                {
                    return false;
                }
            }

            if (!string.IsNullOrEmpty(parsedPass.HlslProgram))
            {
#if !XENGINE_OFFLINE_SHADERS_ONLY
                if (!TryBuildStageSources(sourceFilePath, parsedPass.HlslProgram!, parsedPass.HlslProgramStartLine,
                        parsedPass.Line, parsedPass.Name, ".hlsl", includeResolver,
                        out hlslVertexShader, out hlslFragmentShader, out hlslComputeShader))
                {
                    return false;
                }
#endif
            }

            bool hasGraphicsGlsl = !string.IsNullOrEmpty(vertexShader) && !string.IsNullOrEmpty(fragmentShader);
#if XENGINE_OFFLINE_SHADERS_ONLY
            bool hasGraphicsHlsl = !string.IsNullOrEmpty(parsedPass.HlslProgram);
#else
            bool hasGraphicsHlsl = !string.IsNullOrEmpty(hlslVertexShader) && !string.IsNullOrEmpty(hlslFragmentShader);
#endif
            bool hasCompute = !string.IsNullOrEmpty(hlslComputeShader) || !string.IsNullOrEmpty(glslComputeShader);
            if (!hasGraphicsGlsl && !hasGraphicsHlsl && !hasCompute)
            {
                LogCompilationError(sourceFilePath, "Failed to compile shader pass of " + parsedPass.Name + ". Vertex Shader is null or empty.", parsedPass.Line, 0);
                return false;
            }

            passes[i] = new ShaderPass(
                parsedPass.Name,
                parsedPass.Tags,
                parsedPass.TagSortOffsets,
                parsedPass.State,
                vertexShader,
                fragmentShader,
                fallback,
                parsedPass.GrabTextureName ?? "",
                parsedPass.GrabDepthTextureName ?? "",
                hlslVertexShader,
                hlslFragmentShader,
                parsedPass.ModernSourceKind,
                hlslComputeShader);

            if (!BindStateProperties(passes[i], parsedPass, properties, sourceFilePath))
                return false;
        }

        shader = new Shader(
            name,
            [.. properties ?? []],
            passes,
            offlineVariants?.Keys,
            offlineVariants?.Keywords);

        return true;
    }

    private static string RemoveBom(string content)
    {
        // Strip all leading BOM characters (handles double/triple BOM from editor tools)
        content = content.TrimStart('\uFEFF');

        // Replace non-ASCII characters with spaces (GLSL compilers only accept ASCII).
        // This handles em-dashes, smart quotes, etc. that editors may insert into comments.
        var sb = new StringBuilder(content.Length);
        foreach (char c in content)
            sb.Append(c > 127 ? ' ' : c);
        return sb.ToString();
    }

    private static bool ExtractShaderSections(string sourceFilePath, string program, int startLine,
                                     out string sharedCode, out string vertexCode, out string fragmentCode,
                                     out string computeCode)
    {
        sharedCode = "";
        vertexCode = "";
        fragmentCode = "";
        computeCode = "";
        try
        {
            // Extract sections using balanced brace matching
            sharedCode = ExtractSectionContent(program, "Shared");
            vertexCode = ExtractSectionContent(program, "Vertex");
            fragmentCode = ExtractSectionContent(program, "Fragment");
            computeCode = ExtractSectionContent(program, "Compute");

            bool hasVertex = !string.IsNullOrEmpty(vertexCode);
            bool hasFragment = !string.IsNullOrEmpty(fragmentCode);
            bool hasCompute = !string.IsNullOrEmpty(computeCode);
            if (hasVertex != hasFragment)
            {
                LogCompilationError(sourceFilePath,
                    hasVertex ? "Missing FragmentShader section" : "Missing VertexShader section",
                    startLine, 0);
                return false;
            }

            if (!hasVertex && !hasCompute)
            {
                LogCompilationError(sourceFilePath, "Missing VertexShader section", startLine, 0);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            LogCompilationError(sourceFilePath, $"Error parsing shader sections: {ex.Message}", startLine, 0);
            return false;
        }
    }

    private static string ExtractSectionContent(string program, string sectionName)
    { // Look for the exact section name followed by opening brace
        int openBracePos = FindSectionOpenBrace(program, sectionName);
        if (openBracePos < 0)
            return "";
        int braceCount = 1;
        int contentStart = openBracePos + 1;
        int contentEnd = contentStart;

        // Track string literals to avoid counting braces inside strings
        bool inString = false;
        bool escapeNext = false;

        while (contentEnd < program.Length && braceCount > 0)
        {
            char c = program[contentEnd];

            // Handle string literals
            if (c == '"' && !escapeNext)
                inString = !inString;

            // Only count braces outside of string literals
            if (!inString)
            {
                if (c == '{') braceCount++;
                else if (c == '}') braceCount--;
            }

            // Handle escape sequences in strings
            escapeNext = (c == '\\' && !escapeNext);

            contentEnd++;
        }

        if (braceCount == 0)
        {
            return program.Substring(contentStart, contentEnd - contentStart - 1).Trim();
        }

        return "";
    }

    internal static int FindSectionOpenBrace(string program, string sectionName)
    {
        if (string.IsNullOrEmpty(program) || string.IsNullOrEmpty(sectionName))
            return -1;

        int searchIndex = 0;
        while (searchIndex < program.Length)
        {
            int idx = program.IndexOf(sectionName, searchIndex, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return -1;

            bool leftBoundary = idx == 0 || !IsWordChar(program[idx - 1]);
            int afterName = idx + sectionName.Length;
            if (leftBoundary)
            {
                int scan = afterName;
                while (scan < program.Length && char.IsWhiteSpace(program[scan]))
                    scan++;
                if (scan < program.Length && program[scan] == '{')
                    return scan;
            }

            searchIndex = idx + 1;
        }
        return -1;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    internal static bool TryParseIncludeDirective(ReadOnlySpan<char> line, out string includeTarget)
    {
        includeTarget = string.Empty;
        ReadOnlySpan<char> trimmed = line.Trim();
        const string prefix = "#include";
        if (!trimmed.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        ReadOnlySpan<char> rest = trimmed[prefix.Length..].TrimStart();
        if (rest.Length < 3)
            return false;

        char open = rest[0];
        if (open != '"' && open != '<')
            return false;

        char close = rest[^1];
        if (close != '"' && close != '>')
            return false;

        includeTarget = rest[1..^1].ToString();
        return includeTarget.Length > 0;
    }

    internal static string ExpandIncludes(string source, Func<string, string> resolveInclude)
    {
        if (string.IsNullOrEmpty(source) || !source.Contains("#include", StringComparison.Ordinal))
            return source;

        var sb = new StringBuilder(source.Length);
        int pos = 0;
        while (pos <= source.Length)
        {
            int lf = source.IndexOf('\n', pos);
            bool hasLf = lf >= 0;
            int lineEnd = hasLf ? lf : source.Length;
            ReadOnlySpan<char> line = source.AsSpan(pos, lineEnd - pos);

            if (TryParseIncludeDirective(line, out string includeTarget))
                sb.Append(resolveInclude(includeTarget));
            else
                sb.Append(line);

            if (!hasLf)
                break;

            sb.Append('\n');
            pos = lf + 1;
        }

        return sb.ToString();
    }

    private static void LogCompilationError(string sourceFilePath, string message, int line, int column)
    {
        DebugStackFrame frame = new(sourceFilePath, line, column);
        DebugStackTrace trace = new(frame);

        Debug.Log("Error compiling shader: " + message, LogSeverity.Error, trace);
    }

    private static bool HandleCommentWhitespace(char c, Tokenizer tokenizer)
    {
        // Use explicit whitespace check to avoid culture-dependent behavior
        return c == ' ' || c == '\t' || c == '\n' || c == '\r';
    }


    private static ShaderToken HandleSingleCharToken(Tokenizer tokenizer, ShaderToken tokenType)
    {
        tokenizer.TokenMemory = tokenizer.Input.Slice(tokenizer.TokenPosition, 1);
        tokenizer.IncrementInputPosition();

        return tokenType;
    }


    private static List<ShaderProperty> ParseProperties(Tokenizer<ShaderToken> tokenizer)
    {
        List<ShaderProperty> properties = [];

        ExpectToken("properties", tokenizer, ShaderToken.OpenCurlBrace);

        while (tokenizer.MoveNext() && tokenizer.TokenType != ShaderToken.CloseCurlBrace)
        {
            if (tokenizer.TokenType == ShaderToken.Equals)
            {
                if (properties.Count == 0)
                    throw new ParseException("properties", tokenizer, ShaderToken.Identifier);

                ShaderProperty last = properties[^1];

                ShaderProperty def = ParseDefault(tokenizer, last.PropertyType);

                def.Name = last.Name;
                def.DisplayName = last.DisplayName;
                // Preserve Range hint across the default-value replacement so Range
                // properties keep their inspector bounds.
                def.Range = last.Range;
                def.HasRange = last.HasRange;
                def.ColorEncoding = last.ColorEncoding;
                def.IsHdr = last.IsHdr;
                def.Attributes = last.Attributes;

                properties[^1] = def;

                tokenizer.MoveNext();

                if (tokenizer.TokenType == ShaderToken.CloseCurlBrace)
                    break;
            }

            // Bracket attributes precede the declaration: [HDR] _EmissionColor (...) = (0,0,0).
            // The raw text is kept so the inspector can apply Unity-compatible decorators and
            // drawers; only the color-encoding attributes are interpreted here.
            List<string> attributes = new();

            bool srgbColor = false;
            bool hdrColor = false;
            while (tokenizer.TokenType == ShaderToken.OpenSquareBrace)
            {
                string attribute = ReadAttributeText(tokenizer);
                attributes.Add(attribute);

                string attributeName = AttributeName(attribute);
                if (attributeName.Equals("SRGB", StringComparison.Ordinal) || attributeName.Equals("Gamma", StringComparison.Ordinal))
                {
                    if (srgbColor) throw new ParseException("property attribute", "[SRGB] may only appear once per property");
                    srgbColor = true;
                }
                else if (attributeName.Equals("HDR", StringComparison.Ordinal))
                {
                    if (hdrColor) throw new ParseException("property attribute", "[HDR] may only appear once per property");
                    hdrColor = true;
                }

                if (!tokenizer.MoveNext()) throw new ParseException("property", tokenizer, ShaderToken.Identifier);
            }

            string name = tokenizer.Token.ToString();

            ExpectToken("property", tokenizer, ShaderToken.OpenParen);

            ExpectToken("property", tokenizer, ShaderToken.Identifier);
            string displayName = tokenizer.ParseQuotedStringValue();

            ExpectToken("property", tokenizer, ShaderToken.Comma);
            ExpectToken("property", tokenizer, ShaderToken.Identifier);

            // Range(min, max) a Float with inspector-slider bounds. Parse + swap
            // the effective type to Float so the rest of the pipeline treats it
            // uniformly.
            Float2 rangeBounds = default;
            bool   hasRange = false;
            ShaderPropertyType type;
            if (tokenizer.Token.ToString().Equals("Range", System.StringComparison.Ordinal))
            {
                ExpectToken("property", tokenizer, ShaderToken.OpenParen);
                ExpectToken("property", tokenizer, ShaderToken.Identifier);
                float rMin = DoubleParse(tokenizer.Token, "range min");
                ExpectToken("property", tokenizer, ShaderToken.Comma);
                ExpectToken("property", tokenizer, ShaderToken.Identifier);
                float rMax = DoubleParse(tokenizer.Token, "range max");
                ExpectToken("property", tokenizer, ShaderToken.CloseParen);
                rangeBounds = new Float2(rMin, rMax);
                hasRange = true;
                type = ShaderPropertyType.Float;
            }
            else if (tokenizer.Token.ToString().Equals("Cube", StringComparison.OrdinalIgnoreCase))
            {
                type = ShaderPropertyType.TextureCube;
            }
            else
            {
                type = EnumParse<ShaderPropertyType>(tokenizer.Token.ToString(), "property type");
            }

            ExpectToken("property", tokenizer, ShaderToken.CloseParen);

            if (srgbColor && type != ShaderPropertyType.Color)
                throw new ParseException("property attribute", "[SRGB] requires a Color property");

            ShaderProperty property = type switch
            {
                ShaderPropertyType.Float => 0f,
                ShaderPropertyType.Int => (int)0,
                ShaderPropertyType.Vector2 => Float2.Zero,
                ShaderPropertyType.Vector3 => Float3.Zero,
                ShaderPropertyType.Vector4 => Float4.Zero,
                ShaderPropertyType.Color => Color.White,
                ShaderPropertyType.Matrix => Float4x4.Identity,
                ShaderPropertyType.Texture2D => Texture2D.LoadDefault(DefaultTexture.White),
                ShaderPropertyType.Texture3D => Texture3D.White,
                ShaderPropertyType.Texture2DArray => Texture2DArray.White,
                ShaderPropertyType.TextureCube => Cubemap.White,
                _ => throw new Exception($"Invalid property type") // Should never execute unless EnumParse() breaks.
            };

            property.Name = name;
            property.DisplayName = displayName;
            property.ColorEncoding = srgbColor ? ShaderColorEncoding.Srgb : ShaderColorEncoding.Linear;
            property.IsHdr = hdrColor;
            property.Attributes = attributes;
            if (hdrColor && type != ShaderPropertyType.Color)
                throw new ParseException("property attribute", "[HDR] requires a Color property");
            if (hasRange)
            {
                property.Range = rangeBounds;
                property.HasRange = true;
            }

            properties.Add(property);
        }

        return properties;
    }

    /// <summary>Consumes the bracket attribute the tokenizer is positioned on (its token is the
    /// opening '[') and returns the verbatim text between the brackets. The tokenizer is left on
    /// the token following ']'; the caller still has to <see cref="Tokenizer.MoveNext"/> to it.</summary>
    private static string ReadAttributeText(Tokenizer<ShaderToken> tokenizer)
    {
        ReadOnlySpan<char> input = tokenizer.Input.Span;
        int start = tokenizer.InputPosition;
        int depth = 0;
        char quote = '\0';
        int index = start;

        for (; index < input.Length; index++)
        {
            char c = input[index];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                continue;
            }

            if (c is '"' or '\'') quote = c;
            else if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (c == ']' && depth == 0) break;
        }

        if (index >= input.Length)
            throw new ParseException("property attribute", $"unclosed '[' on line {tokenizer.CurrentLine}");

        tokenizer.IncrementInputPosition(index + 1 - start);
        return input[start..index].Trim().ToString();
    }

    private static string AttributeName(string attribute)
    {
        int open = attribute.IndexOf('(');
        return (open < 0 ? attribute : attribute[..open]).Trim();
    }

    private static (string[] Keys, string[] Keywords) ParseVariants(Tokenizer<ShaderToken> tokenizer)
    {
        const int maximumVariants = 4096;
        ExpectToken("variants", tokenizer, ShaderToken.OpenCurlBrace);
        var keys = new List<string>();
        var keySet = new HashSet<string>(StringComparer.Ordinal);
        var allKeywords = new HashSet<string>(StringComparer.Ordinal);

        while (tokenizer.MoveNext() && tokenizer.TokenType != ShaderToken.CloseCurlBrace)
        {
            if (!tokenizer.Token.ToString().Equals("Variant", StringComparison.Ordinal))
                throw new ParseException("variants", $"unknown variants token: {tokenizer.Token}");
            ExpectToken("variant", tokenizer, ShaderToken.OpenParen);

            var keywords = new List<string>();
            var variantKeywordSet = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                ExpectToken("variant", tokenizer, ShaderToken.Identifier);
                string keyword = tokenizer.ParseQuotedStringValue();
                if (!IsValidKeyword(keyword))
                    throw new ParseException("variant", $"invalid keyword '{keyword}'");
                if (!variantKeywordSet.Add(keyword))
                    throw new ParseException("variant", $"duplicate keyword '{keyword}'");
                keywords.Add(keyword);
                allKeywords.Add(keyword);

                tokenizer.MoveNext();
                if (tokenizer.TokenType == ShaderToken.Comma)
                    continue;
                if (tokenizer.TokenType == ShaderToken.CloseParen)
                    break;
                throw new ParseException("variant", $"expected comma or closing parenthesis, found {tokenizer.Token}");
            }

            keywords.Sort(StringComparer.Ordinal);
            string key = string.Join(';', keywords) + ";";
            if (!keySet.Add(key))
                throw new ParseException("variants", $"duplicate variant '{key}'");
            keys.Add(key);
            if (keys.Count > maximumVariants)
                throw new ParseException("variants", $"variant count exceeds {maximumVariants}");
        }

        keys.Sort(StringComparer.Ordinal);
        string[] keywordArray = [.. allKeywords];
        Array.Sort(keywordArray, StringComparer.Ordinal);
        return ([.. keys], keywordArray);
    }

    private static bool IsValidKeyword(string keyword)
    {
        if (keyword.Length == 0)
            return false;
        for (int i = 0; i < keyword.Length; i++)
        {
            char value = keyword[i];
            if ((value < 'A' || value > 'Z') && (value < '0' || value > '9') && value != '_')
                return false;
        }
        return true;
    }


    private static ShaderProperty ParseDefault(Tokenizer<ShaderToken> tokenizer, ShaderPropertyType type)
    {
        switch (type)
        {
            case ShaderPropertyType.Float:
                ExpectToken("property", tokenizer, ShaderToken.Identifier);
                return DoubleParse(tokenizer.Token, "decimal value");

            case ShaderPropertyType.Int:
                ExpectToken("property", tokenizer, ShaderToken.Identifier);
                return IntParse(tokenizer.Token, "integer value");

            case ShaderPropertyType.Vector2:
                float[] v2 = VectorParse(tokenizer, 2);
                return new Float2(v2[0], v2[1]);

            case ShaderPropertyType.Vector3:
                float[] v3 = VectorParse(tokenizer, 3);
                return new Float3(v3[0], v3[1], v3[2]);

            case ShaderPropertyType.Color:
                float[] col = VectorParse(tokenizer, 4);
                return new Color((float)col[0], (float)col[1], (float)col[2], (float)col[3]);

            case ShaderPropertyType.Vector4:
                float[] v4 = VectorParse(tokenizer, 4);
                return new Float4(v4[0], v4[1], v4[2], v4[3]);

            case ShaderPropertyType.Matrix:
                throw new ParseException("property", "matrix properties are only assignable programatically and cannot be assigned defaults");

            case ShaderPropertyType.Texture2D:
                ExpectToken("property", tokenizer, ShaderToken.Identifier);
                return Texture2DParse(tokenizer.ParseQuotedStringValue());

            case ShaderPropertyType.Texture3D:
                ExpectToken("property", tokenizer, ShaderToken.Identifier);
                return Texture3DParse(tokenizer.ParseQuotedStringValue());

            case ShaderPropertyType.Texture2DArray:
                ExpectToken("property", tokenizer, ShaderToken.Identifier);
                return Texture2DArrayParse(tokenizer.ParseQuotedStringValue());

            case ShaderPropertyType.TextureCube:
                ExpectToken("property", tokenizer, ShaderToken.Identifier);
                return TextureCubeParse(tokenizer.ParseQuotedStringValue());
        }

        throw new Exception($"Invalid property type");
    }

    private static ParsedPass ParsePass(Tokenizer<ShaderToken> tokenizer)
    {
        var pass = new ParsedPass();

        pass.Line = tokenizer.CurrentLine;

        if (tokenizer.MoveNext() && tokenizer.TokenType == ShaderToken.Identifier)
        {
            pass.Name = tokenizer.ParseQuotedStringValue();
            ExpectToken("pass", tokenizer, ShaderToken.OpenCurlBrace);
        }
        else if (tokenizer.TokenType != ShaderToken.OpenCurlBrace)
        {
            throw new ParseException("pass", $"{ShaderToken.OpenCurlBrace} or {ShaderToken.Identifier}", tokenizer.TokenType);
        }

        while (tokenizer.MoveNext() && tokenizer.TokenType != ShaderToken.CloseCurlBrace)
        {
            switch (tokenizer.Token.ToString())
            {
                case "Tags":
                    EnsureUndef(pass.Tags, "'Tags' in pass");
                    (pass.Tags, pass.TagSortOffsets) = ParseTags(tokenizer);
                    break;

                case "GrabTexture":
                    EnsureUndef(pass.GrabTextureName, "'GrabTexture' in pass");
                    ExpectToken("grabtexture", tokenizer, ShaderToken.Identifier);
                    pass.GrabTextureName = tokenizer.ParseQuotedStringValue();
                    break;

                case "GrabDepth":
                    EnsureUndef(pass.GrabDepthTextureName, "'GrabDepth' in pass");
                    ExpectToken("grabdepth", tokenizer, ShaderToken.Identifier);
                    pass.GrabDepthTextureName = tokenizer.ParseQuotedStringValue();
                    break;

                case "Blend":
                    ParseBlendState(tokenizer, pass);
                    break;

                case "BlendOp":
                    ParseBlendOp(tokenizer, pass);
                    break;

                case "ColorMask":
                    if (TryReadPropertyReference(tokenizer, out string colorMaskProperty)) pass.ColorMaskProperty = colorMaskProperty;
                    else
                    {
                        string channels = tokenizer.Token.ToString();
                        RasterizerState.ColorChannels colorMask = RasterizerState.ColorChannels.None;
                        if (channels != "0")
                        {
                            foreach (char channel in channels)
                                colorMask |= char.ToUpperInvariant(channel) switch
                                {
                                    'R' => RasterizerState.ColorChannels.Red,
                                    'G' => RasterizerState.ColorChannels.Green,
                                    'B' => RasterizerState.ColorChannels.Blue,
                                    'A' => RasterizerState.ColorChannels.Alpha,
                                    _ => throw new ParseException("color mask", $"invalid channel in '{channels}'"),
                                };
                        }
                        pass.State.ColorMask = colorMask;
                    }
                    break;

                case "Cull":
                    if (TryReadPropertyReference(tokenizer, out string cullProperty)) pass.CullProperty = cullProperty;
                    else pass.State.CullFace = ParseCullMode(tokenizer.Token.ToString());
                    break;

                case "ZTest":
                    if (TryReadPropertyReference(tokenizer, out string depthTestProperty))
                    {
                        pass.DepthTestProperty = depthTestProperty;
                    }
                    else if (tokenizer.Token.ToString().Equals("Off", StringComparison.OrdinalIgnoreCase))
                    {
                        pass.State.DepthTest = false;
                    }
                    else
                    {
                        pass.State.DepthTest = true;
                        pass.State.Depth = EnumParse<RasterizerState.DepthMode>(tokenizer.Token.ToString(), "Z test");
                    }
                    break;

                case "ZWrite":
                    if (TryReadPropertyReference(tokenizer, out string depthWriteProperty)) pass.DepthWriteProperty = depthWriteProperty;
                    else pass.State.DepthWrite = BoolParse(tokenizer.Token, "Z write");
                    break;

                case "Winding":
                    ExpectToken("winding", tokenizer, ShaderToken.Identifier);
                    pass.State.Winding = EnumParse<RasterizerState.WindingOrder>(tokenizer.Token.ToString(), "winding order");
                    break;

                case "Stencil":
                    ParseStencilState(tokenizer, pass);
                    break;

                case "GLSLPROGRAM":
                    pass.GlslProgramStartLine = tokenizer.CurrentLine;
                    EnsureUndef(pass.GlslProgram, "'GLSLPROGRAM' in pass");
                    SliceTo(tokenizer, "ENDGLSL");
                    pass.GlslProgram = tokenizer.Token.ToString();
                    // Legacy alias used by older call sites / diagnostics.
                    pass.Program = pass.GlslProgram;
                    pass.ProgramStartLine = pass.GlslProgramStartLine;
                    pass.ProgramLines = (tokenizer.CurrentLine - pass.GlslProgramStartLine) + 1;
                    break;

                case "HLSLPROGRAM":
                    pass.HlslProgramStartLine = tokenizer.CurrentLine;
                    EnsureUndef(pass.HlslProgram, "modern program in pass");
                    SliceTo(tokenizer, "ENDHLSL");
                    pass.HlslProgram = tokenizer.Token.ToString();
                    pass.ModernSourceKind = ShaderModernSourceKind.LegacyHlsl;
                    break;

                case "SLANGPROGRAM":
                    pass.HlslProgramStartLine = tokenizer.CurrentLine;
                    EnsureUndef(pass.HlslProgram, "modern program in pass");
                    SliceTo(tokenizer, "ENDSLANG");
                    pass.HlslProgram = tokenizer.Token.ToString();
                    pass.ModernSourceKind = ShaderModernSourceKind.Slang;
                    break;

                default:
                    throw new ParseException("pass", $"unknown pass token: {tokenizer.Token}");
            }
        }

        if (pass.GlslProgram == null && pass.HlslProgram == null)
            throw new ParseException("pass", "pass does not contain a GLSLPROGRAM, SLANGPROGRAM, or legacy HLSLPROGRAM");

        return pass;
    }

    private static (Dictionary<string, string>, Dictionary<string, int>) ParseTags(Tokenizer<ShaderToken> tokenizer)
    {
        var tags = new Dictionary<string, string>();
        var tagSortOffsets = new Dictionary<string, int>();
        ExpectToken("tags", tokenizer, ShaderToken.OpenCurlBrace);

        //while (_tokenizer.MoveNext() && _tokenizer.TokenType != TokenType.CloseBrace)
        while (true)
        {
            ExpectToken("tags", tokenizer, ShaderToken.Identifier);
            string key = tokenizer.ParseQuotedStringValue();

            ExpectToken("tags", tokenizer, ShaderToken.Equals);
            ExpectToken("tags", tokenizer, ShaderToken.Identifier);

            string rawValue = tokenizer.ParseQuotedStringValue();

            // Parse sort offset from value (e.g., "Transparent+1000" -> "Transparent", offset=1000)
            string value = rawValue;
            int sortOffset = 0;

            // Look for + or - followed by a number
            int plusIndex = rawValue.LastIndexOf('+');
            int minusIndex = rawValue.LastIndexOf('-');
            int offsetIndex = Maths.Max(plusIndex, minusIndex);

            if (offsetIndex > 0) // Must be after at least one character
            {
                string offsetStr = rawValue.Substring(offsetIndex);
                if (int.TryParse(offsetStr, out sortOffset))
                {
                    // Successfully parsed offset, extract base value
                    value = rawValue.Substring(0, offsetIndex);
                    tagSortOffsets[key] = sortOffset;
                }
            }

            tags[key] = value;

            // Next token should either be a comma or a closing brace
            // if it's a comma there's another tag so continue, if not break
            tokenizer.MoveNext();

            if (tokenizer.TokenType == ShaderToken.Comma)
                continue;

            if (tokenizer.TokenType == ShaderToken.CloseCurlBrace)
                break;

            throw new ParseException("tags", $"{ShaderToken.Comma} or {ShaderToken.CloseCurlBrace}", tokenizer.TokenType);
        }

        return (tags, tagSortOffsets);
    }

    /// <summary>
    /// Parses the blend state of a pass. Supports XEngine presets (<c>Blend Alpha</c>), block form
    /// (<c>Blend { Src One Dst Zero SrcAlpha One DstAlpha One Mode Add ModeAlpha Max }</c>),
    /// Unity's <c>Blend SrcFactor DstFactor</c>, and Unity's separate alpha syntax
    /// <c>Blend SrcFactor DstFactor, SrcFactorA DstFactorA</c>, with literals or float property refs.
    /// </summary>
    private static void ParseBlendState(Tokenizer<ShaderToken> tokenizer, ParsedPass pass)
    {
        ref RasterizerState state = ref pass.State;

        // Enable blending by default
        state.DoBlend = true;

        if (!tokenizer.MoveNext() || tokenizer.TokenType == ShaderToken.OpenCurlBrace)
        {
            while (tokenizer.MoveNext() && tokenizer.TokenType != ShaderToken.CloseCurlBrace)
            {
                string key = tokenizer.Token.ToString();

                switch (key)
                {
                    case "Src":
                        ExpectToken("blend state", tokenizer, ShaderToken.Identifier);
                        state.BlendSrc = EnumParse<RasterizerState.Blending>(tokenizer.Token.ToString(), "Src blend factor");
                        break;

                    case "Dst":
                        ExpectToken("blend state", tokenizer, ShaderToken.Identifier);
                        state.BlendDst = EnumParse<RasterizerState.Blending>(tokenizer.Token.ToString(), "Dst blend factor");
                        break;

                    case "SrcAlpha":
                        ExpectToken("blend state", tokenizer, ShaderToken.Identifier);
                        state.BlendSrcAlpha = EnumParse<RasterizerState.Blending>(tokenizer.Token.ToString(), "SrcAlpha blend factor");
                        break;

                    case "DstAlpha":
                        ExpectToken("blend state", tokenizer, ShaderToken.Identifier);
                        state.BlendDstAlpha = EnumParse<RasterizerState.Blending>(tokenizer.Token.ToString(), "DstAlpha blend factor");
                        break;

                    case "Mode":
                        ExpectToken("blend state", tokenizer, ShaderToken.Identifier);
                        state.Blend = ParseBlendMode(tokenizer.Token.ToString());
                        break;

                    case "ModeAlpha":
                        ExpectToken("blend state", tokenizer, ShaderToken.Identifier);
                        state.BlendAlpha = ParseBlendMode(tokenizer.Token.ToString());
                        break;

                    default:
                        throw new ParseException("blend state", $"unknown blend key: {key}");
                }
            }

            return;
        }

        string preset = tokenizer.Token.ToString();

        if (preset.Equals("Additive", StringComparison.OrdinalIgnoreCase))
        {
            state.BlendSrc = RasterizerState.Blending.One;
            state.BlendDst = RasterizerState.Blending.One;
            state.Blend = RasterizerState.BlendMode.Add;
            state.ClearSeparateAlphaBlend();
            return;
        }

        if (preset.Equals("Alpha", StringComparison.OrdinalIgnoreCase))
        {
            // Standard Porter-Duff Over: blend RGB by SrcAlpha/OneMinusSrcAlpha while keeping
            // destination alpha monotonically non-decreasing (One/OneMinusSrcAlpha) so semi-transparent
            // edges never punch alpha holes into opaque render targets.
            state.BlendSrc = RasterizerState.Blending.SrcAlpha;
            state.BlendDst = RasterizerState.Blending.OneMinusSrcAlpha;
            state.BlendSrcAlpha = RasterizerState.Blending.One;
            state.BlendDstAlpha = RasterizerState.Blending.OneMinusSrcAlpha;
            state.Blend = RasterizerState.BlendMode.Add;
            state.BlendAlpha = RasterizerState.BlendMode.Add;
            return;
        }

        if (preset.Equals("Override", StringComparison.OrdinalIgnoreCase))
        {
            state.BlendSrc = RasterizerState.Blending.One;
            state.BlendDst = RasterizerState.Blending.Zero;
            state.Blend = RasterizerState.BlendMode.Add;
            state.ClearSeparateAlphaBlend();
            return;
        }

        if (preset.Equals("Off", StringComparison.OrdinalIgnoreCase))
        {
            state.DoBlend = false;
            state.ClearSeparateAlphaBlend();
            return;
        }

        ReadBlendFactor(tokenizer, pass, source: true, alpha: false);
        tokenizer.MoveNext();
        ReadBlendFactor(tokenizer, pass, source: false, alpha: false);

        if (TryConsumeComma(tokenizer))
        {
            tokenizer.MoveNext();
            ReadBlendFactor(tokenizer, pass, source: true, alpha: true);
            tokenizer.MoveNext();
            ReadBlendFactor(tokenizer, pass, source: false, alpha: true);
        }
    }

    /// <summary>Parses Unity's <c>BlendOp ColorOp</c> or <c>BlendOp ColorOp, AlphaOp</c> directive,
    /// accepting standard/Unity names (<c>Add</c>, <c>Sub</c>/<c>Subtract</c>, <c>RevSub</c>/<c>ReverseSubtract</c>,
    /// <c>Min</c>, <c>Max</c>) or material property references (<c>[_BlendOp]</c>).</summary>
    private static void ParseBlendOp(Tokenizer<ShaderToken> tokenizer, ParsedPass pass)
    {
        tokenizer.MoveNext();
        ReadBlendOp(tokenizer, pass, alpha: false);

        if (TryConsumeComma(tokenizer))
        {
            tokenizer.MoveNext();
            ReadBlendOp(tokenizer, pass, alpha: true);
        }
    }

    private static void ReadBlendOp(Tokenizer<ShaderToken> tokenizer, ParsedPass pass, bool alpha)
    {
        if (tokenizer.TokenType == ShaderToken.OpenSquareBrace)
        {
            ExpectToken("blend op", tokenizer, ShaderToken.Identifier);
            if (alpha) pass.BlendOpAlphaProperty = tokenizer.Token.ToString();
            else pass.BlendOpProperty = tokenizer.Token.ToString();
            ExpectToken("blend op", tokenizer, ShaderToken.CloseSquareBrace);
            return;
        }

        RasterizerState.BlendMode op = ParseBlendMode(tokenizer.Token.ToString());
        if (alpha) pass.State.BlendAlpha = op;
        else pass.State.Blend = op;
    }

    private static RasterizerState.BlendMode ParseBlendMode(string raw)
    {
        if (raw.Equals("Sub", StringComparison.OrdinalIgnoreCase))
            return RasterizerState.BlendMode.Subtract;
        if (raw.Equals("RevSub", StringComparison.OrdinalIgnoreCase))
            return RasterizerState.BlendMode.ReverseSubtract;
        return EnumParse<RasterizerState.BlendMode>(raw, "blend mode");
    }

    /// <summary>Consumes a comma if the next non-whitespace character in the input stream is <c>,</c>
    /// without disturbing the tokenizer when the next token belongs to another pass directive.</summary>
    private static bool TryConsumeComma(Tokenizer<ShaderToken> tokenizer)
    {
        ReadOnlySpan<char> input = tokenizer.Input.Span;
        int p = tokenizer.InputPosition;
        while (p < input.Length && (input[p] == ' ' || input[p] == '\t' || input[p] == '\r' || input[p] == '\n'))
            p++;
        if (p < input.Length && input[p] == ',')
        {
            tokenizer.MoveNext();
            return true;
        }
        return false;
    }

    /// <summary>Reads one blend factor at the tokenizer's current token: a BlendMode name, or a material
    /// property reference in square brackets that the pipeline reads from each material.</summary>
    private static void ReadBlendFactor(Tokenizer<ShaderToken> tokenizer, ParsedPass pass, bool source, bool alpha)
    {
        if (tokenizer.TokenType == ShaderToken.OpenSquareBrace)
        {
            ExpectToken("blend factor", tokenizer, ShaderToken.Identifier);
            string prop = tokenizer.Token.ToString();
            if (alpha)
            {
                if (source) pass.BlendSrcAlphaProperty = prop;
                else pass.BlendDstAlphaProperty = prop;
            }
            else
            {
                if (source) pass.BlendSrcProperty = prop;
                else pass.BlendDstProperty = prop;
            }
            ExpectToken("blend factor", tokenizer, ShaderToken.CloseSquareBrace);
            return;
        }

        RasterizerState.Blending factor = EnumParse<RasterizerState.Blending>(tokenizer.Token.ToString(), "blend factor");
        if (alpha)
        {
            if (source) pass.State.BlendSrcAlpha = factor;
            else pass.State.BlendDstAlpha = factor;
        }
        else
        {
            if (source) pass.State.BlendSrc = factor;
            else pass.State.BlendDst = factor;
        }
    }

    /// <summary>Reads the value after a render-state key such as <c>Cull</c>. A bracket opens a material
    /// property reference (<c>Cull [_Cull]</c>, Unity's property-bound render state) and yields the property
    /// name; otherwise the tokenizer is left on the literal and this returns false.</summary>
    private static bool TryReadPropertyReference(Tokenizer<ShaderToken> tokenizer, out string property)
    {
        property = "";
        tokenizer.MoveNext();
        if (tokenizer.TokenType != ShaderToken.OpenSquareBrace) return false;

        ExpectToken("property reference", tokenizer, ShaderToken.Identifier);
        property = tokenizer.Token.ToString();
        ExpectToken("property reference", tokenizer, ShaderToken.CloseSquareBrace);
        return true;
    }

    /// <summary>Matches the property references in a pass's render state with the shader's Properties block
    /// and records each property's default. A reference to a property that is not a float fails the parse.</summary>
    private static bool BindStateProperties(ShaderPass pass, ParsedPass parsed, List<ShaderProperty>? properties, string sourceFilePath)
    {
        return Bind(ShaderPassStateKey.Cull, parsed.CullProperty)
            && Bind(ShaderPassStateKey.DepthWrite, parsed.DepthWriteProperty)
            && Bind(ShaderPassStateKey.DepthTest, parsed.DepthTestProperty)
            && Bind(ShaderPassStateKey.BlendSrc, parsed.BlendSrcProperty)
            && Bind(ShaderPassStateKey.BlendDst, parsed.BlendDstProperty)
            && Bind(ShaderPassStateKey.BlendSrcAlpha, parsed.BlendSrcAlphaProperty)
            && Bind(ShaderPassStateKey.BlendDstAlpha, parsed.BlendDstAlphaProperty)
            && Bind(ShaderPassStateKey.BlendOp, parsed.BlendOpProperty)
            && Bind(ShaderPassStateKey.BlendOpAlpha, parsed.BlendOpAlphaProperty)
            && Bind(ShaderPassStateKey.StencilRef, parsed.StencilRefProperty)
            && Bind(ShaderPassStateKey.StencilComp, parsed.StencilCompProperty)
            && Bind(ShaderPassStateKey.StencilPassOp, parsed.StencilPassOpProperty)
            && Bind(ShaderPassStateKey.StencilFailOp, parsed.StencilFailOpProperty)
            && Bind(ShaderPassStateKey.StencilZFailOp, parsed.StencilZFailOpProperty)
            && Bind(ShaderPassStateKey.StencilReadMask, parsed.StencilReadMaskProperty)
            && Bind(ShaderPassStateKey.StencilWriteMask, parsed.StencilWriteMaskProperty)
            && Bind(ShaderPassStateKey.ColorMask, parsed.ColorMaskProperty);

        bool Bind(ShaderPassStateKey key, string? name)
        {
            if (name == null) return true;

            ShaderProperty? property = null;
            if (properties != null)
                for (int i = 0; i < properties.Count; i++)
                    if (properties[i].Name == name)
                    {
                        property = properties[i];
                        break;
                    }

            if (property == null || (property.PropertyType != ShaderPropertyType.Float && property.PropertyType != ShaderPropertyType.Int))
            {
                LogCompilationError(sourceFilePath,
                    $"Pass '{parsed.Name}' binds its render state to '{name}', which is not a float or int property of this shader.",
                    parsed.Line, 0);
                return false;
            }

            pass.BindStateProperty(key, name,
                property.PropertyType == ShaderPropertyType.Float ? (float)property : (int)property);
            return true;
        }
    }

    /// <summary>
    /// Parses a Stencil block: <c>Stencil { Ref 1 Comp Equal Pass Replace Fail Keep ZFail Keep ReadMask 255 WriteMask 255 }</c>
    /// All keys are optional; unspecified values keep their defaults. Any value may instead be a material
    /// property reference (<c>Ref [_Stencil] Comp [_StencilComp]</c>), the way Unity binds UI mask state.
    /// </summary>
    private static void ParseStencilState(Tokenizer<ShaderToken> tokenizer, ParsedPass pass)
    {
        ref RasterizerState state = ref pass.State;
        state.StencilEnabled = true;

        // Expect opening brace
        ExpectToken("stencil", tokenizer, ShaderToken.OpenCurlBrace);

        while (tokenizer.MoveNext() && tokenizer.TokenType != ShaderToken.CloseCurlBrace)
        {
            string key = tokenizer.Token.ToString();

            switch (key)
            {
                case "Ref":
                    if (TryReadPropertyReference(tokenizer, out string refProperty)) pass.StencilRefProperty = refProperty;
                    else state.StencilRef = int.Parse(tokenizer.Token.ToString());
                    break;

                case "Comp":
                    if (TryReadPropertyReference(tokenizer, out string compProperty)) pass.StencilCompProperty = compProperty;
                    else state.StencilFunc = EnumParse<RasterizerState.StencilFunction>(tokenizer.Token.ToString(), "stencil comparison");
                    break;

                case "Pass":
                    if (TryReadPropertyReference(tokenizer, out string passProperty)) pass.StencilPassOpProperty = passProperty;
                    else state.StencilPassOp = EnumParse<RasterizerState.StencilOp>(tokenizer.Token.ToString(), "stencil pass op");
                    break;

                case "Fail":
                    if (TryReadPropertyReference(tokenizer, out string failProperty)) pass.StencilFailOpProperty = failProperty;
                    else state.StencilFailOp = EnumParse<RasterizerState.StencilOp>(tokenizer.Token.ToString(), "stencil fail op");
                    break;

                case "ZFail":
                    if (TryReadPropertyReference(tokenizer, out string zFailProperty)) pass.StencilZFailOpProperty = zFailProperty;
                    else state.StencilZFailOp = EnumParse<RasterizerState.StencilOp>(tokenizer.Token.ToString(), "stencil zfail op");
                    break;

                case "ReadMask":
                    if (TryReadPropertyReference(tokenizer, out string readMaskProperty)) pass.StencilReadMaskProperty = readMaskProperty;
                    else state.StencilReadMask = int.Parse(tokenizer.Token.ToString());
                    break;

                case "WriteMask":
                    if (TryReadPropertyReference(tokenizer, out string writeMaskProperty)) pass.StencilWriteMaskProperty = writeMaskProperty;
                    else state.StencilWriteMask = int.Parse(tokenizer.Token.ToString());
                    break;

                default:
                    throw new ParseException("stencil state", $"unknown stencil key: {key}");
            }
        }
    }

    private static RasterizerState.PolyFace ParseCullMode(string cullMode)
    {
        if (cullMode.Equals("Off", StringComparison.OrdinalIgnoreCase))
            return RasterizerState.PolyFace.None;

        return EnumParse<RasterizerState.PolyFace>(cullMode, "cull mode", "Off");
    }

    private static void ExpectToken(string type, Tokenizer<ShaderToken> tokenizer, ShaderToken expectedType)
    {
        tokenizer.MoveNext();

        if (tokenizer.TokenType != expectedType)
            throw new ParseException(type, expectedType, $"{tokenizer.TokenType} ('{tokenizer.Token}')");
    }


    public static bool SliceTo(Tokenizer tokenizer, string token)
    {
        int startPos = tokenizer.InputPosition;

        while (tokenizer.MoveNext())
        {
            if (tokenizer.Token.ToString().Equals(token, StringComparison.Ordinal))
            {
                tokenizer.TokenMemory = tokenizer.Input.Slice(startPos, tokenizer.InputPosition - tokenizer.Token.Length - startPos);

                return true;
            }
        }
        return false;
    }


    private static void EnsureUndef(object? value, string property)
    {
        if (value != null)
            throw new ParseException(property, $"redefinition of {property}");
    }


    private static T EnumParse<T>(ReadOnlySpan<char> text, string fieldName, params string[] extraValues) where T : struct, Enum
    {
        if (Enum.TryParse(text, true, out T value))
            return value;

        List<string> values = [.. Enum.GetNames<T>()];
        values.AddRange(extraValues);

        throw new ParseException(fieldName, $"unknown value '{text.ToString()}' (possible values: [{string.Join(", ", values)}])");
    }

    private static float DoubleParse(ReadOnlySpan<char> text, string fieldName)
    {
        try
        {
            return float.Parse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            throw new ParseException(fieldName, $"incorrect format. Attempted to parse '{text.ToString()}' as a number");
        }
        catch (OverflowException)
        {
            throw new ParseException(fieldName, $"value is too large. Attempted to parse '{text.ToString()}'");
        }
    }

    private static int IntParse(ReadOnlySpan<char> text, string fieldName)
    {
        try
        {
            return int.Parse(text, NumberStyles.Integer | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            throw new ParseException(fieldName, $"incorrect format. Attempted to parse '{text.ToString()}' as an integer");
        }
        catch (OverflowException)
        {
            throw new ParseException(fieldName, $"value is too large. Attempted to parse '{text.ToString()}'");
        }
    }


    private static float[] VectorParse(Tokenizer<ShaderToken> tokenizer, int dimensions)
    {
        ExpectToken("vector", tokenizer, ShaderToken.OpenParen);

        float[] vector = new float[dimensions];
        int count = 0;

        while (tokenizer.MoveNext() && tokenizer.TokenType != ShaderToken.CloseParen)
        {
            try
            {
                vector[count] = DoubleParse(tokenizer.Token, $"vector element at index {count}");
            }
            catch (ParseException ex)
            {
                throw new ParseException("vector", $"failed to parse element {count} of {dimensions}-dimensional vector. {ex.Message}");
            }

            if (count != dimensions - 1)
                ExpectToken("vector", tokenizer, ShaderToken.Comma);

            if (count >= dimensions)
                throw new ParseException("vector", $"too many elements: expected {dimensions}, got {count + 1}+");

            count++;
        }

        if (count < dimensions - 1)
            throw new ParseException("vector", $"not enough elements: expected {dimensions}, got {count}");

        return vector;
    }


    private static Texture2D Texture2DParse(string texture)
    {
        return texture switch
        {
            "white" => Texture2D.LoadDefault(DefaultTexture.White),
            "gray" or "grey" => Texture2D.LoadDefault(DefaultTexture.Gray18),
            "grid" => Texture2D.LoadDefault(DefaultTexture.Grid),
            "black" or "emission" => Texture2D.LoadDefault(DefaultTexture.Emission),
            "normal" => Texture2D.LoadDefault(DefaultTexture.Normal),
            "surface" => Texture2D.LoadDefault(DefaultTexture.Surface),
            "noise" => Texture2D.LoadDefault(DefaultTexture.Noise),
            _ => throw new ParseException("texture 2d", $"unknown texture default: {texture}")
        };
    }


    private static Texture3D Texture3DParse(string texture)
    {
        return texture switch
        {
            "white" => Texture3D.White,
            _ => throw new ParseException("texture 3d", $"unknown texture default: {texture}")
        };
    }

    private static Texture2DArray Texture2DArrayParse(string texture)
    {
        return texture switch
        {
            "white" => Texture2DArray.White,
            _ => throw new ParseException("texture 2d array", $"unknown texture default: {texture}")
        };
    }

    private static Cubemap TextureCubeParse(string texture)
    {
        return texture.ToLowerInvariant() switch
        {
            "" or "white" => Cubemap.White,
            "black" => Cubemap.Black,
            "gray" or "grey" => Cubemap.Gray,
            _ => throw new ParseException("texture cube", $"unknown cubemap default: {texture}")
        };
    }

    private static bool BoolParse(ReadOnlySpan<char> text, string fieldName)
    {
        text = text.Trim();

        if (text.Equals("on", StringComparison.OrdinalIgnoreCase))
            return true;

        if (text.Equals("off", StringComparison.OrdinalIgnoreCase))
            return false;

        throw new ParseException(fieldName, $"incorrect format. Attempted to parse '{text.ToString()}' as boolean (expected 'On' or 'Off')");
    }

    public class ParsedPass
    {
        public int Line;
        public string Name = "";

        public Dictionary<string, string>? Tags = null;
        public Dictionary<string, int>? TagSortOffsets = null;
        public RasterizerState State = new();

        // Render-state keys bound to material properties (Cull [_Cull] and the like); null when literal.
        public string? CullProperty;
        public string? DepthWriteProperty;
        public string? DepthTestProperty;
        public string? BlendSrcProperty;
        public string? BlendDstProperty;
        public string? BlendSrcAlphaProperty;
        public string? BlendDstAlphaProperty;
        public string? BlendOpProperty;
        public string? BlendOpAlphaProperty;
        public string? StencilRefProperty;
        public string? StencilCompProperty;
        public string? StencilPassOpProperty;
        public string? StencilFailOpProperty;
        public string? StencilZFailOpProperty;
        public string? StencilReadMaskProperty;
        public string? StencilWriteMaskProperty;
        public string? ColorMaskProperty;

        public int ProgramStartLine;
        public int ProgramLines;
        /// <summary>Legacy alias for <see cref="GlslProgram"/>.</summary>
        public string? Program;

        public int GlslProgramStartLine;
        public string? GlslProgram;

        public int HlslProgramStartLine;
        public string? HlslProgram;
        public ShaderModernSourceKind ModernSourceKind;

        public string? GrabTextureName = null;
        public string? GrabDepthTextureName = null;
    }

    public struct EntryPoint(ShaderStages stages, string name)
    {
        public ShaderStages Stage = stages;
        public string Name = name;
    }

    private static string? ResolveEmbeddedIncludePath(string sourceFilePath, string relativePath)
    {
        string sourceDir = Path.GetDirectoryName(sourceFilePath) ?? "";
        return Path.Combine(sourceDir, relativePath).Replace('\\', '/');
    }

    /// <summary>
    /// Extract Shared/Vertex/Fragment sections, resolve <c>#include</c> with the given
    /// extension (<c>.glsl</c> or <c>.hlsl</c>), and return combined stage sources.
    /// </summary>
    private static bool TryBuildStageSources(
        string sourceFilePath,
        string program,
        int programStartLine,
        int passLine,
        string passName,
        string includeExtension,
        Func<string, string?>? includeResolver,
        out string vertexShader,
        out string fragmentShader,
        out string computeShader)
    {
        vertexShader = "";
        fragmentShader = "";
        computeShader = "";

        if (!ExtractShaderSections(sourceFilePath, program, programStartLine,
                out string sharedCode, out string vertexCode, out string fragmentCode, out string computeCode))
        {
            return false;
        }

        vertexShader = string.IsNullOrEmpty(vertexCode) ? "" : sharedCode + "\n" + vertexCode;
        fragmentShader = string.IsNullOrEmpty(fragmentCode) ? "" : sharedCode + "\n" + fragmentCode;
        computeShader = string.IsNullOrEmpty(computeCode) ? "" : sharedCode + "\n" + computeCode;

        string ResolveInclude(string includeTarget)
        {
            string relativePath = includeTarget + includeExtension;
            string? includeContent = includeResolver != null
                ? ResolveWithCustomResolver(relativePath)
                : ResolveFromFileSystem(relativePath);

            if (includeContent == null)
                return string.Empty;

            return ExpandIncludes($"\n{RemoveBom(includeContent)}\n", ResolveInclude);
        }

        string? ResolveWithCustomResolver(string relativePath)
        {
            string? resolvedPath = ResolveEmbeddedIncludePath(sourceFilePath, relativePath);
            if (resolvedPath == null)
            {
                LogCompilationError(sourceFilePath, $"Failed to Import Shader. Include not found: {relativePath}", passLine, 0);
                return null;
            }

            string? content = includeResolver!(resolvedPath);
            if (content == null && !string.Equals(resolvedPath, relativePath, StringComparison.Ordinal))
                content = includeResolver(relativePath);
            if (content == null)
                LogCompilationError(sourceFilePath, $"Failed to Import Shader. Include not found: {resolvedPath}", passLine, 0);

            return content;
        }

        string? ResolveFromFileSystem(string relativePath)
        {
            string absolutePath = Path.GetFullPath(Path.Combine(new FileInfo(sourceFilePath).Directory!.FullName, relativePath));
            if (!File.Exists(absolutePath))
            {
                LogCompilationError(sourceFilePath, $"Failed to Import Shader. Include not found: {absolutePath}", passLine, 0);
                return null;
            }

            return File.ReadAllText(absolutePath);
        }

        vertexShader = string.IsNullOrEmpty(vertexShader) ? vertexShader : ExpandIncludes(vertexShader, ResolveInclude);
        fragmentShader = string.IsNullOrEmpty(fragmentShader) ? fragmentShader : ExpandIncludes(fragmentShader, ResolveInclude);
        computeShader = string.IsNullOrEmpty(computeShader) ? computeShader : ExpandIncludes(computeShader, ResolveInclude);

        bool hasCompute = !string.IsNullOrEmpty(computeShader);
        if (!hasCompute && string.IsNullOrEmpty(vertexShader))
        {
            LogCompilationError(sourceFilePath, "Failed to compile shader pass of " + passName + ". Vertex Shader is null or empty.", passLine, 0);
            return false;
        }

        if (!hasCompute && string.IsNullOrEmpty(fragmentShader))
        {
            LogCompilationError(sourceFilePath, "Failed to compile shader pass of " + passName + ". Fragment Shader is null or empty.", passLine, 0);
            return false;
        }

        return true;
    }

    internal class ParseException : Exception
    {
        public ParseException(string type, object message) :
            base($"Error parsing {type}: {message}")
        { }

        public ParseException(string type, object expected, object found) :
            base($"Error parsing {type}: expected {expected}, found {found}.")
        { }
    }
}
