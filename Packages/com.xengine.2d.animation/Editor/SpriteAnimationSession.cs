// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Editor.AnimationEditor;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.TwoD.Animation;

using Sprite = global::XEngine.Runtime.Resources.Sprite;

/// <summary>Immutable frame versions. The destination survives draft undo so subsequent saves keep the asset GUID.</summary>
internal sealed record SpriteSequence(string Name, SpriteAnimationFrame[] Frames, float Fps, bool Loop)
{
    internal sealed class Output
    {
        public Guid Asset;
        public SpriteSequence? Saved;
    }

    public Output Destination { get; init; } = new();
    public bool Dirty => !ReferenceEquals(this, Destination.Saved) && (Frames.Length != 0 || Destination.Saved != null);
    public static SpriteSequence Empty(string name) => new(name, [], 12, true);

    public static SpriteSequence? FromClip(AnimationClip clip)
    {
        if (SpriteAnimationUtility.GetRootTrack(clip) is { } track && track.Keys.Count > 0)
        {
            float fps = float.IsFinite(clip.FrameRate) && clip.FrameRate > 0 ? clip.FrameRate : 12;
            var frames = new SpriteAnimationFrame[track.Keys.Count];
            for (int i = 0; i < frames.Length; i++)
            {
                var key = track.Keys[i];
                float end = i + 1 < frames.Length ? track.Keys[i + 1].Time : clip.Duration;
                // SpriteTrack also samples the first sprite before its first key.
                float seconds = end - (i == 0 ? 0 : key.Time);
                frames[i] = new(key.Sprite, float.IsFinite(seconds) && seconds > 0 ? seconds : 1 / fps);
            }
            var sequence = new SpriteSequence(clip.Name, frames, fps, clip.LoopTime);
            sequence.Destination.Asset = clip.AssetID;
            sequence.Destination.Saved = sequence;
            return sequence;
        }
        return null;
    }
}

