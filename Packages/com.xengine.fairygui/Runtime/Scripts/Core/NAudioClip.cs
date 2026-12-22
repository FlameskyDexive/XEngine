// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;

using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace FairyGUI
{
    /// <summary>
    /// Wrapper around an XEngine <see cref="AudioClip"/> with FairyGUI's lifetime disposal policies.
    /// </summary>
    public class NAudioClip
    {
        public static Action<AudioClip>? CustomDestroyMethod;

        public DestroyMethod destroyMethod;
        public AudioClip? nativeClip;

        [OnAssemblyUnload]
        internal static void ResetStatics()
        {
            CustomDestroyMethod = null;
        }

        public NAudioClip(AudioClip? audioClip)
        {
            nativeClip = audioClip;
        }

        public void Unload()
        {
            if (nativeClip == null)
                return;

            if (destroyMethod == DestroyMethod.Unload || destroyMethod == DestroyMethod.Destroy)
            {
                FairyTransformHelpers.DestroyEngineObject(nativeClip);
            }
            else if (destroyMethod == DestroyMethod.Custom)
            {
                if (CustomDestroyMethod == null)
                    Debug.LogWarning("NAudioClip.CustomDestroyMethod must be set to handle DestroyMethod.Custom");
                else
                    CustomDestroyMethod(nativeClip);
            }

            nativeClip = null;
        }

        public void Reload(AudioClip? audioClip)
        {
            if (nativeClip != null && !ReferenceEquals(nativeClip, audioClip))
                Unload();

            nativeClip = audioClip;
        }
    }
}
