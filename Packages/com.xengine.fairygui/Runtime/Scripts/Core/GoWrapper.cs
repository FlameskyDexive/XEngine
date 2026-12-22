// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace FairyGUI
{
    /// <summary>
    /// Wraps an arbitrary XEngine <see cref="GameObject"/> (3D <see cref="MeshRenderer"/>,
    /// <see cref="FairyMeshRenderer"/>, Spine skeleton, particle system, or <see cref="GameCanvas"/>)
    /// inside a FairyGUI display list so it inherits transforms, clipping, and sorting order.
    /// </summary>
    public class GoWrapper : DisplayObject
    {
        [Obsolete("Stencil support is handled automatically.")]
        public bool supportStencil;

        public event Action<UpdateContext>? onUpdate;
        public Action<Dictionary<Material, Material>>? customCloneMaterials;
        public Action? customRecoverMaterials;

        protected GameObject? _wrapTarget;
        protected List<RendererInfo> _renderers;
        protected Dictionary<Material, Material> _materialsBackup;
        protected GameCanvas? _canvas;
        protected bool _cloneMaterial;
        protected bool _shouldCloneMaterial;

        protected struct RendererInfo
        {
            public MonoBehaviour renderer;
            public Material?[] materials;
            public int sortingOrder;
        }

        public GoWrapper()
        {
            _renderers = new List<RendererInfo>();
            _materialsBackup = new Dictionary<Material, Material>();
            CreateGameObject("GoWrapper");
        }

        public GoWrapper(GameObject go) : this()
        {
            SetWrapTarget(go, false);
        }

        public GameObject? wrapTarget
        {
            get => _wrapTarget;
            set => SetWrapTarget(value, false);
        }

        [Obsolete("Use SetWrapTarget instead.")]
        public void setWrapTarget(GameObject? target, bool cloneMaterial)
        {
            SetWrapTarget(target, cloneMaterial);
        }

        public void SetWrapTarget(GameObject? target, bool cloneMaterial)
        {
            InvalidateBatchingState();
            RecoverMaterials();

            _cloneMaterial = cloneMaterial;
            if (_wrapTarget != null && !_wrapTarget.IsDisposed)
                _wrapTarget.SetParent(null, worldPositionStays: false);

            _canvas = null;
            _wrapTarget = target;
            _shouldCloneMaterial = false;
            _renderers.Clear();

            if (_wrapTarget != null && !_wrapTarget.IsDisposed)
            {
                _wrapTarget.SetParent(gameObject, worldPositionStays: false);
                _canvas = _wrapTarget.GetComponent<GameCanvas>();
                if (_canvas != null)
                {
                    _canvas.RenderMode = XEngine.Runtime.UI.RenderMode.WorldSpace;

                    RectTransform? rt = _wrapTarget.GetComponent<RectTransform>();
                    if (rt != null)
                    {
                        rt.Pivot = new Float2(0f, 1f);
                        Float2 sz = rt.ComputedRect.Size;
                        SetSize(sz.X, sz.Y);
                    }
                }
                else
                {
                    CacheRenderers();
                    SetSize(0f, 0f);
                }

                SetGoLayers(layer);
            }
        }

        internal override void _SetLayerDirect(int value)
        {
            gameObject.LayerIndex = value;
            if (_wrapTarget != null && !_wrapTarget.IsDisposed)
                SetGoLayersRecursive(_wrapTarget, value);
        }

        public void CacheRenderers()
        {
            if (_canvas != null || _wrapTarget == null || _wrapTarget.IsDisposed)
                return;

            RecoverMaterials();
            _renderers.Clear();

            CollectRenderersRecursive(_wrapTarget, _renderers);
            _renderers.Sort(static (a, b) => a.sortingOrder.CompareTo(b.sortingOrder));
            _shouldCloneMaterial = _cloneMaterial;
        }

        private static void CollectRenderersRecursive(GameObject go, List<RendererInfo> output)
        {
            MeshRenderer? mr = go.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                int count = mr.Materials.Count;
                Material?[] mats = new Material?[count];
                for (int i = 0; i < count; i++)
                    mats[i] = mr.Materials[i].ResWeak;
                output.Add(new RendererInfo
                {
                    renderer = mr,
                    materials = mats,
                    sortingOrder = 0
                });
            }

            FairyMeshRenderer? fmr = go.GetComponent<FairyMeshRenderer>();
            if (fmr != null)
            {
                output.Add(new RendererInfo
                {
                    renderer = fmr,
                    materials = fmr.SharedMaterial != null ? [fmr.SharedMaterial] : Array.Empty<Material?>(),
                    sortingOrder = fmr.SortingOrder
                });
            }

            for (int i = 0; i < go.Children.Count; i++)
                CollectRenderersRecursive(go.Children[i], output);
        }

        private void CloneMaterials()
        {
            _shouldCloneMaterial = false;

            for (int i = 0; i < _renderers.Count; i++)
            {
                RendererInfo ri = _renderers[i];
                Material?[] mats = ri.materials;
                if (mats == null || mats.Length == 0)
                    continue;

                for (int j = 0; j < mats.Length; j++)
                {
                    Material? mat = mats[j];
                    if (mat == null || mat.IsDisposed)
                        continue;

                    if (!_materialsBackup.TryGetValue(mat, out Material? cloned))
                    {
                        cloned = CloneMaterial(mat);
                        _materialsBackup[mat] = cloned;
                    }
                    mats[j] = cloned;
                }

                if (customCloneMaterials != null)
                {
                    customCloneMaterials.Invoke(_materialsBackup);
                }
                else if (ri.renderer is MeshRenderer mr)
                {
                    for (int j = 0; j < mats.Length && j < mr.Materials.Count; j++)
                    {
                        if (mats[j] != null)
                            mr.Materials[j] = mats[j]!;
                    }
                }
                else if (ri.renderer is FairyMeshRenderer fmr && mats.Length > 0)
                {
                    fmr.SharedMaterial = mats[0];
                }
            }
        }

        private static Material CloneMaterial(Material source)
        {
            Material clone = new(source.Shader);
            clone.Name = source.Name + " (Clone)";
            return clone;
        }

        private void RecoverMaterials()
        {
            if (_materialsBackup.Count == 0)
                return;

            for (int i = 0; i < _renderers.Count; i++)
            {
                RendererInfo ri = _renderers[i];
                Material?[] mats = ri.materials;
                if (mats == null)
                    continue;

                for (int j = 0; j < mats.Length; j++)
                {
                    Material? mat = mats[j];
                    foreach (KeyValuePair<Material, Material> kv in _materialsBackup)
                    {
                        if (ReferenceEquals(kv.Value, mat))
                        {
                            mats[j] = kv.Key;
                            break;
                        }
                    }
                }

                if (customRecoverMaterials != null)
                {
                    customRecoverMaterials.Invoke();
                }
                else if (ri.renderer is MeshRenderer mr && !mr.IsDisposed)
                {
                    for (int j = 0; j < mats.Length && j < mr.Materials.Count; j++)
                    {
                        if (mats[j] != null)
                            mr.Materials[j] = mats[j]!;
                    }
                }
                else if (ri.renderer is FairyMeshRenderer fmr && !fmr.IsDisposed && mats.Length > 0)
                {
                    fmr.SharedMaterial = mats[0];
                }
            }

            foreach (KeyValuePair<Material, Material> kv in _materialsBackup)
            {
                if (!kv.Value.IsDisposed)
                    kv.Value.Dispose();
            }
            _materialsBackup.Clear();
        }

        public override void SetRenderingOrder(UpdateContext context, bool inBatch)
        {
            base.SetRenderingOrder(context, inBatch);

            int value = renderingOrder;
            if (_canvas != null && !_canvas.IsDisposed)
            {
                _canvas.SortOrder = value;
            }
            else
            {
                for (int i = 0; i < _renderers.Count; i++)
                {
                    RendererInfo ri = _renderers[i];
                    if (ri.renderer is FairyMeshRenderer fmr && !fmr.IsDisposed)
                    {
                        if (i != 0 && _renderers[i].sortingOrder != _renderers[i - 1].sortingOrder)
                            value = context.renderingOrder++;
                        fmr.SortingOrder = value;
                    }
                }
            }
        }

        public override BatchElement? AddToBatch(List<BatchElement> batchElements, bool force)
        {
            if (_wrapTarget != null)
            {
                BatchElement? batchElement = base.AddToBatch(batchElements, true);
                if (batchElement != null)
                    batchElement.breakBatch = true;
                return batchElement;
            }
            return null;
        }

        protected override bool SetLayer(int value, bool fromParent)
        {
            if (base.SetLayer(value, fromParent))
            {
                SetGoLayers(value);
                return true;
            }
            return false;
        }

        protected void SetGoLayers(int targetLayer)
        {
            if (_wrapTarget == null || _wrapTarget.IsDisposed)
                return;
            SetGoLayersRecursive(_wrapTarget, targetLayer);
        }

        private static void SetGoLayersRecursive(GameObject go, int targetLayer)
        {
            go.LayerIndex = targetLayer;
            for (int i = 0; i < go.Children.Count; i++)
                SetGoLayersRecursive(go.Children[i], targetLayer);
        }

        public override void Update(UpdateContext context)
        {
            onUpdate?.Invoke(context);

            if (_shouldCloneMaterial)
                CloneMaterials();

            ApplyClipping(context);

            base.Update(context);
        }

        protected virtual void ApplyClipping(UpdateContext context)
        {
            for (int i = 0; i < _renderers.Count; i++)
            {
                Material?[] mats = _renderers[i].materials;
                if (mats == null)
                    continue;

                for (int j = 0; j < mats.Length; j++)
                {
                    Material? mat = mats[j];
                    if (mat != null && !mat.IsDisposed)
                        context.ApplyClippingProperties(mat, false);
                }
            }
        }

        public override void Dispose()
        {
            if ((_flags & Flags.Disposed) != 0)
                return;

            if (_wrapTarget != null)
            {
                if (!_wrapTarget.IsDisposed)
                    _wrapTarget.Dispose();
                _wrapTarget = null;

                foreach (KeyValuePair<Material, Material> kv in _materialsBackup)
                {
                    if (!kv.Value.IsDisposed)
                        kv.Value.Dispose();
                }
                _materialsBackup.Clear();
            }

            _renderers.Clear();
            _canvas = null;
            customCloneMaterials = null;
            customRecoverMaterials = null;

            base.Dispose();
        }
    }
}
