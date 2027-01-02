// Tests~/validate.py copies this component into the disposable project's Editor assembly.
using System;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.TwoD.Aseprite;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.TwoD.Animation;

[ExecuteAlways]
public sealed class SpriteAuthoringProbe : MonoBehaviour
{
    public string Result = "not run";

    public override void OnEnable()
    {
        if (Application.IsPlaying || Result != "not run") return;
        try { Run(); }
        catch (Exception ex) { Result = ex.ToString(); }
    }

    private static GameObject Actor()
    {
        foreach (var obj in Scene.Current!.RootObjects)
            if (obj.Name == "Hero") return obj;
        throw new InvalidOperationException("Actor not found");
    }

    private void Run()
    {
        var db = EditorAssetBackend.Instance!;
        Guid id = db.PathToGuid("Hero.aseprite");
        var asset = (AsepriteAsset)db.Get(id)!;
        Guid idle = AssetEntry.DeriveSubAssetGuid(id, "clip:Idle");
        Check(Actor().GetComponent<Animator>() is null, "unexpected legacy player");
        if (Actor().GetComponent<Animator2D>() is { } saved)
        {
            Check(saved.DefaultAnimation == "Idle", "default animation not restored");
            Check(saved.Clips.Length == 3 && saved.Clips[0].AssetID == idle, "lost clip references");
            var updated = (AnimationClip)db.Get(idle)!;
            Check(MathF.Abs(updated.Duration - .43f) < .00001f, "reimport duration");
            var edited = (AnimationClip)db.Get(db.PathToGuid("Editable.anim"))!;
            Check(!edited.LoopTime && MathF.Abs(edited.Duration - .25f) < .00001f &&
                edited.SpriteTracks[0].Keys.Count == 2, "standalone clip changed during reimport");
            Check(edited.Events.Count == 1 && edited.Events[0].FunctionName == "Footstep", "event lost on save");
            var protectedClip = (AnimationClip)db.Get(db.PathToGuid("Timed.anim"))!;
            Check(MathF.Abs(protectedClip.Duration - .4f) < .00001f && protectedClip.Events.Count == 1 &&
                protectedClip.Events[0].FunctionName == "Footstep" && protectedClip.Events[0].Time == .31f &&
                protectedClip.SpriteTracks.Count == 2 && protectedClip.SpriteTracks[0].Keys.Count == 1 &&
                protectedClip.SpriteTracks[1].Path == "Torch" && protectedClip.SpriteTracks[1].Keys[0].Time == .35f &&
                protectedClip.SpriteTracks[1].Keys[0].Time < protectedClip.Duration, "truncated event or child key on reload");
            // Exercise the component-only workflow, without opening Sprite Animation.
            var box = new Animator2DPreview(saved);
            box.Refresh();
            box.Choose(1);
            box.SetDefault();
            Check(saved.DefaultAnimation == "Run", $"preview default action {saved.DefaultAnimation} of {saved.Clips.Length}");
            box.Append([id, edited.AssetID]);
            Check(saved.Clips.Length == 4 && saved.DefaultAnimation == "Run" &&
                saved.GetComponent<SpriteRenderer>()!.Sprite.AssetID ==
                saved.Clips[1].Res!.SpriteTracks[0].Keys[0].Sprite.AssetID, "append or default lost");
            box.Choose(0);
            box.SetDefault();
            box.Stop();
            Result = "reloaded " + idle;
            return;
        }

        AsepriteChecks.Run();
        SpriteEditorChecks.Run();
        new SpriteAnimationWindow().CheckSheet(db.PathToGuid("Sheet.png"));
        var window = new SpriteAnimationWindow();
        window.AddAssets([id]);
        Check(window.AnimationCount == 3 && window.FrameCount == 4, "open Aseprite in editor");
        var original = (AnimationClip)db.Get(idle)!;
        var first = original.SpriteTracks[0].Keys[0].Sprite;
        var last = original.SpriteTracks[0].Keys[2].Sprite;
        Guid timed = SpriteAnimationUtility.SaveClip("Timed", [new(first, .08f), new(last, .32f)], 10, true);
        var multi = (AnimationClip)db.Get(timed)!;
        multi.Events.Add(new AnimationClipEvent { Time = .31f, FunctionName = "Footstep" });
        multi.SpriteTracks.Add(new AnimationClip.SpriteTrack { Path = "Torch", Keys = [new(.35f, last)] });
        new SpriteAnimationWindow().CheckDurationGuard(timed);
        Guid copy = SpriteAnimationUtility.SaveClip("Editable", [new(first, .1f)], 10, true, idle);
        Check(idle != copy && SpriteAnimationUtility.IsEditable(copy) && !SpriteAnimationUtility.IsEditable(idle),
            "imported clip copy");
        var editable = (AnimationClip)db.Get(copy)!;
        editable.Events.Add(new AnimationClipEvent { Time = .05f, FunctionName = "Footstep" });
        Guid editedClip = SpriteAnimationUtility.SaveClip("Editable", [new(first, .1f), new(last, .15f)], 10, false, copy);
        Check(editedClip == copy && ((AnimationClip)db.Get(idle)!).SpriteTracks[0].Keys.Count == 4,
            "identity on save or original overwritten");
        var fromSheet = new SpriteAnimationWindow();
        fromSheet.AddAssets([first.AssetID, last.AssetID]);
        Check(fromSheet.FrameCount == 2, "multi-sprite selection");
        var clips = window.SaveClips(Actor());
        Check(Actor().GetComponent<SpriteRenderer>()!.Sprite.AssetID == first.AssetID, "initial sprite");
        var animator = Actor().GetComponent<Animator2D>()!;
        Check(animator.DefaultAnimation == "Idle" && animator.Clips.Length == 3 && Actor().GetComponent<Animator>() is null &&
              clips.Length == 3 && clips[0] == idle, "bind clips directly");
        foreach (var child in db.GetSubAssets(id))
            Check(child.Type?.Name != "AnimatorController", "unexpected state machine sub-asset");
        var available = new System.Collections.Generic.List<AnimationClip>();
        AnimationWindowBinding.CollectClips(Actor(), available);
        Check(available.Count == 3, "Animation window did not collect the actor's clips");
        AnimationWindowBinding.AssignClipToRoot(Actor(), original);
        Check(Actor().GetComponent<Animator>() is null && animator.Clips.Length == 3, "standalone clip binding");
        Check(EditorRegistries.GetCustomEditor(typeof(Animator2D)) is Animator2DEditor, "inspector not registered");
        var preview = new Animator2DPreview(animator);
        var renderer = Actor().GetComponent<SpriteRenderer>()!;
        bool wasDirty = GUI.SceneView.EditorSceneManager.IsDirty;
        preview.Refresh();
        preview.Choose(0);
        preview.Toggle();
        preview.Tick(.08f);
        Check(preview.Playing && preview.Frame == 1, "preview playback");
        first.EnsureLoaded();
        preview.Seek(2);
        Check(!preview.Playing && preview.Frame == 2 && renderer.DisplayedSprite?.AssetID == last.AssetID &&
              renderer.Sprite.AssetID == first.AssetID,
              $"preview paused={!preview.Playing} frame={preview.Frame} visible={renderer.DisplayedSprite?.AssetID} wanted={last.AssetID} saved={renderer.Sprite.AssetID} expected={first.AssetID}");
        preview.Stop();
        Check(renderer.DisplayedSprite?.AssetID == first.AssetID && preview.Frame == 0, "restore original sprite");
        preview.Choose(1);
        Check(animator.DefaultAnimation == "Idle" && wasDirty == GUI.SceneView.EditorSceneManager.IsDirty, "preview edited scene");
        preview.Stop();
        var standalone = new GameObject("New actor");
        standalone.AddComponent<SpriteRenderer>();
        AnimationWindowBinding.AssignClipToRoot(standalone, original);
        Check(standalone.GetComponent<Animator2D>() is { Clips.Length: 1 } &&
            standalone.GetComponent<Animator>() is null, "Animation window created a legacy player on a fresh sprite");
        standalone.Dispose();
        Check(asset.AnimationClips[0].AssetID == idle, "tag reference");
        var open = new SpriteAnimationWindow();
        open.OpenActor(Actor());
        Check(open.AnimationCount == 3, "reopen actor in editor");
        Result = "saved " + idle;
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
    }
}
