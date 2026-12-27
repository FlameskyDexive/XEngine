// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Text;

using XEngine.Echo;

namespace XEngine.Runtime.Resources;

/// <summary>
/// Runtime text or raw binary asset (e.g. <c>.bytes</c>, <c>.textasset</c>, <c>.json</c>,
/// <c>.xml</c>, <c>.csv</c>). Stores raw bytes directly and lazily decodes UTF-8 text (stripping
/// a leading UTF-8 BOM when present), allowing configuration tables, navigation mesh binaries,
/// hotfix assembly payloads, and structured text files to be imported, bundled, and loaded
/// uniformly through <see cref="AssetDatabase"/> and <see cref="AssetBundles.XAssets"/>.
/// </summary>
public sealed class TextAsset : EngineObject, ISerializable
{
    private byte[] _bytes = Array.Empty<byte>();
    private string? _cachedText;

    public TextAsset() : base("TextAsset") { }

    public TextAsset(string text, string name = "TextAsset") : base(name)
    {
        text ??= string.Empty;
        _bytes = Encoding.UTF8.GetBytes(text);
        _cachedText = text;
    }

    public TextAsset(byte[] bytes, string name = "TextAsset") : base(name)
    {
        _bytes = bytes ?? Array.Empty<byte>();
    }

    /// <summary>Raw byte payload of the asset.</summary>
    public byte[] Bytes
    {
        get
        {
            EnsureNotDisposed();
            return _bytes;
        }
        set
        {
            EnsureNotDisposed();
            _bytes = value ?? Array.Empty<byte>();
            _cachedText = null;
        }
    }

    /// <summary>Length in bytes of <see cref="Bytes"/>.</summary>
    public int ByteLength
    {
        get
        {
            EnsureNotDisposed();
            return _bytes.Length;
        }
    }

    /// <summary>UTF-8 decoded text representation of <see cref="Bytes"/> (cached on first access).</summary>
    public string Text
    {
        get
        {
            EnsureNotDisposed();
            return _cachedText ??= DecodeUtf8(_bytes);
        }
    }

    /// <summary>Read-only byte view over <see cref="Bytes"/> without allocating.</summary>
    public ReadOnlySpan<byte> AsSpan()
    {
        EnsureNotDisposed();
        return _bytes;
    }

    public override string ToString() => IsDisposed ? base.ToString() : Text;

    public void Serialize(ref EchoObject compoundTag, SerializationContext ctx)
    {
        EnsureNotDisposed();
        compoundTag["Name"] = new EchoObject(Name);
        compoundTag["Bytes"] = new EchoObject(_bytes);
    }

    public void Deserialize(EchoObject value, SerializationContext ctx)
    {
        if (value == null || value.TagType != EchoType.Compound)
        {
            _bytes = Array.Empty<byte>();
            _cachedText = null;
            return;
        }

        if (value.TryGet("Name", out EchoObject? nameTag) && nameTag.TagType == EchoType.String)
            Name = nameTag.StringValue;

        if (value.TryGet("Bytes", out EchoObject? bytesTag))
        {
            if (bytesTag.TagType == EchoType.ByteArray)
                _bytes = bytesTag.ByteArrayValue ?? Array.Empty<byte>();
            else if (bytesTag.TagType == EchoType.String && !string.IsNullOrEmpty(bytesTag.StringValue))
                _bytes = Convert.FromBase64String(bytesTag.StringValue);
            else
                _bytes = Array.Empty<byte>();
        }
        else if (value.TryGet("Text", out EchoObject? textTag) && textTag.TagType == EchoType.String)
        {
            string s = textTag.StringValue ?? string.Empty;
            _bytes = Encoding.UTF8.GetBytes(s);
            _cachedText = s;
            return;
        }
        else
        {
            _bytes = Array.Empty<byte>();
        }

        _cachedText = null;
    }

    private static string DecodeUtf8(byte[] data)
    {
        if (data.Length == 0)
            return string.Empty;

        int offset = 0;
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            offset = 3;

        return Encoding.UTF8.GetString(data, offset, data.Length - offset);
    }
}
