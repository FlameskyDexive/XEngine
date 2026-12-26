#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_android_nativeaot.cs
// Profile round-trip and project export only. No NDK, Android SDK or connected device required.
using System.Text.Json;
using System.Xml.Linq;
using XEngine.Echo;
using XEngine.Editor.Build.Android;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Projects.Build;

var root = Directory.CreateTempSubdirectory("xengine-android-aot-");
try
{
    var android = new AndroidBuildProfile
    {
        RuntimeBackend = AndroidRuntimeBackend.NativeAOT,
        TargetAbis = ["arm64-v8a", "armeabi-v7a"],
    };
    foreach (var (abi, rid) in new[] { ("arm64-v8a", "linux-bionic-arm64"), ("x86_64", "linux-bionic-x64") })
    {
        android.NativeAotAbi = abi;
        var profile = new BuildProfile { PipelineId = "xengine.android", PlatformSettings = android };
        string path = Path.Combine(root.FullName, abi + ".buildprofile");
        File.WriteAllText(path, Serializer.Serialize(profile, TypeMode.Auto).WriteToYaml());
        var saved = Serializer.Deserialize<BuildProfile>(EchoObject.ReadFromYaml(File.ReadAllText(path)));
        if (saved?.PlatformSettings is not AndroidBuildProfile loaded || loaded.RuntimeBackend != AndroidRuntimeBackend.NativeAOT)
            throw new InvalidDataException("Android runtime backend was lost on reload.");

        var layout = await AndroidNativeAotProjectGenerator.GenerateAsync(Path.Combine(root.FullName, abi),
            new AndroidPlayerProjectOptions { TargetAbis = loaded.ResolveTargetAbis() });
        var properties = XElement.Load(layout.PlayerProjectPath).Element("PropertyGroup")!;
        using var json = JsonDocument.Parse(File.ReadAllText(layout.ProjectMetadataPath));
        var metadata = json.RootElement;
        if (properties.Element("PublishAot")?.Value != "true" || properties.Element("NativeLib")?.Value != "Shared" ||
            properties.Element("RuntimeIdentifier")?.Value != rid || metadata.GetProperty("abi").GetString() != abi ||
            metadata.GetProperty("runtimeIdentifier").GetString() != rid || metadata.GetProperty("runtimeBackend").GetString() != "NativeAOT")
            throw new InvalidDataException($"Incorrect generated NativeAOT project for {abi}.");

        loaded.RuntimeBackend = AndroidRuntimeBackend.CoreCLR;
        if (loaded.ResolveTargetAbis() is not ["arm64-v8a", "armeabi-v7a"])
            throw new InvalidDataException("Switching back to CoreCLR lost the multi-ABI selection.");
    }

    android.NativeAotAbi = "";
    android.TargetAbis = ["x86_64"];
    if (android.ResolveTargetAbis() is not ["x86_64"])
        throw new InvalidDataException("Legacy single-ABI profile changed.");
    foreach (var unsupported in new string[][] { ["arm64-v8a", "x86_64"], ["armeabi-v7a"] })
    {
        android.TargetAbis = [.. unsupported];
        try { android.ResolveTargetAbis(); throw new InvalidDataException("Accepted invalid NativeAOT ABI selection."); }
        catch (NotSupportedException) { }
    }
    Console.WriteLine("Android NativeAOT profile and project export checks passed.");
}
finally { root.Delete(recursive: true); }
