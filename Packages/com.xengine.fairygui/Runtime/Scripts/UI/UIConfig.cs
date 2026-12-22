// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

using XEngine.Runtime;

namespace FairyGUI
{
    /// <summary>
    /// Global FairyGUI configuration. Properties that affect Core/Text synchronize directly with
    /// <see cref="FairyRuntimeSettings"/>.
    /// </summary>
    [AddComponentMenu("FairyGUI/UI Config")]
    public class UIConfig : MonoBehaviour
    {
        public static string defaultFont
        {
            get => FairyRuntimeSettings.defaultFont;
            set => FairyRuntimeSettings.defaultFont = value ?? string.Empty;
        }

        public static string? windowModalWaiting;
        public static string? globalModalWaiting;
        public static Color modalLayerColor = new Color(0f, 0f, 0f, 0.4f);
        public delegate NAudioClip? SoundLoader(string url);
        public static SoundLoader? soundLoader;
        public static NAudioClip? buttonSound;
        public static float buttonSoundVolumeScale = 1f;
        public static string? horizontalScrollBar;
        public static string? verticalScrollBar;
        public static float defaultScrollStep = 25f;
        public static float defaultScrollDecelerationRate = 0.967f;
        public static ScrollBarDisplayType defaultScrollBarDisplay = ScrollBarDisplayType.Default;
        public static bool defaultScrollTouchEffect = true;
        public static bool defaultScrollBounceEffect = true;
        public static float defaultScrollSnappingThreshold = 0.5f;
        public static float defaultScrollPagingThreshold = 0.3f;
        public static string? popupMenu;
        public static string? popupMenu_seperator;
        public static string? loaderErrorSign;
        public static string? tooltipsWin;
        public static int defaultComboBoxVisibleItemCount = 10;
        public static int touchScrollSensitivity = 20;
        public static int touchDragSensitivity = 10;
        public static int clickDragSensitivity = 2;
        public static bool allowSoftnessOnTopOrLeftSide = true;
        public static bool bringWindowToFrontOnClick = true;
        public static float frameTimeForAsyncUIConstruction = 0.002f;
        public static string? renderingTextBrighterOnDesktop;
        public static int branch = 0;

        public static Color inputHighlightColor
        {
            get => FairyRuntimeSettings.inputHighlightColor;
            set => FairyRuntimeSettings.inputHighlightColor = value;
        }

        public static int inputCaretSize
        {
            get => FairyRuntimeSettings.inputCaretSize;
            set => FairyRuntimeSettings.inputCaretSize = value;
        }

        public static bool enhancedTextOutlineEffect
        {
            get => FairyRuntimeSettings.enhancedTextOutlineEffect;
            set => FairyRuntimeSettings.enhancedTextOutlineEffect = value;
        }

        public static float depthSupportForPaintingMode = 0f;
        public static bool richTextRowVerticalAlign = false;

        public enum ConfigKey
        {
            DefaultFont,
            ButtonSound,
            ButtonSoundVolumeScale,
            HorizontalScrollBar,
            VerticalScrollBar,
            DefaultScrollStep,
            DefaultScrollBarDisplay,
            DefaultScrollTouchEffect,
            DefaultScrollBounceEffect,
            TouchScrollSensitivity,
            WindowModalWaiting,
            GlobalModalWaiting,
            PopupMenu,
            PopupMenu_seperator,
            LoaderErrorSign,
            TooltipsWin,
            DefaultComboBoxVisibleItemCount,
            TouchDragSensitivity,
            ClickDragSensitivity,
            ModalLayerColor,
            RenderingTextBrighterOnDesktop,
            AllowSoftnessOnTopOrLeftSide,
            InputCaretSize,
            InputHighlightColor,
            EnhancedTextOutlineEffect,
            DepthSupportForPaintingMode,
            RichTextRowVerticalAlign,
            PleaseSelect = 100
        }

        [Serializable]
        public class ConfigValue
        {
            public bool valid;
            public string? s;
            public int i;
            public float f;
            public bool b;
            public Color c;

            public void Reset()
            {
                valid = false;
                s = null;
                i = 0;
                f = 0f;
                b = false;
                c = Color.black;
            }
        }

