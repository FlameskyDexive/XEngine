// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime;

namespace XEngine.CameraRig;

/// <summary>
/// One From→To custom blend entry in <see cref="CameraRigBlenderSettings"/>.
/// Use <see cref="CameraRigBlenderSettings.AnyCameraLabel"/> as a wildcard.
/// </summary>
[Serializable]
public sealed class CustomBlend
{
    public string From = CameraRigBlenderSettings.AnyCameraLabel;
    public string To = CameraRigBlenderSettings.AnyCameraLabel;
    public BlendDefinition Blend = BlendDefinition.EaseInOut(0.5f);
}

/// <summary>
/// Asset/container defining custom per-pair camera transitions (CM2 BlenderSettings),
/// e.g. BattleCam → MusouCam = Cut (0s), BossIntroCam → BattleCam = EaseInOut (0.8s).
/// </summary>
[Serializable]
public sealed class CameraRigBlenderSettings : ScriptableObject
{
    public const string AnyCameraLabel = "**ANY CAMERA**";

    [SerializeField] private List<CustomBlend> _customBlends = new();

    public List<CustomBlend> CustomBlends => _customBlends;

    public BlendDefinition GetBlendForVirtualCameras(string? fromCameraName, string? toCameraName, BlendDefinition defaultBlend)
    {
        string from = fromCameraName ?? string.Empty;
        string to = toCameraName ?? string.Empty;

        CustomBlend? fromAnyMatch = null;
        CustomBlend? anyToMatch = null;
        CustomBlend? anyAnyMatch = null;

        for (int i = 0; i < _customBlends.Count; i++)
        {
            CustomBlend entry = _customBlends[i];
            if (entry?.Blend == null) continue;

            bool exactFrom = string.Equals(entry.From, from, StringComparison.Ordinal);
            bool exactTo = string.Equals(entry.To, to, StringComparison.Ordinal);
            bool anyFrom = string.Equals(entry.From, AnyCameraLabel, StringComparison.Ordinal);
            bool anyTo = string.Equals(entry.To, AnyCameraLabel, StringComparison.Ordinal);

            if (exactFrom && exactTo)
                return entry.Blend;
            if (exactFrom && anyTo && fromAnyMatch == null)
                fromAnyMatch = entry;
            else if (anyFrom && exactTo && anyToMatch == null)
                anyToMatch = entry;
            else if (anyFrom && anyTo && anyAnyMatch == null)
                anyAnyMatch = entry;
        }

        return fromAnyMatch?.Blend
            ?? anyToMatch?.Blend
            ?? anyAnyMatch?.Blend
            ?? defaultBlend;
    }
}
