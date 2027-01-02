// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;

using XEngine.Echo;
using XEngine.Scribe;

namespace XEngine.Runtime.Resources;

/// <summary>Single glyph entry in an AngelCode BMFont or custom sprite bitmap font.</summary>
public readonly struct BitmapGlyph
{
    public readonly int Id;
    public readonly float X;
    public readonly float Y;
    public readonly float Width;
    public readonly float Height;
    public readonly float XOffset;
    public readonly float YOffset;
    public readonly float XAdvance;
    public readonly int Page;

    public BitmapGlyph(int id, float x, float y, float width, float height,
        float xOffset, float yOffset, float xAdvance, int page = 0)
    {
        Id = id;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        XOffset = xOffset;
        YOffset = yOffset;
        XAdvance = xAdvance;
        Page = page;
    }
}

/// <summary>
/// Parsed bitmap font metrics, glyph map, and kerning table supporting AngelCode BMFont
/// (text and XML <c>.fnt</c>) and programmatic sprite-font tables (e.g. NGUI bitmap fonts).
/// </summary>
public sealed class BitmapFontData
{
    public string FaceName = string.Empty;
    public float Size = 32f;
    public float LineHeight = 32f;
    public float Base = 26f;
    public float ScaleW = 256f;
    public float ScaleH = 256f;
    public readonly Dictionary<int, BitmapGlyph> Glyphs = new();
    public readonly Dictionary<long, float> Kernings = new();
    public readonly List<string> PageFiles = new();

    public bool TryGetGlyph(int codepoint, out BitmapGlyph glyph)
        => Glyphs.TryGetValue(codepoint, out glyph);

    public float GetKerning(int first, int second)
    {
        long key = ((long)first << 32) | (uint)second;
        return Kernings.TryGetValue(key, out float amount) ? amount : 0f;
    }

    public void AddKerning(int first, int second, float amount)
    {
        long key = ((long)first << 32) | (uint)second;
        Kernings[key] = amount;
    }

    /// <summary>Parses an AngelCode BMFont text or XML <c>.fnt</c> payload.</summary>
    public static BitmapFontData Parse(string content)
    {
        var data = new BitmapFontData();
        if (string.IsNullOrWhiteSpace(content))
            return data;

        ReadOnlySpan<char> trimmed = content.AsSpan().TrimStart();
        if (trimmed.Length > 0 && trimmed[0] == '<')
        {
            ParseXml(content, data);
            return data;
        }

        ParseText(content, data);
        return data;
    }

    /// <summary>
    /// Lightweight zero-dependency AngelCode BMFont XML parser. Avoids pulling System.Private.Xml
    /// (~1,600 methods + DTD resources) into trimmed and NativeAOT players.
    /// </summary>
    private static void ParseXml(string xml, BitmapFontData data)
    {
        var kv = new Dictionary<string, string>(16, StringComparer.OrdinalIgnoreCase);
        ReadOnlySpan<char> span = xml.AsSpan();
        int i = 0;
        while (i < span.Length)
        {
            int lt = span.Slice(i).IndexOf('<');
            if (lt < 0) break;
            i += lt + 1;
            if (i >= span.Length) break;

            // Skip XML comments <!-- ... -->
            if (span.Slice(i).StartsWith("!--", StringComparison.Ordinal))
            {
                int commentEnd = span.Slice(i + 3).IndexOf("-->", StringComparison.Ordinal);
                if (commentEnd < 0) break;
                i += 3 + commentEnd + 3;
                continue;
            }

            // Skip processing instructions <?...?>, closing tags </...>, and declarations <!...>
            char first = span[i];
            if (first == '?' || first == '/' || first == '!')
            {
                int gt = span.Slice(i).IndexOf('>');
                if (gt < 0) break;
                i += gt + 1;
                continue;
            }

            int tagStart = i;
            while (i < span.Length && !char.IsWhiteSpace(span[i]) && span[i] != '>' && span[i] != '/')
                i++;
            string tag = span.Slice(tagStart, i - tagStart).ToString();

            // Find the closing '>' outside quoted attribute values
            int attrStart = i;
            char quote = '\0';
            while (i < span.Length)
            {
                char c = span[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                }
                else if (c == '"' || c == '\'')
                {
                    quote = c;
                }
                else if (c == '>')
                {
                    break;
                }
                i++;
            }

            int attrEnd = i;
            if (attrEnd > attrStart && span[attrEnd - 1] == '/')
                attrEnd--;
            if (i < span.Length && span[i] == '>')
                i++;

            if (attrEnd > attrStart)
            {
                kv.Clear();
                ParseKeyValues(span.Slice(attrStart, attrEnd - attrStart), kv, unescapeXml: true);
                ApplyTag(tag, kv, data);
            }
        }

        if (data.Size <= 0f)
            data.Size = data.LineHeight > 0f ? data.LineHeight : 32f;
    }

