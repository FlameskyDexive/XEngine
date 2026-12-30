#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_browser_asset_rendering.cs
// Verify runtime materials with no scene usage and resource streaming without a GPU.
using System.IO.Compression;
using System.Text.Json;
using XEngine.Editor.Build.Web;
using XEngine.Editor.Projects.Build;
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

// The portable pak count and boundaries need not match the desktop layout.
var tmp = Directory.CreateTempSubdirectory("xengine-browser-");
try
{
    string desktop = Path.Combine(tmp.FullName, "desktop");
    string portable = Path.Combine(tmp.FullName, "handheld");
    string output = Path.Combine(tmp.FullName, "wwwroot");
    string remote = Path.Combine(tmp.FullName, "cdn");
    Directory.CreateDirectory(Path.Combine(desktop, "Content"));
    Directory.CreateDirectory(Path.Combine(desktop, "Shaders"));
    Directory.CreateDirectory(portable);
    File.WriteAllText(Path.Combine(desktop, "Content", "a.pak"), "high");
    File.WriteAllText(Path.Combine(desktop, "Content", "b.pak"), "data");
    File.WriteAllText(Path.Combine(desktop, "Shaders", "shaders.bin"), "shared");
    File.WriteAllText(Path.Combine(portable, "a.pak"), "small");
    var local = WebAssetPackager.DistributePayload(desktop, output, remote,
        WebAssetDeliveryMode.SubpackageOnly, browserMobileContent: portable);
    using var index = JsonDocument.Parse(File.ReadAllText(local.PackageIndexPath));
    var main = index.RootElement.GetProperty("files");
    var mobile = index.RootElement.GetProperty("mobileContent");
    Check(main.GetArrayLength() == 3 && main[0].GetString() == "Content/a.pak" &&
        main[2].GetString() == "Shaders/shaders.bin" && mobile.GetArrayLength() == 1 &&
        mobile[0].GetString() == "Content/a.pak", "Browser index mixed device packages.");
    Check(File.ReadAllText(Path.Combine(output, "Content", "a.pak")) == "high" &&
        File.ReadAllText(Path.Combine(output, "mobile", "Content", "a.pak")) == "small" &&
        local.LocalFileCount == 4 && local.RemoteFileCount == 0 && local.LocalBytes == 19,
        "Browser packages or size accounting were overwritten.");
    var previous = WebAssetPackager.DistributePayload(desktop, output, remote, WebAssetDeliveryMode.SubpackageOnly);
    using var normal = JsonDocument.Parse(File.ReadAllText(previous.PackageIndexPath));
    Check(!normal.RootElement.TryGetProperty("mobileContent", out _), "Default package index changed.");

    string page = "Content/WorldPages/" + Guid.NewGuid().ToString("N") + ".bin";
    Directory.CreateDirectory(Path.Combine(desktop, "Content", "WorldPages"));
    File.WriteAllText(Path.Combine(desktop, page), "detail");
    string boot = Path.Combine(tmp.FullName, "mini", "cdn");
    var hybrid = WebAssetPackager.DistributePayload(desktop, boot, remote, WebAssetDeliveryMode.HybridFirstSceneAndCdn,
        "https://example.invalid/hybrid/", aliasDisallowedLocalExtensionsToBin: true);
    Check(hybrid.RemoteFileCount == 1 && hybrid.RemoteBytes == 6 &&
        File.ReadAllText(Path.Combine(remote, page)) == "detail" && !File.Exists(Path.Combine(boot, page)) &&
        File.ReadAllText(hybrid.PackageIndexPath).Contains(page, StringComparison.Ordinal) &&
        File.ReadAllText(hybrid.CdnManifestPath!).Contains(page, StringComparison.Ordinal) &&
        WebAssetPackager.ShouldPlaceInLocalSubpackage(page, WebAssetDeliveryMode.SubpackageOnly) &&
        !WebAssetPackager.ShouldPlaceInLocalSubpackage(page.Replace('/', '\\'), WebAssetDeliveryMode.HybridFirstSceneAndCdn),
        "World pages must remain indexed and separately downloadable in hybrid mini-games.");
}
finally
{
    tmp.Delete(recursive: true);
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
Console.WriteLine("PASS: runtime shader variants, browser device packages, package ownership and streaming.");
