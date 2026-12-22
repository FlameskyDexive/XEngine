// Isolated candidate. A metadata-only FBX probe, not full-file validation.
using System.Buffers.Binary;
using System.Text;

namespace XEngine.Clay.Formats.Fbx;

public readonly record struct FbxSourceUnits(SourceUnitOrigin Origin, float? MetersPerUnit, string? Error = null)
{
    /// <summary>Original FBX UnitScaleFactor, expressed in centimeters, when available.</summary>
    public double? FbxScaleCentimeters { get; init; }
}

public static class FbxSourceUnitProbe
{
    // This cap applies to the selected metadata block, not to the model file.
    private const int MaxMetadataBytes = 256 * 1024;
    // A malformed or unusually laid out ASCII file must not consume unbounded IO/CPU while an
    // Inspector is waiting for a unit caption. StreamReader can read ahead by its 4 KiB buffer.
    private const int MaxAsciiScanChars = 8 * 1024 * 1024;
    private const int MaxBinaryRootNodes = 65_536;
    private static readonly byte[] BinaryMagic = "Kaydara FBX Binary  \0\u001a\0"u8.ToArray();

    public static FbxSourceUnits Read(Stream input, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        try
        {
            if (!input.CanRead || !input.CanSeek) return new(SourceUnitOrigin.Unknown, null, "Stream must be readable and seekable.");
            cancellation.ThrowIfCancellationRequested();
            input.Position = 0;
            Span<byte> head = stackalloc byte[27];
            int n = 0;
            while (n < head.Length) { int k = input.Read(head[n..]); if (k == 0) break; n += k; }
            input.Position = 0;
            if (n >= 7 && head[..7].SequenceEqual("Kaydara"u8))
            {
                if (n < 27 || !head[..BinaryMagic.Length].SequenceEqual(BinaryMagic))
                    throw new InvalidDataException("Invalid binary header.");
                uint version = BinaryPrimitives.ReadUInt32LittleEndian(head[23..27]);
                if (version < 7100) throw new InvalidDataException("Unsupported FBX version.");
                return ReadBinary(input, version, cancellation);
            }
            return ReadAscii(input, cancellation);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or OverflowException or InvalidCastException or ImportException or FormatException or IndexOutOfRangeException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException)
        { return new(SourceUnitOrigin.Unknown, null, e.Message); }
    }

    private static FbxSourceUnits ReadBinary(Stream s, uint version, CancellationToken cancellation)
    {
        bool wide = version >= 7500;
        int width = wide ? 8 : 4, headerLength = width * 3 + 1;
        s.Position = 27;
        using var r = new BinaryReader(s, Encoding.UTF8, leaveOpen: true);
        int rootNodes = 0;
        while (s.Position < s.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            long start = s.Position;
            if (s.Length - start < headerLength) throw new EndOfStreamException("Truncated FBX node header.");
            ulong end = wide ? r.ReadUInt64() : r.ReadUInt32();
            ulong props = wide ? r.ReadUInt64() : r.ReadUInt32();
            ulong propBytes = wide ? r.ReadUInt64() : r.ReadUInt32();
            int nameLength = r.ReadByte();
            if (end == 0 && props == 0 && propBytes == 0 && nameLength == 0) return Default();
            if (++rootNodes > MaxBinaryRootNodes) throw new InvalidDataException("FBX root node count exceeds bound.");
            if (end > (ulong)s.Length || end <= (ulong)start || end < (ulong)s.Position
                || (ulong)nameLength > end - (ulong)s.Position)
                throw new InvalidDataException("Invalid FBX node offset.");
            byte[] name = r.ReadBytes(nameLength);
            if (name.Length != nameLength || propBytes > end - (ulong)s.Position)
                throw new InvalidDataException("Invalid FBX node properties.");
            if (name.AsSpan().SequenceEqual("GlobalSettings"u8))
            {
                long count = checked((long)end - start);
                if (count > MaxMetadataBytes) throw new InvalidDataException("FBX GlobalSettings exceeds size limit.");
                s.Position = start;
                byte[] bytes = r.ReadBytes(checked((int)count));
                if (bytes.Length != count) throw new EndOfStreamException("Truncated GlobalSettings.");
                return FromNode(BoundedFbxBinaryReader.ReadBoundedNode(bytes, start, version));
            }
            s.Position = checked((long)end);
        }
        throw new EndOfStreamException("Missing FBX terminator.");
    }

