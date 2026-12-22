// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using XEngine.Runtime;

namespace FairyGUI
{
    /// <summary>
    /// Computes FairyGUI's global content scale factor and scale level from screen dimensions and DPI.
    /// </summary>
    [AddComponentMenu("FairyGUI/UI Content Scaler")]
    public class UIContentScaler : MonoBehaviour
    {
        public enum ScaleMode
        {
            ConstantPixelSize,
            ScaleWithScreenSize,
            ConstantPhysicalSize
        }

        public enum ScreenMatchMode
        {
            MatchWidthOrHeight,
            MatchWidth,
            MatchHeight
        }

        public ScaleMode scaleMode;
        public ScreenMatchMode screenMatchMode;
        public int designResolutionX;
        public int designResolutionY;
        public int fallbackScreenDPI = 96;
        public int defaultSpriteDPI = 96;
        public float constantScaleFactor = 1f;
        public bool ignoreOrientation = false;

        public static float scaleFactor
        {
            get => FairyRuntimeSettings.contentScaleFactor;
            set => FairyRuntimeSettings.contentScaleFactor = value;
        }

        public static int scaleLevel = 0;

        private bool _changed;

        public override void OnEnable()
        {
            UIContentScaler? scaler = Stage.inst.gameObject.GetComponent<UIContentScaler>();
            if (scaler != null && !ReferenceEquals(scaler, this))
            {
                scaler.scaleMode = scaleMode;
                if (scaleMode == ScaleMode.ScaleWithScreenSize)
                {
                    scaler.designResolutionX = designResolutionX;
                    scaler.designResolutionY = designResolutionY;
                    scaler.screenMatchMode = screenMatchMode;
                    scaler.ignoreOrientation = ignoreOrientation;
                }
                else if (scaleMode == ScaleMode.ConstantPhysicalSize)
                {
                    scaler.fallbackScreenDPI = fallbackScreenDPI;
                    scaler.defaultSpriteDPI = defaultSpriteDPI;
                }
                else
                {
                    scaler.constantScaleFactor = constantScaleFactor;
                }

                scaler.ApplyChange();
                GRoot.inst.ApplyContentScaleFactor();
            }
        }

        public override void Update()
        {
            if (_changed)
            {
                _changed = false;
                ApplyChange();
            }
        }

        public void ApplyModifiedProperties()
        {
            _changed = true;
        }

        public void ApplyChange()
        {
            float screenWidth = Stage.inst.width > 0 ? Stage.inst.width : FairyScreen.width;
            float screenHeight = Stage.inst.height > 0 ? Stage.inst.height : FairyScreen.height;

            if (scaleMode == ScaleMode.ScaleWithScreenSize)
            {
                if (designResolutionX <= 0 || designResolutionY <= 0)
                    return;

                int dx = designResolutionX;
                int dy = designResolutionY;
                if (!ignoreOrientation && ((screenWidth > screenHeight && dx < dy) || (screenWidth < screenHeight && dx > dy)))
                {
                    int tmp = dx;
                    dx = dy;
                    dy = tmp;
                }

                if (screenMatchMode == ScreenMatchMode.MatchWidthOrHeight)
                {
                    float s1 = screenWidth / dx;
                    float s2 = screenHeight / dy;
                    scaleFactor = Mathf.Min(s1, s2);
                }
                else if (screenMatchMode == ScreenMatchMode.MatchWidth)
                {
                    scaleFactor = screenWidth / dx;
                }
                else
                {
                    scaleFactor = screenHeight / dy;
                }
            }
            else if (scaleMode == ScaleMode.ConstantPhysicalSize)
            {
                float dpi = FairyScreen.dpi;
                if (dpi <= 0f)
                    dpi = fallbackScreenDPI;
                if (dpi <= 0f)
                    dpi = 96f;
                scaleFactor = dpi / (defaultSpriteDPI <= 0 ? 96f : defaultSpriteDPI);
            }
            else
            {
                scaleFactor = constantScaleFactor;
            }

            if (scaleFactor <= 0f)
                scaleFactor = 1f;
            if (scaleFactor > 10f)
                scaleFactor = 10f;

            UpdateScaleLevel();
        }

        private static void UpdateScaleLevel()
        {
            if (scaleFactor > 3f)
                scaleLevel = 3;
            else if (scaleFactor > 2f)
                scaleLevel = 2;
            else if (scaleFactor > 1f)
                scaleLevel = 1;
            else
                scaleLevel = 0;
        }

        [OnAssemblyUnload]
        internal static void ResetStatics()
        {
            scaleFactor = 1f;
            scaleLevel = 0;
        }
    }
}
