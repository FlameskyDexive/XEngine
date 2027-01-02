// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Importers;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.TwoD.Animation;

using Sprite = global::XEngine.Runtime.Resources.Sprite;

// Compiled only into the temporary project's editor assembly.
public sealed partial class SpriteAnimationWindow
{
    internal void CheckDurationGuard(Guid guid)
    {
        AddAssets([guid]);
        _session.SelectFrame(1);
        _session.DeleteFrame();
        var dialog = DurationDialog(Command.SaveAll) ?? throw new InvalidOperationException("Missing batch duration warning");
        dialog.Buttons[0].OnClick();
        if (!_session.Current.Dirty || _session.Duration > .09f || Load<AnimationClip>(guid)!.SpriteTracks[0].Keys.Count != 2)
            throw new InvalidOperationException("Cancelling modified the asset or draft");
        if (DurationDialog(Command.Bind) == null || DurationDialog(Command.Events) == null || DurationDialog(Command.SaveCopy) == null)
            throw new InvalidOperationException("Saving through another entry point bypassed the duration warning");
        var confirm = DurationDialog(Command.Save) ?? throw new InvalidOperationException("Missing duration warning");
        confirm.Buttons[1].OnClick();
        if (_session.Current.Dirty || MathF.Abs(_session.Duration - .4f) > .00001f || _session.Current.Destination.Asset != guid)
            throw new InvalidOperationException("Saved duration missing from preview. " + _hint);
    }

    internal void CheckSheet(Guid guid)
    {
        var target = SpriteEditRegistry.Get(guid);
        PreviewGrid(target, Load<Texture2D>(guid)!, 2, 2);
        FinishSlicing();
        if (_slices.Count != 0 || !target.Dirty || target.Settings.Slices.Count != 4)
            throw new InvalidOperationException("PNG draft changed before Apply");
        TextureSpriteMeta.Save(guid, target.Settings);
        SpriteEditRegistry.ClearDirty(guid);
        FinishSlicing();
        Execute(Command.AddAll);
        if (FrameCount != 4) throw new InvalidOperationException("PNG slices missing after Apply. " + _hint);
        var frames = _session.Current.Frames;
        var first = frames[0].Sprite.Res!.Rect;
        if (first.X >= frames[1].Sprite.Res!.Rect.X || first.MaxY <= frames[2].Sprite.Res!.Rect.MaxY)
            throw new InvalidOperationException("PNG sheet row order");
        var texture = Load<Texture2D>(guid)!;
        var viewport = new Float2(texture.Width, texture.Height) * 16;
        var point = viewport * .25f;
        LayoutSheet(viewport, texture.Width, texture.Height);
        ZoomSheet(4, point);
        LayoutSheet(viewport, texture.Width, texture.Height);
        AddRegion(point, point);
        if (FrameCount != 5 || _session.Current.Frames[^1].Sprite.AssetID != frames[0].Sprite.AssetID ||
            MathF.Abs(_sheetOrigin.X + viewport.X * .75f) > .0001f)
            throw new InvalidOperationException("Sheet zoom moved the cursor away from its original tile");
        _sheetPan = viewport * -10;
        LayoutSheet(viewport, texture.Width, texture.Height);
        AddRegion(point, point);
        if (FrameCount != 6 || _session.Current.Frames[^1].Sprite.AssetID != frames[3].Sprite.AssetID)
            throw new InvalidOperationException("Clamped sheet pan did not reach final tile");
        Execute(Command.FitSheet);
        LayoutSheet(viewport, texture.Width, texture.Height);
        if (_sheetOrigin.X != 0 || _sheetOrigin.Y != viewport.Y) throw new InvalidOperationException("Fit sheet");
    }
}