/// <summary>Local, bounded undo history. Only the edited sequence's frame array is copied.</summary>
internal sealed class SpriteAnimationSession
{
    private readonly record struct Snapshot(SpriteSequence[] Clips, int Clip, int Frame, int Anchor = -1);
    private readonly List<Snapshot> _undo = [], _redo = [];
    private Snapshot _state = new([SpriteSequence.Empty("Idle")], 0, 0);
    private float[] _ends = [];
    public SpriteSequence[] Clips => _state.Clips;
    public int Clip => _state.Clip;
    public int Frame => _state.Frame;
    private int Anchor => _state.Anchor < 0 ? Frame : _state.Anchor;
    public int FirstSelected => Math.Min(Frame, Anchor);
    public int SelectedCount => _ends.Length == 0 ? 0 : Math.Abs(Frame - Anchor) + 1;
    public bool IsSelected(int index) => (uint)(index - FirstSelected) < SelectedCount;
    public SpriteSequence Current => Clips[Clip];
    public float Duration => _ends.Length == 0 ? 0 : _ends[^1];
    public float FrameStart => Frame == 0 ? 0 : _ends[Frame - 1];
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public int FrameAt(float seconds)
    {
        int lo = 0, hi = _ends.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (seconds < _ends[mid]) hi = mid;
            else lo = mid + 1;
        }
        return Math.Min(lo, Math.Max(0, _ends.Length - 1));
    }

    private void Restore(Snapshot state)
    {
        _state = state;
        var frames = Current.Frames;
        if (_ends.Length != frames.Length) _ends = new float[frames.Length];
        double total = 0;
        for (int i = 0; i < frames.Length; i++) _ends[i] = (float)(total += frames[i].Duration);
    }

    public void History(bool redo)
    {
        var from = redo ? _redo : _undo;
        if (from.Count == 0) return;
        (redo ? _undo : _redo).Add(_state);
        Restore(from[^1]);
        from.RemoveAt(from.Count - 1);
    }

    public void SelectClip(int index)
    {
        if ((uint)index < Clips.Length) Restore(new(Clips, index, 0));
    }

    public void SelectFrame(int index, bool extend = false)
        => _state = _state with { Frame = Math.Clamp(index, 0, Math.Max(0, _ends.Length - 1)), Anchor = extend ? Anchor : -1 };

    private void Commit(SpriteSequence[] clips, int clip, int frame = 0, int anchor = -1)
    {
        if (_undo.Count == 64) _undo.RemoveAt(0);
        _undo.Add(_state);
        _redo.Clear();
        int last = Math.Max(0, clips[clip].Frames.Length - 1);
        Restore(new(clips, clip, Math.Clamp(frame, 0, last), Math.Clamp(anchor, -1, last)));
    }

    private void Edit(SpriteSequence next, int frame, int anchor = -1)
    {
        var clips = (SpriteSequence[])Clips.Clone();
        clips[Clip] = next;
        Commit(clips, Clip, frame, anchor);
    }

    public void AcceptSave(SpriteSequence sequence, Guid id, SpriteAnimationDuration timing)
    {
        var output = sequence.Destination;
        output.Asset = id;
        if (timing.PreservesDuration)
        {
            // Mirror the held final frame immediately, without adding a second undo item.
            int index = Array.IndexOf(Clips, sequence);
            var frames = (SpriteAnimationFrame[])sequence.Frames.Clone();
            double start = 0;
            for (int i = 0; i < frames.Length - 1; i++) start += frames[i].Duration;
            frames[^1] = frames[^1] with { Duration = timing.Saved - (float)start };
            sequence = sequence with { Frames = frames };
            var clips = (SpriteSequence[])Clips.Clone();
            clips[index] = sequence;
            Restore(_state with { Clips = clips });
        }
        output.Saved = sequence;
    }

    public void NewClip(bool copy)
    {
        int n = Clips.Length + 1;
        string name;
        do name = (copy ? Current.Name + " " : "Animation ") + n++;
        while (Array.Exists(Clips, clip => clip.Name == name));
        Commit([.. Clips, copy ? Current with { Name = name, Destination = new() } : SpriteSequence.Empty(name)], Clips.Length);
    }

    public void Open(List<SpriteSequence> clips)
    {
        var next = new List<SpriteSequence>(Clips);
        bool added = false;
        int first = -1;
        foreach (var sequence in clips)
        {
            int existing = sequence.Destination.Asset == Guid.Empty ? -1 :
                next.FindIndex(c => c.Destination.Asset == sequence.Destination.Asset);
            if (existing < 0)
            {
                if (next.Count == 1 && next[0].Frames.Length == 0 && next[0].Destination.Asset == Guid.Empty) next.Clear();
                existing = next.Count;
                next.Add(sequence);
                added = true;
            }
            else if (!next[existing].Dirty)
            {
                // An explicit reopen picks up Aseprite reimports but never replaces an edited draft.
                next[existing] = sequence;
            }
            if (first == -1) first = existing;
        }
        if (first < 0) return;
        if (added) Commit(next.ToArray(), first);
        else Restore(new(next.ToArray(), first, 0));
    }

    /// <summary>Switch to the actor's order without discarding an unsaved edit or mixing actors' clip lists.</summary>
    public bool OpenActor(SpriteSequence[] clips)
    {
        if (clips.Length == 0) return false;
        var next = (SpriteSequence[])clips.Clone();
        foreach (var current in Clips)
        {
            if (!current.Dirty) continue;
            Guid id = current.Destination.Asset;
            if (id == Guid.Empty) return false;
            int index = Array.FindIndex(next, clip => clip.Destination.Asset == id);
            if (index == -1) return false;
            next[index] = current;
        }
        Commit(next, 0);
        return true;
    }

    public void RemoveClip()
    {
        var next = new List<SpriteSequence>(Clips);
        next.RemoveAt(Clip);
        if (next.Count == 0) next.Add(SpriteSequence.Empty("Idle"));
        Commit(next.ToArray(), Math.Min(Clip, next.Count - 1));
    }

    public void Rename(string name)
    {
        if (name != Current.Name) Edit(Current with { Name = name }, Frame, Anchor);
    }

    public void ToggleLoop() => Edit(Current with { Loop = !Current.Loop }, Frame, Anchor);

    public void Retime(float fps)
    {
        if (!float.IsFinite(fps) || fps <= 0) return;
        fps = Math.Clamp(fps, .1f, 1000);
        if (Current.Fps == fps) return;
        var frames = (SpriteAnimationFrame[])Current.Frames.Clone();
        float ratio = Current.Fps / fps;
        for (int i = 0; i < frames.Length; i++) frames[i] = frames[i] with { Duration = frames[i].Duration * ratio };
        Edit(Current with { Frames = frames, Fps = fps }, Frame, Anchor);
    }

    public void SetMilliseconds(float ms)
    {
        if (Current.Frames.Length == 0 || !float.IsFinite(ms) || ms <= 0) return;
        float duration = Math.Clamp(ms, 1, 3600000) / 1000;
        int end = FirstSelected + SelectedCount;
        SpriteAnimationFrame[]? frames = null;
        for (int i = FirstSelected; i < end; i++)
        {
            if (Current.Frames[i].Duration == duration) continue;
            frames ??= (SpriteAnimationFrame[])Current.Frames.Clone();
            frames[i] = frames[i] with { Duration = duration };
        }
        if (frames != null) Edit(Current with { Frames = frames }, Frame, Anchor);
    }

    public void Append(IReadOnlyList<AssetRef<Sprite>> sprites, bool insertBefore = false)
    {
        if (sprites.Count == 0) return;
        var old = Current.Frames;
        int start = insertBefore ? FirstSelected : old.Length;
        var frames = new SpriteAnimationFrame[old.Length + sprites.Count];
        Array.Copy(old, frames, start);
        Array.Copy(old, start, frames, start + sprites.Count, old.Length - start);
        for (int i = 0; i < sprites.Count; i++) frames[start + i] = new(sprites[i], 1 / Current.Fps);
        Edit(Current with { Frames = frames }, start);
    }

    public void DuplicateFrame()
    {
        if (Current.Frames.Length == 0) return;
        int count = SelectedCount, end = FirstSelected + count;
        var old = Current.Frames;
        var frames = new SpriteAnimationFrame[old.Length + count];
        Array.Copy(old, frames, end);
        Array.Copy(old, FirstSelected, frames, end, old.Length - FirstSelected);
        Edit(Current with { Frames = frames }, Frame + count, Anchor + count);
    }

    public void DeleteFrame()
    {
        if (Current.Frames.Length == 0) return;
        int first = FirstSelected, end = first + SelectedCount;
        var old = Current.Frames;
        var frames = new SpriteAnimationFrame[old.Length - SelectedCount];
        Array.Copy(old, frames, first);
        Array.Copy(old, end, frames, first, old.Length - end);
        Edit(Current with { Frames = frames }, first);
    }

    public void Move(int from, int to)
    {
        var frames = Current.Frames;
        if (from == to || (uint)from >= frames.Length || (uint)to >= frames.Length) return;
        bool group = IsSelected(from) && SelectedCount > 1;
        int start = group ? FirstSelected : from;
        int count = group ? SelectedCount : 1;
        int dest = Math.Clamp(start + (to - from), 0, frames.Length - count);
        if (start == dest) return;
        var next = (SpriteAnimationFrame[])frames.Clone();
        if (start < dest) Array.Copy(frames, start + count, next, start, dest - start);
        else Array.Copy(frames, dest, next, dest + count, start - dest);
        Array.Copy(frames, start, next, dest, count);
        int shift = dest - start;
        Edit(Current with { Frames = next }, group ? Frame + shift : dest, group ? Anchor + shift : -1);
    }

    public void Reverse()
    {
        if (Current.Frames.Length < 2) return;
        var frames = (SpriteAnimationFrame[])Current.Frames.Clone();
        Array.Reverse(frames);
        Edit(Current with { Frames = frames }, frames.Length - Frame - 1);
    }

    public void PingPong()
    {
        var frames = Current.Frames;
        if (frames.Length < 3 || frames.Length > 32769) return;
        int length = frames.Length;
        Array.Resize(ref frames, length + length - 2);
        for (int i = length; i < frames.Length; i++) frames[i] = frames[frames.Length - i];
        Edit(Current with { Frames = frames }, Frame);
    }
}