    private static void ParseText(string text, BitmapFontData data)
    {
        var kv = new Dictionary<string, string>(16, StringComparer.OrdinalIgnoreCase);
        int pos = 0;
        while (pos < text.Length)
        {
            int lineEnd = text.IndexOf('\n', pos);
            string line = lineEnd < 0 ? text.Substring(pos) : text.Substring(pos, lineEnd - pos);
            pos = lineEnd < 0 ? text.Length : lineEnd + 1;

            line = line.Trim();
            if (line.Length == 0) continue;

            int firstSpace = line.IndexOf(' ');
            if (firstSpace <= 0) continue;
            string tag = line.Substring(0, firstSpace);

            kv.Clear();
            ParseKeyValues(line.AsSpan(firstSpace + 1), kv, unescapeXml: false);
            ApplyTag(tag, kv, data);
        }

        if (data.Size <= 0f)
            data.Size = data.LineHeight > 0f ? data.LineHeight : 32f;
    }

    private static void ApplyTag(string tag, Dictionary<string, string> kv, BitmapFontData data)
    {
        if (tag.Equals("info", StringComparison.OrdinalIgnoreCase))
        {
            if (kv.TryGetValue("face", out string? face)) data.FaceName = face;
            if (kv.TryGetValue("size", out string? sizeStr)) data.Size = MathF.Abs(ParseFloat(sizeStr, data.Size));
        }
        else if (tag.Equals("common", StringComparison.OrdinalIgnoreCase))
        {
            if (kv.TryGetValue("lineHeight", out string? lh)) data.LineHeight = ParseFloat(lh, data.Size);
            if (kv.TryGetValue("base", out string? b)) data.Base = ParseFloat(b, data.LineHeight * 0.8f);
            if (kv.TryGetValue("scaleW", out string? sw)) data.ScaleW = MathF.Max(1f, ParseFloat(sw, 256f));
            if (kv.TryGetValue("scaleH", out string? sh)) data.ScaleH = MathF.Max(1f, ParseFloat(sh, 256f));
        }
        else if (tag.Equals("page", StringComparison.OrdinalIgnoreCase))
        {
            if (kv.TryGetValue("file", out string? file) && !string.IsNullOrEmpty(file))
                data.PageFiles.Add(file);
        }
        else if (tag.Equals("char", StringComparison.OrdinalIgnoreCase))
        {
            int id = kv.TryGetValue("id", out string? idStr) ? ParseInt(idStr, -1) : -1;
            if (id < 0) return;
            var glyph = new BitmapGlyph(
                id,
                kv.TryGetValue("x", out string? x) ? ParseFloat(x, 0f) : 0f,
                kv.TryGetValue("y", out string? y) ? ParseFloat(y, 0f) : 0f,
                kv.TryGetValue("width", out string? w) ? ParseFloat(w, 0f) : 0f,
                kv.TryGetValue("height", out string? h) ? ParseFloat(h, 0f) : 0f,
                kv.TryGetValue("xoffset", out string? xo) ? ParseFloat(xo, 0f) : 0f,
                kv.TryGetValue("yoffset", out string? yo) ? ParseFloat(yo, 0f) : 0f,
                kv.TryGetValue("xadvance", out string? xa) ? ParseFloat(xa, 0f) : 0f,
                kv.TryGetValue("page", out string? pg) ? ParseInt(pg, 0) : 0);
            data.Glyphs[id] = glyph;
        }
        else if (tag.Equals("kerning", StringComparison.OrdinalIgnoreCase))
        {
            int first = kv.TryGetValue("first", out string? f) ? ParseInt(f, -1) : -1;
            int second = kv.TryGetValue("second", out string? s) ? ParseInt(s, -1) : -1;
            float amount = kv.TryGetValue("amount", out string? a) ? ParseFloat(a, 0f) : 0f;
            if (first >= 0 && second >= 0)
                data.AddKerning(first, second, amount);
        }
    }

