using System;
using System.Collections.Generic;

using XEngine.Editor.GUI.SceneView;
using XEngine.Runtime;

namespace XEngine.Editor.Core;

public static partial class Undo
{
    // Collects every step pushed while RunTransaction executes. Null outside of a transaction.
    private static UndoStep? s_transaction;

    /// <summary>
    /// Run several scene edits as one undo step. When <paramref name="edit"/> throws, everything it
    /// recorded is undone in reverse order, the scene keeps its previous dirty state and the exception
    /// is rethrown. Play Mode records no undo, so nothing is rolled back there.
    /// </summary>
    internal static T RunTransaction<T>(string description, Func<T> edit)
    {
        if (s_transaction != null) throw new InvalidOperationException("An undo transaction is already running.");
        if (Application.IsPlaying) return edit();

        CommitNumericEdits();
        FlushPendingRecords();

        bool wasDirty = EditorSceneManager.IsDirty;
        var step = new UndoStep(description, []);
        s_transaction = step;
        try
        {
            T result = edit();
            FlushPendingRecords();
            s_transaction = null;
            if (step.Records.Count > 0) PushStep(step);
            return result;
        }
        catch
        {
            // Created objects are recorded on flush; without it they would survive the rollback.
            FlushPendingRecords();
            s_transaction = null;
            RollBack(step.Records);
            EditorSceneManager.IsDirty = wasDirty;
            OnUndoRedo?.Invoke();
            throw;
        }
        finally
        {
            s_transaction = null;
        }
    }

    private static void RollBack(List<UndoRecord> records)
    {
        for (int i = records.Count - 1; i >= 0; i--)
        {
            try { records[i].PerformUndo(); }
            catch (Exception ex) { Runtime.Debug.LogWarning($"Undo: rollback failed for record {i}: {ex.Message}"); }
        }
    }

    /// <summary>Descriptions of the newest undo or redo steps, newest first.</summary>
    internal static string[] GetHistory(bool redo, int limit)
    {
        List<UndoStep> stack = redo ? _redoStack : _undoStack;
        var names = new string[Math.Min(limit, stack.Count)];
        for (int i = 0; i < names.Length; i++) names[i] = stack[stack.Count - 1 - i].Description;
        return names;
    }
}
