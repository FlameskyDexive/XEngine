// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;

using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace FairyGUI
{
    /// <summary>
    /// Orthographic camera component for FairyGUI <see cref="RenderMode.ScreenSpaceCamera"/> UI rendering.
    /// Tracks viewport dimensions and updates <see cref="unitsPerPixel"/> and <see cref="Stage.inst"/>.
    /// </summary>
    [AddComponentMenu("FairyGUI/UI Camera")]
    public class StageCamera : MonoBehaviour
    {
        public bool constantSize = true;

        [NonSerialized]
        public float unitsPerPixel = DefaultUnitsPerPixel;

        [NonSerialized]
        public Transform? cachedTransform;

        [NonSerialized]
        public Camera? cachedCamera;

        [NonSerialized]
        private int _screenWidth;

        [NonSerialized]
        private int _screenHeight;

        [NonSerialized]
        private bool _isMain;

        [NonSerialized]
        public static Camera? main;

        [NonSerialized]
        public static int screenSizeVer = 1;

        public const string Name = "Stage Camera";
        public const string LayerName = "UI";

        public static float DefaultCameraSize = 5f;
        public static float DefaultUnitsPerPixel = 0.02f;

        [OnAssemblyUnload]
        internal static void ResetStatics()
        {
            main = null;
            screenSizeVer = 1;
        }

        public override void OnEnable()
        {
            cachedTransform = Transform;
            cachedCamera = GameObject.GetComponent<Camera>();
            if (cachedCamera == null)
                cachedCamera = GameObject.AddComponent<Camera>();

            if (string.Equals(GameObject.Name, Name, StringComparison.Ordinal) || main == null)
            {
                main = cachedCamera;
                _isMain = true;
            }

            (int width, int height) = GetTargetDimensions();
            OnScreenSizeChanged(width, height);
        }

        public override void OnDispose()
        {
            if (ReferenceEquals(main, cachedCamera))
                main = null;
            base.OnDispose();
        }

        public override void Update()
        {
            (int width, int height) = GetTargetDimensions();
            if (_screenWidth != width || _screenHeight != height)
                OnScreenSizeChanged(width, height);
        }

        private (int width, int height) GetTargetDimensions()
        {
            if (cachedCamera?.Target != null)
                return (cachedCamera.Target.Width, cachedCamera.Target.Height);
            if (cachedCamera != null && cachedCamera.PixelWidth > 0 && cachedCamera.PixelHeight > 0)
                return ((int)cachedCamera.PixelWidth, (int)cachedCamera.PixelHeight);
            return (FairyScreen.width, FairyScreen.height);
        }

        public void OnScreenSizeChanged(int newWidth, int newHeight)
        {
            if (newWidth <= 0 || newHeight <= 0 || cachedCamera == null || cachedTransform == null)
                return;

            _screenWidth = newWidth;
            _screenHeight = newHeight;

            cachedCamera.ProjectionMode = Camera.ProjectionType.Orthographic;
            if (constantSize)
            {
                // XEngine Camera.OrthographicSize is the full vertical extent (2 * Unity's half-size).
                cachedCamera.OrthographicSize = DefaultCameraSize * 2f;
                unitsPerPixel = cachedCamera.OrthographicSize / _screenHeight;
            }
            else
            {
                unitsPerPixel = DefaultUnitsPerPixel;
                cachedCamera.OrthographicSize = _screenHeight * unitsPerPixel;
            }

            float halfHeight = cachedCamera.OrthographicSize * 0.5f;
            float halfWidth = halfHeight * _screenWidth / _screenHeight;
            cachedTransform.LocalPosition = new Float3(halfWidth, -halfHeight, -10f);

            if (_isMain)
            {
                screenSizeVer++;
                Stage.inst.HandleScreenSizeChanged(_screenWidth, _screenHeight, unitsPerPixel);

                Scene? scene = Scene ?? Scene.Current;
                if (scene != null)
                {
                    foreach (GameObject go in scene.AllObjects)
                    {
                        UIContentScaler? scaler = go.GetComponent<UIContentScaler>();
                        if (scaler != null && scaler.Enabled)
                        {
                            scaler.ApplyChange();
                            break;
                        }
                    }
                }
            }
        }

        public void ApplyModifiedProperties()
        {
            _screenWidth = 0;
        }

        /// <summary>
        /// Ensures a <see cref="StageCamera"/> exists in the active scene, creating one if missing.
        /// </summary>
        public static Camera CheckMainCamera(Scene? targetScene = null)
        {
            if (main != null && !main.IsDisposed)
                return main;

            Scene? scene = targetScene ?? Scene.Current;
            if (scene != null)
            {
                foreach (GameObject existing in scene.AllObjects)
                {
                    if (!string.Equals(existing.Name, Name, StringComparison.Ordinal))
                        continue;
                    Camera? existingCam = existing.GetComponent<Camera>();
                    if (existingCam != null)
                    {
                        main = existingCam;
                        return existingCam;
                    }
                }
            }

            int layer = ResolveUILayer();
            return CreateCamera(Name, 1 << layer, scene);
        }

        public static void CheckCaptureCamera(Scene? targetScene = null)
        {
            CheckMainCamera(targetScene);
        }

        public static Camera CreateCamera(string name, int cullingMask, Scene? targetScene = null)
        {
            GameObject cameraObject = new(name);
            Scene? scene = targetScene ?? Scene.Current;
            scene?.Add(cameraObject);

            Camera camera = cameraObject.AddComponent<Camera>();
            camera.Depth = 1;
            LayerMask mask = LayerMask.Nothing;
            for (int bit = 0; bit < 32; bit++)
            {
                if ((cullingMask & (1 << bit)) != 0)
                    mask.SetLayer(bit);
            }
            camera.CullingMask = mask;
            camera.ClearFlags = CameraClearFlags.Depth;
            camera.ProjectionMode = Camera.ProjectionType.Orthographic;
            camera.OrthographicSize = DefaultCameraSize;
            camera.NearClipPlane = -30f;
            camera.FarClipPlane = 30f;
            camera.HDR = false;

            StageCamera stageCam = cameraObject.AddComponent<StageCamera>();
            stageCam.cachedCamera = camera;
            stageCam.cachedTransform = cameraObject.Transform;
            if (string.Equals(name, Name, StringComparison.Ordinal) || main == null)
                main = camera;

            return camera;
        }

        internal static int ResolveUILayer()
        {
            int idx = TagLayerManager.GetLayerIndex(LayerName);
            return idx >= 0 ? idx : 5;
        }
    }
}