    private static FbxSourceUnits ReadAscii(Stream s, CancellationToken cancellation)
    {
        Span<byte> bom = stackalloc byte[3];
        int bomLength = 0;
        while (bomLength < bom.Length)
        {
            int read = s.Read(bom[bomLength..]);
            if (read == 0) break;
            bomLength += read;
        }
        s.Position = bomLength == 3 && bom.SequenceEqual("\uFEFF"u8) ? 3 : 0;
        using var r = new StreamReader(s, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, 4096, leaveOpen: true);
        string? header = null, global = null;
        var token = new StringBuilder();
        bool tooLong = false, quoted = false, comment = false, hadSpace = false;
        int depth = 0, c, scanCount = 0;
        while ((c = ReadAsciiChar(r, ref scanCount, cancellation)) >= 0)
        {
            char ch = (char)c;
            if (comment) { if (ch == '\n') comment = false; continue; }
            if (quoted) { if (ch == '"') quoted = false; continue; }
            if (ch == ';') { comment = true; continue; }
            if (ch == '"') { quoted = true; token.Clear(); tooLong = false; continue; }
            if (ch == '{') { if (++depth > 256) throw new InvalidDataException("ASCII nesting exceeds bound."); token.Clear(); tooLong = false; continue; }
            if (ch == '}') { if (--depth < 0) throw new InvalidDataException("Unexpected ASCII close brace."); token.Clear(); tooLong = false; continue; }
            if (depth != 0) continue;
            if (ch == ':')
            {
                string key = tooLong ? "" : token.ToString(); token.Clear(); tooLong = false; hadSpace = false;
                if ((key == "FBXHeaderExtension" && header == null) || (key == "GlobalSettings" && global == null))
                {
                    string block = CaptureScope(r, key, ref scanCount, cancellation);
                    if (key == "FBXHeaderExtension") header = block; else global = block;
                    if (header != null && global != null) break;
                }
                continue;
            }
            if (ch == ',') { token.Clear(); tooLong = false; hadSpace = false; continue; }
            if (char.IsWhiteSpace(ch)) { if (token.Length > 0) hadSpace = true; continue; }
            if (hadSpace) { token.Clear(); tooLong = false; hadSpace = false; }
            if (token.Length < 128) token.Append(ch); else tooLong = true;
        }
        if (quoted || depth != 0) throw new InvalidDataException("Unclosed ASCII scope.");
        if (header == null) throw new InvalidDataException("Missing ASCII FBX header.");
        var parser = FbxAsciiReader.Create(Encoding.UTF8.GetBytes(header + "\n" + global));
        FbxNode root = parser.ReadRoot();
        if (parser.Version < 7100) throw new InvalidDataException("Unsupported ASCII FBX version.");
        return FromNode(root.FindChild("GlobalSettings"));
    }

    private static int ReadAsciiChar(StreamReader reader, ref int count, CancellationToken cancellation)
    {
        int c = reader.Read();
        if (c < 0) return c;
        if (++count > MaxAsciiScanChars) throw new InvalidDataException("ASCII FBX scan exceeds size limit.");
        if ((count & 4095) == 0) cancellation.ThrowIfCancellationRequested();
        return c;
    }

    private static string CaptureScope(StreamReader r, string key, ref int scanCount, CancellationToken cancellation)
    {
        var b = new StringBuilder(key).Append(": ");
        bool comment = false, quoted = false; int c, prefixCount = 0;
        while ((c = ReadAsciiChar(r, ref scanCount, cancellation)) >= 0)
        {
            ++prefixCount;
            if (prefixCount > MaxMetadataBytes) throw new InvalidDataException("Metadata scope prefix exceeds size limit.");
            char ch = (char)c;
            if (comment) { if (ch == '\n') comment = false; continue; }
            if (ch == ';') { comment = true; continue; }
            if (char.IsWhiteSpace(ch)) continue;
            if (ch != '{') throw new InvalidDataException("Expected metadata scope.");
            b.Append(ch); break;
        }
        if (c < 0) throw new EndOfStreamException("Truncated metadata scope.");
        int depth = 1;
        while ((c = ReadAsciiChar(r, ref scanCount, cancellation)) >= 0)
        {
            if (b.Length >= MaxMetadataBytes) throw new InvalidDataException("ASCII metadata exceeds size limit.");
            char ch = (char)c; b.Append(ch);
            if (comment) { if (ch == '\n') comment = false; continue; }
            if (quoted) { if (ch == '"') quoted = false; continue; }
            if (ch == ';') { comment = true; continue; }
            if (ch == '"') { quoted = true; continue; }
            if (ch == '{' && ++depth > 64) throw new InvalidDataException("Metadata nesting exceeds limit.");
            if (ch == '}' && --depth == 0) return b.ToString();
        }
        throw new EndOfStreamException("Truncated metadata scope.");
    }

    private static FbxSourceUnits FromNode(FbxNode? global)
    {
        FbxNode? properties = global?.FindChild("Properties70") ?? global?.FindChild("Properties60");
        if (properties == null) return Default();
        var table = FbxPropertyTable.From(properties);
        if (!table.TryGetDouble("UnitScaleFactor", out double cm)) return Default();
        double m = cm * 0.01;
        if (!double.IsFinite(m) || m <= 0 || !float.IsFinite((float)m) || (float)m <= 0)
            return new(SourceUnitOrigin.Invalid, null, "Invalid FBX source unit value.");
        return new(SourceUnitOrigin.Declared, (float)m) { FbxScaleCentimeters = cm };
    }
    private static FbxSourceUnits Default() => new(SourceUnitOrigin.Defaulted, 0.01f) { FbxScaleCentimeters = 1d };
}