        public List<ConfigValue> Items = new();
        public List<string> PreloadPackages = new();

        public override void OnEnable()
        {
            foreach (string packagePath in PreloadPackages)
                UIPackage.AddPackage(packagePath);

            Load();
        }

        public void Load()
        {
            int cnt = Items.Count;
            for (int i = 0; i < cnt; i++)
            {
                ConfigValue value = Items[i];
                if (!value.valid)
                    continue;

                SetDefaultValue((ConfigKey)i, value);
            }
        }

        public static void SetDefaultValue(ConfigKey key, ConfigValue value)
        {
            switch (key)
            {
                case ConfigKey.DefaultFont:
                    defaultFont = value.s ?? string.Empty;
                    break;
                case ConfigKey.ButtonSound:
                    if (!string.IsNullOrEmpty(value.s))
                        buttonSound = UIPackage.GetItemAssetByURL(value.s) as NAudioClip;
                    break;
                case ConfigKey.ButtonSoundVolumeScale:
                    buttonSoundVolumeScale = value.f;
                    break;
                case ConfigKey.HorizontalScrollBar:
                    horizontalScrollBar = value.s;
                    break;
                case ConfigKey.VerticalScrollBar:
                    verticalScrollBar = value.s;
                    break;
                case ConfigKey.DefaultScrollStep:
                    defaultScrollStep = value.i;
                    break;
                case ConfigKey.DefaultScrollBarDisplay:
                    defaultScrollBarDisplay = (ScrollBarDisplayType)value.i;
                    break;
                case ConfigKey.DefaultScrollTouchEffect:
                    defaultScrollTouchEffect = value.b;
                    break;
                case ConfigKey.DefaultScrollBounceEffect:
                    defaultScrollBounceEffect = value.b;
                    break;
                case ConfigKey.TouchScrollSensitivity:
                    touchScrollSensitivity = value.i;
                    break;
                case ConfigKey.WindowModalWaiting:
                    windowModalWaiting = value.s;
                    break;
                case ConfigKey.GlobalModalWaiting:
                    globalModalWaiting = value.s;
                    break;
                case ConfigKey.PopupMenu:
                    popupMenu = value.s;
                    break;
                case ConfigKey.PopupMenu_seperator:
                    popupMenu_seperator = value.s;
                    break;
                case ConfigKey.LoaderErrorSign:
                    loaderErrorSign = value.s;
                    break;
                case ConfigKey.TooltipsWin:
                    tooltipsWin = value.s;
                    break;
                case ConfigKey.DefaultComboBoxVisibleItemCount:
                    defaultComboBoxVisibleItemCount = value.i;
                    break;
                case ConfigKey.TouchDragSensitivity:
                    touchDragSensitivity = value.i;
                    break;
                case ConfigKey.ClickDragSensitivity:
                    clickDragSensitivity = value.i;
                    break;
                case ConfigKey.ModalLayerColor:
                    modalLayerColor = value.c;
                    break;
                case ConfigKey.AllowSoftnessOnTopOrLeftSide:
                    allowSoftnessOnTopOrLeftSide = value.b;
                    break;
                case ConfigKey.InputCaretSize:
                    inputCaretSize = value.i;
                    break;
                case ConfigKey.InputHighlightColor:
                    inputHighlightColor = value.c;
                    break;
                case ConfigKey.EnhancedTextOutlineEffect:
                    enhancedTextOutlineEffect = value.b;
                    break;
                case ConfigKey.DepthSupportForPaintingMode:
                    depthSupportForPaintingMode = value.f;
                    break;
                case ConfigKey.RichTextRowVerticalAlign:
                    richTextRowVerticalAlign = value.b;
                    break;
            }
        }

        public static void ClearResourceRefs()
        {
            buttonSound = null;
            windowModalWaiting = null;
            globalModalWaiting = null;
            horizontalScrollBar = null;
            verticalScrollBar = null;
            popupMenu = null;
            popupMenu_seperator = null;
            loaderErrorSign = null;
            tooltipsWin = null;
        }
    }
}
