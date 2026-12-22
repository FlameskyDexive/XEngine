// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Globalization;
using System.Text;

using XEngine.Animation;
using XEngine.Playables;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Runtime.Benchmarks;

/// <summary>
/// Fast allocation + timing probe for the animation hot paths (single-clip, crossfade mixer,
/// BlendTree). Reports allocated bytes per Evaluate (must be 0 — the zero-alloc contract) and
/// nanoseconds per frame. Cheaper than a full BenchmarkDotNet run; writes a CSV the perf-validation
/// evidence pipeline consumes.
/// </summary>
internal static class AnimationPerfProbe
{
    private const int BoneCount = 32;
    private const float Dt = 1f / 60f;

    public static void Run(string outputPath)
    {
        var csv = new StringBuilder();
        csv.AppendLine("Scenario,Bones,AllocatedBytesPerFrame,NanosecondsPerFrame");

        Measure(csv, "SingleClip", BuildSingleClip());
        Measure(csv, "CrossfadeMixer", BuildCrossfade());
        Measure(csv, "EasedCrossfade", BuildEasedCrossfade());
        Measure(csv, "BlendTree1D", BuildBlendTree());

        string? directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllText(outputPath, csv.ToString());
    }

    private static void Measure(StringBuilder csv, string scenario, GraphCtx ctx)
    {
        for (int i = 0; i < 1000; i++) // warm up JIT + one-time work.
            ctx.Graph.Evaluate(Dt);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        const int frames = 10_000;
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < frames; i++)
            ctx.Graph.Evaluate(Dt);
        sw.Stop();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;

        double nsPerFrame = sw.Elapsed.TotalMilliseconds * 1_000_000.0 / frames;
        double bytesPerFrame = allocated / (double)frames;

        csv.Append(scenario).Append(',')
           .Append(BoneCount.ToString(CultureInfo.InvariantCulture)).Append(',')
           .Append(bytesPerFrame.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
           .AppendLine(nsPerFrame.ToString("F2", CultureInfo.InvariantCulture));

        ctx.Graph.Destroy();
    }

    private static SkeletonBinding BuildSkeleton()
    {
        var root = new GameObject("Armature");
        for (int i = 0; i < BoneCount; i++)
        {
            var b = new GameObject("Bone" + i);
            b.SetParent(root);
        }
        return SkeletonBinding.Build(root.Transform);
    }

    private static AnimationClip MakeClip(string name, float pos)
    {
        var clip = new AnimationClip { Name = name, Duration = 1f };
        clip.Wrap = AnimationWrapMode.Loop;
        for (int i = 0; i < BoneCount; i++)
        {
            var bone = new AnimationClip.AnimBone { BoneName = "Bone" + i };
            bone.PosX = new AnimationCurve(new[] { new KeyFrame(0, pos), new KeyFrame(1f, pos) });
            bone.PosY = new AnimationCurve(new[] { new KeyFrame(0, 0) });
            bone.PosZ = new AnimationCurve(new[] { new KeyFrame(0, 0) });
            clip.AddBone(bone);
        }
        return clip;
    }

    private static GraphCtx BuildSingleClip()
    {
        var binding = BuildSkeleton();
        var playable = new AnimationClipPlayable(MakeClip("idle", 1f));
        playable.Bind(binding);
        playable.Play();
        playable.Weight = 1f;

        var graph = new PlayableGraph(new GameClock());
        graph.AddOutput(new AnimationPlayableOutput { Source = playable, Binding = binding });
        graph.Root = playable;
        return new GraphCtx(graph);
    }

    private static GraphCtx BuildCrossfade()
    {
        var binding = BuildSkeleton();
        var a = new AnimationClipPlayable(MakeClip("a", 0f)); a.Bind(binding); a.Play(); a.Weight = 0.5f; a.SetTime(0);
        var b = new AnimationClipPlayable(MakeClip("b", 1f)); b.Bind(binding); b.Play(); b.Weight = 0.5f; b.SetTime(0);

        var mixer = new AnimationMixerPlayable();
        mixer.Bind(binding);
        mixer.AddInput(a);
        mixer.AddInput(b);

        var graph = new PlayableGraph(new GameClock());
        graph.AddOutput(new AnimationPlayableOutput { Source = mixer, Binding = binding });
        graph.Root = mixer;
        return new GraphCtx(graph);
    }

    /// <summary>
    /// M46 — crossfade with an eased, never-completing fade active on both states so every frame
    /// exercises the absolute eased-fade math in <see cref="Playable.UpdateFade"/>.
    /// </summary>
    private static GraphCtx BuildEasedCrossfade()
    {
        var binding = BuildSkeleton();
        var a = new AnimationClipPlayable(MakeClip("a", 0f)); a.Bind(binding); a.Play(); a.Weight = 0f; a.SetTime(0);
        var b = new AnimationClipPlayable(MakeClip("b", 1f)); b.Bind(binding); b.Play(); b.Weight = 1f; b.SetTime(0);

        var mixer = new AnimationMixerPlayable();
        mixer.Bind(binding);
        mixer.AddInput(a);
        mixer.AddInput(b);

        a.StartFade(1f, 600_000f, FadeMode.FixedDuration, FadeEasing.CubicInOut);
        b.StartFade(0f, 600_000f, FadeMode.FixedSpeed, FadeEasing.SineInOut);

        var graph = new PlayableGraph(new GameClock());
        graph.AddOutput(new AnimationPlayableOutput { Source = mixer, Binding = binding });
        graph.Root = mixer;
        return new GraphCtx(graph);
    }

    private static GraphCtx BuildBlendTree()
    {
        var binding = BuildSkeleton();
        var bt = new BlendTreePlayable { Type = BlendType.OneD, ParameterValue = 0.5f };
        bt.Bind(binding);
        bt.AddChild(Child(binding, 0f), 0f);
        bt.AddChild(Child(binding, 5f), 0.5f);
        bt.AddChild(Child(binding, 10f), 1f);

        var graph = new PlayableGraph(new GameClock());
        graph.AddOutput(new AnimationPlayableOutput { Source = bt, Binding = binding });
        graph.Root = bt;
        return new GraphCtx(graph);
    }

    private static AnimationClipPlayable Child(SkeletonBinding binding, float pos)
    {
        var c = new AnimationClipPlayable(MakeClip("c", pos));
        c.Bind(binding);
        c.Play();
        c.SetTime(0);
        return c;
    }

    private readonly struct GraphCtx(PlayableGraph graph)
    {
        public readonly PlayableGraph Graph = graph;
    }
}
