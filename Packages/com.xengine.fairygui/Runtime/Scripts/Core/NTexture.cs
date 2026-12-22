// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace FairyGUI
{
    public enum DestroyMethod
    {
        Destroy,
        Unload,
        None,
        ReleaseTemp,
        Custom
    }

    public class NTexture
    {
        public static event Action<Texture2D>? CustomDestroyMethod;

        public Rect uvRect;
        public bool rotated;
        public int refCount;
        public float lastActive;
        public DestroyMethod destroyMethod;

        public event Action<NTexture>? onSizeChanged;
        public event Action<NTexture>? onRelease;

        private Texture2D? _nativeTexture;
        private Texture2D? _alphaTexture;
        private RenderTexture? _renderTexture;

        private Rect _region;
        private Vector2 _offset;
        private Vector2 _originalSize;

        private NTexture? _root;
        private Dictionary<string, MaterialManager>? _materialManagers;

        internal static Texture2D? CreateEmptyTexture()
        {
            if (Graphics.Device == null)
                return null;

            Texture2D emptyTexture = new Texture2D(1, 1, false, TextureImageFormat.Color4b)
            {
                Name = "White Texture"
            };
            byte[] white = [255, 255, 255, 255];
            emptyTexture.SetData<byte>(white, 0, 0, 1, 1);
            return emptyTexture;
        }

        private static NTexture? _empty;

        public static NTexture Empty
        {
            get
            {
                if (_empty == null || (_empty._nativeTexture == null && Graphics.Device != null))
                {
                    Texture2D? tex = CreateEmptyTexture();
                    _empty = tex != null
                        ? new NTexture(tex)
                        : new NTexture((Texture2D?)null, new Rect(0, 0, 1, 1));
                }

                return _empty;
            }
        }

        public static void DisposeEmpty()
        {
            if (_empty != null)
            {
                NTexture tmp = _empty;
                _empty = null;
                tmp.Dispose();
            }
        }

        public NTexture(Texture2D? texture) : this(texture, null, 1f, 1f)
        {
        }

        public NTexture(Texture2D? texture, Texture2D? alphaTexture, float xScale, float yScale)
        {
            _root = this;
            _nativeTexture = texture;
            _alphaTexture = alphaTexture;
            InitScale(xScale, yScale, texture != null ? (int)texture.Width : 0, texture != null ? (int)texture.Height : 0);
        }

        public NTexture(RenderTexture renderTexture)
        {
            _root = this;
            _renderTexture = renderTexture;
            _nativeTexture = renderTexture.MainTexture;
            InitScale(1f, 1f, renderTexture.Width, renderTexture.Height);
        }

        public NTexture(Texture2D? texture, Rect region)
        {
            _root = this;
            _nativeTexture = texture;
            _region = region;
            _originalSize = new Vector2(_region.width, _region.height);
            if (_nativeTexture != null && _nativeTexture.Width > 0 && _nativeTexture.Height > 0)
            {
                uvRect = new Rect(
                    region.x / _nativeTexture.Width,
                    1f - region.yMax / _nativeTexture.Height,
                    region.width / _nativeTexture.Width,
                    region.height / _nativeTexture.Height);
            }
            else
            {
                uvRect.Set(0f, 0f, 1f, 1f);
            }
        }

        public NTexture(NTexture root, Rect region, bool rotated)
        {
            _root = root;
            this.rotated = rotated;
            region.x += root._region.x;
            region.y += root._region.y;
            uvRect = new Rect(
                region.x * root.uvRect.width / root.width,
                1f - region.yMax * root.uvRect.height / root.height,
                region.width * root.uvRect.width / root.width,
                region.height * root.uvRect.height / root.height);
            if (rotated)
            {
                float tmp = region.width;
                region.width = region.height;
                region.height = tmp;

                tmp = uvRect.width;
                uvRect.width = uvRect.height;
                uvRect.height = tmp;
            }
            _region = region;
            _originalSize = _region.size;
        }

        public NTexture(NTexture root, Rect region, bool rotated, Vector2 originalSize, Vector2 offset)
            : this(root, region, rotated)
        {
            _originalSize = originalSize;
            _offset = offset;
        }

        public NTexture(Sprite sprite)
        {
            Texture2D? tex = sprite.Texture.Res;
            int texWidth = tex != null ? (int)tex.Width : Math.Max(1, sprite.Rect.Width);
            int texHeight = tex != null ? (int)tex.Height : Math.Max(1, sprite.Rect.Height);

            Rect rect = new Rect(sprite.Rect.X, sprite.Rect.Y, sprite.Rect.Width, sprite.Rect.Height);
            rect.y = texHeight - rect.yMax;

            _root = this;
            _nativeTexture = tex;
            _region = rect;
            _originalSize = new Vector2(_region.width, _region.height);
            uvRect = new Rect(
                _region.x / texWidth,
                1f - _region.yMax / texHeight,
                _region.width / texWidth,
                _region.height / texHeight);
        }

        private void InitScale(float xScale, float yScale, int texWidth, int texHeight)
        {
            uvRect = new Rect(0f, 0f, xScale, yScale);
            if (yScale < 0f)
            {
                uvRect.y = -yScale;
                uvRect.yMax = 0f;
            }
            if (xScale < 0f)
            {
                uvRect.x = -xScale;
                uvRect.xMax = 0f;
            }
            _originalSize = new Vector2(texWidth, texHeight);
            _region = new Rect(0f, 0f, _originalSize.x, _originalSize.y);
        }

        public int width => (int)_region.width;
        public int height => (int)_region.height;

        public Vector2 offset
        {
            get => _offset;
            set => _offset = value;
        }

        public Vector2 originalSize
        {
            get => _originalSize;
            set => _originalSize = value;
        }

        public Rect GetDrawRect(Rect drawRect) => GetDrawRect(drawRect, FlipType.None);

        public Rect GetDrawRect(Rect drawRect, FlipType flip)
        {
            if (_originalSize.x == _region.width && _originalSize.y == _region.height)
                return drawRect;

            float sx = _originalSize.x != 0f ? drawRect.width / _originalSize.x : 1f;
            float sy = _originalSize.y != 0f ? drawRect.height / _originalSize.y : 1f;
            Rect rect = new Rect(_offset.x * sx, _offset.y * sy, _region.width * sx, _region.height * sy);

            if (flip != FlipType.None)
            {
                if (flip == FlipType.Horizontal || flip == FlipType.Both)
                    rect.x = drawRect.width - rect.xMax;
                if (flip == FlipType.Vertical || flip == FlipType.Both)
                    rect.y = drawRect.height - rect.yMax;
            }

            return rect;
        }

        public void GetUV(Vector2[] uv)
        {
            uv[0] = uvRect.position;
            uv[1] = new Vector2(uvRect.xMin, uvRect.yMax);
            uv[2] = new Vector2(uvRect.xMax, uvRect.yMax);
            uv[3] = new Vector2(uvRect.xMax, uvRect.yMin);
            if (rotated)
            {
                float xMin = uvRect.xMin;
                float yMin = uvRect.yMin;
                float yMax = uvRect.yMax;

                for (int i = 0; i < 4; i++)
                {
                    Vector2 m = uv[i];
                    float tmp = m.y;
                    m.y = yMin + m.x - xMin;
                    m.x = xMin + yMax - tmp;
                    uv[i] = m;
                }
            }
        }

        public NTexture? root => _root;
        public bool disposed => _root == null;
        public Texture2D? nativeTexture => _root != null ? _root._nativeTexture : null;
        public Texture2D? alphaTexture => _root != null ? _root._alphaTexture : null;
        public RenderTexture? renderTexture => _root != null ? _root._renderTexture : null;

        public MaterialManager? GetMaterialManager(string shaderName)
        {
            if (_root != this)
            {
                if (_root == null)
                    return null;
                return _root.GetMaterialManager(shaderName);
            }

            _materialManagers ??= new Dictionary<string, MaterialManager>();

            if (!_materialManagers.TryGetValue(shaderName, out MaterialManager? mm))
            {
                mm = new MaterialManager(this, ShaderConfig.GetShader(shaderName));
                _materialManagers.Add(shaderName, mm);
            }

            return mm;
        }

        public void Unload() => Unload(false);

        public void Unload(bool destroyMaterials)
        {
            if (this == _empty)
                return;

            if (_root != this)
                throw new InvalidOperationException("Unload is not allowed to call on non-root NTexture.");

            if (_nativeTexture != null || _renderTexture != null)
            {
                DestroyTexture();

                if (destroyMaterials)
                    DestroyMaterials();
                else
                    RefreshMaterials();
            }
        }

        public void Reload(Texture2D? nativeTexture, Texture2D? alphaTexture)
        {
            if (_root != this)
                throw new InvalidOperationException("Reload is not allowed to call on non-root NTexture.");

            if (_nativeTexture != null && !ReferenceEquals(_nativeTexture, nativeTexture))
                DestroyTexture();

            _renderTexture = null;
            _nativeTexture = nativeTexture;
            _alphaTexture = alphaTexture;

            Vector2 lastSize = _originalSize;
            if (_nativeTexture != null)
                _originalSize = new Vector2(_nativeTexture.Width, _nativeTexture.Height);
            else
                _originalSize = Vector2.zero;
            _region = new Rect(0f, 0f, _originalSize.x, _originalSize.y);

            RefreshMaterials();

            if (onSizeChanged != null && lastSize != _originalSize)
                onSizeChanged(this);
        }

        private void DestroyTexture()
        {
            switch (destroyMethod)
            {
                case DestroyMethod.Destroy:
                case DestroyMethod.Unload:
                    if (_renderTexture != null)
                    {
                        FairyTransformHelpers.DestroyEngineObject(_renderTexture);
                    }
                    else
                    {
                        FairyTransformHelpers.DestroyEngineObject(_nativeTexture);
                    }
                    FairyTransformHelpers.DestroyEngineObject(_alphaTexture);
                    break;
                case DestroyMethod.ReleaseTemp:
                    if (_renderTexture != null && !_renderTexture.IsDisposed)
                        RenderTexture.ReleaseTemporaryRT(_renderTexture);
                    break;
                case DestroyMethod.Custom:
                    if (CustomDestroyMethod == null)
                    {
                        Debug.LogWarning("NTexture.CustomDestroyMethod must be set to handle DestroyMethod.Custom");
                    }
                    else
                    {
                        if (_nativeTexture != null)
                            CustomDestroyMethod(_nativeTexture);
                        if (_alphaTexture != null)
                            CustomDestroyMethod(_alphaTexture);
                    }
                    break;
                case DestroyMethod.None:
                    break;
            }

            _renderTexture = null;
            _nativeTexture = null;
            _alphaTexture = null;
        }

        private void RefreshMaterials()
        {
            if (_materialManagers != null && _materialManagers.Count > 0)
            {
                foreach (KeyValuePair<string, MaterialManager> kv in _materialManagers)
                    kv.Value.RefreshMaterials();
            }
        }

        private void DestroyMaterials()
        {
            if (_materialManagers != null && _materialManagers.Count > 0)
            {
                foreach (KeyValuePair<string, MaterialManager> kv in _materialManagers)
                    kv.Value.DestroyMaterials();
            }
        }

        public void AddRef()
        {
            if (_root == null)
                return;

            if (_root != this && refCount == 0)
                _root.AddRef();

            refCount++;
        }

        public void ReleaseRef()
        {
            if (_root == null)
                return;

            refCount--;

            if (refCount == 0)
            {
                if (_root != this)
                    _root.ReleaseRef();

                onRelease?.Invoke(this);
            }
        }

        public void Dispose()
        {
            if (this == _empty)
                return;

            if (_root == this)
                Unload(true);
            _root = null;
            onSizeChanged = null;
            onRelease = null;
        }
    }
}
