#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_vulkan_position.cs
using System.Runtime.InteropServices;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

const string varyings = """
    struct Varyings
    {
        float4 p : SV_Position;
        float3 n : TEXCOORD0;
    };

    """;
foreach (bool depthOnly in new[] { true, false })
{
    var result = new RuntimeSlangShaderCompiler().Compile(new ShaderCompileRequest
    {
        TargetBackend = GraphicsBackend.Vulkan,
        Language = ShaderLanguage.Hlsl,
        ShaderName = "PrimedPosition",
        PassName = depthOnly ? "Depth" : "Lit",
        VertexSource = varyings + """
            cbuffer Frame { float4x4 projection; float4x4 transform; };
            Varyings main(float3 p : POSITION, float3 n : NORMAL)
            {
                Varyings o;
                o.p = mul(projection, mul(transform, float4(p, 1)));
                o.n = n;
                return o;
            }
            """,
        FragmentSource = varyings + (depthOnly ?
            "float4 main(Varyings v) : SV_Target { return 0; }" :
            "float4 main(Varyings v) : SV_Target { return float4(v.n, v.p.z); }")
    });
    if (!result.Success) throw new Exception(result.ErrorMessage);
    var vertex = result.VertexBytecode!;
    CheckDecorations(vertex, true);
    CheckDecorations(result.FragmentBytecode!, false);
    if (!ReferenceEquals(vertex, RuntimeSlangShaderCompiler.NormalizeSpirvVertexPosition(vertex)))
        throw new Exception("Applied the position decoration twice.");
}

// Independent word-level fixtures for block members, another member
// already marked invariant, missing positions and malformed instructions.
static byte[] Words(params uint[] words) => MemoryMarshal.AsBytes(words.AsSpan()).ToArray();
const uint magic = 0x07230203, decorate = (3u << 16) | 71, member = (4u << 16) | 72;
byte[] block = Words(magic, 0x10500, 0, 41, 0, member, 7, 1, 18, member + (1u << 16), 7, 2, 11, 0);
byte[] expected = Words(magic, 0x10500, 0, 41, 0, member, 7, 1, 18, member, 7, 2, 18,
    member + (1u << 16), 7, 2, 11, 0);
if (!expected.AsSpan().SequenceEqual(RuntimeSlangShaderCompiler.NormalizeSpirvVertexPosition(block)))
    throw new Exception("Incorrect per-vertex block decoration.");
foreach (var source in new[] {
    expected,
    Words(magic, 0x10500, 0, 41, 0, decorate + (1u << 16), 7, 11, 0, decorate, 7, 18),
    Words(magic, 0x10500, 0, 41, 0, decorate + (1u << 16), 7, 11, 42),
    Words(magic, 0x10500, 0, 41, 0, 0),
    Words(magic, 0x10500, 0, 41, 0, member + (1u << 16), 7),
    block[..^1] })
    if (!ReferenceEquals(source, RuntimeSlangShaderCompiler.NormalizeSpirvVertexPosition(source)))
        throw new Exception("Changed an unrelated, malformed or already invariant module.");

Console.WriteLine("PASS invariant Vulkan position for depth, color, interface blocks and idempotent compilation.");

static void CheckDecorations(byte[] module, bool vertex)
{
    var words = MemoryMarshal.Cast<byte, uint>(module.AsSpan());
    var positions = new List<(uint, uint)>();
    var invariants = new List<(uint, uint)>();
    for (int i = 5; i < words.Length;)
    {
        int length = (int)(words[i] >> 16);
        if (length == 0 || length > words.Length - i) throw new Exception("Invalid instruction size.");
        uint op = words[i] & 0xffff;
        if (op is 71 or 72)
        {
            int start = op == 71 ? 2 : 3;
            var id = (words[i + 1], op == 71 ? uint.MaxValue : words[i + 2]);
            if (length == start + 2 && words[i + start] == 11 && words[i + start + 1] == 0)
                positions.Add(id);
            if (length == start + 1 && words[i + start] == 18)
                invariants.Add(id);
        }
        i += length;
    }
    if ((vertex ? positions.Count != 1 : positions.Count != 0) || !CollectionsMarshal.AsSpan(positions).SequenceEqual(CollectionsMarshal.AsSpan(invariants)))
        throw new Exception("Expected exactly the vertex Position output to be invariant.");
}
