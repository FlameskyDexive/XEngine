using BenchmarkDotNet.Running;

namespace XEngine.Runtime.Benchmarks;

public static class Program
{
    public static void Main(string[] args)
    {
        if (args is ["--curve-load-probe", string curveOutputPath])
        {
            CurveLoadProbe.Run(curveOutputPath);
            return;
        }
        if (args.Length >= 2 && args[0] == "--frame-loop-probe")
        {
            int warmupFrames = ReadPositiveIntOption(args, "--warmup", 2_000);
            int measuredFrames = ReadPositiveIntOption(args, "--frames", 10_000);
            FrameLoopProbe.Run(args[1], warmupFrames, measuredFrames);
            return;
        }

        if (args is ["--allocation-probe", string outputPath])
        {
            AllocationProbe.Run(outputPath);
            return;
        }

        if (args is ["--animation-probe", string animOutputPath])
        {
            AnimationPerfProbe.Run(animOutputPath);
            return;
        }

        if (args.Length >= 2 && args[0] == "--transform-probe")
        {
            TransformProbe.Run(
                args[1],
                ReadPositiveIntOption(args, "--warmup", 200),
                ReadPositiveIntOption(args, "--frames", 2_000));
            return;
        }

        if (args.Length >= 2 && args[0] == "--cluster-light-probe")
        {
            // One leg per process: see ClusterLightProbe for why (descriptor pools only recycle
            // when a swapchain is present, so a long-lived offscreen loop exhausts them).
            ClusterLightProbe.RunLeg(
                args[1],
                ReadPositiveIntOption(args, "--lights", 32),
                Array.IndexOf(args, "--bvh") < 0,
                ReadPositiveIntOption(args, "--round", 1),
                ReadPositiveIntOption(args, "--warmup", 30),
                ReadPositiveIntOption(args, "--frames", 120),
                Array.IndexOf(args, "--sparse") >= 0);
            return;
        }

        if (args.Length >= 2 && args[0] == "--scene-load-probe")
        {
            SceneLoadProbe.Run(
                args[1],
                ReadPositiveIntOption(args, "--warmup", 10),
                ReadPositiveIntOption(args, "--frames", 60));
            return;
        }

        if (args is ["--nodeplay-probe", string npOutputPath])
        {
            NodePlayPerfProbe.Run(npOutputPath);
            return;
        }

        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, BenchmarkConfig.Instance);
    }

    private static int ReadPositiveIntOption(string[] args, string option, int defaultValue)
    {
        for (int i = 2; i < args.Length - 1; i++)
        {
            if (args[i] != option)
                continue;
            if (int.TryParse(args[i + 1], out int value) && value > 0)
                return value;
            throw new ArgumentException($"{option} requires a positive integer.");
        }

        return defaultValue;
    }
}
