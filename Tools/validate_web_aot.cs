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
    foreach (bool core in new[] { false, true })
    {
        string assembly = (core ? typeof(object) : typeof(Float3)).Assembly.Location;
        var summary = WebAotProfileGenerator.Generate(file, [assembly], maxMethods: 1100);
        // Search the owner of each method, not just names in the bytes. A
        // signature on Float4x4 may reference Quaternion without compiling it.
        using var reader = new BinaryReader(File.OpenRead(file));
        if (!reader.ReadBytes(10).AsSpan().SequenceEqual("AOTPROFILE"u8) ||
            reader.ReadUInt16() != 0 || reader.ReadUInt16() != 1)
            throw new InvalidDataException("Unexpected profile header.");
        string ReadName() => System.Text.Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
        var types = new Dictionary<int, string>();
        var methods = new HashSet<(string Type, string Name)>();
        bool rotation = false;
        while (true)
        {
            byte kind = reader.ReadByte();
            int id = reader.ReadInt32();
            if (kind == 0) break;
            switch (kind)
            {
                case 1:
                    ReadName();
                    ReadName();
                    break;
                case 2:
                    reader.ReadByte();
                    reader.ReadInt32();
                    reader.ReadInt32();
                    types.Add(id, ReadName());
                    break;
                case 4:
                    string owner = types[reader.ReadInt32()];
                    reader.ReadInt32();
                    reader.ReadInt32();
                    string method = ReadName();
                    string signature = ReadName();
                    methods.Add((owner, method));
                    rotation |= owner == "XEngine.Vector.Quaternion" && method == "op_Multiply"
                        && signature.Contains("XEngine.Vector.Float3", StringComparison.Ordinal);
                    break;
                default:
                    throw new InvalidDataException($"Unknown AOT profile record {kind}");
            }
        }
        if (core)
        {
            if (!methods.Contains(("System.String", "op_Equality")) ||
                !methods.Contains(("System.String", "GetNonRandomizedHashCode")) ||
                !methods.Contains(("System.String", "Equals")) ||
                !methods.Contains(("System.String", "GetHashCode")) ||
                methods.Contains(("System.String", "Format")) ||
                methods.Contains(("System.String", "Concat")))
                throw new InvalidDataException($"String comparison AOT coverage failed at {summary.MethodCount} methods.");
            Console.WriteLine($"PASS CoreLib profile includes ordinal comparisons and hashing, {summary.MethodCount} methods.");
            continue;
        }
        if (!methods.Contains(("XEngine.Vector.Float3", "get_XY")) ||
            !methods.Contains(("XEngine.Vector.Float4", "get_XYZ")) ||
            methods.Contains(("XEngine.Vector.Float4", "get_XZYW")) ||
            methods.Contains(("XEngine.Vector.Float3", "set_YZX")) ||
            !methods.Contains(("XEngine.Vector.Quaternion", "Inverse")) || !rotation)
            throw new InvalidDataException($"Vector AOT coverage failed at {summary.MethodCount} methods.");
        Console.WriteLine($"PASS Vector profile includes projection math and common accessors, {summary.MethodCount} methods.");
    }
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
