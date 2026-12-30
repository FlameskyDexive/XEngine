#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// No Android SDK, editor or hardware is needed for this packaging regression.
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using XEngine.Editor.AssetBundles.PlatformVariants;
using XEngine.Editor.Build.Android;
using XEngine.Runtime;

static void Check(bool ok, string what)
{
    if (!ok) throw new InvalidDataException(what);
}

var temp = Directory.CreateTempSubdirectory("xe-android-texture-");
try
{
    Guid image = Guid.NewGuid(), other = Guid.NewGuid();
    byte[] original = "RGBA input before the final transform"u8.ToArray();
    byte[] final = "packed Echo"u8.ToArray();
    string sourceHash = Convert.ToHexString(SHA256.HashData(original));
    string finalHash = Convert.ToHexString(SHA256.HashData(final));
    var settings = new TexturePlatformSettings();
    var plan = new AndroidTextureVariantBuildPlan();
    plan.Entries.Add(new AndroidTextureVariantBuildEntry(image, "Scenery.png", original, original,
        original.Length, sourceHash, sourceHash, TextureVariantFormat.Automatic, TextureVariantFormat.RGBA32,
        true, "test", 2048, 50, false, true, false, 1, 1, 1, false, "rgba8", $"{image}.asset"));
    foreach (var mode in new[] { AssetPackagingMode.LooseFiles, AssetPackagingMode.XEnginePak })
    {
        string root = Path.Combine(temp.FullName, mode.ToString());
        string content = Directory.CreateDirectory(Path.Combine(root, "Content")).FullName;
        string container;
        if (mode == AssetPackagingMode.XEnginePak)
        {
            container = "Content/data_7.xenginepak";
            using var zip = ZipFile.Open(Path.Combine(root, container), ZipArchiveMode.Create);
            using (var entry = zip.CreateEntry($"{image}.asset").Open()) entry.Write(final);
            using (var entry = zip.CreateEntry($"{other}.asset").Open()) entry.Write(original);
        }
        else
        {
            container = $"Content/{image}.asset";
            File.WriteAllBytes(Path.Combine(content, $"{image}.asset"), final);
            File.WriteAllBytes(Path.Combine(content, $"{other}.asset"), original);
        }

        var physical = AndroidAssetPayloadInspector.Inspect(root, mode, [image, other],
            textureGuids: new HashSet<Guid> { image });
        Check(physical.IsExactClosure && physical.Assets.Count == 2, "Closure");
        Check(physical.Assets[other].TexturePayloadSha256 == null, "Hashed unrelated geometry");
        Check(physical.Assets[image].TexturePayloadSha256 == finalHash, "Wrong physical digest");
        string path = Path.Combine(root, AndroidTextureVariantManifest.FileName);
        Check(AndroidTextureVariantManifest.WritePlan(path, settings, default, plan, physical) == 1, "Count");
        using var json = JsonDocument.Parse(File.ReadAllBytes(path));
        var texture = json.RootElement.GetProperty("textures")[0];
        Check(texture.GetProperty("sourcePayloadSha256").GetString() == sourceHash, "Lost source digest");
        Check(texture.GetProperty("packagedPayloadSha256").GetString() == finalHash, "Used pre-transform digest");
        Check(texture.GetProperty("packagedPayloadBytes").GetInt64() == final.Length, "Wrong packaged size");
        Check(texture.GetProperty("container").GetString() == container, "Wrong container");
        Check(texture.GetProperty("payloadFormat").GetString() == "rgba8", "Lost format");
        var invalid = new AndroidTextureVariantBuildPlan();
        invalid.Entries.Add(plan.Entries[0] with { EncodedPayload = true });
        try
        {
            AndroidTextureVariantManifest.WritePlan(path, settings, default, invalid, physical);
            throw new Exception("Accepted a modified GPU texture.");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("Encoded texture changed")) { }
        Console.WriteLine($"PASS {mode} final payload length/digest, source identity, selective hashing, container and encoded-byte mismatch");
    }
}
finally
{
    temp.Delete(recursive: true);
}
