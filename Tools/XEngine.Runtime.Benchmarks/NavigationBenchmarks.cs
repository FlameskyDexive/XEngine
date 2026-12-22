// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;

using DotRecast.Detour.Crowd;

using XEngine.Runtime.Navigation;
using XEngine.Vector;

namespace XEngine.Runtime.Benchmarks;

[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class NavigationBenchmarks
{
    private NavMeshData _data = null!;
    private readonly NavMeshPath _path = new();
    private DtCrowdAgent[] _agents = [];
    private Float3 _start = new(2f, 0f, 2f);
    private Float3 _end = new(18f, 0f, 18f);

    [GlobalSetup]
    public void Setup()
    {
        NavMesh.RemoveAllNavMeshData();
        _data = NavMeshBuilder.Build(
        [
            new Float3(0f, 0f, 0f),
            new Float3(20f, 0f, 0f),
            new Float3(20f, 0f, 20f),
            new Float3(0f, 0f, 20f),
        ], [0, 1, 2, 0, 2, 3], new NavMeshBuildSettings
        {
            TileSize = 0,
            CellSize = 0.3f,
            CellHeight = 0.2f,
            AgentRadius = 0.4f,
            AgentHeight = 2f,
            AgentMaxClimb = 0.4f,
            AgentMaxSlope = 45f,
        });
        NavMesh.AddNavMeshData(_data);

        NavMeshCrowdParams p = NavMeshCrowdParams.Default;
        p.Radius = 0.35f;
        p.MaxSpeed = 3.5f;
        p.Acceleration = 8f;
        _agents = new DtCrowdAgent[100];
        for (int i = 0; i < _agents.Length; i++)
        {
            int row = i / 10;
            int col = i % 10;
            Float3 spawn = new(2f + col * 1.6f, 0f, 2f + row * 1.6f);
            _agents[i] = NavMesh.Crowd.AddAgent(spawn, p);
            NavMesh.Crowd.SetDestination(_agents[i], new Float3(18f - col * 0.1f, 0f, 18f - row * 0.1f));
        }

        // Warm crowd queues / path cache so the measured Update is steady-state.
        for (int i = 0; i < 8; i++)
            NavMesh.Crowd.Update(1f / 60f);
        NavMesh.CalculatePath(_start, _end, _path);
        NavMesh.SamplePosition(_start, out _, 2f);
    }

    [GlobalCleanup]
    public void Cleanup() => NavMesh.RemoveAllNavMeshData();

    [Benchmark]
    [BenchmarkCategory("Query")]
    public bool CalculatePath_ReusedBuffer() => NavMesh.CalculatePath(_start, _end, _path);

    [Benchmark]
    [BenchmarkCategory("Query")]
    public bool SamplePosition() => NavMesh.SamplePosition(_start, out _, 2f);

    [Benchmark]
    [BenchmarkCategory("Crowd")]
    public void CrowdUpdate_100Agents() => NavMesh.Crowd.Update(1f / 60f);
}
