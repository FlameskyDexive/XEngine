// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

Application.IsPlaying = true;
Time.TimeStack.Push(new TimeData());
try
{
    Console.WriteLine($"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.RuntimeIdentifier}, server GC {System.Runtime.GCSettings.IsServerGC}");
    var scene = new Scene();
    Scene.Load(scene);
    var first = new Sprite { Name = "Head" };
    var last = new Sprite { Name = "Tail" };
    var idle = SpriteAnimationUtility.CreateClip("Idle",
        [new(first, .07f), new(default, .14f), new(last, .06f)], 10f);
    var walk = SpriteAnimationUtility.CreateClip("Walk", [new(last, .1f), new(first, .1f)], 10f, false);
    var track = idle.SpriteTracks[0];
    Check(MathF.Abs(idle.Duration - .27f) < .00001f && idle.LoopTime && !walk.LoopTime, "clip duration or looping");
    Check(track.TryEvaluateAt(.069f, out var a) && ReferenceEquals(a.ResWeak, first) &&
          track.TryEvaluateAt(.07f, out var b) && b.IsExplicitNull &&
          track.TryEvaluateAt(.211f, out var c) && ReferenceEquals(c.ResWeak, last), "step keys or transparent exposure");
    var root = new GameObject("AnimationProbe");
    var renderer = root.AddComponent<SpriteRenderer>();
    var animator = root.AddComponent<Animator2D>();
    animator.Clips = [idle, walk];
    animator.DefaultAnimation = "Idle";
    scene.Add(root);
    animator.Advance(.01f);
    Check(ReferenceEquals(renderer.Sprite.ResWeak, first), "initial frame");
    animator.Advance(.10f);
    Check(renderer.Sprite.IsExplicitNull, "empty frame must clear previous sprite");
    animator.Advance(.12f);
    Check(ReferenceEquals(renderer.Sprite.ResWeak, last), "nonuniform playback");
    animator.Advance(.05f);
    Check(ReferenceEquals(renderer.Sprite.ResWeak, first), "loop");
    Check(root.GetComponent<Animator>() is null, "standalone component");
    animator.Pause();
    animator.SetFrameAndProgress(1, .5f);
    animator.Advance(.23f);
    Check(!animator.IsPlaying && animator.Frame == 1 && renderer.Sprite.IsExplicitNull &&
        MathF.Abs(animator.FrameProgress - .5f) < .001f, "seek and pause");
    animator.Play();
    animator.Advance(.08f);
    Check(animator.Frame == 2, "resume from selected frame");
    animator.Stop();
    Check(!animator.IsPlaying && animator.Frame == 0, "stop at start");
    Check(animator.Play("Walk"), "named play");
    animator.Advance(.01f);
    Check(ReferenceEquals(renderer.Sprite.ResWeak, last), "animated state change");
    animator.Advance(.27f);
    Check(ReferenceEquals(renderer.Sprite.ResWeak, first), "non-loop holds last frame");
    Check(!animator.IsPlaying && animator.FrameProgress == 1f, "one-shot finishes");
    animator.Play(idle);
    Measure("Animator2D playback", () => animator.Advance(1f / 60));
    bool run = false;
    Measure("Animator2D.Play(clip) + playback", () =>
    {
        run = !run;
        var next = run ? walk : idle;
        animator.Play(next);
        animator.Advance(1f / 60);
    });
    const int actorCount = 64;
    var crowd = new Animator2D[actorCount];
    for (int i = 0; i < actorCount; i++)
    {
        var actor = new GameObject("Crowd");
        actor.AddComponent<SpriteRenderer>();
        var instance = actor.AddComponent<Animator2D>();
        instance.Clips = [idle, walk];
        scene.Add(actor);
        instance.Advance(.01f);
        if ((i & 1) != 0) instance.Play(walk);
        crowd[i] = instance;
    }
    Measure("64 Animator2D, shared clips", () =>
    {
        foreach (var instance in crowd) instance.Advance(1f / 60);
    });
    Check(ReferenceEquals(crowd[0].CurrentClip, idle) && ReferenceEquals(crowd[1].CurrentClip, walk), "independent state on shared clips");
    var prop = new GameObject("Animated door");
    var receiver = prop.AddComponent<FrameReceiver>();
    var door = prop.AddComponent<Animator2D>();
    var open = SpriteAnimationUtility.CreateClip("Open", [new(first, .25f), new(last, .25f)], 4, false);
    open.Events.Add(new AnimationClipEvent { Time = .25f, FunctionName = "Opened" });
    door.Clips = [open];
    door.PlayAutomatically = false;
    scene.Add(prop);
    door.Update();
    Check(prop.GetComponent<SpriteRenderer>() is not null && prop.GetComponent<Animator>() is null &&
        !door.IsPlaying && door.CurrentClip is null, "manual prop only needs Animator2D");
    door.SpeedScale = .5f;
    door.Play();
    door.Advance(.4f);
    Check(door.Frame == 0 && receiver.Hits == 0, "speed multiplier");
    door.Advance(.2f);
    door.Advance(.6f);
    Check(door.Frame == 1 && receiver.Hits == 1 && !door.IsPlaying, "authored event once");
    Measure("Animator2D.Play + authored event", () =>
    {
        door.Play("Open");
        door.Advance(1);
    });
    MotionChecks.Run(Measure);
    SkinChecks.Run(Measure);
    Console.WriteLine("AnimationProbe passed");
}
finally
{
    Scene.Unload();
    Time.TimeStack.Pop();
    Application.IsPlaying = false;
}

static void Check(bool success, string label)
{
    if (!success) throw new InvalidOperationException(label);
}

static void Measure(string label, Action action)
{
    for (int i = 0; i < 2048; i++) action();
    const int count = 10000;
    for (int round = 0; round < 3; round++)
    {
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1);
        long start = Stopwatch.GetTimestamp();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++) action();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / count;
        Console.WriteLine($"{label}: {ns:F0} ns/op, {bytes} B / {count} iterations, Gen0 {GC.CollectionCount(0) - gen0}, Gen1 {GC.CollectionCount(1) - gen1}");
        Check(bytes == 0, label);
    }
}

public sealed class FrameReceiver : MonoBehaviour
{
    public int Hits;
    public void Opened() => Hits++;
}
