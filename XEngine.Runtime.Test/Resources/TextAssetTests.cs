// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Text;

using XEngine.Echo;
using XEngine.Runtime.Resources;

using Xunit;

namespace XEngine.Runtime.Test;

public class TextAssetTests
{
    [Fact]
    public void TextAsset_BinaryEchoRoundTrip_PreservesExactBytesAndName()
    {
        byte[] payload = [0x00, 0x01, 0x7F, 0x80, 0xFE, 0xFF, 0x42];
        var original = new TextAsset(payload, "RecastNavMesh");

        EchoObject serialized = Serializer.Serialize(original);
        using var ms = new MemoryStream();
        serialized.WriteToBinary(new BinaryWriter(ms));
        ms.Position = 0;

        EchoObject readBack = EchoObject.ReadFromBinary(new BinaryReader(ms));
        var restored = Serializer.Deserialize<TextAsset>(readBack);

        Assert.NotNull(restored);
        Assert.Equal("RecastNavMesh", restored!.Name);
        Assert.Equal(payload.Length, restored.ByteLength);
        Assert.Equal(payload, restored.Bytes);
        Assert.True(restored.AsSpan().SequenceEqual(payload));
    }

    [Fact]
    public void TextAsset_Utf8WithBom_StripsBomWhenDecodingText()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF];
        byte[] utf8 = Encoding.UTF8.GetBytes("{\"hello\":\"世界\"}");
        byte[] combined = new byte[bom.Length + utf8.Length];
        bom.CopyTo(combined, 0);
        utf8.CopyTo(combined, bom.Length);

        var asset = new TextAsset(combined, "Config");

        Assert.Equal("{\"hello\":\"世界\"}", asset.Text);
        Assert.Equal(combined.Length, asset.ByteLength);
        Assert.Equal(asset.Text, asset.ToString());
    }

    [Fact]
    public void TextAsset_SetBytes_InvalidatesCachedText()
    {
        var asset = new TextAsset("first", "Dynamic");
        Assert.Equal("first", asset.Text);

        asset.Bytes = Encoding.UTF8.GetBytes("second");
        Assert.Equal("second", asset.Text);
    }
}
