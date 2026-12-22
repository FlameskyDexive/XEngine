using System.Collections.Generic;
using System;
using XEngine.PaperUI;

namespace XEngine.Editor.Core;

public static partial class Undo
{
    // Active gestures only; completed history keeps weak asset/window references.
    private static readonly List<IInputEditSession> s_assetEdits = new();
    private static readonly List<(IInputEditSession Session, WeakReference<Paper> Owner)> s_assetModalOwners = new();
    // A gesture a control opened on an asset (a slider drag on a material property) owns what it edits
    // until the control releases it. A component snapshot that holds that asset would record the same
    // edit a second time, so such snapshots are skipped while the gesture is open.
    private static readonly List<(IInputEditSession Session, Func<object, bool> Owns)> s_assetFieldOwners = new();

    internal static void TrackAssetEdit(IInputEditSession session) => s_assetEdits.Add(session);
    internal static void TrackAssetModal(IInputEditSession session, Paper owner) => s_assetModalOwners.Add((session, new(owner)));
    internal static void TrackAssetFieldOwner(IInputEditSession session, Func<object, bool> owns) => s_assetFieldOwners.Add((session, owns));

    internal static void UntrackAssetEdit(IInputEditSession session)
    {
        s_assetEdits.Remove(session);
        for (int i = s_assetModalOwners.Count - 1; i >= 0; i--)
            if (ReferenceEquals(s_assetModalOwners[i].Session, session)) s_assetModalOwners.RemoveAt(i);
        for (int i = s_assetFieldOwners.Count - 1; i >= 0; i--)
            if (ReferenceEquals(s_assetFieldOwners[i].Session, session)) s_assetFieldOwners.RemoveAt(i);
    }

    private static bool HasAssetModalInput(Paper paper)
    {
        for (int i = 0; i < s_assetModalOwners.Count; i++)
            if (s_assetModalOwners[i].Owner.TryGetTarget(out var owner) && ReferenceEquals(owner, paper)) return true;
        return false;
    }

    private static bool AssetFieldOwns(object target)
    {
        for (int i = 0; i < s_assetFieldOwners.Count; i++)
            if (s_assetFieldOwners[i].Owns(target)) return true;
        return false;
    }

    private static void CompleteAssetEdits(bool cancel)
    {
        while (s_assetEdits.Count > 0)
        {
            var session = s_assetEdits[^1];
            s_assetEdits.RemoveAt(s_assetEdits.Count - 1);
            session.Complete(cancel);
        }
    }
}
