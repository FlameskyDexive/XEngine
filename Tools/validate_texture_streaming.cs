#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_texture_streaming.cs [-- WebGPU|Vulkan]
using XEngine.Editor;
using XEngine.Editor.Build.Profiles;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.VirtualGeometry;
using XEngine.Vector;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static EchoObject Read(byte[] data)
{
    using var reader = new BinaryReader(new MemoryStream(data));
    return EchoObject.ReadFromBinary(reader);
}

var gi = Guid.NewGuid();
var tex = Guid.NewGuid();
var shared = Guid.NewGuid();
var user = Guid.NewGuid();
var materialId = Guid.NewGuid();
var entries = new[]
{
    new AssetEntry
    {
        Guid = Guid.NewGuid(), Path = "Nature/Ridge.glb",
        SubAssets = [
            new SubAssetEntry { Guid = gi, Type = typeof(VirtualGeometryData) },
            new SubAssetEntry { Guid = materialId, Type = typeof(Material), Dependencies = [tex, shared] }]
    },
    new AssetEntry { Guid = tex, MainAssetType = typeof(Texture2D), Path = "Nature/Cliff.png" },
    new AssetEntry { Guid = user, MainAssetType = typeof(Material), Path = "UI/Button.mat", Dependencies = [shared] },
};
var included = new HashSet<Guid> { gi, tex, materialId, shared, user };
Check(WorldTexturePageBuilder.Select(entries, included).SetEquals([tex]), "Selected shared map");
entries[1].Path = "Resources/Cliff.png";
Check(WorldTexturePageBuilder.Select(entries, included).Count == 0, "Selected a Resources entry");
byte[] bw = [0,0,0,0, 255,255,255,255, 0,0,0,0, 255,255,255,255];
byte[] color = WorldTexturePageBuilder.Reduce(bw, 2, 2, true);
byte[] linear = WorldTexturePageBuilder.Reduce(bw, 2, 2, false);
Check(color[0] == 188 && color[3] == 128 && linear[0] == 128, "Color/data filter mismatch");
Console.WriteLine("PASS material-only selection and sRGB / linear / alpha reduction");

var temp = Directory.CreateTempSubdirectory("xe-tex-");
const int width = 1025, height = 649;
byte[] pixels = new byte[width * height * 4];
new Random(3109).NextBytes(pixels);
bool gpu = args.Length != 0;
if (gpu)
{
    GraphicsBackendSelection.Preferred = Enum.Parse<GraphicsBackend>(args[0], true);
    Graphics.Initialize(debug: true);
}

