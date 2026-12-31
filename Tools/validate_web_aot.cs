#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:include ../XEngine.Editor/Projects/Build/Web/WebAotProfileGenerator.cs
#:property PublishAot=false

// dotnet run --file Tools/validate_web_aot.cs
// Exercise the real profile writer against the engine's vector library. The
// compiled type list is sorted, so expendable accessors on Float2/3/4 can
// otherwise consume all slots before Quaternion is reached.
using XEngine.Editor.Build.Web;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Vector;

var file = Path.Combine(Path.GetTempPath(), $"xengine-profile-{Guid.NewGuid():N}.aotprofile");
try
{
    foreach (Type source in new[] { typeof(Float3), typeof(object), typeof(VirtualGeometryViewBounds) })
    {
        bool runtime = source == typeof(VirtualGeometryViewBounds);
        bool core = source == typeof(object);
        string assembly = source.Assembly.Location;
        var summary = WebAotProfileGenerator.Generate(file, [assembly], maxMethods: runtime ? 4800 : 1100);
        // Search the owner of each method, not just names in the bytes. A
        // signature on Float4x4 may reference Quaternion without compiling it.
        using var reader = new BinaryReader(File.OpenRead(file));
        if (!reader.ReadBytes(10).AsSpan().SequenceEqual("AOTPROFILE"u8) ||
            reader.ReadUInt16() != 0 || reader.ReadUInt16() != 1)
            throw new InvalidDataException("Unexpected profile header.");
        string ReadName() => System.Text.Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
        var types = new Dictionary<int, string>();
        var methods = new HashSet<(string Type, string Name)>();
        bool rotation = false, pair = false, dictionary = false, nested = false, byRef = false, init = false;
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
                    pair |= owner == typeof(VirtualGeometryUpdateClock).FullName && method == "Predict"
                         && signature == "System.ValueTuple`2<single, single>(int)";
                    dictionary |= owner == "XEngine.Runtime.Rendering.MaterialUniformPacking"
                         && method == "ApplyReflectedTextureBindings"
                         && signature == "void(System.Collections.Generic.Dictionary`2<string, XEngine.Runtime.GraphicsTexture>," +
                            "XEngine.Runtime.Rendering.PropertyState,XEngine.Runtime.Resources.Shader,XEngine.Runtime.RHI.ShaderBindingSlot[])";
                    nested |= owner == "XEngine.Runtime.Rendering.SurfaceCacheGpuBvh" && method == "PackSnapshot"
                         && signature.Contains("MeshBlas, System.ValueTuple`2<int, int>>)", StringComparison.Ordinal);
                    byRef |= owner == "XEngine.Runtime.Rendering.StandardRenderPipeline" && method == "Render"
                         && signature == "void(XEngine.Runtime.Camera,XEngine.Runtime.Rendering.RenderingData " +
                            "modreq(System.Runtime.InteropServices.InAttribute)&)";
                    init |= owner == "XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchData/Level"
                         && method == "set_Error"
                         && signature == "void modreq(System.Runtime.CompilerServices.IsExternalInit)(single)";
                    rotation |= owner == "XEngine.Vector.Quaternion" && method == "op_Multiply"
                        && signature.Contains("XEngine.Vector.Float3", StringComparison.Ordinal);
                    break;
                default:
                    throw new InvalidDataException($"Unknown AOT profile record {kind}");
            }
        }
        if (runtime)
        {
            foreach (var (type, method) in new[] {
                (typeof(VirtualGeometryViewBounds), "Intersects"),
                (typeof(VirtualGeometryViewBounds), "Contains"),
                (typeof(VirtualGeometryViewBounds), "Inside"),
                (typeof(VirtualGeometryViewPath), "TryAppend"),
                (typeof(VirtualGeometryViewPath), "ClipBounds"),
                (typeof(VirtualGeometryUpdateClock), "Observe"),
                (typeof(VirtualGeometryUpdateClock), "Predict") })
            {
                if (!methods.Contains((type.FullName!, method)))
                    throw new InvalidDataException($"Missing {type.Name}.{method} from the Web geometry profile.");
            }
            if (!pair || !dictionary || !nested || !byRef || !init)
                throw new InvalidDataException($"Invalid Mono signature syntax: tuple={pair}, dictionary={dictionary}, nested={nested}, in={byRef}, init={init}.");
            Console.WriteLine($"PASS swept views, prediction and Mono generic and modified signatures in {summary.MethodCount} profiled methods.");
            continue;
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
// The generator reads assembly metadata directly without opening the editor.
namespace XEngine.Editor.Build.Web
{
    internal sealed record WebManagedAssemblyInput(string Name, string SourcePath, string Role);
}
