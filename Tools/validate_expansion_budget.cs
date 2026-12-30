#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// Force more material sections than fit into a 16-bit draw, using a small
// triangle for each. Verify that switching the scratch owner restores its data.
using System.Runtime.InteropServices;
using XEngine.Runtime;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

static void Require(bool ok, string reason)
{
    if (!ok) throw new InvalidOperationException(reason);
}

static byte[] Read(GraphicsBuffer buffer, int bytes) => Graphics.BackendDevice switch
{
    VulkanGraphicsDevice vk => vk.ReadBuffer(vk.Buffers[buffer.Handle], 0, bytes),
    WebGPUGraphicsDevice web => web.ReadBuffer(web.Buffers[buffer.Handle], 0, bytes),
    _ => throw new NotSupportedException()
};

var errors = new List<string>();
Debug.OnLog += (s, _, level) =>
{
    if (level is LogSeverity.Error or LogSeverity.Exception) errors.Add(s);
};
GraphicsBackendSelection.Preferred = Enum.Parse<GraphicsBackend>(args[0], true);
Graphics.Initialize(debug: true);
try
{
    using var scene = new Scene();
    var go = new GameObject("Expansion cache");
    scene.Add(go);
    using var material = new Material(Shader.LoadDefault(DefaultShader.Standard));
    using var extra = Graphics.CreateBuffer(BufferType.StructuredBuffer, new Float4[16]);
    using var index = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 });
    const int slots = 65535;
    foreach (int budget in new[] { 1, 2, 3 })
    {
        var view = new VirtualGeometryBatch.Storage(extra, index, extra, extra, 9) { ExpansionBuffers = budget };
        using var batch = new VirtualGeometryBatch(go, default, view, [material], []);
        var draws = new List<IRenderable>();
        void Publish(int total)
        {
            batch.Begin();
            for (int i = 0; i < total; i++)
                batch.Select(0, 3 * (i / slots), 3, 0, 0, 0);
            batch.Publish();
            draws.Clear();
            batch.Collect(draws);
            Require(batch.VisibleTriangles == total && draws.Count == (total + slots - 1) / slots, "Incomplete cut");
            var distinct = new HashSet<GraphicsBuffer>();
            foreach (VirtualGeometryBatch.BatchDraw draw in draws) distinct.Add(draw.VertexArray.Indices!);
            Require(distinct.Count == Math.Min(draws.Count, budget), "Unexpected number of buffers");
        }

        long tested = 0;
        void Verify(int n, int source = -1)
        {
            var draw = (VirtualGeometryBatch.BatchDraw)draws[n];
            using (var cmd = Graphics.GetCommandBuffer())
            {
                draw.Batch.Expand(cmd);
                Graphics.SubmitAndWait(cmd);
            }
            var values = MemoryMarshal.Cast<byte, uint>(Read(draw.VertexArray.Indices!, draw.Count * 4).AsSpan());
            for (int i = 0; i < values.Length; i++)
                if (values[i] != (uint)((i / 3 << 16) | ((source < 0 ? n : source) * 3 + i % 3)))
                    throw new Exception($"Index mismatch in partition {n} at {i}");
            tested += values.Length;
        }

        Publish(2);
        Verify(0);
        Publish(slots * 2 + 3);
        foreach (int part in new[] { 0, 1, 2, 0, 2, 1, 1, 0 }) Verify(part);
        // Exercise repeated ownership changes within one command buffer.
        using (var cmd = Graphics.GetCommandBuffer())
        {
            foreach (int n in new[] { 1, 2, 1, 0, 2 })
                ((VirtualGeometryBatch.BatchDraw)draws[n]).Batch.Expand(cmd);
            Graphics.SubmitAndWait(cmd);
        }
        Verify(2);
        Publish(0);
        Publish(slots + 1);
        Verify(1);
        Verify(0);

        // Keep each instance atomic, including when a set grows into two
        // physical slots or becomes empty. Compare the actual GPU index data
        // after every partial and complete publication, in both orders.
        void Fill(int source, int count = 1)
        {
            for (int i = 0; i < count; i++) batch.Select(0, 3 * source, 3, 0, source, 0);
        }
        void Expect(params (int Source, int Count)[] ranges)
        {
            draws.Clear();
            batch.Collect(draws);
            Require(batch.VisibleTriangles == ranges.Sum(r => r.Count), "Wrong partial triangle count");
            Require(draws.Count == ranges.Length, "Missing or duplicate partial draw");
            for (int k = 0; k < 2 * draws.Count; k++)
            {
                int i = k < draws.Count ? k : 2 * draws.Count - k - 1;
                Require(((VirtualGeometryBatch.BatchDraw)draws[i]).Count == 3 * ranges[i].Count, "Wrong partial span");
                Verify(i, ranges[i].Source);
            }
        }
        batch.Begin(3);
        Fill(1);
        Require(!batch.NextSegment(true), "Mixed cuts with different set counts");
        Fill(0);
        batch.NextSegment();
        Fill(2);
        batch.Publish();
        Expect((1, 1), (0, 1), (2, 1));
        batch.Begin(3);
        Fill(0, slots + 1);
        Require(batch.NextSegment(true), "No partial update");
        Expect((0, slots), (0, 1), (0, 1), (2, 1));
        Require(batch.NextSegment(true), "No empty update");
        Expect((0, slots), (0, 1), (2, 1));
        Fill(1, 31);
        batch.Publish();
        Expect((0, slots), (0, 1), (1, 31));
        batch.Begin(3);
        Fill(2, 2);
        Require(batch.NextSegment(true), "No shrinking update");
        Expect((2, 2), (1, 31));
        Fill(1, 7);
        // A restart must never show the seven uncommitted instances.
        batch.Begin(3);
        Fill(0);
        Require(!batch.NextSegment(true), "Exposed an abandoned set");
        Expect((2, 2), (1, 31));
        Fill(2);
        batch.NextSegment();
        bool rejected = false;
        try { batch.NextSegment(true); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected, "Accepted an extra set");
        batch.Publish();
        Expect((0, 1), (2, 1));
        batch.Begin(3);
        rejected = false;
        try { batch.Publish(); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected, "Accepted an incomplete cut");
        Publish(slots + 1);
        Verify(0);
        Verify(1);
        Require(errors.Count == 0, string.Join("\n", errors));
        Console.WriteLine($"PASS {args[0]} budget={budget} compared {tested} expanded indices with cache reuse and growth");
    }
}
finally
{
    Graphics.Dispose();
}
