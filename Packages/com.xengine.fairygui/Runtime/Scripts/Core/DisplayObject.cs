// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;
using System.Text;

using FairyGUI.Utils;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace FairyGUI
{
    public class DisplayObject : EventDispatcher, IBatchable, ITweenTargetObject
    {
        bool ITweenTargetObject.isTweenTargetDisposed => isDisposed;
        void ITweenTargetObject.ApplyTweenProgress(double value) { }
        public string? name;
        public Container? parent { get; private set; }
        public GameObject gameObject { get; protected set; } = null!;
        public Transform cachedTransform { get; protected set; } = null!;
        public NGraphics? graphics { get; protected set; }
        public NGraphics? paintingGraphics { get; protected set; }
        public event Action? onPaint;

        private GObject? _gOwner;

        /// <summary>Owning UI <see cref="GObject"/> (also wires event bubbling via <see cref="OwnerDispatcher"/>).</summary>
        public GObject? gOwner
        {
            get => _gOwner;
            set
            {
                _gOwner = value;
                OwnerDispatcher = value;
            }
        }

        /// <summary>Event owner hook (set by <see cref="gOwner"/>).</summary>
        internal EventDispatcher? OwnerDispatcher;

        public uint id;

        private bool _visible;
        private bool _touchable;
        private Vector2 _pivot;
        private Vector3 _pivotOffset;
        private Vector3 _rotation;
        private Vector2 _skew;
        private int _renderingOrder;
        private float _alpha;
        private bool _grayed;
        private BlendMode _blendMode;
        private IFilter? _filter;
        private Transform? _home;
        private string? _cursor;
        private bool _perspective;
        private int _focalLength;
        private Vector3 _pixelPerfectAdjustment;
        private int _checkPixelPerfect;

        private EventListener? _onClick;
        private EventListener? _onRightClick;
        private EventListener? _onTouchBegin;
        private EventListener? _onTouchMove;
        private EventListener? _onTouchEnd;
        private EventListener? _onRollOver;
        private EventListener? _onRollOut;
        private EventListener? _onMouseWheel;
        private EventListener? _onAddedToStage;
        private EventListener? _onRemovedFromStage;
        private EventListener? _onKeyDown;
        private EventListener? _onClickLink;
        private EventListener? _onFocusIn;
        private EventListener? _onFocusOut;

        protected internal int _paintingMode; // 1-filter, 2-blendMode, 4-transformMatrix, 8-cacheAsBitmap
        protected internal PaintingInfo? _paintingInfo;
        protected Rect _contentRect;
        protected NGraphics.VertexMatrix? _vertexMatrix;
        protected internal Flags _flags;

        internal static uint _gInstanceCounter;
        internal static HideFlags hideFlags = HideFlags.None;

        public DisplayObject()
        {
            id = _gInstanceCounter++;

            _alpha = 1f;
            _visible = true;
            _touchable = true;
            _blendMode = BlendMode.Normal;
            _focalLength = 2000;
            _flags |= Flags.OutlineChanged;
        }

        public EventListener onClick => _onClick ??= new EventListener(this, "onClick");
        public EventListener onRightClick => _onRightClick ??= new EventListener(this, "onRightClick");
        public EventListener onTouchBegin => _onTouchBegin ??= new EventListener(this, "onTouchBegin");
        public EventListener onTouchMove => _onTouchMove ??= new EventListener(this, "onTouchMove");
        public EventListener onTouchEnd => _onTouchEnd ??= new EventListener(this, "onTouchEnd");
        public EventListener onRollOver => _onRollOver ??= new EventListener(this, "onRollOver");
        public EventListener onRollOut => _onRollOut ??= new EventListener(this, "onRollOut");
        public EventListener onMouseWheel => _onMouseWheel ??= new EventListener(this, "onMouseWheel");
        public EventListener onAddedToStage => _onAddedToStage ??= new EventListener(this, "onAddedToStage");
        public EventListener onRemovedFromStage => _onRemovedFromStage ??= new EventListener(this, "onRemovedFromStage");
        public EventListener onKeyDown => _onKeyDown ??= new EventListener(this, "onKeyDown");
        public EventListener onClickLink => _onClickLink ??= new EventListener(this, "onClickLink");
        public EventListener onFocusIn => _onFocusIn ??= new EventListener(this, "onFocusIn");
        public EventListener onFocusOut => _onFocusOut ??= new EventListener(this, "onFocusOut");

        protected void CreateGameObject(string gameObjectName)
        {
            gameObject = new GameObject(gameObjectName);
            cachedTransform = gameObject.Transform;
            if (Application.IsPlaying)
            {
                DisplayObjectInfo info = gameObject.AddComponent<DisplayObjectInfo>();
                info.displayObject = this;
            }
            gameObject.HideFlags = hideFlags;
            gameObject.Enabled = false;
        }

        protected void SetGameObject(GameObject gameObject)
        {
            this.gameObject = gameObject;
            cachedTransform = gameObject.Transform;
            Float3 euler = cachedTransform.LocalEulerAngles;
            _rotation = new Vector3(euler.X, euler.Y, euler.Z);
            _flags |= Flags.UserGameObject;
        }

        protected void DestroyGameObject()
        {
            if ((_flags & Flags.UserGameObject) == 0 && gameObject != null)
            {
                if (!gameObject.IsDisposed)
                    gameObject.Dispose();
                gameObject = null!;
                cachedTransform = null!;
            }
        }

        public float alpha
        {
            get => _alpha;
            set => _alpha = value;
        }

        public bool grayed
        {
            get => _grayed;
            set => _grayed = value;
        }

        public bool visible
        {
            get => _visible;
            set
            {
                if (_visible != value)
                {
                    _visible = value;
                    _flags |= Flags.OutlineChanged;
                    if (parent != null && _visible)
                    {
                        gameObject.Enabled = true;
                        InvalidateBatchingState();
                        if (this is Container container)
                            container.InvalidateBatchingState(true);
                    }
                    else
                    {
                        gameObject.Enabled = false;
                    }
                }
            }
        }

        public float x
        {
            get => cachedTransform.LocalPosition.X;
            set => SetPosition(value, -cachedTransform.LocalPosition.Y, cachedTransform.LocalPosition.Z);
        }

        public float y
        {
            get => -cachedTransform.LocalPosition.Y;
            set => SetPosition(cachedTransform.LocalPosition.X, value, cachedTransform.LocalPosition.Z);
        }

        public float z
        {
            get => cachedTransform.LocalPosition.Z;
            set => SetPosition(cachedTransform.LocalPosition.X, -cachedTransform.LocalPosition.Y, value);
        }

        public Vector2 xy
        {
            get => new(x, y);
            set => SetPosition(value.x, value.y, cachedTransform.LocalPosition.Z);
        }

        public Vector3 position
        {
            get => new(x, y, z);
            set => SetPosition(value.x, value.y, value.z);
        }

        public void SetXY(float xv, float yv)
        {
            SetPosition(xv, yv, cachedTransform.LocalPosition.Z);
        }

        public void SetPosition(float xv, float yv, float zv)
        {
            Vector3 v = new(xv, -yv, zv);
            Vector3 cur = cachedTransform.LocalPosition;
            if (v != cur)
            {
                cachedTransform.LocalPosition = v;
                _flags |= Flags.OutlineChanged;
                if ((_flags & Flags.PixelPerfect) != 0)
                {
                    _checkPixelPerfect = FairyTime.frameCount;
                    _pixelPerfectAdjustment = Vector3.zero;
                }
            }
        }

        public bool pixelPerfect
        {
            get => (_flags & Flags.PixelPerfect) != 0;
            set
            {
                if (value)
                    _flags |= Flags.PixelPerfect;
                else
                    _flags &= ~Flags.PixelPerfect;
            }
        }

        public float width
        {
            get
            {
                EnsureSizeCorrect();
                return _contentRect.width;
            }
            set
            {
                if (!Mathf.Approximately(value, _contentRect.width))
                {
                    _contentRect.width = value;
                    _flags |= Flags.WidthChanged;
                    _flags &= ~Flags.HeightChanged;
                    OnSizeChanged();
                }
            }
        }

        public float height
        {
            get
            {
                EnsureSizeCorrect();
                return _contentRect.height;
            }
            set
            {
                if (!Mathf.Approximately(value, _contentRect.height))
                {
                    _contentRect.height = value;
                    _flags &= ~Flags.WidthChanged;
                    _flags |= Flags.HeightChanged;
                    OnSizeChanged();
                }
            }
        }

        public Vector2 size
        {
            get
            {
                EnsureSizeCorrect();
                return _contentRect.size;
            }
            set => SetSize(value.x, value.y);
        }

        public void SetSize(float wv, float hv)
        {
            if (!Mathf.Approximately(wv, _contentRect.width))
                _flags |= Flags.WidthChanged;
            else
                _flags &= ~Flags.WidthChanged;

            if (!Mathf.Approximately(hv, _contentRect.height))
                _flags |= Flags.HeightChanged;
            else
                _flags &= ~Flags.HeightChanged;

            if ((_flags & Flags.WidthChanged) != 0 || (_flags & Flags.HeightChanged) != 0)
            {
                _contentRect.width = wv;
                _contentRect.height = hv;
                OnSizeChanged();
            }
        }

        public virtual void EnsureSizeCorrect()
        {
        }

        protected virtual void OnSizeChanged()
        {
            ApplyPivot();

            if (_paintingInfo != null)
                _paintingInfo.flag = 1;
            if (graphics != null)
                graphics.contentRect = _contentRect;
            _flags |= Flags.OutlineChanged;
        }

        public float scaleX
        {
            get => cachedTransform.LocalScale.X;
            set
            {
                Vector3 v = cachedTransform.LocalScale;
                v.x = v.z = ValidateScale(value);
                cachedTransform.LocalScale = v;
                _flags |= Flags.OutlineChanged;
                ApplyPivot();
            }
        }

        public float scaleY
        {
            get => cachedTransform.LocalScale.Y;
            set
            {
                Vector3 v = cachedTransform.LocalScale;
                v.y = ValidateScale(value);
                cachedTransform.LocalScale = v;
                _flags |= Flags.OutlineChanged;
                ApplyPivot();
            }
        }

        public void SetScale(float xv, float yv)
        {
            Vector3 v = new(ValidateScale(xv), ValidateScale(yv), ValidateScale(xv));
            cachedTransform.LocalScale = v;
            _flags |= Flags.OutlineChanged;
            ApplyPivot();
        }

        private static float ValidateScale(float value)
        {
            if (value >= 0f && value < 0.001f)
                return 0.001f;
            if (value < 0f && value > -0.001f)
                return -0.001f;
            return value;
        }

        public Vector2 scale
        {
            get
            {
                Float3 s = cachedTransform.LocalScale;
                return new Vector2(s.X, s.Y);
            }
            set => SetScale(value.x, value.y);
        }

        public float rotation
        {
            get => -_rotation.z;
            set
            {
                _rotation.z = -value;
                _flags |= Flags.OutlineChanged;
                if (_perspective)
                    UpdateTransformMatrix();
                else
                {
                    cachedTransform.LocalEulerAngles = _rotation;
                    ApplyPivot();
                }
            }
        }

        public float rotationX
        {
            get => _rotation.x;
            set
            {
                _rotation.x = value;
                _flags |= Flags.OutlineChanged;
                if (_perspective)
                    UpdateTransformMatrix();
                else
                {
                    cachedTransform.LocalEulerAngles = _rotation;
                    ApplyPivot();
                }
            }
        }

        public float rotationY
        {
            get => _rotation.y;
            set
            {
                _rotation.y = value;
                _flags |= Flags.OutlineChanged;
                if (_perspective)
                    UpdateTransformMatrix();
                else
                {
                    cachedTransform.LocalEulerAngles = _rotation;
                    ApplyPivot();
                }
            }
        }

        public Vector2 skew
        {
            get => _skew;
            set
            {
                _skew = value;
                _flags |= Flags.OutlineChanged;
                UpdateTransformMatrix();
            }
        }

        public bool perspective
        {
            get => _perspective;
            set
            {
                if (_perspective != value)
                {
                    _perspective = value;
                    cachedTransform.LocalEulerAngles = _perspective ? (Float3)Vector3.zero : (Float3)_rotation;
                    ApplyPivot();
                    UpdateTransformMatrix();
                }
            }
        }

        public int focalLength
        {
            get => _focalLength;
            set
            {
                if (value <= 0)
                    value = 1;
                _focalLength = value;
                if (_vertexMatrix != null)
                    UpdateTransformMatrix();
            }
        }

        private void UpdateTransformMatrix()
        {
            Matrix4x4 matrix = Matrix4x4.identity;
            if (_skew.x != 0f || _skew.y != 0f)
                ToolSet.SkewMatrix(ref matrix, _skew.x, _skew.y);
            if (_perspective)
                matrix *= Matrix4x4.TRS(Vector3.zero, FairyTransformHelpers.QuaternionFromEulerDegrees(_rotation), Vector3.one);

            if (matrix.isIdentity)
                _vertexMatrix = null;
            else
                _vertexMatrix ??= new NGraphics.VertexMatrix();

            if (_vertexMatrix != null)
            {
                _vertexMatrix.matrix = matrix;
                _vertexMatrix.cameraPos = new Vector3(_pivot.x * _contentRect.width, -_pivot.y * _contentRect.height, _focalLength);
                if (graphics == null)
                    EnterPaintingMode(4, null);
            }
            else if (graphics == null)
            {
                LeavePaintingMode(4);
            }

            if (_paintingMode > 0 && paintingGraphics != null)
            {
                paintingGraphics.vertexMatrix = _vertexMatrix;
                if (_paintingInfo != null)
                    _paintingInfo.flag = 1;
            }
            else if (graphics != null)
            {
                graphics.vertexMatrix = _vertexMatrix;
            }

            _flags |= Flags.OutlineChanged;
        }

        public Vector2 pivot
        {
            get => _pivot;
            set
            {
                Vector3 deltaPivot = new((value.x - _pivot.x) * _contentRect.width, (_pivot.y - value.y) * _contentRect.height, 0f);
                Vector3 oldOffset = _pivotOffset;

                _pivot = value;
                UpdatePivotOffset();
                Vector3 v = cachedTransform.LocalPosition;
                v += oldOffset - _pivotOffset + deltaPivot;
                cachedTransform.LocalPosition = v;
                _flags |= Flags.OutlineChanged;
            }
        }

        private void UpdatePivotOffset()
        {
            float px = _pivot.x * _contentRect.width;
            float py = _pivot.y * _contentRect.height;

            Matrix4x4 matrix = Matrix4x4.TRS(Vector3.zero, cachedTransform.LocalRotation, cachedTransform.LocalScale);
            _pivotOffset = matrix.MultiplyPoint(new Vector3(px, -py, 0f));

            if (_vertexMatrix != null)
                _vertexMatrix.cameraPos = new Vector3(_pivot.x * _contentRect.width, -_pivot.y * _contentRect.height, _focalLength);
        }

        private void ApplyPivot()
        {
            if (_pivot.x != 0f || _pivot.y != 0f)
            {
                Vector3 oldOffset = _pivotOffset;

                UpdatePivotOffset();
                Vector3 v = cachedTransform.LocalPosition;

                if ((_flags & Flags.PixelPerfect) != 0)
                {
                    v -= _pixelPerfectAdjustment;
                    _checkPixelPerfect = FairyTime.frameCount;
                    _pixelPerfectAdjustment = Vector3.zero;
                }

                v += oldOffset - _pivotOffset;
                cachedTransform.LocalPosition = v;
                _flags |= Flags.OutlineChanged;
            }
        }

        public Vector3 location
        {
            get
            {
                Vector3 pos = position;
                pos.x += _pivotOffset.x;
                pos.y -= _pivotOffset.y;
                pos.z += _pivotOffset.z;
                return pos;
            }
            set => SetPosition(value.x - _pivotOffset.x, value.y + _pivotOffset.y, value.z - _pivotOffset.z);
        }

        public Material? material
        {
            get => graphics?.material;
            set
            {
                if (graphics != null)
                    graphics.material = value;
            }
        }

        public string? shader
        {
            get => graphics?.shader;
            set
            {
                if (graphics != null && value != null)
                    graphics.shader = value;
            }
        }

        public int renderingOrder => _renderingOrder;

        public virtual void SetRenderingOrder(UpdateContext context, bool inBatch)
        {
            if ((_flags & Flags.GameObjectDisposed) != 0)
            {
                DisplayDisposedWarning();
                return;
            }

            _renderingOrder = context.renderingOrder;
            if (graphics != null)
                graphics.SetRenderingOrder(context, inBatch);
            else
                context.renderingOrder++;

            if (_paintingMode > 0 && paintingGraphics != null)
                paintingGraphics.renderingOrder = _renderingOrder;
        }

        public int layer
        {
            get => _paintingMode > 0 && paintingGraphics != null ? paintingGraphics.gameObject.LayerIndex : gameObject.LayerIndex;
            set => SetLayer(value, false);
        }

        public bool focusable
        {
            get => (_flags & Flags.NotFocusable) == 0;
            set
            {
                if (value)
                    _flags &= ~Flags.NotFocusable;
                else
                    _flags |= Flags.NotFocusable;
            }
        }

        public bool tabStop
        {
            get => (_flags & Flags.TabStop) != 0;
            set
            {
                if (value)
                    _flags |= Flags.TabStop;
                else
                    _flags &= ~Flags.TabStop;
            }
        }

        public bool focused => Stage.inst.focus == this || (this is Container c && c.IsAncestorOf(Stage.inst.focus));

        internal bool _AcceptTab()
        {
            if (_touchable && _visible
                && ((_flags & Flags.TabStop) != 0 || (_flags & Flags.TabStopChildren) != 0)
                && (_flags & Flags.NotFocusable) == 0)
            {
                Stage.inst.SetFocus(this, true);
                return true;
            }
            return false;
        }

        public string? cursor
        {
            get => _cursor;
            set
            {
                _cursor = value;
                if (Application.IsPlaying
                    && (this == Stage.inst.touchTarget || (this is Container c && c.IsAncestorOf(Stage.inst.touchTarget))))
                {
                    Stage.inst._ChangeCursor(_cursor);
                }
            }
        }

        public bool isDisposed => (_flags & Flags.Disposed) != 0 || gameObject == null;

        internal void InternalSetParent(Container? value)
        {
            if (parent != value)
            {
                if (value == null && parent != null && (parent._flags & Flags.Disposed) != 0)
                {
                    parent = null;
                }
                else
                {
                    parent = value;
                    UpdateHierarchy();
                }
                _flags |= Flags.OutlineChanged;
            }
        }

        public Container? topmost
        {
            get
            {
                DisplayObject currentObject = this;
                while (currentObject.parent != null)
                    currentObject = currentObject.parent;
                return currentObject as Container;
            }
        }

        public Stage? stage => topmost as Stage;

        public Container? worldSpaceContainer
        {
            get
            {
                DisplayObject currentObject = this;
                while (currentObject.parent != null)
                {
                    if (currentObject is Container c && c.renderMode == RenderMode.WorldSpace)
                        return c;
                    currentObject = currentObject.parent;
                }
                return null;
            }
        }

        public bool touchable
        {
            get => _touchable;
            set => _touchable = value;
        }

        public bool touchDisabled => (_flags & Flags.TouchDisabled) != 0;

        public void EnterPaintingMode() => EnterPaintingMode(16384, null, 1f);
        public void EnterPaintingMode(int requestorId, Margin? extend) => EnterPaintingMode(requestorId, extend, 1f);

        public void EnterPaintingMode(int requestorId, Margin? extend, float scale)
        {
            bool first = _paintingMode == 0;
            _paintingMode |= requestorId;
            if (first)
            {
                _paintingInfo ??= new PaintingInfo
                {
                    captureDelegate = Capture,
                    scale = 1f
                };

                if (paintingGraphics == null)
                {
                    if (graphics == null)
                    {
                        paintingGraphics = new NGraphics(gameObject);
                    }
                    else
                    {
                        GameObject go = new GameObject(gameObject.Name + " (Painter)")
                        {
                            LayerIndex = gameObject.LayerIndex,
                            HideFlags = hideFlags
                        };
                        go.SetParent(gameObject, worldPositionStays: false);
                        paintingGraphics = new NGraphics(go);
                    }
                }
                else
                {
                    paintingGraphics.enabled = true;
                }
                paintingGraphics.vertexMatrix = null;

                if (this is Container container)
                    container.UpdateBatchingFlags();
                else
                    InvalidateBatchingState();
            }
            if (extend != null)
                _paintingInfo!.extend = extend.Value;
            _paintingInfo!.scale = scale;
            _paintingInfo.flag = 1;
        }

        public void LeavePaintingMode(int requestorId)
        {
            if (_paintingMode == 0 || (_flags & Flags.Disposed) != 0)
                return;

            _paintingMode &= ~requestorId;
            if (_paintingMode == 0)
            {
                if (paintingGraphics != null)
                    paintingGraphics.enabled = false;

                if (this is Container container)
                    container.UpdateBatchingFlags();
                else
                    InvalidateBatchingState();
            }
        }

        public bool paintingMode => _paintingMode > 0;

        public bool cacheAsBitmap
        {
            get => (_flags & Flags.CacheAsBitmap) != 0;
            set
            {
                if (value)
                {
                    _flags |= Flags.CacheAsBitmap;
                    EnterPaintingMode(8, null, Stage.inst.contentScaleFactor);
                }
                else
                {
                    _flags &= ~Flags.CacheAsBitmap;
                    LeavePaintingMode(8);
                }
            }
        }

        public IFilter? filter
        {
            get => _filter;
            set
            {
                if (value == _filter)
                    return;

                _filter?.Dispose();

                if (value != null && value.target != null)
                    value.target.filter = null;

                _filter = value;
                if (_filter != null)
                    _filter.target = this;
            }
        }

        public BlendMode blendMode
        {
            get => _blendMode;
            set
            {
                _blendMode = value;
                InvalidateBatchingState();

                if (graphics == null)
                {
                    if (_blendMode != BlendMode.Normal)
                    {
                        EnterPaintingMode(2, null);
                        if (paintingGraphics != null)
                            paintingGraphics.blendMode = _blendMode;
                    }
                    else
                    {
                        LeavePaintingMode(2);
                    }
                }
                else
                {
                    graphics.blendMode = _blendMode;
                }
            }
        }

        public virtual Rect GetBounds(DisplayObject? targetSpace)
        {
            EnsureSizeCorrect();

            if (targetSpace == this)
                return _contentRect;

            if (targetSpace == parent && _rotation.z == 0f)
            {
                Float3 pos = cachedTransform.LocalPosition;
                Float3 scl = cachedTransform.LocalScale;
                return new Rect(pos.X, -pos.Y, _contentRect.width * scl.X, _contentRect.height * scl.Y);
            }

            return TransformRect(_contentRect, targetSpace);
        }

        internal DisplayObject? InternalHitTest()
        {
            if (_visible && (!HitTestContext.forTouch || _touchable))
                return HitTest();
            return null;
        }

        internal DisplayObject? InternalHitTestMask()
        {
            if (_visible)
                return HitTest();
            return null;
        }

        protected virtual DisplayObject? HitTest()
        {
            Rect rect = GetBounds(this);
            if (rect.width == 0f || rect.height == 0f)
                return null;

            Vector2 localPoint = WorldToLocal(HitTestContext.worldPoint, HitTestContext.direction);
            return rect.Contains(localPoint) ? this : null;
        }

        public Vector2 GlobalToLocal(Vector2 point)
        {
            Vector3 worldPoint = FairyTransformHelpers.TransformPoint(Stage.inst.cachedTransform, point.x, -point.y, 0f);
            return WorldToLocal(worldPoint, Vector3.back);
        }

        public Vector2 LocalToGlobal(Vector2 point)
        {
            Vector3 worldPoint = FairyTransformHelpers.TransformPoint(cachedTransform, point.x, -point.y, 0f);
            Vector3 stageLocal = FairyTransformHelpers.InverseTransformPoint(Stage.inst.cachedTransform, worldPoint);
            return new Vector2(stageLocal.x, -stageLocal.y);
        }

        public Vector3 WorldToLocal(Vector3 worldPoint, Vector3 direction)
        {
            Vector3 localPoint = FairyTransformHelpers.InverseTransformPoint(cachedTransform, worldPoint);
            if (localPoint.z != 0f)
            {
                direction = FairyTransformHelpers.InverseTransformDirection(cachedTransform, direction);
                float denom = Vector3.Dot(direction, Vector3.forward);
                if (denom == 0f)
                    return Vector3.zero;
                float distOnLine = Vector3.Dot(Vector3.zero - localPoint, Vector3.forward) / denom;
                if (float.IsInfinity(distOnLine) || float.IsNaN(distOnLine))
                    return Vector3.zero;

                localPoint += direction * distOnLine;
            }
            else if (_vertexMatrix != null)
            {
                Vector3 center = _vertexMatrix.cameraPos;
                center.z = 0f;
                center -= _vertexMatrix.matrix.MultiplyPoint(center);

                Matrix4x4 mm = _vertexMatrix.matrix.inverse;

                localPoint -= center;
                localPoint = mm.MultiplyPoint(localPoint);

                Vector3 camPos = mm.MultiplyPoint(_vertexMatrix.cameraPos);
                Vector3 vec = localPoint - camPos;
                float lambda = vec.z != 0f ? -camPos.z / vec.z : 1f;
                localPoint = camPos + lambda * vec;
                localPoint.z = 0f;
            }
            localPoint.y = -localPoint.y;
            return localPoint;
        }

        public Vector3 LocalToWorld(Vector3 localPoint)
        {
            localPoint.y = -localPoint.y;
            if (_vertexMatrix != null)
            {
                Vector3 center = _vertexMatrix.cameraPos;
                center.z = 0f;
                center -= _vertexMatrix.matrix.MultiplyPoint(center);

                localPoint = _vertexMatrix.matrix.MultiplyPoint(localPoint);
                localPoint += center;

                Vector3 camPos = _vertexMatrix.cameraPos;
                Vector3 vec = localPoint - camPos;
                float lambda = vec.z != 0f ? -camPos.z / vec.z : 1f;
                localPoint = camPos + lambda * vec;
                localPoint.z = 0f;
            }

            return FairyTransformHelpers.TransformPoint(cachedTransform, localPoint);
        }

        public Vector2 TransformPoint(Vector2 point, DisplayObject? targetSpace)
        {
            if (targetSpace == this)
                return point;

            Vector3 world = LocalToWorld(new Vector3(point.x, point.y, 0f));
            if (targetSpace != null)
                return targetSpace.WorldToLocal(world, Vector3.back);

            return new Vector2(world.x, world.y);
        }

        public Rect TransformRect(Rect rect, DisplayObject? targetSpace)
        {
            if (targetSpace == this)
                return rect;

            if (targetSpace == parent && _rotation.z == 0f)
            {
                Float3 vec = cachedTransform.LocalScale;
                return new Rect((x + rect.x) * vec.X, (y + rect.y) * vec.Y,
                    rect.width * vec.X, rect.height * vec.Y);
            }

            Vector4 vec4 = new(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
            TransformRectPoint(rect.xMin, rect.yMin, targetSpace, ref vec4);
            TransformRectPoint(rect.xMax, rect.yMin, targetSpace, ref vec4);
            TransformRectPoint(rect.xMin, rect.yMax, targetSpace, ref vec4);
            TransformRectPoint(rect.xMax, rect.yMax, targetSpace, ref vec4);
            return Rect.MinMaxRect(vec4.x, vec4.y, vec4.z, vec4.w);
        }

        protected void TransformRectPoint(float px, float py, DisplayObject? targetSpace, ref Vector4 vec4)
        {
            Vector2 v = TransformPoint(new Vector2(px, py), targetSpace);
            if (vec4.x > v.x) vec4.x = v.x;
            if (vec4.z < v.x) vec4.z = v.x;
            if (vec4.y > v.y) vec4.y = v.y;
            if (vec4.w < v.y) vec4.w = v.y;
        }

        public void RemoveFromParent()
        {
            parent?.RemoveChild(this);
        }

        public void InvalidateBatchingState()
        {
            parent?.InvalidateBatchingState(true);
        }

        public virtual void Update(UpdateContext context)
        {
            if (_checkPixelPerfect != 0)
            {
                if (_rotation == Vector3.zero)
                {
                    Vector3 cur = cachedTransform.LocalPosition;
                    Vector3 snapped = new(Mathf.Round(cur.x), Mathf.Round(cur.y), cur.z);
                    _pixelPerfectAdjustment = snapped - cur;
                    if (_pixelPerfectAdjustment != Vector3.zero)
                        cachedTransform.LocalPosition = snapped;
                }
                _checkPixelPerfect = 0;
            }

            if (graphics != null)
                graphics.Update(context, context.alpha * _alpha, context.grayed | _grayed);

            if (_paintingMode != 0 && paintingGraphics != null)
            {
                UpdatePainting();

                if (this is not Container)
                {
                    if ((_flags & Flags.CacheAsBitmap) == 0 || _paintingInfo!.flag != 2)
                        UpdateContext.OnEnd += _paintingInfo!.captureDelegate;
                }

                paintingGraphics.Update(context, 1f, false);
            }

            _filter?.Update();
            Stats.ObjectCount++;
        }

        protected void UpdatePainting()
        {
            if (paintingGraphics == null || _paintingInfo == null)
                return;

            NTexture? paintingTexture = paintingGraphics.texture;
            if (paintingTexture != null && paintingTexture.disposed)
            {
                paintingTexture = null;
                _paintingInfo.flag = 1;
            }

            if (_paintingInfo.flag == 1)
            {
                _paintingInfo.flag = 0;

                Margin extend = _paintingInfo.extend;
                paintingGraphics.contentRect = new Rect(
                    -extend.left,
                    -extend.top,
                    _contentRect.width + extend.left + extend.right,
                    _contentRect.height + extend.top + extend.bottom);

                int textureWidth = Mathf.RoundToInt(paintingGraphics.contentRect.width * _paintingInfo.scale);
                int textureHeight = Mathf.RoundToInt(paintingGraphics.contentRect.height * _paintingInfo.scale);
                if (paintingTexture == null || paintingTexture.width != textureWidth || paintingTexture.height != textureHeight)
                {
                    paintingTexture?.Dispose();
                    if (textureWidth > 0 && textureHeight > 0 && Graphics.Device != null)
                    {
                        RenderTexture rt = RenderTexture.GetTemporaryRT(
                            textureWidth, textureHeight, true, [TextureImageFormat.Color4b]);
                        paintingTexture = new NTexture(rt) { destroyMethod = DestroyMethod.ReleaseTemp };
                        Stage.inst.MonitorTexture(paintingTexture);
                    }
                    else
                    {
                        paintingTexture = null;
                    }
                    paintingGraphics.texture = paintingTexture;
                }
            }

            if (paintingTexture != null)
                paintingTexture.lastActive = FairyTime.time;
        }

        private void Capture()
        {
            if (paintingGraphics?.texture == null || _paintingInfo == null)
                return;

            _paintingInfo.flag = 2;
            if (paintingGraphics.texture.renderTexture != null)
            {
                Vector2 offset = new(_paintingInfo.extend.left, _paintingInfo.extend.top);
                CaptureCamera.Capture(this, paintingGraphics.texture.renderTexture, paintingGraphics.contentRect.height, offset);
            }
            onPaint?.Invoke();
        }

        public Transform? home
        {
            get => _home;
            set
            {
                _home = value;
                if (value != null && cachedTransform.Parent == null)
                    gameObject.SetParent(value.GameObject, worldPositionStays: false);
            }
        }

        private static void AttachSubtreeToScene(GameObject go, Scene scene)
        {
            if (go.Scene == null)
                scene.Add(go);
            for (int i = 0; i < go.Children.Count; i++)
                AttachSubtreeToScene(go.Children[i], scene);
        }

        private void UpdateHierarchy()
        {
            if ((_flags & Flags.GameObjectDisposed) != 0)
                return;

            if ((_flags & Flags.UserGameObject) != 0)
            {
                if (gameObject != null)
                    gameObject.Enabled = parent != null && _visible;
            }
            else if (parent != null)
            {
                gameObject.SetParent(parent.gameObject, worldPositionStays: false);
                if (parent.gameObject.Scene != null && gameObject.Scene == null)
                    AttachSubtreeToScene(gameObject, parent.gameObject.Scene);
                if (_visible)
                    gameObject.Enabled = true;

                int layerValue = parent.gameObject.LayerIndex;
                SetLayer(layerValue, true);
            }
            else if ((_flags & Flags.Disposed) == 0 && gameObject != null)
            {
                gameObject.SetParent(_home?.GameObject, worldPositionStays: false);
                gameObject.Enabled = false;
            }
        }

        protected virtual bool SetLayer(int value, bool fromParent)
        {
            if ((_flags & Flags.LayerSet) != 0)
            {
                if (fromParent)
                    return false;
            }
            else if ((_flags & Flags.LayerFromParent) != 0)
            {
                if (!fromParent)
                    _flags |= Flags.LayerSet;
            }
            else
            {
                _flags |= fromParent ? Flags.LayerFromParent : Flags.LayerSet;
            }

            if (_paintingMode > 0 && paintingGraphics != null)
            {
                paintingGraphics.gameObject.LayerIndex = value;
            }
            else if (gameObject.LayerIndex != value)
            {
                _SetLayerDirect(value);

                if (this is Container container)
                {
                    int cnt = container.numChildren;
                    for (int i = 0; i < cnt; i++)
                        container.GetChildAt(i).SetLayer(value, true);
                }
            }

            return true;
        }

        internal virtual void _SetLayerDirect(int value)
        {
            gameObject.LayerIndex = value;

            if (graphics?.subInstances != null)
            {
                for (int i = 0; i < graphics.subInstances.Count; i++)
                    graphics.subInstances[i].gameObject.LayerIndex = value;
            }
        }

        public virtual void Dispose()
        {
            if ((_flags & Flags.Disposed) != 0)
                return;

            _flags |= Flags.Disposed;
            RemoveFromParent();
            RemoveEventListeners();
            graphics?.Dispose();
            _filter?.Dispose();
            if (paintingGraphics != null)
            {
                paintingGraphics.texture?.Dispose();
                paintingGraphics.Dispose();
                if (paintingGraphics.gameObject != gameObject && !paintingGraphics.gameObject.IsDisposed)
                    paintingGraphics.gameObject.Dispose();
            }
            DestroyGameObject();
        }

        internal void DisplayDisposedWarning()
        {
            if ((_flags & Flags.DisposedWarning) == 0)
            {
                _flags |= Flags.DisposedWarning;
                StringBuilder sb = new();
                sb.Append("DisplayObject is still in use but GameObject was disposed. (id=")
                  .Append(id).Append(", type=").Append(GetType().Name)
                  .Append(", name=").Append(name).Append(')');
                Debug.LogError(sb.ToString());
            }
        }

        private BatchElement? _batchElement;

        public virtual BatchElement? AddToBatch(List<BatchElement> batchElements, bool force)
        {
            if (graphics != null || force)
            {
                _batchElement ??= new BatchElement(this, null);
                _batchElement.material = material;
                _batchElement.breakBatch = (_flags & Flags.SkipBatching) != 0;
                batchElements.Add(_batchElement);

                if (graphics?.subInstances != null)
                {
                    for (int i = 0; i < graphics.subInstances.Count; i++)
                    {
                        NGraphics g = graphics.subInstances[i];
                        Material? m = g.material;
                        if (m != null)
                        {
                            BatchElement subBatchElement = g._batchElement ??= new BatchElement(g, _batchElement.bounds);
                            subBatchElement.material = m;
                            batchElements.Add(subBatchElement);
                        }
                    }
                }

                return _batchElement;
            }
            return null;
        }

        protected internal class PaintingInfo
        {
            public Action captureDelegate = null!;
            public Margin extend;
            public float scale;
            public int flag;
        }

        [Flags]
        public enum Flags
        {
            Disposed = 1,
            UserGameObject = 2,
            TouchDisabled = 4,
            OutlineChanged = 8,
            UpdatingSize = 0x10,
            WidthChanged = 0x20,
            HeightChanged = 0x40,
            PixelPerfect = 0x80,
            LayerSet = 0x100,
            LayerFromParent = 0x200,
            NotFocusable = 0x400,
            TabStop = 0x800,
            TabStopChildren = 0x1000,
            FairyBatching = 0x2000,
            BatchingRequested = 0x4000,
            BatchingRoot = 0x8000,
            SkipBatching = 0x10000,
            CacheAsBitmap = 0x20000,
            GameObjectDisposed = 0x40000,
            DisposedWarning = 0x80000
        }
    }

    public class DisplayObjectInfo : MonoBehaviour
    {
        [System.NonSerialized]
        public DisplayObject? displayObject;

        public override void OnDispose()
        {
            if (displayObject != null)
                displayObject._flags |= DisplayObject.Flags.GameObjectDisposed;
        }
    }
}