/// <summary>Compile with the package editor sources to exercise the Sprite Animation editing model.</summary>
public static class SpriteEditorChecks
{
    public static void Run()
    {
        var a = new AssetRef<Sprite>(Guid.NewGuid());
        var b = new AssetRef<Sprite>(Guid.NewGuid());
        var c = new AssetRef<Sprite>(Guid.NewGuid());
        var range = new SpriteAnimationSession();
        range.Append([a, b, c, a, b]);
        range.SelectFrame(2);
        range.SelectFrame(1, extend: true);
        var previous = range.Current;
        range.SetMilliseconds(240);
        Require(range.FirstSelected == 1 && range.SelectedCount == 2 && range.Current.Frames[1].Duration == .24f &&
            range.Current.Frames[2].Duration == .24f && range.Current.Frames[3].Duration == previous.Frames[3].Duration,
            "Reverse selection updates only the selected durations");
        range.History(false);
        Require(ReferenceEquals(range.Current, previous) && range.SelectedCount == 2, "Undo range in one step");
        range.History(true);
        range.Move(1, 3);
        Require(range.FirstSelected == 3 && range.Current.Frames[4].Sprite.AssetID == c.AssetID &&
            range.Current.Frames[3].Duration == .24f, "Move selected range");
        range.DuplicateFrame();
        Require(range.FirstSelected == 5 && range.Current.Frames.Length == 7 && range.SelectedCount == 2, "Duplicate range");
        range.DeleteFrame();
        Require(range.SelectedCount == 1 && range.Current.Frames.Length == 5, "Delete selected range");
        var session = new SpriteAnimationSession();
        session.Append([a, b, c]);
        session.Retime(10);
        session.SelectFrame(1);
        session.Append([a, c], insertBefore: true);
        Require(session.Current.Frames.Length == 5 && session.Current.Frames[2].Sprite.AssetID == c.AssetID &&
            session.Current.Frames[3].Sprite.AssetID == b.AssetID, "Insert before the selected frame");
        session.History(false);
        session.SetMilliseconds(200);
        Require(MathF.Abs(session.Duration - .4f) < .0001f && session.FrameAt(.25f) == 1 &&
            session.FrameAt(.35f) == 2 && session.FrameAt(.5f) == 2, "Variable exposure preview");
        session.PingPong();
        Require(session.Current.Frames.Length == 4 && session.Current.Frames[3].Sprite.AssetID == b.AssetID,
            "Ping Pong excludes end points");
        session.Reverse();
        Require(session.Current.Frames[0].Sprite.AssetID == b.AssetID, "Reverse");
        session.Move(0, 3);
        Require(session.Current.Frames[0].Sprite.AssetID == c.AssetID && session.Frame == 3, "Drag reorder");
        session.DuplicateFrame();
        session.DeleteFrame();
        session.History(false);
        Require(session.Current.Frames.Length == 5, "Undo delete");
        session.History(true);
        Require(session.Current.Frames.Length == 4, "Redo delete");
        session.NewClip(true);
        session.Rename("Run");
        session.ToggleLoop();
        session.DeleteFrame();
        Require(session.Current.Frames.Length == 3 && session.Clips[0].Frames.Length == 4 &&
            !session.Current.Loop && session.Clips[0].Loop, "Cloned clip isolation");
        session.RemoveClip();
        session.History(false);
        Require(session.Current.Name == "Run", "Undo close");
        var clip = SpriteAnimationUtility.CreateClip("Idle", [new(a, .12f), new(default, .08f), new(c, .19f)]);
        try
        {
            clip.AssetID = Guid.NewGuid();
            var open = SpriteSequence.FromClip(clip);
            Require(open != null && open.Frames[1].Sprite.IsExplicitNull &&
                MathF.Abs(open.Frames[2].Duration - .19f) < .0001f, "Open clip including empty exposures");
            var loaded = new SpriteAnimationSession();
            loaded.Open([open!]);
            clip.Duration += .1f;
            loaded.Open([SpriteSequence.FromClip(clip)!]);
            Require(loaded.Clips.Length == 1 && MathF.Abs(loaded.Duration - .49f) < .0001f, "Reopen a reimported clip");
            loaded.DeleteFrame();
            loaded.Open([SpriteSequence.FromClip(clip)!]);
            Require(loaded.Current.Frames.Length == 2 && loaded.Current.Dirty, "Reopen protects draft changes");
            var other = SpriteSequence.FromClip(clip)!;
            other.Destination.Asset = Guid.NewGuid();
            Require(!loaded.OpenActor([other]) && loaded.Current.Dirty && loaded.Current.Frames.Length == 2,
                "Switching actors cannot discard unrelated edits");
            Require(loaded.OpenActor([other, open!]) && loaded.Clips.Length == 2 && loaded.Current == other &&
                loaded.Clips[1].Dirty && loaded.Clips[1].Frames.Length == 2,
                "Actor order with the original unsaved edits");
            loaded.NewClip(false);
            loaded.Append([b]);
            Require(!loaded.OpenActor([open!]) && loaded.Current.Frames[0].Sprite.AssetID == b.AssetID,
                "New drafts must be saved before switching actors");

            SpriteAnimationFrame[] shortFrames = [new(a, .1f)];
            Require(!SpriteAnimationUtility.AnalyzeDuration(clip, shortFrames).PreservesDuration, "Root track may shrink");
            clip.Events.Add(new AnimationClipEvent { Time = .3f, FunctionName = "Footstep" });
            var timing = SpriteAnimationUtility.AnalyzeDuration(clip, shortFrames);
            Require(timing.PreservesDuration && timing.Events == 1 && timing.Tracks == 0, "Event alone protects duration");
            clip.Events.Clear();
            var channel = new AnimationClip.GenericCurve();
            // AnimationCurve() supplies demo keys at 0 and 1 s. The last key here must be at .33 s.
            channel.Curve.Keys.Clear();
            channel.Curve.Keys.Add(new(.33f, 1f));
            clip.GenericCurves.Add(channel);
            clip.SpriteTracks.Add(new AnimationClip.SpriteTrack { Path = "Child", Keys = [new(.1f, b)] });
            timing = SpriteAnimationUtility.AnalyzeDuration(clip, shortFrames);
            Require(timing.PreservesDuration && timing.Tracks == 2 && timing.Events == 0, "Child sprite boundary and generic curve");
            clip.TicksPerSecond = 30;
            SpriteAnimationUtility.SetFrames(clip, shortFrames, 10, true);
            Require(MathF.Abs(clip.Duration - .49f) < .0001f && MathF.Abs(clip.DurationInTicks - 14.7f) < .0001f &&
                clip.SpriteTracks[1].Keys[0].Sprite.AssetID == b.AssetID, "Direct API preserves tail and ticks");
            SpriteAnimationUtility.SetFrames(clip, [new(c, .38f)], 10, false);
            Require(MathF.Abs(clip.Duration - .38f) < .0001f, "Safe trim with earlier keys");
        }
        finally { clip.Dispose(); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
