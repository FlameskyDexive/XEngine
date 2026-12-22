// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace FairyGUI
{
    public readonly struct FairyDrawEntry
    {
        public readonly Mesh Mesh;
        public readonly Material Material;
        public readonly Float4x4 LocalToWorld;
        public readonly int SortingOrder;
        public readonly PropertyState? PropertyBlock;

        public FairyDrawEntry(Mesh mesh, Material material, Float4x4 localToWorld, int sortingOrder, PropertyState? propertyBlock)
        {
            Mesh = mesh;
            Material = material;
            LocalToWorld = localToWorld;
            SortingOrder = sortingOrder;
            PropertyBlock = propertyBlock;
        }
    }

    public class Container : DisplayObject
    {
        public RenderMode renderMode;
        public Camera? renderCamera;
        public bool opaque;
        public Vector4? clipSoftness;
        public IHitTest? hitArea;
        public bool touchChildren;
        public event Action? onUpdate;
        public bool reversedMask;

        private List<DisplayObject> _children = null!;
        private DisplayObject? _mask;
        private Rect? _clipRect;
        private List<BatchElement>? _batchElements;

        internal int _panelOrder;
        internal DisplayObject? _lastFocus;

        public Container() : base()
        {
            CreateGameObject("Container");
            Init();
        }

        public Container(string gameObjectName) : base()
        {
            CreateGameObject(gameObjectName);
            Init();
        }

        public Container(GameObject attachTarget) : base()
        {
            SetGameObject(attachTarget);
            Init();
        }

        private void Init()
        {
            _children = new List<DisplayObject>();
            touchChildren = true;
        }

        public int numChildren => _children.Count;

        public DisplayObject AddChild(DisplayObject child)
        {
            AddChildAt(child, _children.Count);
            return child;
        }

        public DisplayObject AddChildAt(DisplayObject child, int index)
        {
            int count = _children.Count;
            if (index >= 0 && index <= count)
            {
                if (child.parent == this)
                {
                    SetChildIndex(child, index);
                }
                else
                {
                    child.RemoveFromParent();
                    if (index == count)
                        _children.Add(child);
                    else
                        _children.Insert(index, child);
                    child.InternalSetParent(this);

                    if (stage != null)
                    {
                        if (child is Container)
                            child.BroadcastEvent("onAddedToStage", null);
                        else
                            child.DispatchEvent("onAddedToStage", null);
                    }

                    InvalidateBatchingState(true);
                }
                return child;
            }
            throw new ArgumentOutOfRangeException(nameof(index), "Invalid child index");
        }

        public bool Contains(DisplayObject child) => _children.Contains(child);
        public DisplayObject GetChildAt(int index) => _children[index];

        public DisplayObject? GetChild(string name)
        {
            int cnt = _children.Count;
            for (int i = 0; i < cnt; ++i)
            {
                if (_children[i].name == name)
                    return _children[i];
            }
            return null;
        }

        public DisplayObject[] GetChildren() => _children.ToArray();
        public int GetChildIndex(DisplayObject child) => _children.IndexOf(child);

        public DisplayObject? RemoveChild(DisplayObject child) => RemoveChild(child, false);

        public DisplayObject? RemoveChild(DisplayObject child, bool dispose)
        {
            if (child.parent != this)
                throw new ArgumentException("obj is not a child", nameof(child));

            int i = _children.IndexOf(child);
            return i >= 0 ? RemoveChildAt(i, dispose) : null;
        }

        public DisplayObject RemoveChildAt(int index) => RemoveChildAt(index, false);

        public DisplayObject RemoveChildAt(int index, bool dispose)
        {
            if (index >= 0 && index < _children.Count)
            {
                DisplayObject child = _children[index];

                if (stage != null && (child._flags & Flags.Disposed) == 0)
                {
                    if (child is Container childContainer)
                    {
                        child.BroadcastEvent("onRemovedFromStage", null);
                        if (child == Stage.inst.focus || childContainer.IsAncestorOf(Stage.inst.focus))
                            Stage.inst._OnFocusRemoving(this);
                    }
                    else
                    {
                        child.DispatchEvent("onRemovedFromStage", null);
                        if (child == Stage.inst.focus)
                            Stage.inst._OnFocusRemoving(this);
                    }
                }
                _children.RemoveAt(index);
                InvalidateBatchingState(true);
                if (!dispose)
                    child.InternalSetParent(null);
                else
                    child.Dispose();

                return child;
            }
            throw new ArgumentOutOfRangeException(nameof(index), "Invalid child index");
        }

        public void RemoveChildren() => RemoveChildren(0, int.MaxValue, false);

        public void RemoveChildren(int beginIndex, int endIndex, bool dispose)
        {
            if (endIndex < 0 || endIndex >= numChildren)
                endIndex = numChildren - 1;

            for (int i = beginIndex; i <= endIndex; ++i)
                RemoveChildAt(beginIndex, dispose);
        }

        public void SetChildIndex(DisplayObject child, int index)
        {
            int oldIndex = _children.IndexOf(child);
            if (oldIndex == index)
                return;
            if (oldIndex == -1)
                throw new ArgumentException("Not a child of this container", nameof(child));
            _children.RemoveAt(oldIndex);
            if (index >= _children.Count)
                _children.Add(child);
            else
                _children.Insert(index, child);
            InvalidateBatchingState(true);
        }

        public void SwapChildren(DisplayObject child1, DisplayObject child2)
        {
            int index1 = _children.IndexOf(child1);
            int index2 = _children.IndexOf(child2);
            if (index1 == -1 || index2 == -1)
                throw new ArgumentException("Not a child of this container");
            SwapChildrenAt(index1, index2);
        }

        public void SwapChildrenAt(int index1, int index2)
        {
            (_children[index1], _children[index2]) = (_children[index2], _children[index1]);
            InvalidateBatchingState(true);
        }

        public void ChangeChildrenOrder(IList<int> indice, IList<DisplayObject> objs)
        {
            int cnt = objs.Count;
            for (int i = 0; i < cnt; i++)
            {
                DisplayObject obj = objs[i];
                if (obj.parent != this)
                    throw new ArgumentException("Not a child of this container");
                _children[indice[i]] = obj;
            }
            InvalidateBatchingState(true);
        }

        public IEnumerator<DisplayObject> GetDescendants(bool backward) => new DescendantsEnumerator(this, backward);

        public Rect? clipRect
        {
            get => _clipRect;
            set
            {
                if (_clipRect != value)
                {
                    _clipRect = value;
                    UpdateBatchingFlags();
                }
            }
        }

        public DisplayObject? mask
        {
            get => _mask;
            set
            {
                if (_mask != value)
                {
                    _mask = value;
                    _flags |= Flags.BatchingRequested;
                    UpdateBatchingFlags();
                }
            }
        }

        public void CreateGraphics()
        {
            if (graphics == null)
            {
                graphics = new NGraphics(gameObject);
                graphics.texture = NTexture.Empty;
            }
        }

        public override Rect GetBounds(DisplayObject? targetSpace)
        {
            if (_clipRect != null)
                return TransformRect(_clipRect.Value, targetSpace);

            int count = _children.Count;
            if (count == 0)
            {
                Vector2 v = TransformPoint(Vector2.zero, targetSpace);
                return Rect.MinMaxRect(v.x, v.y, v.x, v.y);
            }
            if (count == 1)
                return _children[0].GetBounds(targetSpace);

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            for (int i = 0; i < count; ++i)
            {
                Rect rect = _children[i].GetBounds(targetSpace);
                if (rect.xMin < minX) minX = rect.xMin;
                if (rect.xMax > maxX) maxX = rect.xMax;
                if (rect.yMin < minY) minY = rect.yMin;
                if (rect.yMax > maxY) maxY = rect.yMax;
            }
            return Rect.MinMaxRect(minX, minY, maxX, maxY);
        }

        public Camera? GetRenderCamera()
        {
            if (renderMode == RenderMode.ScreenSpaceOverlay)
                return renderCamera;
            return renderCamera ?? HitTestContext.cachedMainCamera;
        }

        public DisplayObject? HitTest(Vector2 stagePoint, bool forTouch)
        {
            HitTestContext.screenPoint = new Vector3(stagePoint.x, FairyScreen.height - stagePoint.y, 0f);
            HitTestContext.worldPoint = FairyTransformHelpers.TransformPoint(Stage.inst.cachedTransform, stagePoint.x, -stagePoint.y, 0f);
            HitTestContext.direction = Vector3.back;
            HitTestContext.forTouch = forTouch;
            HitTestContext.camera = GetRenderCamera();

            DisplayObject? ret = HitTest();
            if (ret != null)
                return ret;
            return this is Stage ? this : null;
        }

        protected override DisplayObject? HitTest()
        {
            if ((_flags & Flags.UserGameObject) != 0 && !gameObject.EnabledInHierarchy)
                return null;

            Float3 scl = cachedTransform.LocalScale;
            if (scl.X == 0f || scl.Y == 0f)
                return null;

            Camera? savedCamera = HitTestContext.camera;
            Vector3 savedWorldPoint = HitTestContext.worldPoint;
            Vector3 savedDirection = HitTestContext.direction;

            DisplayObject? target = HitTest_Container();

            HitTestContext.camera = savedCamera;
            HitTestContext.worldPoint = savedWorldPoint;
            HitTestContext.direction = savedDirection;

            return target;
        }

        private DisplayObject? HitTest_Container()
        {
            Vector2 localPoint = WorldToLocal(HitTestContext.worldPoint, HitTestContext.direction);
            if (_vertexMatrix != null)
                HitTestContext.worldPoint = FairyTransformHelpers.TransformPoint(cachedTransform, new Vector3(localPoint.x, -localPoint.y, 0f));

            if (hitArea != null)
            {
                if (!hitArea.HitTest(_contentRect, localPoint))
                    return null;
            }
            else if (_clipRect != null && !_clipRect.Value.Contains(localPoint))
            {
                return null;
            }

            if (_mask != null)
            {
                DisplayObject? tmp = _mask.InternalHitTestMask();
                if ((!reversedMask && tmp == null) || (reversedMask && tmp != null))
                    return null;
            }

            DisplayObject? target = null;
            if (touchChildren)
            {
                int count = _children.Count;
                for (int i = count - 1; i >= 0; --i)
                {
                    DisplayObject child = _children[i];
                    if ((child._flags & Flags.GameObjectDisposed) != 0)
                    {
                        child.DisplayDisposedWarning();
                        continue;
                    }

                    if (child == _mask || (child._flags & Flags.TouchDisabled) != 0)
                        continue;

                    target = child.InternalHitTest();
                    if (target != null)
                        break;
                }
            }

            if (target == null && opaque && (hitArea != null || _contentRect.Contains(localPoint)))
                target = this;

            return target;
        }

        public bool IsAncestorOf(DisplayObject? obj)
        {
            if (obj == null)
                return false;

            Container? p = obj.parent;
            while (p != null)
            {
                if (p == this)
                    return true;
                p = p.parent;
            }
            return false;
        }

        public bool fairyBatching
        {
            get => (_flags & Flags.FairyBatching) != 0;
            set
            {
                bool oldValue = (_flags & Flags.FairyBatching) != 0;
                if (oldValue != value)
                {
                    if (value)
                        _flags |= Flags.FairyBatching;
                    else
                        _flags &= ~Flags.FairyBatching;
                    UpdateBatchingFlags();
                }
            }
        }

        internal void UpdateBatchingFlags()
        {
            bool oldValue = (_flags & Flags.BatchingRoot) != 0;
            bool newValue = (_flags & Flags.FairyBatching) != 0 || _clipRect != null || _mask != null || _paintingMode > 0;
            if (newValue)
                _flags |= Flags.BatchingRoot;
            else
                _flags &= ~Flags.BatchingRoot;

            if (oldValue != newValue)
            {
                if (newValue)
                    _flags |= Flags.BatchingRequested;
                else
                    _batchElements?.Clear();

                InvalidateBatchingState();
            }
        }

        public void InvalidateBatchingState(bool childrenChanged)
        {
            if (childrenChanged && (_flags & Flags.BatchingRoot) != 0)
            {
                _flags |= Flags.BatchingRequested;
            }
            else
            {
                Container? p = parent;
                while (p != null)
                {
                    if ((p._flags & Flags.BatchingRoot) != 0)
                    {
                        p._flags |= Flags.BatchingRequested;
                        break;
                    }
                    p = p.parent;
                }
            }
        }

        public void SetChildrenLayer(int value)
        {
            int cnt = _children.Count;
            for (int i = 0; i < cnt; i++)
            {
                DisplayObject child = _children[i];
                if (child._paintingMode > 0 && child.paintingGraphics != null)
                    child.paintingGraphics.gameObject.LayerIndex = value;
                else
                    child._SetLayerDirect(value);

                if (child is Container childContainer && child._paintingMode == 0)
                    childContainer.SetChildrenLayer(value);
            }
        }

        public override void Update(UpdateContext context)
        {
            if ((_flags & Flags.UserGameObject) != 0 && !gameObject.EnabledInHierarchy)
                return;

            bool savedOverlay = context.isOverlay;
            if (renderMode != RenderMode.ScreenSpaceOverlay)
                context.isOverlay = false;

            base.Update(context);

            // Ensure GList / GTree / GComponent child positions are finalized before traversing
            // children so TextField pixel-grid snapping sees the exact final screen coordinates
            // on the very first frame (rather than pre-layout (0, 0) coordinates).
            if (gOwner is GComponent ownerComp)
                ownerComp.EnsureBoundsCorrect();

            if (_paintingMode != 0)
            {
                if ((_flags & Flags.CacheAsBitmap) != 0 && _paintingInfo!.flag == 2)
                {
                    onUpdate?.Invoke();
                    return;
                }
                context.EnterPaintingMode();
            }

            if (_mask != null)
            {
                context.EnterClipping(id, reversedMask);
                _mask.graphics?._PreUpdateMask(context, _mask.id);
            }
            else if (_clipRect != null)
            {
                context.EnterClipping(id, TransformRect(_clipRect.Value, null), clipSoftness);
            }

            float savedAlpha = context.alpha;
            context.alpha *= alpha;
            bool savedGrayed = context.grayed;
            context.grayed = context.grayed || grayed;

            if ((_flags & Flags.FairyBatching) != 0)
                context.batchingDepth++;

            if (context.batchingDepth > 0)
            {
                int cnt = _children.Count;
                for (int i = 0; i < cnt; i++)
                {
                    DisplayObject child = _children[i];
                    if ((child._flags & Flags.GameObjectDisposed) != 0)
                    {
                        child.DisplayDisposedWarning();
                        continue;
                    }

                    if (child.visible)
                        child.Update(context);
                }
            }
            else
            {
                if (_mask != null)
                    _mask.SetRenderingOrder(context, false);

                int cnt = _children.Count;
                for (int i = 0; i < cnt; i++)
                {
                    DisplayObject child = _children[i];
                    if ((child._flags & Flags.GameObjectDisposed) != 0)
                    {
                        child.DisplayDisposedWarning();
                        continue;
                    }

                    if (child.visible)
                    {
                        if (!(child.graphics != null && child.graphics._maskFlag == 1))
                            child.SetRenderingOrder(context, false);

                        child.Update(context);
                    }
                }

                if (_mask?.graphics != null)
                    _mask.graphics._SetStencilEraserOrder(context.renderingOrder++);
            }

            if ((_flags & Flags.FairyBatching) != 0)
            {
                if (context.batchingDepth == 1)
                    SetRenderingOrderAll(context);
                context.batchingDepth--;
            }

            context.alpha = savedAlpha;
            context.grayed = savedGrayed;
            context.isOverlay = savedOverlay;

            if (_clipRect != null || _mask != null)
                context.LeaveClipping();

            if (_paintingMode != 0)
            {
                context.LeavePaintingMode();
                UpdateContext.OnEnd += _paintingInfo!.captureDelegate;
            }

            onUpdate?.Invoke();
        }

        /// <summary>Collects all enabled draw calls in this subtree sorted ascending by
        /// <see cref="DisplayObject.renderingOrder"/> for overlay rendering or GPU acceptance.</summary>
        public void CollectDrawEntries(List<FairyDrawEntry> output)
        {
            CollectDrawEntriesRecursive(this, output);
            output.Sort(static (a, b) => a.SortingOrder.CompareTo(b.SortingOrder));
        }

        private static void CollectDrawEntriesRecursive(DisplayObject obj, List<FairyDrawEntry> output)
        {
            if (!obj.visible || obj.isDisposed)
                return;

            if (obj._paintingMode > 0 && obj.paintingGraphics != null)
            {
                AppendGraphicsDraws(obj.paintingGraphics, output);
                return;
            }

            if (obj.graphics != null)
                AppendGraphicsDraws(obj.graphics, output);

            if (obj is Container container)
            {
                int cnt = container._children.Count;
                for (int i = 0; i < cnt; i++)
                    CollectDrawEntriesRecursive(container._children[i], output);
            }
        }

        private static void AppendGraphicsDraws(NGraphics g, List<FairyDrawEntry> output)
        {
            if (g.enabled && g.mesh != null && !g.mesh.IsDisposed && g.mesh.VertexCount > 0 && g.meshRenderer.SharedMaterial != null)
            {
                output.Add(new FairyDrawEntry(
                    g.mesh,
                    g.meshRenderer.SharedMaterial,
                    g.gameObject.Transform.LocalToWorldMatrix,
                    g.meshRenderer.SortingOrder,
                    g.meshRenderer.PropertyBlockState));
            }

            if (g._stencilEraser != null && g._stencilEraser.enabled
                && g._stencilEraser.meshRenderer.Mesh != null
                && g._stencilEraser.meshRenderer.SharedMaterial != null
                && g._stencilEraser.meshRenderer.Mesh.VertexCount > 0)
            {
                output.Add(new FairyDrawEntry(
                    g._stencilEraser.meshRenderer.Mesh,
                    g._stencilEraser.meshRenderer.SharedMaterial,
                    g._stencilEraser.gameObject.Transform.LocalToWorldMatrix,
                    g._stencilEraser.meshRenderer.SortingOrder,
                    null));
            }

            if (g.subInstances != null)
            {
                for (int i = 0; i < g.subInstances.Count; i++)
                    AppendGraphicsDraws(g.subInstances[i], output);
            }
        }

        private void SetRenderingOrderAll(UpdateContext context)
        {
            if ((_flags & Flags.BatchingRequested) != 0)
                DoFairyBatching();

            if (_mask != null)
                _mask.SetRenderingOrder(context, false);

            if (_batchElements != null)
            {
                int cnt = _batchElements.Count;
                for (int i = 0; i < cnt; i++)
                {
                    BatchElement batchElement = _batchElements[i];
                    batchElement.owner.SetRenderingOrder(context, true);

                    if (batchElement.isRoot)
                        ((Container)batchElement.owner).SetRenderingOrderAll(context);
                }
            }

            if (_mask?.graphics != null)
                _mask.graphics._SetStencilEraserOrder(context.renderingOrder++);
        }

        private void DoFairyBatching()
        {
            _flags &= ~Flags.BatchingRequested;

            if (_batchElements == null)
                _batchElements = new List<BatchElement>();
            else
                _batchElements.Clear();
            CollectChildren(this, false);

            int cnt = _batchElements.Count;
            for (int i = 0; i < cnt; i++)
            {
                BatchElement current = _batchElements[i];
                float[] bounds = current.bounds;
                Material? curMat = current.material;
                if (curMat == null || current.breakBatch)
                    continue;

                int k = -1;
                Material? lastMat = null;
                int m = i;
                for (int j = i - 1; j >= 0; j--)
                {
                    BatchElement test = _batchElements[j];
                    if (test.breakBatch)
                        break;

                    Material? testMat = test.material;
                    if (testMat != null)
                    {
                        if (!ReferenceEquals(lastMat, testMat))
                        {
                            lastMat = testMat;
                            m = j + 1;
                        }

                        if (ReferenceEquals(curMat, testMat))
                            k = m;
                    }

                    if ((bounds[0] > test.bounds[0] ? bounds[0] : test.bounds[0])
                        <= (bounds[2] < test.bounds[2] ? bounds[2] : test.bounds[2])
                        && (bounds[1] > test.bounds[1] ? bounds[1] : test.bounds[1])
                        <= (bounds[3] < test.bounds[3] ? bounds[3] : test.bounds[3]))
                    {
                        if (k == -1)
                            k = m;
                        break;
                    }
                }
                if (k != -1 && i != k)
                {
                    _batchElements.RemoveAt(i);
                    _batchElements.Insert(k, current);
                }
            }
        }

        private void CollectChildren(Container initiator, bool outlineChanged)
        {
            EnsureSizeCorrect();
            int count = _children.Count;
            for (int i = 0; i < count; i++)
            {
                DisplayObject child = _children[i];
                if (!child.visible || child == initiator._mask)
                    continue;

                bool childOutlineChanged = outlineChanged || (child._flags & Flags.OutlineChanged) != 0;
                bool isRoot = (child._flags & Flags.BatchingRoot) != 0;
                BatchElement? batchElement = child.AddToBatch(initiator._batchElements!, isRoot);
                if (batchElement != null)
                {
                    batchElement.isRoot = isRoot;
                    if (childOutlineChanged)
                    {
                        Rect rect = child.GetBounds(initiator);
                        batchElement.bounds[0] = rect.xMin;
                        batchElement.bounds[1] = rect.yMin;
                        batchElement.bounds[2] = rect.xMax;
                        batchElement.bounds[3] = rect.yMax;
                        child._flags &= ~Flags.OutlineChanged;
                    }
                }

                if (isRoot)
                {
                    if ((child._flags & Flags.BatchingRequested) != 0)
                        ((Container)child).DoFairyBatching();
                }
                else if (child is Container childContainer)
                {
                    childContainer.CollectChildren(initiator, childOutlineChanged);
                }
            }
        }

        public override void Dispose()
        {
            if ((_flags & Flags.Disposed) != 0)
                return;

            base.Dispose();

            int count = _children.Count;
            for (int i = count - 1; i >= 0; --i)
            {
                DisplayObject obj = _children[i];
                obj.InternalSetParent(null);
                obj.Dispose();
            }
            _children.Clear();
        }

        public bool tabStopChildren
        {
            get => (_flags & Flags.TabStopChildren) != 0;
            set
            {
                if (value)
                    _flags |= Flags.TabStopChildren;
                else
                    _flags &= ~Flags.TabStopChildren;
            }
        }

        private struct DescendantsEnumerator : IEnumerator<DisplayObject>
        {
            private readonly Container _root;
            private Container _com;
            private DisplayObject? _current;
            private int _index;
            private readonly bool _forward;

            public DescendantsEnumerator(Container root, bool backward)
            {
                _root = root;
                _com = _root;
                _current = null;
                _forward = !backward;
                _index = _forward ? 0 : _com._children.Count - 1;
            }

            public DisplayObject Current => _current!;
            object IEnumerator.Current => _current!;

            public bool MoveNext()
            {
                if (_forward)
                {
                    if (_index >= _com._children.Count)
                    {
                        if (_com == _root)
                        {
                            _current = null;
                            return false;
                        }

                        _current = _com;
                        _com = _com.parent!;
                        _index = _com.GetChildIndex(_current) + 1;
                        return true;
                    }

                    DisplayObject obj = _com._children[_index];
                    if (obj is Container childContainer)
                    {
                        _com = childContainer;
                        _index = 0;
                        return MoveNext();
                    }
                    _index++;
                    _current = obj;
                    return true;
                }
                else
                {
                    if (_index < 0)
                    {
                        if (_com == _root)
                        {
                            _current = null;
                            return false;
                        }

                        _current = _com;
                        _com = _com.parent!;
                        _index = _com.GetChildIndex(_current) - 1;
                        return true;
                    }

                    DisplayObject obj = _com._children[_index];
                    if (obj is Container childContainer)
                    {
                        _com = childContainer;
                        _index = _com._children.Count - 1;
                        return MoveNext();
                    }
                    _index--;
                    _current = obj;
                    return true;
                }
            }

            public void Reset()
            {
                _com = _root;
                _current = null;
                _index = _forward ? 0 : _com._children.Count - 1;
            }

            public void Dispose() { }
        }
    }

    public class BatchElement
    {
        public Material? material;
        public float[] bounds;
        public IBatchable owner;
        public bool isRoot;
        public bool breakBatch;

        public BatchElement(IBatchable owner, float[]? bounds)
        {
            this.owner = owner;
            this.bounds = bounds ?? new float[4];
        }
    }

    public interface IBatchable
    {
        void SetRenderingOrder(UpdateContext context, bool inBatch);
    }
}
