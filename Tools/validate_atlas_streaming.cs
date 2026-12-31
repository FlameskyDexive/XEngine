#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_atlas_streaming.cs [-- WebGPU|Vulkan]
using System.Runtime.InteropServices;
using XEngine.Editor.Build.Profiles;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.Capture;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static byte[] Encode(int width, int height, out byte[][] raw)
{
    using var buffer = new MemoryStream();
    using var w = new BinaryWriter(buffer);
    w.Write(WorldTextureAtlas.Signature);
    w.Write(2); w.Write(2); w.Write(1);
    raw = new byte[4][];
    for (int i = 0; i < raw.Length; i++)
    {
        var pixels = new byte[width * height * 4];
        new Random(49 + i).NextBytes(pixels);
        // Include transparency and non-zero RGB under a zero alpha.
        for (int k = 0; k < pixels.Length; k += 32) pixels[k + 3] = 0;
        byte[] file = PngEncoder.Encode(pixels, width, height);
        w.Write(file.Length);
        w.Write(file);
        var inverted = raw[i] = new byte[pixels.Length];
        for (int y = 0; y < height; y++)
            pixels.AsSpan(y * width * 4, width * 4).CopyTo(inverted.AsSpan((height - 1 - y) * width * 4));
    }
    w.Write(98234);
    return buffer.ToArray();
}

float focused = WorldTextureAtlas.ViewWeight(.2f, .2f, 4, 1, .6f, .4f, 4);
float offscreen = WorldTextureAtlas.ViewWeight(6, 2, 4, 1, .6f, .4f, 4);
float backdrop = WorldTextureAtlas.ViewWeight(0, 0, 50, 80, .6f, .4f, 4);
Check(focused > .9f && offscreen < .3f && backdrop < .1f &&
    WorldTextureAtlas.ViewWeight(0, 0, -2, 3, .6f, .4f) < .1f, "Lens and guard band weighting");