    private static void ParseKeyValues(ReadOnlySpan<char> span, Dictionary<string, string> dst, bool unescapeXml)
    {
        int i = 0;
        while (i < span.Length)
        {
            while (i < span.Length && char.IsWhiteSpace(span[i])) i++;
            if (i >= span.Length) break;

            int keyStart = i;
            while (i < span.Length && span[i] != '=' && !char.IsWhiteSpace(span[i])) i++;
            if (i >= span.Length || span[i] != '=')
            {
                while (i < span.Length && !char.IsWhiteSpace(span[i])) i++;
                continue;
            }
            string key = span.Slice(keyStart, i - keyStart).ToString();
            i++; // skip '='
            while (i < span.Length && char.IsWhiteSpace(span[i])) i++;

            string value;
            if (i < span.Length && (span[i] == '"' || span[i] == '\''))
            {
                char quote = span[i++];
                int valStart = i;
                while (i < span.Length && span[i] != quote) i++;
                value = span.Slice(valStart, i - valStart).ToString();
                if (i < span.Length) i++;
            }
            else
            {
                int valStart = i;
                while (i < span.Length && !char.IsWhiteSpace(span[i])) i++;
                value = span.Slice(valStart, i - valStart).ToString();
            }
            if (unescapeXml && value.IndexOf('&') >= 0)
            {
                value = value
                    .Replace("&quot;", "\"", StringComparison.Ordinal)
                    .Replace("&apos;", "'", StringComparison.Ordinal)
                    .Replace("&lt;", "<", StringComparison.Ordinal)
                    .Replace("&gt;", ">", StringComparison.Ordinal)
                    .Replace("&amp;", "&", StringComparison.Ordinal);
            }
            dst[key] = value;
        }
    }

    private static float ParseFloat(string? s, float fallback)
        => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;

    private static int ParseInt(string? s, int fallback)
        => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;
}

/// <summary>
/// A font asset wrapping either a TrueType/OpenType font (Scribe SDF) or a Bitmap Font
/// (AngelCode BMFont <c>.fnt</c> / custom sprite-font atlas).
/// </summary>
public sealed class FontAsset : EngineObject
{
    /// <summary>Raw font file bytes (TTF or OTF). Serialized with the asset.</summary>
    [SerializeField]
    private byte[] _fontData = [];

    /// <summary>Optional BMFont text/XML descriptor for bitmap fonts.</summary>
    [SerializeField]
    private string _bitmapFontText = string.Empty;

    /// <summary>Atlas page texture references for bitmap fonts.</summary>
    [SerializeField]
    private AssetRef<Texture2D>[] _bitmapPages = [];

    [SerializeIgnore]
    private FontFile? _fontFile;

    [SerializeIgnore]
    private BitmapFontData? _bitmapFont;

    [SerializeIgnore]
    private Texture2D?[]? _runtimeBitmapPages;

    /// <summary>True when this asset represents a bitmap/sprite font rather than a TTF/OTF SDF font.</summary>
    public bool IsBitmapFont => _bitmapFont != null || !string.IsNullOrEmpty(_bitmapFontText);

    /// <summary>Parsed bitmap font metrics and glyph table (null for TTF/OTF fonts).</summary>
    public BitmapFontData? BitmapData
    {
        get
        {
            EnsureNotDisposed();
            if (_bitmapFont == null && !string.IsNullOrEmpty(_bitmapFontText))
                _bitmapFont = BitmapFontData.Parse(_bitmapFontText);
            return _bitmapFont;
        }
    }

