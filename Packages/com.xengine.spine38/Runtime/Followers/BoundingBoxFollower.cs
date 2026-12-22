using System;
using System.Collections.Generic;

using Spine;

using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Spine38;

/// <summary>
/// Tracks Spine 3.8 <see cref="BoundingBoxAttachment"/>s on a named <see cref="SlotName"/> and
/// drives matching <see cref="PolygonCollider2D"/>s (spine-unity 3.8 <c>BoundingBoxFollower</c> parity).
/// </summary>
[AddComponentMenu("Spine 3.8/Bounding Box Follower")]
public sealed class BoundingBoxFollower : MonoBehaviour
{
    public SkeletonRenderer? SkeletonRenderer;
    public string SlotName = "";
    public bool IsTrigger;
    public bool ClearStateOnDisable = true;

    [NonSerialized] private Slot? _slot;
    [NonSerialized] private BoundingBoxAttachment? _currentAttachment;
    [NonSerialized] private PolygonCollider2D? _currentCollider;
    [NonSerialized] private readonly Dictionary<BoundingBoxAttachment, PolygonCollider2D> _colliderTable = [];
    [NonSerialized] private float[] _vertexBuffer = new float[16];
    [NonSerialized] private SkeletonAnimation? _subscribedAnim;

    public Slot? Slot => _slot;
    public BoundingBoxAttachment? CurrentAttachment => _currentAttachment;
    public PolygonCollider2D? CurrentCollider => _currentCollider;
    public IReadOnlyDictionary<BoundingBoxAttachment, PolygonCollider2D> ColliderTable => _colliderTable;

    public override void OnEnable()
    {
        Initialize();
    }

    public override void OnDisable()
    {
        if (_subscribedAnim != null)
        {
            _subscribedAnim.UpdateWorld -= OnSkeletonUpdateWorld;
            _subscribedAnim = null;
        }

        if (ClearStateOnDisable)
        {
            _currentAttachment = null;
            if (_currentCollider != null)
            {
                _currentCollider.Enabled = false;
                _currentCollider = null;
            }
        }
    }

    public void Initialize(bool overwrite = false)
    {
        if (SkeletonRenderer == null)
            SkeletonRenderer = GetComponentInParent<SkeletonRenderer>();
        if (SkeletonRenderer == null)
            return;

        Skeleton? skeleton = SkeletonRenderer.Skeleton;
        if (skeleton == null || string.IsNullOrEmpty(SlotName))
            return;

        if (_subscribedAnim != null)
        {
            _subscribedAnim.UpdateWorld -= OnSkeletonUpdateWorld;
            _subscribedAnim = null;
        }
        if (SkeletonRenderer is SkeletonAnimation anim)
        {
            _subscribedAnim = anim;
            _subscribedAnim.UpdateWorld += OnSkeletonUpdateWorld;
        }

        if (overwrite)
            ClearColliders();

        _slot = skeleton.FindSlot(SlotName);
        if (_slot == null)
            return;

        int slotIndex = _slot.Data.Index;
        ExposedList<Skin> skins = skeleton.Data.Skins;
        var entries = new List<Skin.SkinEntry>();
        for (int s = 0; s < skins.Count; s++)
        {
            entries.Clear();
            skins.Items[s].GetAttachments(slotIndex, entries);
            for (int e = 0; e < entries.Count; e++)
            {
                if (entries[e].Attachment is BoundingBoxAttachment bb && !_colliderTable.ContainsKey(bb))
                {
                    PolygonCollider2D col = CreateColliderForAttachment(bb);
                    _colliderTable[bb] = col;
                }
            }
        }

        MatchAttachment(_slot.Attachment);
    }

    public override void LateUpdate()
    {
        if (_slot == null)
            Initialize();
        if (_slot != null)
            MatchAttachment(_slot.Attachment);
    }

    private void OnSkeletonUpdateWorld(SkeletonAnimation anim)
    {
        if (_slot != null)
            MatchAttachment(_slot.Attachment);
    }

    private void MatchAttachment(Attachment? attachment)
    {
        BoundingBoxAttachment? bb = attachment as BoundingBoxAttachment;
        if (!ReferenceEquals(bb, _currentAttachment))
        {
            if (_currentCollider != null)
                _currentCollider.Enabled = false;

            _currentAttachment = bb;
            if (bb != null)
            {
                if (!_colliderTable.TryGetValue(bb, out _currentCollider))
                {
                    _currentCollider = CreateColliderForAttachment(bb);
                    _colliderTable[bb] = _currentCollider;
                }
                _currentCollider.Enabled = true;
            }
            else
            {
                _currentCollider = null;
            }
        }

        if (_currentAttachment != null && _currentCollider != null && _slot != null)
            UpdateColliderPoints(_currentCollider, _currentAttachment, _slot);
    }

    private PolygonCollider2D CreateColliderForAttachment(BoundingBoxAttachment bb)
    {
        PolygonCollider2D col = GameObject.AddComponent<PolygonCollider2D>();
        col.IsTrigger = IsTrigger;
        col.Enabled = false;
        if (_slot != null)
            UpdateColliderPoints(col, bb, _slot);
        return col;
    }

    private void UpdateColliderPoints(PolygonCollider2D collider, BoundingBoxAttachment bb, Slot slot)
    {
        int floatCount = bb.WorldVerticesLength;
        if (floatCount < 6)
            return;

        if (_vertexBuffer.Length < floatCount)
            _vertexBuffer = new float[floatCount];

        bb.ComputeWorldVertices(slot, 0, floatCount, _vertexBuffer, 0);

        int pointCount = floatCount >> 1;
        Float2[] pts = collider.Points;
        bool resized = pts == null || pts.Length != pointCount;
        if (resized)
            pts = new Float2[pointCount];

        // Spine ComputeWorldVertices writes skeleton-local coordinates. Convert into this GO's local
        // space if BoundingBoxFollower sits on a child object with a different transform than SkeletonRenderer.
        Transform? skelTf = SkeletonRenderer?.Transform;
        Transform? selfTf = Transform;
        bool convertSpace = skelTf != null && selfTf != null && !ReferenceEquals(skelTf, selfTf);

        bool changed = resized;
        for (int i = 0; i < pointCount; i++)
        {
            float vx = _vertexBuffer[i << 1];
            float vy = _vertexBuffer[(i << 1) + 1];
            Float2 next;
            if (convertSpace)
            {
                Float3 world = skelTf!.TransformPoint(new Float3(vx, vy, 0f));
                Float3 local = selfTf!.InverseTransformPoint(world);
                next = new Float2(local.X, local.Y);
            }
            else
            {
                next = new Float2(vx, vy);
            }

            if (!changed && (MathF.Abs(pts[i].X - next.X) > 1e-4f || MathF.Abs(pts[i].Y - next.Y) > 1e-4f))
                changed = true;
            pts[i] = next;
        }

        if (changed)
            collider.Points = pts;
    }

    private void ClearColliders()
    {
        foreach (PolygonCollider2D col in _colliderTable.Values)
            col.Enabled = false;
        _colliderTable.Clear();
        _currentAttachment = null;
        _currentCollider = null;
    }
}
