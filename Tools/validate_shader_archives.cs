#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_shader_archives.cs [-- path/to/legacy-web-shader-pack]
using System.Buffers.Binary;
using System.IO.Compression;
using XEngine.Runtime.RHI.Shaders;

static void Check(bool value, string message)
{
    if (!value) throw new InvalidDataException(message);
}

static void Invalid(Action test, string message)
{
    try { test(); }
    catch (InvalidDataException) { return; }
    catch (EndOfStreamException) { return; }
    throw new InvalidOperationException(message);
}

static void Inspect(string pack, string[] sources)
{
    using var provider = ShaderPackArchive.OpenProvider(File.OpenRead(pack), pack);
    Check(provider.OpenRead("not-here.xshader") == null, "Asset not in the package unexpectedly loaded.");
    // Revisit the first entry after crossing multiple block boundaries.
    for (int i = 0; i <= sources.Length; ++i)
    {
        string path = sources[i % sources.Length];
        byte[] expected = File.ReadAllBytes(path);
        using var stream = provider.OpenRead(Path.GetFileName(path)) ?? throw new FileNotFoundException(path);
        byte[] data = new byte[expected.Length];
        stream.ReadExactly(data);
        Check(stream.ReadByte() == -1 && data.AsSpan().SequenceEqual(expected), "Entry changed: " + path);
    }
}

var root = Directory.CreateTempSubdirectory("xengine-shader-archives-");
try
{
    string src = root.CreateSubdirectory("raw").FullName;
    string native = Path.Join(root.FullName, "native.xshaderpack");
    string web = Path.Join(root.FullName, "web.xshaderpack");
    string legacy = Path.Join(root.FullName, "old.xshaderpack");
    var random = new Random(9452);
    byte[] reference = new byte[16384];
    random.NextBytes(reference);
    File.WriteAllBytes(Path.Join(src, "empty.xshader"), []);
    File.WriteAllBytes(Path.Join(src, "catalog.xshadercatalog"), [1, 2, 3, 4]);
    for (int i = 0; i < 36; ++i)
    {
        reference[i * 101]++;
        File.WriteAllBytes(Path.Join(src, $"test-{i:D3}.xshader"), reference);
    }
    File.WriteAllBytes(Path.Join(src, "wide.xshader"), new byte[300000]);
    var files = Directory.GetFiles(src);
    ZipFile.CreateFromDirectory(src, legacy);
    ShaderPackArchive.WriteFromDirectory(src, native);
    long length = ShaderPackArchive.WriteZLibFromDirectory(src, web);
    Inspect(native, files);
    Inspect(web, files);
    Inspect(legacy, files);
    byte[] blob = File.ReadAllBytes(web);
    Check(length == blob.Length && length < new FileInfo(legacy).Length, "No compression benefit.");
    Check(BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(4)) == 2 &&
          BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(8)) >= 4, "Web blocks missing.");
    ShaderPackArchive.WriteZLibFromDirectory(src, web);
    Check(blob.AsSpan().SequenceEqual(File.ReadAllBytes(web)), "Unstable web pack.");
    void Open()
    {
        using var p = ShaderPackArchive.OpenProvider(new MemoryStream(blob), "malformed");
        using var catalog = p.OpenRead("catalog.xshadercatalog");
    }
    blob[4] = 3;
    Invalid(Open, "Unsupported version accepted.");
    blob[4] = 2;
    blob[6] = 1;
    Invalid(Open, "Unsupported flags accepted.");
    blob[6] = 0;
    int offset = checked((int)BinaryPrimitives.ReadInt64LittleEndian(blob.AsSpan(16)));
    blob[offset] ^= 16;
    Invalid(Open, "Corrupt zlib header accepted.");
    Console.WriteLine("PASS deterministic web blocks, ZLib, Brotli, ZIP, empty, oversized and malformed records.");

    if (args.Length == 1)
    {
        string existing = Path.GetFullPath(args[0]);
        string artifacts = root.CreateSubdirectory("artifacts").FullName;
        ZipFile.ExtractToDirectory(existing, artifacts);
        var inputs = Directory.GetFiles(artifacts);
        long bytes = ShaderPackArchive.WriteZLibFromDirectory(artifacts, web);
        Inspect(web, inputs);
        Console.WriteLine($"PASS {inputs.Length} entries. Previous {new FileInfo(existing).Length} bytes, web {bytes} bytes.");
    }
}
finally
{
    root.Delete(recursive: true);
}