    /// <summary>Resolves a bitmap font atlas page texture (runtime or asset-referenced).</summary>
    public Texture2D? GetBitmapPage(int pageIndex = 0)
    {
        if (pageIndex < 0) return null;
        if (_runtimeBitmapPages != null && pageIndex < _runtimeBitmapPages.Length && _runtimeBitmapPages[pageIndex] != null)
            return _runtimeBitmapPages[pageIndex];
        if (pageIndex < _bitmapPages.Length)
            return _bitmapPages[pageIndex].ResWeak ?? _bitmapPages[pageIndex].Res;
        return null;
    }

    /// <summary>The Scribe FontFile instance. Lazily created from raw TTF/OTF bytes (null for pure bitmap fonts).</summary>
    public FontFile FontFile
    {
        get
        {
            EnsureNotDisposed();
            if (_fontFile == null && _fontData.Length > 0)
                _fontFile = new FontFile(_fontData);
            return _fontFile!;
        }
    }

    /// <summary>Font family name (e.g. "Roboto", "Arial", or bitmap face name).</summary>
    public string FamilyName => IsBitmapFont
        ? (BitmapData?.FaceName is { Length: > 0 } face ? face : Name)
        : (FontFile?.FamilyName ?? "Unknown");

    /// <summary>Font style (Regular, Bold, Italic, etc.).</summary>
    public FontStyle Style => IsBitmapFont ? FontStyle.Regular : (FontFile?.Style ?? FontStyle.Regular);

    public FontAsset() : base("Font") { }

    public FontAsset(byte[] fontData) : base("Font")
    {
        _fontData = fontData;
        _fontFile = new FontFile(fontData);
    }

    public FontAsset(string name, byte[] fontData) : base(name)
    {
        _fontData = fontData;
        _fontFile = new FontFile(fontData);
    }

    /// <summary>Creates a runtime/serializable bitmap <see cref="FontAsset"/> from BMFont <c>.fnt</c> text/XML and page textures.</summary>
    public static FontAsset CreateBitmapFont(string name, string fntContent, Texture2D page0, params Texture2D[] extraPages)
    {
        var asset = new FontAsset { Name = string.IsNullOrEmpty(name) ? "BitmapFont" : name };
        asset._bitmapFontText = fntContent ?? string.Empty;
        asset._bitmapFont = BitmapFontData.Parse(asset._bitmapFontText);
        var pages = new Texture2D?[1 + (extraPages?.Length ?? 0)];
        var refs = new AssetRef<Texture2D>[pages.Length];
        pages[0] = page0;
        refs[0] = new AssetRef<Texture2D>(page0);
        if (extraPages != null)
        {
            for (int i = 0; i < extraPages.Length; i++)
            {
                pages[i + 1] = extraPages[i];
                refs[i + 1] = new AssetRef<Texture2D>(extraPages[i]);
            }
        }
        asset._runtimeBitmapPages = pages;
        asset._bitmapPages = refs;
        return asset;
    }

    /// <summary>Creates a programmatic bitmap <see cref="FontAsset"/> directly from a <see cref="BitmapFontData"/> table and atlas page(s).</summary>
    public static FontAsset CreateBitmapFont(string name, BitmapFontData data, params Texture2D[] pages)
    {
        var asset = new FontAsset { Name = string.IsNullOrEmpty(name) ? "BitmapFont" : name };
        asset._bitmapFont = data ?? throw new ArgumentNullException(nameof(data));
        asset._runtimeBitmapPages = pages != null ? (Texture2D?[])pages.Clone() : [];
        if (pages != null && pages.Length > 0)
        {
            asset._bitmapPages = new AssetRef<Texture2D>[pages.Length];
            for (int i = 0; i < pages.Length; i++)
                asset._bitmapPages[i] = new AssetRef<Texture2D>(pages[i]);
        }
        return asset;
    }

