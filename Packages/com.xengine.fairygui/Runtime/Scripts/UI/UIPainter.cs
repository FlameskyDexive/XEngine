// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace FairyGUI
{
    /// <summary>
    /// Renders a FairyGUI component onto an offscreen <see cref="RenderTexture"/> and binds that
    /// texture onto the attached <see cref="MeshRenderer"/> via <see cref="MeshRenderer.SetTextureOverride"/>
    /// (supporting diegetic 3D screens, curved meshes, and material-driven surfaces).
    /// </summary>
    [AddComponentMenu("FairyGUI/UI Painter")]
    public class UIPainter : MonoBehaviour
    {
        public Container? container { get; private set; }

        public string packageName = string.Empty;
        public string componentName = string.Empty;
        public int sortingOrder;

        [SerializeField]
        public string packagePath = string.Empty;

        [SerializeField]
        public AssetRef<FairyGuiPackageAsset> packageAsset;

        [SerializeField]
        public Camera? renderCamera;

        [SerializeField]
        public bool fairyBatching;

        [SerializeField]
        public bool touchDisabled;

        [SerializeField]
        public string texturePropertyName = "_MainTex";

        [NonSerialized]
        private GComponent? _ui;

        [NonSerialized]
        private bool _created;

        [NonSerialized]
        private MeshRenderer? _renderer;

        [NonSerialized]
        private RenderTexture? _texture;

        [NonSerialized]
        private Action? _captureDelegate;

        [NonSerialized]
        private bool _capturing;

        public RenderTexture? texture => _texture;

        public override void OnEnable()
        {
            if (container == null)
            {
                CreateContainer();
                EnsurePackageLoaded();
            }
        }

        public override void Start()
        {
            if (!_created)
                CreateUI();
        }

        public override void OnDispose()
        {
            if (_ui != null)
            {
                _ui.Dispose();
                _ui = null;
            }

            if (container != null)
            {
                container.Dispose();
                container = null;
            }

            DestroyTexture();
            _created = false;
            base.OnDispose();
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
            container = new Container("UIPainter");
            container.renderMode = RenderMode.WorldSpace;
            container.renderCamera = renderCamera;
            container.touchable = !touchDisabled;
            container.fairyBatching = fairyBatching;
            container._panelOrder = sortingOrder;
            SetSortingOrder(sortingOrder, apply: true);
            container.layer = CaptureCamera.hiddenLayer;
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

        public GComponent? ui
        {
            get
            {
                if (!_created)
                    CreateUI();
                return _ui;
            }
        }

        public void CreateUI()
        {
            if (_ui != null)
            {
                _ui.Dispose();
                _ui = null;
                DestroyTexture();
            }

            if (container == null)
                CreateContainer();

            _created = true;

            if (string.IsNullOrEmpty(packageName) || string.IsNullOrEmpty(componentName))
                return;

            EnsurePackageLoaded();

            GObject? created = UIPackage.CreateObject(packageName, componentName);
            _ui = created as GComponent;
            if (_ui != null && container != null)
            {
                container.AddChild(_ui.displayObject);
                container.size = _ui.size;

                int rtWidth = Math.Max(1, Mathf.RoundToInt(_ui.width));
                int rtHeight = Math.Max(1, Mathf.RoundToInt(_ui.height));
                _texture = CaptureCamera.CreateRenderTexture(rtWidth, rtHeight, UIConfig.depthSupportForPaintingMode != 0f);

                _renderer = GameObject.GetComponent<MeshRenderer>();
                BindTextureToRenderer();

                _captureDelegate = CaptureAfterUpdate;
                container.onUpdate += () =>
                {
                    if (!_capturing)
                        UpdateContext.OnEnd += _captureDelegate;
                };
            }
            else
            {
                created?.Dispose();
                Debug.LogError($"UIPainter: Create '{componentName}@{packageName}' failed!");
            }
        }

        private void CaptureAfterUpdate()
        {
            if (_capturing || container == null || _texture == null || _texture.IsDisposed || Graphics.Device == null)
                return;

            _capturing = true;
            try
            {
                CaptureCamera.Capture(container, _texture, container.size.y, Vector2.zero);
                BindTextureToRenderer();
            }
            finally
            {
                _capturing = false;
            }
        }

        public void CaptureNow()
        {
            if (_capturing || container == null || _texture == null || _texture.IsDisposed)
                return;

            _capturing = true;
            try
            {
                UpdateContext ctx = new();
                ctx.Begin();
                container.Update(ctx);
                ctx.End();

                CaptureCamera.Capture(container, _texture, container.size.y, Vector2.zero);
                BindTextureToRenderer();
            }
            finally
            {
                _capturing = false;
            }
        }

        private void BindTextureToRenderer()
        {
            if (_renderer == null || _renderer.IsDisposed || _texture == null || _texture.IsDisposed)
                return;

            string prop = string.IsNullOrEmpty(texturePropertyName) ? "_MainTex" : texturePropertyName;
            _renderer.SetTextureOverride(prop, _texture.MainTexture);
            if (!string.Equals(prop, "_BaseMap", StringComparison.Ordinal))
                _renderer.SetTextureOverride("_BaseMap", _texture.MainTexture);
            if (!string.Equals(prop, "_MainTex", StringComparison.Ordinal))
                _renderer.SetTextureOverride("_MainTex", _texture.MainTexture);
        }

        private void DestroyTexture()
        {
            if (_texture != null)
            {
                if (_renderer != null && !_renderer.IsDisposed)
                {
                    string prop = string.IsNullOrEmpty(texturePropertyName) ? "_MainTex" : texturePropertyName;
                    _renderer.SetTextureOverride(prop, null);
                    _renderer.SetTextureOverride("_BaseMap", null);
                    _renderer.SetTextureOverride("_MainTex", null);
                }

                if (!_texture.IsDisposed)
                    _texture.Dispose();
                _texture = null;
            }
        }

        public void ApplyModifiedProperties(bool sortingOrderChanged)
        {
            if (sortingOrderChanged)
                SetSortingOrder(sortingOrder, apply: true);
        }
    }
}
