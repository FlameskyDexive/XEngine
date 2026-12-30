#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// CPU row walker always runs. Set XENGINE_WORLD_ETC2COMP to exercise the
// actual dual-format archive; add -- WebGPU to check native device choice.
using XEngine.Editor.Build.Android;
using XEngine.Editor.Build.Profiles;
using XEngine.Runtime;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Capture;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;

static void Check(bool ok, string what)
{
    if (!ok) throw new InvalidOperationException(what);
}

static int ValidateRows(TextureImageFormat format, int width, int height, int[] fragments)
{
    var cursor = new WorldTextureBlocks(format, width, height);
    var rows = new int[cursor.LevelCount];
    var sizes = new int[rows.Length];
    int bytes = 0, strips = 0;
    foreach (int page in fragments)
    {
        int available = page;
        while (available != 0)
        {
            Check(!cursor.TryTake(available, 1, out _), "Consumed a partial row");
            Check(cursor.TryTake(available, 7777, out var strip), "No progress");
            int mip = strip.Mip;
            Check(strip.Width == Math.Max(1, width >> mip) && strip.Y == rows[mip], "Gap in block range");
            Check(strip.Bytes > 0 && strip.Bytes <= 7777 && strip.Bytes <= available, "Upload quota exceeded");
            Check(strip.Bytes == Texture.GetDataSize(format, (uint)strip.Width, (uint)strip.Height), "Block size");
            rows[mip] += strip.Height;
            sizes[mip] += strip.Bytes;
            bytes += strip.Bytes;
            available -= strip.Bytes;
            strips++;
        }
    }
    Check(cursor.Complete && bytes == WorldTextureAtlas.MipBytes(width, height, format), "Incomplete chain");
    for (int m = 0; m < cursor.LevelCount; m++)
    {
        Check(rows[m] == Math.Max(1, height >> m), $"Missing rows in mip {m}");
        Check(sizes[m] == Texture.GetDataSize(format, (uint)Math.Max(1, width >> m),
            (uint)Math.Max(1, height >> m)), "Incorrect mip layout");
    }
    return strips;
}

var rgb = TextureImageFormat.Etc2Rgb8Srgb;
var rgba = TextureImageFormat.Etc2Rgba8;
Check(ValidateRows(rgb, 12, 8, [24, 24 + 16, 16]) == 5, "Irregular ETC2 tail");
Check(ValidateRows(TextureImageFormat.Astc6x6, 12, 6, [32, 48]) == 4, "ASTC 6x6 tail");
try
{
    var broken = new WorldTextureBlocks(rgba, 12, 8);
    broken.TryTake(47, 128, out _);
    throw new Exception("Split block row was accepted.");
}
catch (InvalidDataException) { }
Console.WriteLine("PASS block rows, tail dimensions, fragmented uploads, invalid strips");

string? tool = Environment.GetEnvironmentVariable("XENGINE_WORLD_ETC2COMP");
if (string.IsNullOrWhiteSpace(tool)) return;
var etc = AndroidTexturePayloadEncoder.DiscoverEtc2Encoder(tool) ?? throw new Exception("Invalid ETC2 encoder");
const int width = 1036, height = 524;
using var source = new MemoryStream();
using var w = new BinaryWriter(source);
w.Write(WorldTextureAtlas.Signature);
w.Write(1); w.Write(2); w.Write(1);
var originals = new byte[2][];
for (int c = 0; c < 2; c++)
{
    var pixels = new byte[width * height * 4];
    for (int i = 0; i < width * height; i++)
    {
        pixels[i * 4] = (byte)((i / width) / 3);
        pixels[i * 4 + 1] = (byte)((i % width) / 5);
        pixels[i * 4 + 2] = (byte)(i % 29);
        pixels[i * 4 + 3] = c == 0 ? (byte)255 : (byte)(i % 253);
    }
    byte[] png = originals[c] = PngEncoder.Encode(pixels, width, height);
    w.Write(png.Length);
    w.Write(png);
}
w.Write(123456);
byte[] input = source.ToArray();
byte[] portable = WorldAtlasPageBuilder.Cook(input, true, etc);
var archive = new WorldPageArchive(portable);
Check(new WorldPageArchive(WorldAtlasPageBuilder.Cook(input, false, etc)).Metadata.Span
    .StartsWith(WorldTextureAtlas.PagedSignature), "Desktop converted to ETC2");
