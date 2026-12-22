// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace FairyGUI
{
    public enum FitScreen
    {
        None,
        FitSize,
        FitWidthAndSetMiddle,
        FitHeightAndSetCenter
    }

    /// <summary>
    /// <see cref="MonoBehaviour"/> host that displays a FairyGUI component in one of three modes:
    /// <list type="bullet">
    /// <item><see cref="RenderMode.ScreenSpaceOverlay"/>: rendered after scene cameras by <see cref="FairyOverlayLayer"/>.</item>
    /// <item><see cref="RenderMode.ScreenSpaceCamera"/>: scaled to <see cref="renderCamera"/> / <see cref="StageCamera.main"/> and submitted via <see cref="FairyMeshRenderer.OnRenderCollect"/>.</item>
    /// <item><see cref="RenderMode.WorldSpace"/>: positioned in 3D world space using this <see cref="GameObject"/>'s <see cref="Transform"/> and submitted via <see cref="FairyMeshRenderer.OnRenderCollect"/>.</item>
    /// </list>
    /// </summary>
    [AddComponentMenu("FairyGUI/UI Panel")]
    public class UIPanel : MonoBehaviour
    {
        public Container? container { get; private set; }

        public string packageName = string.Empty;
        public string componentName = string.Empty;
        public FitScreen fitScreen = FitScreen.None;
        public int sortingOrder;

        [SerializeField]
        public string packagePath = string.Empty;

        [SerializeField]
        public AssetRef<FairyGuiPackageAsset> packageAsset;

        [SerializeField]
        public RenderMode renderMode = RenderMode.ScreenSpaceOverlay;

        [SerializeField]
        public Camera? renderCamera;

        [SerializeField]
        public Float3 position = Float3.Zero;

        [SerializeField]
        public Float3 scale = Float3.One;

        [SerializeField]
        public Float3 rotation = Float3.Zero;

        [SerializeField]
        public bool fairyBatching;

        [SerializeField]
        public bool touchDisabled;

        [SerializeField]
        public Float2 cachedUISize;

        [SerializeField]
        public HitTestMode hitTestMode = HitTestMode.Default;

        [SerializeField]
        public bool setNativeChildrenOrder;

        [NonSerialized]
        private int _screenSizeVer;

        [NonSerialized]
        private Rect _uiBounds;

        [NonSerialized]
        private GComponent? _ui;

        [NonSerialized]
        private bool _created;

        [NonSerialized]
        private List<FairyMeshRenderer>? _renders;

        public override void OnEnable()
        {
            FairyOverlayLayer.EnsureRegistered();
            EnsureStageEngine();

            if (container == null)
            {
                CreateContainer();
                EnsurePackageLoaded();
            }
        }

        public override void Start()
        {
            if (!_created)
                CreateUI_PlayMode();
        }

        public override void Update()
        {
            if (!_created && !string.IsNullOrEmpty(packageName) && !string.IsNullOrEmpty(componentName))
                CreateUI_PlayMode();

            if (_screenSizeVer != StageCamera.screenSizeVer)
                HandleScreenSizeChanged();
        }

        public override void OnDispose()
        {
            if (container != null)
            {
                FairyOverlayLayer.Instance.UnregisterOverlayRoot(container);

                if (_ui != null)
                {
                    _ui.Dispose();
                    _ui = null;
                }

                container.Dispose();
                container = null;
            }

            _renders = null;
            _created = false;
            base.OnDispose();
        }

        private void EnsureStageEngine()
        {
            Scene? scene = Scene ?? Scene.Current;
            if (scene == null)
                return;

            foreach (GameObject go in scene.AllObjects)
            {
                if (go.GetComponent<StageEngine>() != null)
                    return;
            }

            GameObject stageGo = new("StageEngine");
            scene.Add(stageGo);
            stageGo.AddComponent<StageEngine>();
        }

        private void EnsurePackageLoaded()
        {
            if (!string.IsNullOrEmpty(packageName) && UIPackage.GetByName(packageName) != null)
                return;

            if (packageAsset.Res != null)
            {
                UIPackage? pkg = packageAsset.Res.LoadIntoUIPackage();
                if (pkg != null && string.IsNullOrEmpty(packageName))
                    packageName = pkg.name;
                return;
            }

            if (!string.IsNullOrEmpty(packagePath))
            {
                UIPackage? pkg = UIPackage.AddPackage(packagePath);
                if (pkg != null && string.IsNullOrEmpty(packageName))
                    packageName = pkg.name;
            }
        }

        private void CreateContainer()
        {
            container = new Container(GameObject);
            container.renderMode = renderMode;
            container.renderCamera = renderCamera;
            container.touchable = !touchDisabled;
            container._panelOrder = sortingOrder;
            container.fairyBatching = fairyBatching;

            SetSortingOrder(sortingOrder, apply: true);

            if (renderMode == RenderMode.ScreenSpaceOverlay)
                FairyOverlayLayer.Instance.RegisterOverlayRoot(container);

            if (setNativeChildrenOrder)
            {
                CacheNativeChildrenRenderers();
                container.onUpdate += () =>
                {
                    if (_renders == null)
                        return;
                    int sv = UpdateContext.current.renderingOrder++;
                    for (int i = 0; i < _renders.Count; i++)
                    {
                        FairyMeshRenderer r = _renders[i];
                        if (r != null && !r.IsDisposed)
                            r.SortingOrder = sv;
                    }
                };
            }
        }

        public GComponent? ui
        {
            get
            {
                if (!_created)
                {
                    if (container == null)
                        CreateContainer();
                    EnsurePackageLoaded();
                    CreateUI_PlayMode();
                }

                return _ui;
            }
        }

        public void CreateUI()
        {
            if (_ui != null)
            {
                _ui.Dispose();
                _ui = null;
            }

            if (container == null)
                CreateContainer();

            EnsurePackageLoaded();
            CreateUI_PlayMode();
        }

        public void SetSortingOrder(int value, bool apply)
        {
            sortingOrder = value;
            if (container == null)
                return;

            container._panelOrder = value;
            if (apply)
                Stage.inst.ApplyPanelOrder(container);
        }

        public void SetHitTestMode(HitTestMode value)
        {
            hitTestMode = value;
        }

        public void CacheNativeChildrenRenderers()
        {
            _renders ??= new List<FairyMeshRenderer>();
            _renders.Clear();

            if (container == null)
                return;

            GameObject root = container.gameObject;
            for (int i = 0; i < root.Children.Count; i++)
            {
                GameObject child = root.Children[i];
                if (string.Equals(child.Name, "GComponent", StringComparison.Ordinal))
                    continue;
                CollectChildRenderers(child, _renders);
            }
        }

        private static void CollectChildRenderers(GameObject go, List<FairyMeshRenderer> output)
        {
            FairyMeshRenderer? fmr = go.GetComponent<FairyMeshRenderer>();
            if (fmr != null)
                output.Add(fmr);
            for (int i = 0; i < go.Children.Count; i++)
                CollectChildRenderers(go.Children[i], output);
        }

        private void CreateUI_PlayMode()
        {
            _created = true;

            if (string.IsNullOrEmpty(packageName) || string.IsNullOrEmpty(componentName))
                return;

            EnsurePackageLoaded();

            GObject? created = UIPackage.CreateObject(packageName, componentName);
            _ui = created as GComponent;
            if (_ui != null && container != null)
            {
                _ui.position = new Vector3(position.X, position.Y, position.Z);
                if (scale.X != 0f && scale.Y != 0f)
                    _ui.scale = new Vector2(scale.X, scale.Y);
                _ui.rotationX = rotation.X;
                _ui.rotationY = rotation.Y;
                _ui.rotation = rotation.Z;

                // Ensure the display object hierarchy lives in this component's Scene for WorldSpace/Camera OnRenderCollect.
                if (renderMode != RenderMode.ScreenSpaceOverlay && Scene != null)
                    AttachSubtreeToScene(_ui.displayObject.gameObject, Scene);

                container.AddChildAt(_ui.displayObject, 0);
                cachedUISize = new Float2(_ui.width, _ui.height);
                _uiBounds = new Rect(position.X, position.Y, _ui.width, _ui.height);

                HandleScreenSizeChanged();
            }
            else if (created != null)
            {
                created.Dispose();
                Debug.LogWarning($"UIPanel: '{packageName}/{componentName}' is not a GComponent.");
            }
            else
            {
                Debug.LogError($"UIPanel: Create '{packageName}/{componentName}' failed!");
            }
        }

        private static void AttachSubtreeToScene(GameObject go, Scene scene)
        {
            if (go.Scene == null)
                scene.Add(go);
            for (int i = 0; i < go.Children.Count; i++)
                AttachSubtreeToScene(go.Children[i], scene);
        }

        public void HandleScreenSizeChanged()
        {
            _screenSizeVer = StageCamera.screenSizeVer;

            int width = Stage.HasInstance && Stage.inst.stageWidth > 0 ? Stage.inst.stageWidth : FairyScreen.width;
            int height = Stage.HasInstance && Stage.inst.stageHeight > 0 ? Stage.inst.stageHeight : FairyScreen.height;

            if (container != null)
            {
                if (container.renderMode == RenderMode.ScreenSpaceCamera)
                {
                    Camera? cam = container.GetRenderCamera();
                    StageCamera? sc = cam?.GameObject.GetComponent<StageCamera>();
                    if (sc == null && StageCamera.main != null)
                        sc = StageCamera.main.GameObject.GetComponent<StageCamera>();
                    float upp = sc != null ? sc.unitsPerPixel : StageCamera.DefaultUnitsPerPixel;
                    float s = upp * UIContentScaler.scaleFactor;
                    container.scale = new Vector2(s, s);

                    if (cam?.Target != null)
                    {
                        width = cam.Target.Width;
                        height = cam.Target.Height;
                    }
                }
                else if (container.renderMode == RenderMode.ScreenSpaceOverlay)
                {
                    float s = UIContentScaler.scaleFactor;
                    container.scale = new Vector2(s, s);
                }
            }

            float invScale = UIContentScaler.scaleFactor > 0f ? 1f / UIContentScaler.scaleFactor : 1f;
            int logicalW = Mathf.CeilToInt(width * invScale);
            int logicalH = Mathf.CeilToInt(height * invScale);

            if (_ui != null)
            {
                switch (fitScreen)
                {
                    case FitScreen.FitSize:
                        _ui.SetSize(logicalW, logicalH);
                        _ui.SetXY(0f, 0f, true);
                        break;

                    case FitScreen.FitWidthAndSetMiddle:
                        _ui.SetSize(logicalW, _ui.sourceHeight);
                        _ui.SetXY(0f, (int)((logicalH - _ui.sourceHeight) * 0.5f), true);
                        break;

                    case FitScreen.FitHeightAndSetCenter:
                        _ui.SetSize(_ui.sourceWidth, logicalH);
                        _ui.SetXY((int)((logicalW - _ui.sourceWidth) * 0.5f), 0f, true);
                        break;
                }
            }
            else
            {
                switch (fitScreen)
                {
                    case FitScreen.FitSize:
                        _uiBounds = new Rect(0f, 0f, logicalW, logicalH);
                        break;

                    case FitScreen.FitWidthAndSetMiddle:
                        _uiBounds = new Rect(0f, (int)((logicalH - cachedUISize.Y) * 0.5f), logicalW, cachedUISize.Y);
                        break;

                    case FitScreen.FitHeightAndSetCenter:
                        _uiBounds = new Rect((int)((logicalW - cachedUISize.X) * 0.5f), 0f, cachedUISize.X, logicalH);
                        break;
                }
            }
        }

        public void ApplyModifiedProperties(bool sortingOrderChanged, bool fitScreenChanged)
        {
            if (container != null)
            {
                container.renderMode = renderMode;
                container.renderCamera = renderCamera;
                container.touchable = !touchDisabled;
                if (renderMode == RenderMode.ScreenSpaceOverlay)
                    FairyOverlayLayer.Instance.RegisterOverlayRoot(container);
                else
                    FairyOverlayLayer.Instance.UnregisterOverlayRoot(container);

                if (sortingOrderChanged)
                    SetSortingOrder(sortingOrder, apply: true);

                container.fairyBatching = fairyBatching;
            }

            if (_ui != null)
            {
                if (fitScreen == FitScreen.None)
                    _ui.position = new Vector3(position.X, position.Y, position.Z);
                if (scale.X != 0f && scale.Y != 0f)
                    _ui.scale = new Vector2(scale.X, scale.Y);
                _ui.rotationX = rotation.X;
                _ui.rotationY = rotation.Y;
                _ui.rotation = rotation.Z;
            }

            if (fitScreen == FitScreen.None)
                _uiBounds.position = new Vector2(position.X, position.Y);

            _screenSizeVer = 0;

            if (fitScreenChanged && fitScreen == FitScreen.None)
            {
                if (_ui != null)
                    _ui.SetSize(_ui.sourceWidth, _ui.sourceHeight);
                _uiBounds.size = new Vector2(cachedUISize.X, cachedUISize.Y);
            }

            HandleScreenSizeChanged();
        }

        public void MoveUI(Vector3 delta)
        {
            if (fitScreen != FitScreen.None)
                return;

            position = new Float3(position.X + delta.x, position.Y + delta.y, position.Z + delta.z);
            if (_ui != null)
                _ui.position = new Vector3(position.X, position.Y, position.Z);
            _uiBounds.position = new Vector2(position.X, position.Y);
        }

        public Vector3 GetUIWorldPosition()
        {
            if (_ui != null)
                return _ui.displayObject.cachedTransform.Position;
            if (container != null)
            {
                Float4x4 m = container.cachedTransform.LocalToWorldMatrix;
                Float4 wp = m * new Float4(_uiBounds.x, -_uiBounds.y, 0f, 1f);
                return new Vector3(wp.X, wp.Y, wp.Z);
            }
            return Transform.Position;
        }
    }
}
