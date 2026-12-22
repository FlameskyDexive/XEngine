// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace FairyGUI
{
    /// <summary>
    /// Builds and maintains the dynamic XEngine <see cref="Mesh"/>, <see cref="Material"/>,
    /// and <see cref="FairyMeshRenderer"/> for a <see cref="DisplayObject"/>.
    /// </summary>
    public class NGraphics : IMeshFactory, IBatchable
    {
        public GameObject gameObject { get; private set; }
        public FairyMeshRenderer meshRenderer { get; private set; }
        public Mesh mesh { get; private set; }

        public BlendMode blendMode;
        public bool dontClip;
        public event Action? meshModifier;
        public List<NGraphics>? subInstances;
        public Vector4 userData;

        private NTexture? _texture;
        private string _shader;
        private Material? _material;
        private int _customMaterial; // 0-none, 1-common, 2-support internal mask, 128-owns material
        private MaterialManager? _manager;
        private string?[]? _shaderKeywords;
        private int _materialFlags;
        private IMeshFactory? _meshFactory;

        private float _alpha;
        private Color _color;
        private bool _meshDirty;
        private Rect _contentRect;
        private FlipType _flip;

        public class VertexMatrix
        {
            public Vector3 cameraPos;
            public Matrix4x4 matrix;
        }

        private VertexMatrix? _vertexMatrix;

        private bool _hasAlphaBackup;
        private List<byte>? _alphaBackup;

        // Retained CPU streams so Tint()/ChangeAlpha() and dynamic updates avoid re-running
        // mesh generation and feed Mesh.AssignStreams directly.
        private Float3[] _verts = Array.Empty<Float3>();
        private Float2[] _uvs = Array.Empty<Float2>();
        private Float2[]? _uvs2;
        private XEngine.Vector.Color32[] _colors32 = Array.Empty<XEngine.Vector.Color32>();
        private uint[] _indices = Array.Empty<uint>();
        private int _vertexCount;

        internal int _maskFlag;
        internal StencilEraser? _stencilEraser;

        private MaterialPropertyBlock? _propertyBlock;
        private bool _blockUpdated;

        internal BatchElement? _batchElement;

        public NGraphics(GameObject gameObject)
        {
            this.gameObject = gameObject;

            _alpha = 1f;
            _shader = ShaderConfig.imageShader;
            _color = Color.white;
            _meshFactory = this;

            meshRenderer = gameObject.AddComponent<FairyMeshRenderer>();
            meshRenderer.RendererEnabled = true;

            mesh = new Mesh
            {
                Name = gameObject.Name
            };
            meshRenderer.Mesh = mesh;

            Stats.LatestGraphicsCreation++;
        }

        public IMeshFactory? meshFactory
        {
            get => _meshFactory;
            set
            {
                if (_meshFactory != value)
                {
                    _meshFactory = value;
                    _meshDirty = true;
                }
            }
        }

        public T GetMeshFactory<T>() where T : IMeshFactory, new()
        {
            if (_meshFactory is not T)
            {
                _meshFactory = new T();
                _meshDirty = true;
            }
            return (T)_meshFactory;
        }

        public Rect contentRect
        {
            get => _contentRect;
            set
            {
                _contentRect = value;
                _meshDirty = true;

                if (subInstances != null)
                {
                    for (int i = 0; i < subInstances.Count; i++)
                        subInstances[i].contentRect = value;
                }
            }
        }

        public FlipType flip
        {
            get => _flip;
            set
            {
                if (_flip != value)
                {
                    _flip = value;
                    _meshDirty = true;
                }
            }
        }

        public NTexture? texture
        {
            get => _texture;
            set
            {
                if (_texture != value)
                {
                    value?.AddRef();
                    _texture?.ReleaseRef();

                    _texture = value;
                    if (_customMaterial != 0 && _material != null && _texture?.nativeTexture != null)
                        _material.SetTexture(ShaderConfig.ID_MainTex, _texture.nativeTexture);
                    _meshDirty = true;
                    UpdateManager();
                }
            }
        }

        public string shader
        {
            get => _shader;
            set
            {
                _shader = value;
                UpdateManager();
            }
        }

        public void SetShaderAndTexture(string shader, NTexture? texture)
        {
            _shader = shader;
            if (_texture != texture)
                this.texture = texture;
            else
                UpdateManager();
        }

        public Material? material
        {
            get
            {
                if (_customMaterial == 0 && _material == null && _manager != null)
                    _material = _manager.GetMaterial(_materialFlags, blendMode, 0);
                return _material;
            }
            set
            {
                if ((_customMaterial & 128) != 0 && _material != null)
                    FairyTransformHelpers.DestroyEngineObject(_material);

                _material = value;
                if (_material != null)
                {
                    _customMaterial = 1;
                    if (_material.HasProperty(ShaderConfig.ID_Stencil) || _material.HasProperty(ShaderConfig.ID_ClipBox))
                        _customMaterial |= 2;

                    meshRenderer.SharedMaterial = _material;
                    if (_texture?.nativeTexture != null)
                        _material.SetTexture(ShaderConfig.ID_MainTex, _texture.nativeTexture);
                }
                else
                {
                    _customMaterial = 0;
                    meshRenderer.SharedMaterial = null;
                }
            }
        }

        public void SetMaterial(Material? material)
        {
            this.material = material;
            if (material != null)
                _customMaterial |= 128;
        }

        public string?[]? materialKeywords
        {
            get => _shaderKeywords;
            set
            {
                _shaderKeywords = value;
                UpdateMaterialFlags();
            }
        }

        public void ToggleKeyword(string keyword, bool enabled)
        {
            if (enabled)
            {
                if (_shaderKeywords == null)
                {
                    _shaderKeywords = [keyword];
                    UpdateMaterialFlags();
                }
                else if (Array.IndexOf(_shaderKeywords, keyword) == -1)
                {
                    Array.Resize(ref _shaderKeywords, _shaderKeywords.Length + 1);
                    _shaderKeywords[^1] = keyword;
                    UpdateMaterialFlags();
                }
            }
            else if (_shaderKeywords != null)
            {
                int i = Array.IndexOf(_shaderKeywords, keyword);
                if (i != -1)
                {
                    _shaderKeywords[i] = null;
                    UpdateMaterialFlags();
                }
            }
        }

        private void UpdateManager()
        {
            _manager = _texture != null ? _texture.GetMaterialManager(_shader) : null;
            UpdateMaterialFlags();
        }

        private void UpdateMaterialFlags()
        {
            if (_customMaterial != 0)
            {
                if (_material != null && _shaderKeywords != null)
                {
                    for (int i = 0; i < _shaderKeywords.Length; i++)
                    {
                        string? kw = _shaderKeywords[i];
                        if (!string.IsNullOrEmpty(kw))
                            _material.EnableKeyword(kw);
                    }
                }
            }
            else if (_shaderKeywords != null && _manager != null)
            {
                _materialFlags = _manager.GetFlagsByKeywords(_shaderKeywords);
            }
            else
            {
                _materialFlags = 0;
            }
        }

        public bool enabled
        {
            get => meshRenderer != null && meshRenderer.RendererEnabled;
            set
            {
                if (meshRenderer != null)
                    meshRenderer.RendererEnabled = value;
            }
        }

        [Obsolete("Use renderingOrder")]
        public int sortingOrder
        {
            get => meshRenderer != null ? meshRenderer.SortingOrder : 0;
            set
            {
                if (meshRenderer != null)
                    meshRenderer.SortingOrder = value;
            }
        }

        public int renderingOrder
        {
            get => meshRenderer != null ? meshRenderer.SortingOrder : 0;
            set
            {
                if (meshRenderer != null)
                    meshRenderer.SortingOrder = value;
            }
        }

        public void SetRenderingOrder(UpdateContext context, bool inBatch)
        {
            if (meshRenderer != null)
                meshRenderer.SortingOrder = context.renderingOrder++;

            if (subInstances != null && !inBatch)
            {
                for (int i = 0; i < subInstances.Count; i++)
                    subInstances[i].renderingOrder = context.renderingOrder++;
            }
        }

        internal void _SetStencilEraserOrder(int value)
        {
            if (_stencilEraser != null)
                _stencilEraser.meshRenderer.SortingOrder = value;
        }

        public Color color
        {
            get => _color;
            set => _color = value;
        }

        public void Tint()
        {
            if (_meshDirty || _vertexCount == 0)
                return;

            Color32 baseCol = _color;
            for (int i = 0; i < _vertexCount; i++)
            {
                byte a = (byte)(_alpha * (_hasAlphaBackup ? _alphaBackup![i] : (byte)255));
                _colors32[i] = new XEngine.Vector.Color32(baseCol.r, baseCol.g, baseCol.b, a);
            }

            UploadCachedStreams();
        }

        private void ChangeAlpha(float value)
        {
            _alpha = value;
            if (_vertexCount == 0)
                return;

            for (int i = 0; i < _vertexCount; i++)
            {
                XEngine.Vector.Color32 col = _colors32[i];
                col.A = (byte)(_alpha * (_hasAlphaBackup ? _alphaBackup![i] : (byte)255));
                _colors32[i] = col;
            }

            UploadCachedStreams();
        }

        public VertexMatrix? vertexMatrix
        {
            get => _vertexMatrix;
            set
            {
                _vertexMatrix = value;
                _meshDirty = true;

                if (subInstances != null)
                {
                    for (int i = 0; i < subInstances.Count; i++)
                        subInstances[i]._vertexMatrix = value;
                }
            }
        }

        public MaterialPropertyBlock materialPropertyBlock
        {
            get
            {
                _propertyBlock ??= new MaterialPropertyBlock();
                _blockUpdated = true;
                return _propertyBlock;
            }
        }

        public void SetMeshDirty()
        {
            _meshDirty = true;

            if (subInstances != null)
            {
                for (int i = 0; i < subInstances.Count; i++)
                    subInstances[i]._meshDirty = true;
            }
        }

        public bool UpdateMesh()
        {
            bool ret = false;
            if (_meshDirty)
            {
                UpdateMeshNow();
                ret = true;
            }

            if (subInstances != null)
            {
                for (int i = 0; i < subInstances.Count; i++)
                {
                    if (subInstances[i].UpdateMesh())
                        ret = true;
                }
            }

            return ret;
        }

        public void Dispose()
        {
            if (mesh != null)
            {
                FairyTransformHelpers.DestroyEngineObject(mesh);
                mesh = null!;
            }
            if ((_customMaterial & 128) != 0 && _material != null)
                FairyTransformHelpers.DestroyEngineObject(_material);

            if (_texture != null)
            {
                _texture.ReleaseRef();
                _texture = null;
            }

            _stencilEraser?.Dispose();
            _stencilEraser = null;

            _manager = null;
            _material = null;
            meshRenderer = null!;
            meshModifier = null;

            if (subInstances != null)
            {
                for (int i = 0; i < subInstances.Count; i++)
                    subInstances[i].Dispose();
                subInstances.Clear();
            }
        }

        public void Update(UpdateContext context, float alpha, bool grayed)
        {
            Stats.GraphicsCount++;

            if (_meshDirty)
            {
                _alpha = alpha;
                UpdateMeshNow();
            }
            else if (_alpha != alpha)
            {
                ChangeAlpha(alpha);
            }

            if (_propertyBlock != null && _blockUpdated)
            {
                meshRenderer.SetPropertyBlock(_propertyBlock);
                _blockUpdated = false;
            }

            if (_customMaterial != 0)
            {
                if ((_customMaterial & 2) != 0 && _material != null)
                    context.ApplyClippingProperties(_material, false);
            }
            else
            {
                if (_manager != null)
                {
                    if (_maskFlag == 1)
                    {
                        _material = _manager.GetMaterial((int)MaterialFlags.AlphaMask | _materialFlags, BlendMode.Normal, context.clipInfo.clipId);
                        context.ApplyAlphaMaskProperties(_material, false);
                    }
                    else
                    {
                        int matFlags = _materialFlags;
                        if (grayed)
                            matFlags |= (int)MaterialFlags.Grayed;

                        if (context.clipped && !dontClip)
                        {
                            if (context.stencilReferenceValue > 0)
                                matFlags |= (int)MaterialFlags.StencilTest;
                            if (context.rectMaskDepth > 0)
                            {
                                if (context.clipInfo.soft)
                                    matFlags |= (int)MaterialFlags.SoftClipped;
                                else
                                    matFlags |= (int)MaterialFlags.Clipped;
                            }

                            _material = _manager.GetMaterial(matFlags, blendMode, context.clipInfo.clipId);
                            if (_manager.firstMaterialInFrame)
                                context.ApplyClippingProperties(_material, true);
                        }
                        else
                        {
                            _material = _manager.GetMaterial(matFlags, blendMode, 0);
                        }
                    }
                }
                else
                {
                    _material = null;
                }

                if (!ReferenceEquals(_material, meshRenderer.SharedMaterial))
                    meshRenderer.SharedMaterial = _material;
            }

            if (meshRenderer != null)
                meshRenderer.IsOverlayManaged = context.isOverlay;
            if (_stencilEraser?.meshRenderer != null)
                _stencilEraser.meshRenderer.IsOverlayManaged = context.isOverlay;

            if (_maskFlag != 0)
            {
                if (_maskFlag == 1)
                {
                    _maskFlag = 2;
                }
                else
                {
                    if (_stencilEraser != null)
                        _stencilEraser.enabled = false;
                    _maskFlag = 0;
                }
            }

            if (subInstances != null)
            {
                for (int i = 0; i < subInstances.Count; i++)
                    subInstances[i].Update(context, alpha, grayed);
            }
        }

        internal void _PreUpdateMask(UpdateContext context, uint maskId)
        {
            // _maskFlag: 0-new mask, 1-active mask, 2-mask complete
            if (_maskFlag == 0)
            {
                if (_stencilEraser == null)
                {
                    _stencilEraser = new StencilEraser(gameObject);
                    _stencilEraser.meshRenderer.Mesh = mesh;
                }
                else
                {
                    _stencilEraser.enabled = true;
                }
            }

            _maskFlag = 1;

            if (_manager != null)
            {
                Material mat = _manager.GetMaterial((int)MaterialFlags.AlphaMask | _materialFlags, BlendMode.Normal, maskId);
                if (!ReferenceEquals(mat, _stencilEraser!.meshRenderer.SharedMaterial))
                    _stencilEraser.meshRenderer.SharedMaterial = mat;

                context.ApplyAlphaMaskProperties(mat, true);
            }
        }

        private void UpdateMeshNow()
        {
            _meshDirty = false;

            if (_texture == null || _meshFactory == null)
            {
                if (_vertexCount > 0)
                {
                    _vertexCount = 0;
                    mesh.Clear();
                    meshModifier?.Invoke();
                }
                return;
            }

            VertexBuffer vb = VertexBuffer.Begin();
            vb.contentRect = _contentRect;
            vb.uvRect = _texture.uvRect;
            vb.textureSize = new Vector2(_texture.width, _texture.height);

            if (_flip != FlipType.None)
            {
                if (_flip == FlipType.Horizontal || _flip == FlipType.Both)
                {
                    float tmp = vb.uvRect.xMin;
                    vb.uvRect.xMin = vb.uvRect.xMax;
                    vb.uvRect.xMax = tmp;
                }
                if (_flip == FlipType.Vertical || _flip == FlipType.Both)
                {
                    float tmp = vb.uvRect.yMin;
                    vb.uvRect.yMin = vb.uvRect.yMax;
                    vb.uvRect.yMax = tmp;
                }
            }

            vb.vertexColor = _color;
            _meshFactory.OnPopulateMesh(vb);

            int vertCount = vb.currentVertCount;
            if (vertCount == 0 || vb.triangles.Count == 0)
            {
                if (_vertexCount > 0)
                {
                    _vertexCount = 0;
                    mesh.Clear();
                    meshModifier?.Invoke();
                }
                vb.End();
                return;
            }

            if (_texture.rotated)
            {
                float xMin = _texture.uvRect.xMin;
                float yMin = _texture.uvRect.yMin;
                float yMax = _texture.uvRect.yMax;
                for (int i = 0; i < vertCount; i++)
                {
                    Vector2 vec = vb.uvs[i];
                    float tmp = vec.y;
                    vec.y = yMin + vec.x - xMin;
                    vec.x = xMin + yMax - tmp;
                    vb.uvs[i] = vec;
                }
            }

            _hasAlphaBackup = vb._alphaInVertexColor;
            if (_hasAlphaBackup)
            {
                _alphaBackup ??= new List<byte>(vertCount);
                _alphaBackup.Clear();
                for (int i = 0; i < vertCount; i++)
                {
                    Color32 col = vb.colors[i];
                    _alphaBackup.Add(col.a);

                    col.a = (byte)(col.a * _alpha);
                    vb.colors[i] = col;
                }
            }
            else if (_alpha != 1f)
            {
                for (int i = 0; i < vertCount; i++)
                {
                    Color32 col = vb.colors[i];
                    col.a = (byte)(col.a * _alpha);
                    vb.colors[i] = col;
                }
            }

            if (_vertexMatrix != null)
            {
                Vector3 camPos = _vertexMatrix.cameraPos;
                Vector3 center = new Vector3(camPos.x, camPos.y, 0f);
                center -= _vertexMatrix.matrix.MultiplyPoint(center);
                for (int i = 0; i < vertCount; i++)
                {
                    Vector3 pt = vb.vertices[i];
                    pt = _vertexMatrix.matrix.MultiplyPoint(pt);
                    pt += center;
                    Vector3 vec = pt - camPos;
                    float lambda = vec.z != 0f ? -camPos.z / vec.z : 1f;
                    pt.x = camPos.x + lambda * vec.x;
                    pt.y = camPos.y + lambda * vec.y;
                    pt.z = 0f;
                    vb.vertices[i] = pt;
                }
            }

            _vertexCount = vertCount;
            if (_verts.Length != vertCount)
                _verts = new Float3[vertCount];
            if (_uvs.Length != vertCount)
                _uvs = new Float2[vertCount];
            if (_colors32.Length != vertCount)
                _colors32 = new XEngine.Vector.Color32[vertCount];

            for (int i = 0; i < vertCount; i++)
            {
                Vector3 v = vb.vertices[i];
                _verts[i] = new Float3(v.x, v.y, v.z);

                Vector2 uv = vb.uvs[i];
                _uvs[i] = new Float2(uv.x, uv.y);

                Color32 c = vb.colors[i];
                _colors32[i] = new XEngine.Vector.Color32(c.r, c.g, c.b, c.a);
            }

            if (vb.uvs2.Count == vertCount)
            {
                if (_uvs2 == null || _uvs2.Length != vertCount)
                    _uvs2 = new Float2[vertCount];
                for (int i = 0; i < vertCount; i++)
                {
                    Vector2 uv2 = vb.uvs2[i];
                    _uvs2[i] = new Float2(uv2.x, uv2.y);
                }
            }
            else
            {
                _uvs2 = null;
            }

            int triCount = vb.triangles.Count;
            if (_indices.Length != triCount)
                _indices = new uint[triCount];
            for (int i = 0; i < triCount; i++)
                _indices[i] = (uint)vb.triangles[i];

            vb.End();

            UploadCachedStreams();
            meshModifier?.Invoke();
        }

        private void UploadCachedStreams()
        {
            mesh.AssignStreams(_verts, _uvs, _uvs2, _colors32, _indices);
            mesh.RecalculateBounds();
            if (Graphics.Device != null)
                mesh.Upload();
        }

        public void OnPopulateMesh(VertexBuffer vb)
        {
            Rect rect = _texture!.GetDrawRect(vb.contentRect, _flip);
            vb.AddQuad(rect, vb.vertexColor, vb.uvRect);
            vb.AddTriangles();
            vb._isArbitraryQuad = _vertexMatrix != null;
        }

        public NGraphics CreateSubInstance(string name)
        {
            subInstances ??= new List<NGraphics>();

            GameObject newGameObject = new GameObject(name);
            newGameObject.SetParent(gameObject, worldPositionStays: false);
            newGameObject.LayerIndex = gameObject.LayerIndex;
            newGameObject.HideFlags = gameObject.HideFlags;

            NGraphics newGraphics = new NGraphics(newGameObject)
            {
                _vertexMatrix = _vertexMatrix
            };
            return newGraphics;
        }

        internal sealed class StencilEraser
        {
            public GameObject gameObject;
            public FairyMeshRenderer meshRenderer;

            public StencilEraser(GameObject parent)
            {
                gameObject = new GameObject("StencilEraser");
                gameObject.SetParent(parent, worldPositionStays: false);
                gameObject.LayerIndex = parent.LayerIndex;
                gameObject.HideFlags = parent.HideFlags;

                meshRenderer = gameObject.AddComponent<FairyMeshRenderer>();
                meshRenderer.RendererEnabled = true;
            }

            public bool enabled
            {
                get => meshRenderer.RendererEnabled;
                set => meshRenderer.RendererEnabled = value;
            }

            public void Dispose()
            {
                if (gameObject != null && !gameObject.IsDisposed)
                    gameObject.Dispose();
            }
        }
    }
}
