#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_browser_asset_rendering.cs
// Verify runtime materials with no scene usage and resource streaming without a GPU.
using System.IO.Compression;
using XEngine.Echo;
using XEngine.Editor.Build;
using XEngine.Runtime;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Platforms.Browser;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;

static void Check(bool isValid, string message)
{
    if (!isValid) throw new InvalidOperationException(message);
}

static ShaderPass Pass(string name) => new(name, null, null, default, "", "", "",
    hlslVertexSource: "void vertex() {}", hlslFragmentSource: "void fragment() {}");

// A keyword set by game code for the lit material is also part of the
// player's key in passes that do not read the define.
using (var shader = new Shader("Tests/Illuminated", [], [Pass("Standard"), Pass("Prepass"), Pass("Mirror")],
    ["VOLUME_SAMPLING;"], ["VOLUME_SAMPLING"]))
{
    var root = new VulkanShaderVariantRoot(Guid.NewGuid(), shader, []);
    var selections = VulkanShaderVariantCollector.Collect([root]).Descriptors;
    foreach (var pass in shader.Passes)
    {
        bool standard = false, variant = false;
        foreach (var item in selections)
        {
            if (item.PassName != pass.Name) continue;
            standard |= item.CanonicalKeywordSet.Length == 0;
            variant |= item.CanonicalKeywordSet == "VOLUME_SAMPLING;";
        }
        Check(standard && variant, $"Runtime material manifest omitted a key for {pass.Name}.");
    }
}

static byte[] SerializeEcho(EchoObject value)
{
    using var ms = new MemoryStream();
    using var writer = new BinaryWriter(ms);
    value.WriteToBinary(writer);
    writer.Flush();
    return ms.ToArray();
}

var id = Guid.NewGuid();
var bytes = new byte[2 * 1024 * 1024 + 17];
new Random(29).NextBytes(bytes);
using var original = new TextAsset(bytes, "Terrain");
var echo = SerializeEcho(Serializer.Serialize(original)!);
var manifest = SerializeEcho(EchoObject.NewCompound());
using var pak = new MemoryStream();
using (var archive = new ZipArchive(pak, ZipArchiveMode.Create, leaveOpen: true))
{
    var entry = archive.CreateEntry($"{id}.asset", CompressionLevel.Fastest);
    using Stream writable = entry.Open();
    writable.Write(echo);
}
try
{
    BrowserAssetHost.InstallPackage(hostReader: static _ => null);
    BrowserAssetHost.AddPackageFile("Content/asset_manifest.bin", manifest);
    BrowserAssetHost.AddPackageFile($"Content/{id}.asset", echo);
    Array.Clear(echo); // Original two-argument API must still make a defensive copy.
    BrowserAssetHost.AddPackageFile("Content/data_0.xenginepak", pak.ToArray(), takeOwnership: true);
    foreach (var mode in new[] { AssetPackagingMode.LooseFiles, AssetPackagingMode.XEnginePak })
    {
        using var backend = new PlayerAssetBackend(mode, BrowserAssetHost.Package!, "Content");
        using var result = backend.Get(id) as TextAsset;
        Check(result is not null && result.AsSpan().SequenceEqual(bytes), $"Payload mismatch in {mode}.");
        Check(backend.Get(Guid.NewGuid()) is null, "Unknown asset should not resolve.");
    }
}
finally
{
    BrowserAssetHost.Shutdown();
}
Console.WriteLine("PASS: runtime shader variants across three passes and browser package ownership/streaming.");