const int width = 1057, height = 691;
byte[] source = Encode(width, height, out var expected);
var temp = Directory.CreateTempSubdirectory("xe-atlas-");
bool gpu = args.Length > 0;
if (gpu)
{
    GraphicsBackendSelection.Preferred = Enum.Parse<GraphicsBackend>(args[0], true);
    Graphics.Initialize(debug: true);
}
try
{
    int desktop = 0;
    foreach (bool handheld in new[] { false, true })
    {
        var original = EchoObject.NewCompound();
        original["Bytes"] = new EchoObject(source);
        byte[] bytes = BuildWorldPages.Transform(BuildWorldPages.Write(original), temp.FullName, handheld);
        using var reader = new BinaryReader(new MemoryStream(bytes));
        var data = EchoObject.ReadFromBinary(reader)["Bytes"].ByteArrayValue;
        Check(data.Length < source.Length / 4, "Unexpected resident data");
        using var provider = new DirectoryAssetStreamProvider(temp.FullName);
        var archive = new WorldPageArchive(data, provider);
        Check(archive.External && archive.Count >= 8, "Missing external image fragments");
        if (!handheld) desktop = archive.Count;
        else Check(archive.Count > desktop, "Handheld image fragments not reduced");
        Console.WriteLine($"PASS handheld={handheld} atlas startup {source.Length} -> {data.Length}, {archive.Count} pages");
        if (!gpu) continue;

        using var atlas = new WorldTextureAtlas(data, provider) { IdleFrames = 12 };
        using var payload = atlas.OpenPayload();
        Check(payload.ReadInt32() == 98234 && payload.BaseStream.Position == payload.BaseStream.Length, "Missing payload");
        var gov = new WorldRenderGovernor(WorldDeviceProfile.Detect(handheld)) { AutomaticFrameSampling = false };
        long frame = 1;
        void Step()
        {
            gov.Pages.BeginFrame(gov.Current);
            // Leave a narrow, odd strip. All uploads must share this quota.
            Check(gov.Pages.TryReserveUpload(gov.Current.UploadBytesPerFrame - width * 4 * 71), "Reserve");
            atlas.Advance(gov);
            Check(gov.Pages.Stats.UploadedThisFrame <= gov.Current.UploadBytesPerFrame, "Ignored bandwidth cap");
            Check(atlas[0, 0].Width == atlas[0, 1].Width, "Partly published material");
            frame++;
        }
        void Select(int pixels)
        {
            atlas.BeginSelection();
            atlas.Request(0, pixels);
            atlas.PublishSelection();
        }
        int low = handheld ? width / 8 : width / 4;
        for (int c = 0; c < 2; c++)
        {
            Texture2D tex = atlas[0, c];
            Check(tex.Width == low && tex.Height == (handheld ? height / 8 : height / 4), "Preview dimensions");
            Check(tex.ImageFormat == (c == 0 ? TextureImageFormat.Color4bSrgb : TextureImageFormat.Color4b), "Preview space");
            byte[] wanted = expected[c];
            for (int w = width, h = height; w > low; w >>= 1, h >>= 1)
                wanted = WorldTexturePageBuilder.Reduce(wanted, w, h, c == 0);
            var preview = new byte[wanted.Length];
            tex.GetData<byte>(preview);
            Check(preview.AsSpan().SequenceEqual(wanted), "Preview pixels");
            tex.SetTextureSamplerParameters(-.5f, 4);
        }
        Select(40);
        for (int i = 0; i < 5; i++) Step();
        Check(gov.Pages.Stats.CompletedReads == 0 && gov.DetailTextureBytes == 0, "Distant read");
        Select(1400);
        for (int i = 0; i < 1000 && atlas.ResidentSets == 0; i++) { Step(); Thread.Sleep(2); }
        Check(atlas.ResidentSets == 1 && atlas.LastError == null && gov.Pages.Stats.Failures == 0,
            $"Upload failed {atlas.LastError} {gov.Pages.LastError}");
        for (int c = 0; c < 2; c++)
        {
            var tex = atlas[0, c];
            Check(tex.Width == width && tex.Height == height && tex.IsMipmapped && tex.MipBias == -.5f && tex.AnisoLevel == 4,
                "Detail sampler");
            Check(tex.ImageFormat == (c == 0 ? TextureImageFormat.Color4bSrgb : TextureImageFormat.Color4b), "Detail space");
            var pixels = new byte[expected[c].Length];
            tex.GetData<byte>(pixels);
            Check(pixels.AsSpan().SequenceEqual(expected[c]), "Channel, alpha or orientation mismatch");
        }
        Check(atlas[1, 0].Width == low && gov.Pages.Stats.CompletedReads == atlas.PageCount / 2,
            "Fetched an unrelated atlas");
        Check(gov.DetailTextureBytes == atlas.ResidentBytes && gov.DetailTextureBytes > 0, "Missing GPU reservation");
        atlas.BeginSelection();
        atlas.Request(0, 1400);
        var firstView = atlas.RecordView();
        atlas.BeginSelection();
        atlas.Request(1, 1600);
        var secondView = atlas.RecordView();
        // Simulate a second atlas holding the rest of the camera's pool.
        long reserved = gov.Current.GpuTextureBytes - atlas.ResidentBytes;
        Check(gov.ClaimAtlas(reserved), "Could not reserve test budget");
        Check(atlas.TryPrefetchSequence(gov, [firstView, firstView]), "Shared set counted twice");
        Check(!atlas.TryPrefetchSequence(gov, [firstView, secondView]), "Oversized sequence admitted");
        Select(40);
        Step();
        Check(atlas.PendingSets == 0 && atlas.ResidentSets == 1, "Failed sequence replaced a valid forecast");
        atlas.ClearPrefetch();
        void SelectBoth(int a, int b)
        {
            atlas.BeginSelection();
            atlas.Request(0, a);
            atlas.Request(1, b);
            atlas.PublishSelection();
            Step();
            Check(atlas.BudgetLimitedSets == 1 && gov.DetailTextureBytes <= gov.Current.GpuTextureBytes,
                "Unbounded admission");
        }
        Check(atlas.FullDetailBytes == 2 * atlas.ResidentBytes, "Full atlas cost");
        // A tiny swatch covering the viewport cannot supply more texels than
        // its entire source. An out-of-focus backdrop must not steal the slot.
        atlas.BeginSelection();
        atlas.RequestRegion(0, 820, .5f, focused);
        atlas.RequestRegion(1, 65535, .015625f);
        atlas.RequestRegion(1, 4000, .75f, backdrop);
        var lensPlan = atlas.RecordView();
        atlas.PublishSelection();
        Step();
        Check(atlas.MissingSets == 0 && atlas.BudgetLimitedSets == 1 && atlas[0, 0].Width == width,
            "Tiny tile displaced the foreground");
        atlas.BeginSelection();
        atlas.PublishSelection();
        atlas.Prefetch(lensPlan);
        Step();
        Check(atlas.ResidentSets == 1 && atlas.PendingSets == 0 && atlas[0, 0].Width == width,
            "Lost priority in the view prediction");
        atlas.ClearPrefetch();
        // Changing coverage by less than the residency margin must not flip the winner.
        SelectBoth(1500, 1520);
        Check(atlas.MissingSets == 0 && atlas.PendingSets == 0 && atlas[0, 0].Width == width,
            "Stable material blocked by an impossible request");
        SelectBoth(950, 2000);
        for (int i = 0; i < 1000 && atlas.MissingSets != 0; i++) { Step(); Thread.Sleep(2); }
        Check(atlas[1, 0].Width == width && atlas[0, 0].Width == low && atlas.MissingSets == 0 &&
            atlas.PendingSets == 0 && atlas.BudgetLimitedSets == 1, "Foreground failed to take priority");
        // An eligible tile with a low score must still be selected once
        // enough memory becomes available. Its UV fraction is not a quality cap.
        atlas.BeginSelection();
        atlas.RequestRegion(0, 60, .04f, 0);
        atlas.RequestRegion(1, 1100, .75f, focused);
        atlas.PublishSelection();
        Step();
        Check(atlas.BudgetLimitedSets == 1 && atlas[1, 0].Width == width, "Region threshold");
        gov.ReleaseAtlas(reserved);
        // A budget change alone re-admits the first set without another selection.
        Step();
        Check(atlas.BudgetLimitedSets == 0 && atlas.PendingSets == 1, "Released budget was ignored");
        for (int i = 0; i < 1000 && atlas.MissingSets != 0; i++) { Step(); Thread.Sleep(2); }
        Check(atlas.ResidentSets == 2 && atlas.MissingSets == 0, "Detail not restored");
        Select(30);
        for (int i = 0; i < 20; i++) Step();
        Check(atlas.ResidentSets == 0 && gov.DetailTextureBytes == 0 && atlas[0, 0].Width == low, "Unreleased detail");
        Check(atlas.TryPrefetchSequence(gov, [firstView, secondView]), "Available sequence was rejected");
        Step();
        Check(atlas.MissingSets == 0 && atlas.PendingSets == 2, "Prediction became a foreground request");
        for (int i = 0; i < 1000 && atlas.PendingSets != 0; i++) { Step(); Thread.Sleep(2); }
        Check(atlas.ResidentSets == 2 && atlas.PendingSets == 0, "Sequence did not converge");
        atlas.ClearPrefetch();
        for (int i = 0; i < 20; i++) Step();
        Check(atlas.ResidentSets == 0 && gov.DetailTextureBytes == 0, "Sequence leaked its reservations");
        Console.WriteLine($"PASS {args[0]} {frame} frames, paired channels, sRGB, transparent RGB, orientation, strip quota, " +
            $"read {gov.Pages.Stats.TransferredBytes} bytes, pool returned to zero");
    }
}
finally
{
    if (gpu) Graphics.Dispose();
    if (temp.Parent?.FullName != new DirectoryInfo(Path.GetTempPath()).FullName.TrimEnd(Path.DirectorySeparatorChar)
        || !temp.Name.StartsWith("xe-atlas-", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected test directory");
    temp.Delete(recursive: true);
}
