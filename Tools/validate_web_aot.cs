#!/usr/bin/env dotnet
#:project ../ThirdParty/Vector/Vector/Vector.csproj
#:include ../XEngine.Editor/Projects/Build/Web/WebAotProfileGenerator.cs
#:property PublishAot=false

// dotnet run --file Tools/validate_web_aot.cs
// Exercise the real profile writer against the engine's vector library. The
// compiled type list is sorted, so expendable accessors on Float2/3/4 can
// otherwise consume all slots before Quaternion is reached.
using XEngine.Editor.Build.Web;
using XEngine.Vector;

var file = Path.Combine(Path.GetTempPath(), $"xengine-profile-{Guid.NewGuid():N}.aotprofile");
try
{
    var summary = WebAotProfileGenerator.Generate(file, [typeof(Float3).Assembly.Location], maxMethods: 1100);
    ReadOnlySpan<byte> data = File.ReadAllBytes(file);
    if (!data.StartsWith("AOTPROFILE"u8) || data.IndexOf("\u0006\0\0\0get_XY"u8) < 0 || data.IndexOf("\u0007\0\0\0get_XYZ"u8) < 0 ||
        data.IndexOf("get_XZYW"u8) >= 0 || data.IndexOf("set_YZX"u8) >= 0 ||
        data.IndexOf("XEngine.Vector.Quaternion"u8) < 0 || data.IndexOf("Inverse"u8) < 0)
        throw new InvalidDataException($"Vector AOT coverage failed under the normal tier budget ({summary.MethodCount} methods).");
    Console.WriteLine($"PASS Vector profile includes projection math and common accessors, {summary.MethodCount} methods.");
}
finally
{
    File.Delete(file);
}

// Only the optional path discovery helper consumes editor project inputs.
// The generator reads metadata from a compiled vector assembly directly.
namespace XEngine.Editor.Build.Web
{
    internal sealed record WebManagedAssemblyInput(string Name, string SourcePath, string Role);
}