try
{
    var echo = EchoObject.NewCompound();
    if (gpu)
    {
        using var original = new Texture2D(width, height, true, TextureImageFormat.Color4b);
        original._importedPixels = pixels;
        original.Srgb = true;
        original.SetTextureSamplerParameters(-.75f, 4);
        echo = Serializer.Serialize(original);
    }
    else
    {
        echo["Width"] = new EchoObject((uint)width);
        echo["Height"] = new EchoObject((uint)height);
        echo["ImageFormat"] = new EchoObject((int)TextureImageFormat.Color4b);
        echo["IsMipMapped"] = new EchoObject(true);
        echo["Data"] = new EchoObject(pixels);
    }
    var input = BuildWorldPages.Write(echo);
    Check(ReferenceEquals(input, BuildWorldPages.Transform(input, temp.FullName)), "Processed an unrelated texture");
    using var files = new DirectoryAssetStreamProvider(temp.FullName);
    foreach (bool handheld in new[] { false, true })
    {
        byte[] packed = BuildWorldPages.Transform(input, temp.FullName, handheld, streamTexture: true);
        var meta = Read(packed);
        var archive = new WorldPageArchive(meta["TexturePages"].ByteArrayValue, files);
        Check(archive.External && packed.Length < input.Length / 8, "Startup texture still contains oversized data");
        int coarse = handheld ? 128 : 256;
        Check(meta["Width"].UIntValue == coarse, "Incorrect platform fallback size");
        byte[] raw = pixels;
        int x = width, y = height;
        while (x > coarse)
        {
            raw = WorldTexturePageBuilder.Reduce(raw, x, y, true);
            x >>= 1;
            y >>= 1;
        }
        Check(meta["Data"].ByteArrayValue.AsSpan().SequenceEqual(raw), "Fallback pixels differ");
        Console.WriteLine($"PASS handheld={handheld} map {input.Length} -> {packed.Length} bytes, {archive.Count} pages");
        if (!gpu) continue;

        File.WriteAllBytes(Path.Join(temp.FullName, tex + ".asset"), BuildTexturePayloadCompressor.Transform(packed));
        File.WriteAllBytes(Path.Join(temp.FullName, "asset_manifest.bin"), BuildWorldPages.Write(EchoObject.NewCompound()));
        using var player = new PlayerAssetBackend(AssetPackagingMode.LooseFiles, files);
        AssetDatabase.Current = player;
        using var baseMap = (Texture2D)player.Get(tex)!;
        Check(baseMap.SourceWidth == width && baseMap.SourceHeight == height && baseMap.Width == coarse, "Source size lost");
        using var go = new GameObject("Streamed texture");
        var view = go.AddComponent<Camera>();
        var budget = view.WorldBudget = new WorldRenderGovernor(WorldDeviceProfile.Detect(handheld)) { AutomaticFrameSampling = false };
        var instance = go.AddComponent<VirtualGeometryRenderer>();
        using var mesh = Mesh.CreateSphere(1, 8, 12);
        instance.SetRuntimeMesh(mesh, 3);
        using var hierarchy = instance.Data!;
        using var mat = new Material();
        mat.SetTexture("_Albedo", new AssetRef<Texture2D>(tex));
        instance.Materials.Add(new(mat));
        var draws = new List<IRenderable>();
        Texture2D Draw(float distance, int frame)
        {
            budget.BeginFrame(frame, 16, 1080);
            draws.Clear();
            instance.OnRenderCollect(view, draws, []);
            var v = new ViewerData(-Float3.UnitZ * distance, Float3.UnitZ, Float3.UnitX, Float3.UnitY)
                { PixelHeight = 2160, ProjectionMatrix = Float4x4.Identity };
            v.ProjectionMatrix[3, 3] = 0;
            draws[0].GetRenderingData(v, out var props, out _, out _, out _);
            return props.GetTexture("_Albedo") ?? baseMap;
        }
        int frame = 0;
        for (; frame < 10; frame++) Check(ReferenceEquals(Draw(500, frame), baseMap), "Distant material requested full size");
        Check(budget.Pages.Stats.TransferredBytes == 0, "Downloaded an offscreen detail");
        Texture2D active = baseMap;
        for (; frame < 500; frame++)
        {
            var next = Draw(2, frame);
            Check(budget.Pages.Stats.UploadedThisFrame <= budget.Current.UploadBytesPerFrame, "Frame upload cap exceeded");
            if (!ReferenceEquals(next, active))
            {
                Check(next.Width > active.Width && next.IsMipmapped, "Mip chain not complete before publication");
                var expected = pixels;
                for (int w = width, h = height; w > next.Width; w >>= 1, h >>= 1)
                    expected = WorldTexturePageBuilder.Reduce(expected, w, h, true);
                var actual = new byte[expected.Length];
                next.GetData<byte>(actual);
                Check(actual.AsSpan().SequenceEqual(expected), $"GPU texture mismatch at {next.Width}x{next.Height}");
                Check(next.Srgb && next.MipBias == -.75f && next.AnisoLevel == 4, "Sampler state changed");
                active = next;
            }
            if (active.Width == width) break;
            Thread.Sleep(2);
        }
        Check(active.Width == width, $"No convergence {budget.Pages.Stats} {budget.Pages.LastError}");
        Check(ReferenceEquals(mat._properties.GetTexture("_Albedo"), baseMap), "Mutated the shared material");
        long high = budget.DetailTextureBytes;
        for (int i = 0; i < 130; i++) active = Draw(500, ++frame);
        Check(ReferenceEquals(active, baseMap) && budget.DetailTextureBytes == 0, "Distant release failed");
        for (int i = 0; i < 305; i++) budget.BeginFrame(++frame, 16, 1080);
        Check(budget.Pages.Stats.TextureBytes == 0, "Idle CPU pages were retained");
        Console.WriteLine($"PASS {args[0]} complete texture levels verified by GPU readback, fetched {budget.Pages.Stats.TransferredBytes}, GPU detail {high} -> 0");
        AssetDatabase.Current = null;
    }
}
finally
{
    AssetDatabase.Current = null;
    if (gpu)
    {
        Graphics.FlushDeferredDisposes();
        Graphics.Dispose();
    }
    if (temp.Parent?.FullName != new DirectoryInfo(Path.GetTempPath()).FullName.TrimEnd(Path.DirectorySeparatorChar)
        || !temp.Name.StartsWith("xe-tex-", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected test directory");
    temp.Delete(recursive: true);
}