    /// <summary>
    /// Get the shared instance of a default embedded font. Returns the same asset across the whole
    /// app. Used as the fallback font for UI text that has no font assigned.
    /// </summary>
    public static FontAsset LoadDefault(DefaultFont font = DefaultFont.Default)
    {
        if (BuiltInAssets.Get(BuiltInAssets.GuidFor(font)) is FontAsset cached)
            return cached;
        return ParseDefault(font);
    }

    internal static FontAsset ParseDefault(DefaultFont font)
    {
        string fileName = font switch
        {
            DefaultFont.Default => "Geist-Regular.ttf",
            _ => throw new System.ArgumentException($"Unknown default font: {font}")
        };

        using System.IO.Stream stream = EmbeddedResources.GetStream($"Assets/Defaults/{fileName}");
        using var ms = new System.IO.MemoryStream();
        stream.CopyTo(ms);
        return new FontAsset(font.ToString(), ms.ToArray());
    }

    private static readonly Lazy<FontAsset?> s_systemCjkFallback = new(LoadSystemCjkFallback);
    private static readonly Lazy<Task<FontAsset?>> s_backgroundFallback =
        new(() => Task.Run(TryLoadSystemCjkFallback));

    // Overlap file I/O and Scribe's CPU-only table parsing with startup across desktop and Android.
    // On Android 15/16 this prevents the first UI text frame from synchronously probing system fonts.
    public static void PrepareSystemCjkFallback()
    {
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows() || OperatingSystem.IsAndroid()
            || Application.RuntimePlatform == ApplicationRuntimePlatform.Android
            || (OperatingSystem.IsLinux() && !RuntimeUtils.IsHarmonyOS()))
            _ = s_backgroundFallback.Value;
    }

    internal static bool SystemCjkFallbackPending =>
        s_backgroundFallback.IsValueCreated && !s_backgroundFallback.Value.IsCompleted;

    public static FontAsset? TryLoadSystemCjkFallback() => s_systemCjkFallback.Value;

    /// <summary>
    /// Fast header-only probe (&lt;= 4 KiB) detecting OpenType CFF2 variable fonts (standalone <c>OTTO</c>
    /// or inside a TrueType Collection <c>ttcf</c>), which Scribe does not support. Rejects Android 15/16's
    /// ~45 MB Noto CJK CFF2 collections in microseconds without reading the entire file into RAM.
    /// </summary>
    internal static bool IsUnsupportedCff2FontFile(string path)
    {
        try
        {
            using var fs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read);
            Span<byte> header = stackalloc byte[4096];
            int read = fs.Read(header);
            return HasCff2TableInHeader(header.Slice(0, read));
        }
        catch
        {
            return false;
        }
    }

    internal static bool HasCff2TableInHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < 12)
            return false;

        uint tag = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header);
        if (tag == 0x4F54544Fu) // 'OTTO'
            return SfntFaceHasTable(header, 0, 0x43464632u); // 'CFF2'

        if (tag == 0x74746366u) // 'ttcf'
        {
            uint numFonts = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.Slice(8, 4));
            int facesToCheck = (int)Math.Min(numFonts, 8u);
            for (int i = 0; i < facesToCheck; i++)
            {
                int offsetPos = 12 + i * 4;
                if (offsetPos + 4 > header.Length)
                    break;
                uint faceOffset = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.Slice(offsetPos, 4));
                if (faceOffset <= (uint)header.Length - 12 &&
                    SfntFaceHasTable(header, (int)faceOffset, 0x43464632u))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool SfntFaceHasTable(ReadOnlySpan<byte> data, int faceOffset, uint tableTag)
    {
        if (faceOffset < 0 || faceOffset + 12 > data.Length)
            return false;
        uint sfntTag = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.Slice(faceOffset, 4));
        if (sfntTag != 0x4F54544Fu) // CFF2 only lives in OpenType 'OTTO' outlines
            return false;
        ushort numTables = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(data.Slice(faceOffset + 4, 2));
        int tableBase = faceOffset + 12;
        for (int i = 0; i < numTables; i++)
        {
            int entryPos = tableBase + i * 16;
            if (entryPos + 4 > data.Length)
                break;
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.Slice(entryPos, 4)) == tableTag)
                return true;
        }
        return false;
    }

    private static FontAsset? LoadSystemCjkFallback()
    {
        foreach (string path in EnumerateSystemCjkFontPaths())
        {
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
                continue;
            if (IsUnsupportedCff2FontFile(path))
                continue;
            try
            {
                byte[] bytes = System.IO.File.ReadAllBytes(path);
                if (bytes.Length < 64) continue;
                var asset = new FontAsset(System.IO.Path.GetFileNameWithoutExtension(path), bytes);
                if (asset.FontFile.FindGlyphIndex('中') > 0)
                {
                    return asset;
                }
            }
            catch
            {
                // Skip unreadable or unsupported system font files.
            }
        }

        return null;
    }

    private static System.Collections.Generic.IEnumerable<string> EnumerateSystemCjkFontPaths() =>
        SystemCjkFontPaths(
            System.OperatingSystem.IsWindows(),
            System.OperatingSystem.IsMacOS(),
            RuntimeUtils.IsAndroid() || Application.RuntimePlatform == ApplicationRuntimePlatform.Android,
            RuntimeUtils.IsHarmonyOS());

    /// <summary>
    /// Candidate system CJK faces per platform, best first. <paramref name="android"/> and
    /// <paramref name="harmonyOS"/> are checked before the desktop Linux layout they would
    /// otherwise fall into (HarmonyOS runs on a Linux-compatible runtime identifier).
    /// </summary>
    internal static System.Collections.Generic.IEnumerable<string> SystemCjkFontPaths(bool windows, bool macOS, bool android, bool harmonyOS = false)
    {
        if (windows)
        {
            string fontsDir = System.Environment.GetFolderPath(System.Environment.SpecialFolder.Fonts);
            if (string.IsNullOrEmpty(fontsDir))
                fontsDir = @"C:\Windows\Fonts";
            yield return System.IO.Path.Combine(fontsDir, "msyh.ttc");
            yield return System.IO.Path.Combine(fontsDir, "msyh.ttf");
            yield return System.IO.Path.Combine(fontsDir, "simhei.ttf");
            yield return System.IO.Path.Combine(fontsDir, "Deng.ttf");
            yield return System.IO.Path.Combine(fontsDir, "simsun.ttc");
            yield return System.IO.Path.Combine(fontsDir, "simkai.ttf");
        }
        else if (macOS)
        {
            yield return "/System/Library/Fonts/PingFang.ttc";
            yield return "/System/Library/Fonts/STHeiti Medium.ttc";
            yield return "/System/Library/Fonts/STHeiti Light.ttc";
            yield return "/System/Library/Fonts/Hiragino Sans GB.ttc";
        }
        else if (android)
        {
            // /system/fonts is world readable and Noto Sans CJK has shipped there since Android 5.
            // Recent releases swap it for a CFF2 variable face that Scribe cannot open; the probe
            // then moves on, and a game that needs CJK on those devices has to bring its own font.
            yield return "/system/fonts/NotoSansCJK-Regular.ttc";
            yield return "/system/fonts/NotoSerifCJK-Regular.ttc";
            yield return "/system/fonts/DroidSansFallbackFull.ttf";
            yield return "/system/fonts/DroidSansFallback.ttf";
        }
        else if (harmonyOS)
        {
            // HarmonyOS Sans ships with the system under /system/fonts. The SC/TC faces are TrueType
            // (glyf outlines) on HarmonyOS 5-7; Noto Sans CJK is kept as a second choice.
            yield return "/system/fonts/HarmonyOS_Sans_SC.ttf";
            yield return "/system/fonts/HarmonyOS_Sans_TC.ttf";
            yield return "/system/fonts/HarmonyOS_Sans.ttf";
            yield return "/system/fonts/NotoSansCJK-Regular.ttc";
        }
        else
        {
            yield return "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc";
            yield return "/usr/share/fonts/noto-cjk/NotoSansCJK-Regular.ttc";
            yield return "/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc";
            yield return "/usr/share/fonts/truetype/wqy/wqy-microhei.ttc";
            yield return "/usr/share/fonts/truetype/droid/DroidSansFallbackFull.ttf";
        }
    }
}
