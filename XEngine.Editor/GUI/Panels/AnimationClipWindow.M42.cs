// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Editor.AnimationEditor;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    /// <summary>★ M42 — Drive record (write keys) or preview sample from the playhead.</summary>
    void TickRecordingOrPreview()
    {
        if (_recording)
            AnimationRecording.Instance.Tick((float)_playbackTime);
        else
            SyncScenePreview();
    }

    /// <summary>★ M42 — Explicit key at the playhead (AI / tests). Channel is PosX..ScaleZ or a generic property name.</summary>
    public bool RecordKey(string path, string channel, float value, string? typeName = null)
    {
        if (_model.Clip == null || _model.ClipIsReadOnly) return false;
        return AnimationRecording.WriteKey(
            _model.Clip, _model.Root, path ?? "", channel, (float)_playbackTime, value, typeName);
    }

    void StopRecordingSession()
    {
        if (!_recording && !AnimationRecording.Instance.IsRecording)
            return;
        _recording = false;
        AnimationRecording.Instance.End();
    }
}
