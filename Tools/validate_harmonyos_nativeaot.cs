#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_harmonyos_nativeaot.cs
// Test profile serialization and the managed project template without importing an SDK bundle.
using System.Xml.Linq;
using XEngine.Echo;
using XEngine.Editor.Build.HarmonyOS;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Projects.Build;

foreach (var (abi, rid) in new[] { ("arm64-v8a", "linux-musl-arm64"), ("x86_64", "linux-musl-x64") })
{
    var settings = new HarmonyOSBuildProfile { OutputMode = HarmonyOSOutputMode.Hap };
    settings.SelectTargetAbi(abi);
    var profile = new BuildProfile { PipelineId = "xengine.harmonyos", PlatformSettings = settings };
    var yaml = Serializer.Serialize(profile, TypeMode.Auto).WriteToYaml();
    var saved = Serializer.Deserialize<BuildProfile>(EchoObject.ReadFromYaml(yaml));
    if (saved?.PlatformSettings is not HarmonyOSBuildProfile loaded || loaded.TargetAbis.Count != 1 ||
        loaded.TargetAbis[0] != abi || loaded.OutputMode != HarmonyOSOutputMode.Hap)
        throw new InvalidDataException("HarmonyOS build settings were lost on reload.");

    loaded.ValidateForBuild();
    string target = HarmonyOSAbiMapper.ToRuntimeIdentifier(loaded.TargetAbis[0]);
    var project = XElement.Parse(HarmonyOSPlayerProjectGenerator.CreateProject("1.0.0", target, []));
    var group = project.Element("PropertyGroup")!;
    if (group.Element("RuntimeIdentifier")?.Value != rid || group.Element("PublishAot")?.Value != "true" ||
        group.Element("NativeLib")?.Value != "Shared" || group.Element("OpenHarmonyTarget")?.Value != "true" ||
        group.Element("AssemblyName")?.Value != "libxengine_player")
        throw new InvalidDataException($"Incorrect HarmonyOS NativeAOT project for {abi}.");
}
Console.WriteLine("HarmonyOS NativeAOT profile and project template checks passed.");
