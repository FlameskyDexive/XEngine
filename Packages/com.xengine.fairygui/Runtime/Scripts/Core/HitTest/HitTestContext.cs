// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Vector;

namespace FairyGUI
{
    public class HitTestContext
    {
        public static Vector3 screenPoint;
        public static Vector3 worldPoint;
        public static Vector3 direction;
        public static bool forTouch;
        public static Camera? camera;

        public static int layerMask = -1;
        public static float maxDistance = Mathf.Infinity;

        public static Camera? cachedMainCamera;

        private static readonly Dictionary<Camera, RaycastHit?> raycastHits = new Dictionary<Camera, RaycastHit?>();

        public static bool GetRaycastHitFromCache(Camera camera, out RaycastHit hit)
        {
            if (!raycastHits.TryGetValue(camera, out RaycastHit? hitRef))
            {
                Ray ray = camera.ScreenPointToRay(
                    new Float2(screenPoint.x, screenPoint.y),
                    new Float2(FairyScreen.width, FairyScreen.height));
                PhysicsWorld? physics = camera.Scene?.Physics;
                LayerMask mask = BuildLayerMask(layerMask);
                if (physics != null && physics.Raycast(ray.Origin, ray.Direction, out hit, maxDistance, mask))
                {
                    raycastHits[camera] = hit;
                    return true;
                }

                raycastHits[camera] = null;
                hit = default;
                return false;
            }
            if (hitRef == null)
            {
                hit = default;
                return false;
            }

            hit = hitRef.Value;
            return true;
        }

        public static void CacheRaycastHit(Camera camera, ref RaycastHit hit)
        {
            raycastHits[camera] = hit;
        }

        public static void ClearRaycastHitCache()
        {
            raycastHits.Clear();
        }

        private static LayerMask BuildLayerMask(int bits)
        {
            if (bits == -1)
                return LayerMask.Everything;
            LayerMask mask = LayerMask.Nothing;
            uint u = (uint)bits;
            for (int i = 0; i < 32; i++)
            {
                if ((u & (1u << i)) != 0)
                    mask.SetLayer(i);
            }
            return mask;
        }

        internal static void ResetForTests()
        {
            cachedMainCamera = null;
            camera = null;
            raycastHits.Clear();
        }
    }
}