using var r = new BinaryReader(new MemoryStream(archive.Metadata.ToArray()));
Check(r.ReadBytes(8).AsSpan().SequenceEqual(WorldTextureAtlas.VariantSignature), "Missing ETC2 metadata");
Check(r.ReadInt32() == 1 && r.ReadInt32() == 2 && r.ReadInt32() == 1, "Channels");
int page = 0, originalCount = 0, blocks = 0, strips = 0;
var payloads = new byte[2][];
for (int c = 0; c < 2; c++)
{
    Check(r.ReadInt32() == width && r.ReadInt32() == height, "Dimensions");
    r.ReadInt32(); r.ReadInt32();
    int raw = r.ReadInt32(), count = r.ReadInt32();
    byte variant = r.ReadByte();
    Check(variant == c + 1 && count >= 2, "Missing alpha, sRGB or block range");
    originalCount += raw;
    blocks += count;
    using var original = new MemoryStream();
    for (int i = 0; i < raw; i++) original.Write(archive.ReadAsync(page++).GetAwaiter().GetResult());
    Check(original.ToArray().AsSpan().SequenceEqual(originals[c]), "Changed fallback bytes");
    var fragments = new int[count];
    using var compressed = new MemoryStream();
    for (int i = 0; i < count; i++)
    {
        fragments[i] = archive[page].DecodedBytes;
        compressed.Write(archive.ReadAsync(page++).GetAwaiter().GetResult());
    }
    payloads[c] = compressed.ToArray();
    strips += ValidateRows(WorldTextureAtlas.Etc2Format(variant, c == 0), width, height, fragments);
    r.ReadBytes(r.ReadInt32());
}
Check(r.ReadInt32() == 123456 && page == archive.Count, "Unexpected application payload or trailing pages");
Console.WriteLine($"PASS original channel bytes, {blocks} compressed pages and {strips} bounded uploads");
if (args.Length == 0) return;
GraphicsBackendSelection.Preferred = Enum.Parse<GraphicsBackend>(args[0], true);
Graphics.Initialize(debug: true);
try
{
    using var atlas = new WorldTextureAtlas(portable);
    var gpu = Graphics.BackendDevice as WebGPUGraphicsDevice;
    bool enabled = gpu?.Capabilities.SupportsEtc2 == true;
    Check(atlas.BlockCompressedMaps == (enabled ? 2 : 0), "Wrong atlas format");
    var governor = new WorldRenderGovernor(WorldDeviceProfile.Detect(true));
    atlas.BeginSelection();
    atlas.Request(0, 2000);
    atlas.PublishSelection();
    for (int frame = 0; frame < 2000 && atlas.ResidentSets != 1; frame++)
    {
        governor.Pages.BeginFrame(governor.Current);
        Check(governor.Pages.TryReserveUpload(governor.Current.UploadBytesPerFrame - 27781), "Budget");
        atlas.Advance(governor);
        Check(atlas[0,0].Width == atlas[0,1].Width, "Unpaired publication");
        Thread.Sleep(1);
    }
    Check(atlas.ResidentSets == 1 && atlas.LastError == null && governor.Pages.Stats.Failures == 0,
        $"Upload failed: {atlas.LastError}");
    Check(governor.Pages.Stats.CompletedReads == (enabled ? blocks : originalCount), "Unused variant was fetched");
    using (var cmd = Graphics.GetCommandBuffer()) Graphics.SubmitAndWait(cmd);
    for (int c = 0; c < 2; c++)
    {
        var tex = atlas[0,c];
        Check(tex.Width == width && tex.Height == height && tex.IsMipmapped, "Missing mips");
        if (enabled)
        {
            int offset = 0;
            var native = gpu!.Textures[tex.Handle.Handle];
            for (uint m = 0; m < native.MipLevels; m++)
            {
                var data = gpu.ReadTexture2D(native, m);
                Check(data.AsSpan().SequenceEqual(payloads[c].AsSpan(offset, data.Length)), "Wrong block data");
                offset += data.Length;
            }
            Check(offset == payloads[c].Length, "Incomplete mip chain");
        }
        else
        {
            var expected = Texture2D.DecodeForUpload(new MemoryStream(originals[c]));
            var data = new byte[expected.Pixels.Length];
            tex.GetData<byte>(data);
            Check(data.AsSpan().SequenceEqual(expected.Pixels), "Fallback detail changed");
        }
    }
    Console.WriteLine($"PASS {args[0]} ETC2={enabled} atomic publication, readback and no downloads of unused variants");
}
finally { Graphics.Dispose(); }
