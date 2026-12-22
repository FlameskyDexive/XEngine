// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using XEngine.Data.Provenance;
using XEngine.Echo;

namespace XEngine.Data.Provenance.Benchmarks;

/// <summary>
/// A0-cont Undo delta path benchmark. The FlushPendingRecords loop today does:
///   after = Serialize(target); if (!before.Equals(after)) record(...);
/// A0-cont adds, only when Equals is false (a real change): CreateDelta(before, after) + provenance.
/// This measures both branches so the cost of the new path is backed by evidence (AGENTS.md).
///
/// Run: dotnet run -c Release --project Tools/XEngine.Data.Provenance.Benchmarks
/// </summary>
[MemoryDiagnoser]
public class DeltaPathBenchmarks
{
    // A representative GameObject-shaped tree: Name + Transform(Position/Rotation/Scale) + a few
    // scalar component fields. Roughly the size the editor serializes per gizmo-drag target.
    private EchoObject _before = null!;
    private EchoObject _afterNoChange = null!;   // identical → Equals true (no-op frame)
    private EchoObject _afterChanged = null!;    // one field differs → Equals false (real edit)

    [GlobalSetup]
    public void Setup()
    {
        _before = MakeGo("Main Camera", 0f, 1f, -5f, fov: 60f);
        _afterNoChange = MakeGo("Main Camera", 0f, 1f, -5f, fov: 60f);
        _afterChanged = MakeGo("Main Camera", 0f, 4.5f, -5f, fov: 60f);
    }

    /// <summary>The existing Equals short-circuit on a NO-OP frame (most frames): the cost A0-cont
    /// pays before deciding whether to build a delta. This is the baseline — A0-cont adds nothing
    /// here because Equals returns true.</summary>
    [Benchmark(Baseline = true)]
    public bool Equals_NoChangeFrame() => _before.Equals(_afterNoChange);

    /// <summary>The existing Equals check on a REAL-CHANGE frame: returns false. A0-cont's added cost
    /// is whatever comes AFTER this returns false (the CreateDelta below).</summary>
    [Benchmark]
    public bool Equals_RealChangeFrame() => _before.Equals(_afterChanged);

    /// <summary>A0-cont's added work on a real-change frame: build the structured delta + provenance.
    /// This is the ONLY new allocation/complexity, and it runs only when Equals was false.</summary>
    [Benchmark]
    public EchoObject CreateDelta_RealChangeFrame()
        => ProvenancedDelta.Create(_before, _afterChanged, ChangeProvenance.ForEditor("move"));

    /// <summary>The full A0-cont decision as it runs in FlushPendingRecords: Equals, then (only on
    /// change) CreateDelta. Compare its delta-vs-baseline to see the real per-change overhead.</summary>
    [Benchmark]
    public EchoObject FullA0ContPath_RealChangeFrame()
    {
        if (!_before.Equals(_afterChanged)) return EchoObject.NewCompound(); // matched no-change
        return ProvenancedDelta.Create(_before, _afterChanged, ChangeProvenance.ForEditor("move"));
    }

    private static EchoObject MakeGo(string name, float x, float y, float z, float fov)
    {
        EchoObject go = EchoObject.NewCompound();
        go["Name"] = new EchoObject(name);
        go["Identifier"] = new EchoObject(Guid.NewGuid().ToString());

        EchoObject transform = EchoObject.NewCompound();
        EchoObject pos = EchoObject.NewCompound();
        pos["X"] = new EchoObject(x);
        pos["Y"] = new EchoObject(y);
        pos["Z"] = new EchoObject(z);
        transform["_localPosition"] = pos;
        EchoObject rot = EchoObject.NewCompound();
        rot["X"] = new EchoObject(0f); rot["Y"] = new EchoObject(0f); rot["Z"] = new EchoObject(0f); rot["W"] = new EchoObject(1f);
        transform["_localRotation"] = rot;
        EchoObject scl = EchoObject.NewCompound();
        scl["X"] = new EchoObject(1f); scl["Y"] = new EchoObject(1f); scl["Z"] = new EchoObject(1f);
        transform["_localScale"] = scl;
        go["Transform"] = transform;

        EchoObject cam = EchoObject.NewCompound();
        cam["FieldOfView"] = new EchoObject(fov);
        cam["NearClipPlane"] = new EchoObject(0.1f);
        cam["FarClipPlane"] = new EchoObject(100f);
        EchoObject comps = EchoObject.NewList();
        comps.ListAdd(cam);
        go["Components"] = comps;
        go["Children"] = EchoObject.NewList();
        return go;
    }
}

public static class Program
{
    public static void Main(string[] args) =>
        BenchmarkRunner.Run<DeltaPathBenchmarks>();
}
