using System.Collections.Generic;

using BenchmarkDotNet.Attributes;

using XEngine.NodePlay;

namespace XEngine.Runtime.Benchmarks;

/// <summary>
/// Hot-path sanity for NodePlay parameter/blackboard plumbing: these calls sit inside every
/// condition/decorator evaluation once graphs run, so they must be allocation-free and cheap.
/// Numbers land in docs/superpowers/evidence/nodeplay/.
/// </summary>
[MemoryDiagnoser]
public class NodePlayBlackboardBenchmarks
{
    private readonly NPBlackboardSource _local = new();
    private readonly NPBlackboardSource _objectScope = new();
    private readonly NPParameter _inline = new() { InlineValue = 0.35f };
    private readonly NPParameter _bound = new() { VariableName = "speed" };
    private float _sink;

    public NodePlayBlackboardBenchmarks()
    {
        _local.Identifier = "Graph";
        _local.Add("speed", 2.5f);
        _local.Add("heat", 61f);

        _objectScope.Identifier = "Soldier";
        NPGlobalBlackboards.Default.Add("morale", 0.75f);
        _objectScope.Parent = NPGlobalBlackboards.Default;
        _local.Parent = _objectScope;
    }

    [Benchmark(Baseline = true)]
    public void Parameter_Inline()
        => _sink = _inline.GetValue(_local, 0f);

    [Benchmark]
    public void Parameter_BoundLocalVariable()
        => _sink = _bound.GetValue(_local, 0f);

    [Benchmark]
    public void Blackboard_ChainedToGlobal_SlashLookup()
        => _sink = _local.GetValue<float>("Global/morale", 0f);

    [Benchmark]
    public void Converter_IntToFloat_CoercionOnRead()
        => _sink = _local.Add("count", 7).GetValue(0f);
}
