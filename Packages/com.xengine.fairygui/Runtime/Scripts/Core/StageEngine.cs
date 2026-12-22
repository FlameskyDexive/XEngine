// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using XEngine.Runtime;

namespace FairyGUI
{
    /// <summary>
    /// Host <see cref="MonoBehaviour"/> attached to the <see cref="Stage"/> root GameObject.
    /// Drives <see cref="Timers"/>, <see cref="TweenManager"/>, and <see cref="Stage.InternalUpdate"/>
    /// each frame in XEngine's scene lifecycle.
    /// </summary>
    public sealed class StageEngine : MonoBehaviour
    {
        public int ObjectsOnStage;
        public int GraphicsOnStage;

        public static bool beingQuit;

        [OnAssemblyUnload]
        internal static void ResetStatics()
        {
            beingQuit = false;
        }

        public override void Update()
        {
            if (beingQuit)
                return;

            Timers.inst.Update();
            TweenManager.Update();
        }

        public override void LateUpdate()
        {
            if (beingQuit)
                return;

            Stage.inst.InternalUpdate();

            ObjectsOnStage = Stats.ObjectCount;
            GraphicsOnStage = Stats.GraphicsCount;
        }

        public override void OnDispose()
        {
            base.OnDispose();
            if (!beingQuit)
                return;

            FairyRuntimeSettings.onApplicationQuitCleanup?.Invoke();
        }
    }
}
