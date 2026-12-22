using System;

namespace XEngine.Animation;

/// <summary>One bounded write ledger shared by all layers of an Animator. A later layer's
/// actual write replaces the earlier writer; invalidating it never resurrects that earlier write.</summary>
internal sealed class AnimatorParameterCurveTracker(int parameterCount)
{
    private struct Entry
    {
        internal AnimatorControllerRuntime? Writer;
        internal ulong Epoch, Evaluation, StateEntry, FadeRevision;
    }

    private readonly Entry[] _entries = new Entry[parameterCount];
    private ulong _epoch = 1;

    internal void BeginEvaluation()
    {
        if (++_epoch != 0) return;
        Array.Clear(_entries);
        _epoch = 1;
    }

    internal void Record(int index, AnimatorControllerRuntime writer, ulong evaluation, ulong stateEntry, ulong fadeRevision)
        => _entries[index] = new Entry { Writer = writer, Epoch = _epoch,
            Evaluation = evaluation, StateEntry = stateEntry, FadeRevision = fadeRevision };

    internal bool IsControlled(int index)
    {
        if ((uint)index >= (uint)_entries.Length) return false;
        ref readonly Entry entry = ref _entries[index];
        return entry.Epoch == _epoch && entry.Writer != null
            && entry.Writer.IsCurveWriteCurrent(entry.Evaluation, entry.StateEntry, entry.FadeRevision);
    }
}
