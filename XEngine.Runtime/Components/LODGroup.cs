// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// One level of a <see cref="LODGroup"/>: what stands in for the group while it covers at least
/// <see cref="ScreenRelativeTransitionHeight"/> of the view height.
/// </summary>
public sealed class LODLevel
{
    /// <summary>
    /// The share of the camera's view height (0..1) at which this level takes over. The list is
    /// ordered from the largest share (the most detailed level) to the smallest.
    /// </summary>
    public float ScreenRelativeTransitionHeight = 0.5f;

    /// <summary>
    /// The fraction (0..1) of this level's screen-height range, at its small end, over which the
    /// group dither cross-fades into the next level when <see cref="LODGroup.FadeMode"/> is
    /// <see cref="LODFadeMode.CrossFade"/>. 0 switches instantly.
    /// </summary>
    public float FadeTransitionWidth;

    /// <summary>
    /// What this level draws: components that collect renderables, such as <see cref="MeshRenderer"/>,
    /// <see cref="SkinnedMeshRenderer"/> or particle systems. A level with no renderers shows
    /// nothing. Other kinds of components are ignored.
    /// </summary>
    public List<MonoBehaviour> Renderers = new();
}

/// <summary>
/// Shows one of several versions of an object depending on how large it appears to the camera
/// that is rendering.
/// </summary>
/// <remarks>
/// <para>
/// Every camera picks its own levels. Right before a camera collects what to draw, each group of
/// its scene measures its height (<see cref="LODGroup.Size"/> scaled by the object's scale) as a share of
/// the view height, from the camera to <see cref="LODGroup.LocalReferencePoint"/>. It then leaves only the
/// renderers of the matching level visible: the first level whose
/// <see cref="LODLevel.ScreenRelativeTransitionHeight"/> does not exceed that share. Below the last
/// level's threshold (when that threshold is greater than 0), the group enters the culled state
/// and hides every level. <see cref="QualitySettings.LodBias"/> scales the share for the whole
/// project: a bias below 1 brings the lower levels closer, one above 1 keeps detail further away.
/// </para>
/// <para>
/// A last level without renderers therefore hides the whole group once it is small enough.
/// </para>
/// <para>
/// Hidden renderers keep their <c>Enabled</c> state, and a renderer switched off by the game stays
/// off whatever its group decides. Switching the group off shows every level again.
/// </para>
/// <para>
/// The share is the conventional one, validated against reference level selection on 268 camera
/// positions of a commercial scene (docs/superpowers/evidence/rendering/2026-11-26-lod-group.md):
/// for a perspective camera it is half the group's world height over the distance times the
/// tangent of half the vertical field of view; for an orthographic camera it is the group's world
/// height over the view height (<see cref="Camera.OrthographicSize"/>).
/// </para>
/// </remarks>
/// <summary>How a <see cref="LODGroup"/> transitions between levels.</summary>
public enum LODFadeMode
{
    /// <summary>Levels switch instantly.</summary>
    None = 0,
    /// <summary>Screen-door dither cross-fade over <see cref="LODLevel.FadeTransitionWidth"/>.</summary>
    CrossFade = 1,
}

[AddComponentMenu("Rendering/LOD Group")]
[ComponentIcon("\uf1b2")]
public sealed class LODGroup : MonoBehaviour
{
    /// <summary>The levels, most detailed first.</summary>
    public List<LODLevel> Levels = new();

    /// <summary>The centre of the group in this object's local space. The distance is measured to it.</summary>
    public Float3 LocalReferencePoint;

    /// <summary>The height of the group in world units when this object's scale is 1.</summary>
    public float Size = 1f;

    /// <summary>The level to show whatever the cameras see; -1 picks by camera as described in the remarks.</summary>
    public int ForcedLevel = -1;

    /// <summary>
    /// Which LOD level contributes geometry to realtime Global Illumination (SurfaceCache GI),
    /// decoupled from the camera's active rendering LOD. <c>-1</c> (default) automatically picks
    /// the coarsest non-empty LOD level so GI raytracing stays stable as cameras move or cull
    /// distant renderers.
    /// </summary>
    public int GlobalIlluminationLOD = -1;

    /// <summary>None (default, instant switch) or dither cross-fade between adjacent levels.</summary>
    public LODFadeMode FadeMode = LODFadeMode.None;

    internal const int UnappliedLevel = -1;
    internal const int CulledAppliedLevel = -2;

    // Level currently cross-fading in (always level + 1, or Levels.Count when fading out to culled); -1 when idle.
    [SerializeIgnore] internal int FadingInLevel = -1;
    // 0..1 progress toward the next level reported by the last update (0 when idle).
    [SerializeIgnore] internal float CrossFadeProgress;

    // The level whose renderers were left visible by the last update (-1 unapplied, -2 culled), and for which camera.
    [SerializeIgnore] internal int AppliedLevel = UnappliedLevel;
    [SerializeIgnore] internal Camera? AppliedForCamera;
    [SerializeIgnore] internal int HiddenRendererCount;

    // Zero-alloc 2-camera cache of last notified LOD topology per camera so alternating renders
    // (e.g. SceneView EditorCamera + Camera Preview / GameView MainCamera) do not ping-pong
    // StaticBatchRegistry invalidations when neither camera's own LOD selection changed.
    [SerializeIgnore] private Camera? _cachedCamA;
    [SerializeIgnore] private int _cachedLevelA = UnappliedLevel;
    [SerializeIgnore] private int _cachedFadeA = -1;
    [SerializeIgnore] private Camera? _cachedCamB;
    [SerializeIgnore] private int _cachedLevelB = UnappliedLevel;
    [SerializeIgnore] private int _cachedFadeB = -1;

    internal void ClearCameraLodCache()
    {
        _cachedCamA = null;
        _cachedLevelA = UnappliedLevel;
        _cachedFadeA = -1;
        _cachedCamB = null;
        _cachedLevelB = UnappliedLevel;
        _cachedFadeB = -1;
    }

    internal bool RecordCameraLodState(Camera camera, int appliedLevel, int fadingInLevel)
    {
        if (ReferenceEquals(_cachedCamA, camera))
        {
            if (_cachedLevelA == appliedLevel && _cachedFadeA == fadingInLevel)
                return false;
            _cachedLevelA = appliedLevel;
            _cachedFadeA = fadingInLevel;
            return true;
        }
        if (ReferenceEquals(_cachedCamB, camera))
        {
            if (_cachedLevelB == appliedLevel && _cachedFadeB == fadingInLevel)
                return false;
            _cachedLevelB = appliedLevel;
            _cachedFadeB = fadingInLevel;
            return true;
        }
        if (_cachedCamA == null || _cachedCamA.IsDisposed)
        {
            _cachedCamA = camera;
            _cachedLevelA = appliedLevel;
            _cachedFadeA = fadingInLevel;
            return true;
        }
        if (_cachedCamB == null || _cachedCamB.IsDisposed)
        {
            _cachedCamB = camera;
            _cachedLevelB = appliedLevel;
            _cachedFadeB = fadingInLevel;
            return true;
        }
        // More than two live cameras: replace slot B and notify.
        _cachedCamB = camera;
        _cachedLevelB = appliedLevel;
        _cachedFadeB = fadingInLevel;
        return true;
    }

    // Size and reference point in world space, recomputed when the object's world matrix changes.
    [SerializeIgnore] private Float4x4 _matrixOfWorldValues;
    [SerializeIgnore] private bool _hasWorldValues;
    [SerializeIgnore] private Float3 _worldReferencePoint;
    [SerializeIgnore] private float _worldSize;

    public int LevelCount => Levels.Count;

    /// <summary>The level shown to the camera that rendered this group last; -1 before that, when
    /// the group is switched off, or when culled. <see cref="ForcedLevel"/> when it is set.</summary>
    public int CurrentLevel => ForcedLevel >= 0
        ? Math.Min(ForcedLevel, Math.Max(0, Levels.Count - 1))
        : (AppliedLevel >= 0 ? AppliedLevel : -1);

    /// <summary>True when the last camera evaluation culled every level of this group.</summary>
    public bool IsCulled => ForcedLevel < 0 && AppliedLevel == CulledAppliedLevel;

    /// <summary>
    /// Resolves which LOD level should supply geometry to realtime Global Illumination
    /// (<see cref="GlobalIlluminationLOD"/> when &gt;= 0, otherwise the coarsest non-empty level).
    /// Returns -1 if the group has no non-empty levels.
    /// </summary>
    public int ResolveGlobalIlluminationLevel()
    {
        int count = Levels.Count;
        if (count == 0) return -1;
        if (GlobalIlluminationLOD >= 0)
            return Math.Min(GlobalIlluminationLOD, count - 1);
        for (int i = count - 1; i >= 0; i--)
        {
            List<MonoBehaviour> renderers = Levels[i].Renderers;
            for (int j = 0; j < renderers.Count; j++)
            {
                MonoBehaviour r = renderers[j];
                if (r != null && !r.IsDisposed)
                    return i;
            }
        }
        return -1;
    }

    /// <summary>Replaces the levels and shows every renderer again until a camera re-evaluates the group.</summary>
    public void SetLODs(IList<LODLevel> levels)
    {
        ArgumentNullException.ThrowIfNull(levels);
        ShowAll();
        Levels.Clear();
        for (int i = 0; i < levels.Count; i++) Levels.Add(levels[i]);
    }

    /// <summary>
    /// Derives <see cref="Size"/> and <see cref="LocalReferencePoint"/> from the bounds of the
    /// mesh renderers in the levels. Renderers without a loaded mesh, and other kinds of
    /// renderers, do not take part.
    /// </summary>
    /// <returns>False when no renderer contributed, leaving both values as they were.</returns>
    public bool RecalculateBounds()
    {
        AABB bounds = default;
        bool any = false;
        for (int l = 0; l < Levels.Count; l++)
        {
            List<MonoBehaviour> renderers = Levels[l].Renderers;
            for (int i = 0; i < renderers.Count; i++)
            {
                if (renderers[i] is not MeshRenderer meshRenderer || meshRenderer.IsDisposed) continue;
                Mesh? mesh = meshRenderer.Mesh.Res;
                if (mesh == null) continue;
                AABB world = mesh.bounds.TransformBy(meshRenderer.Transform.LocalToWorldMatrix);
                bounds = any ? bounds.Encapsulating(world) : world;
                any = true;
            }
        }
        if (!any) return false;

        Float3 size = bounds.Size;
        float largest = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
        Float3 lossy = Transform.LossyScale;
        float scale = MathF.Max(MathF.Abs(lossy.X), MathF.Max(MathF.Abs(lossy.Y), MathF.Abs(lossy.Z)));
        LocalReferencePoint = Transform.InverseTransformPoint(bounds.Center);
        Size = largest / MathF.Max(scale, 1e-6f);
        return true;
    }

    /// <summary>Pins the group to one level; -1 returns the choice to the cameras.</summary>
    public void ForceLevel(int level)
    {
        int count = Levels.Count;
        ForcedLevel = level < 0 ? -1 : Math.Min(level, Math.Max(0, count - 1));
    }

    /// <summary>
    /// The group's height as a share of this camera's view height, before the LOD bias. NaN when
    /// the camera or the group's size cannot be measured.
    /// </summary>
    public float GetRelativeHeight(Camera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        UpdateWorldValues();
        if (!(camera.FieldOfView > 0f)) return float.NaN;
        if (camera.ProjectionMode == Camera.ProjectionType.Orthographic)
        {
            // OrthographicSize is the full height of the view.
            float viewHeight = MathF.Abs(camera.OrthographicSize);
            return viewHeight > 1e-6f ? _worldSize / viewHeight : float.NaN;
        }
        Float3 toReference = _worldReferencePoint - camera.Transform.Position;
        float tanHalfFov = Maths.Tan(Maths.ToRadians(camera.FieldOfView) * 0.5f);
        float viewHeightAtDistance = 2f * Float3.Length(toReference) * MathF.Abs(tanHalfFov);
        return viewHeightAtDistance > 1e-6f ? _worldSize / viewHeightAtDistance : float.NaN;
    }

    /// <summary>The level this camera gets: <see cref="ForcedLevel"/> when set, otherwise by its
    /// view as described in the remarks. -1 when the group has no levels.</summary>
    public int SelectLevel(Camera camera)
        => SelectLevel(camera, out _);

    /// <summary>
    /// Like <see cref="SelectLevel(Camera)"/>, also reporting the cross-fade progress (0..1)
    /// toward the next level. Progress is 0 unless <see cref="FadeMode"/> is CrossFade and the
    /// group sits inside the selected level's <see cref="LODLevel.FadeTransitionWidth"/> band.
    /// </summary>
    public int SelectLevel(Camera camera, out float crossFade)
    {
        ArgumentNullException.ThrowIfNull(camera);
        crossFade = 0f;
        int count = Levels.Count;
        if (count == 0) return -1;
        if (ForcedLevel >= 0) return Math.Min(ForcedLevel, count - 1);

        UpdateWorldValues();
        if (!(_worldSize > 0f) || !(camera.FieldOfView > 0f)) return count - 1;
        float relative;
        if (camera.ProjectionMode == Camera.ProjectionType.Orthographic)
        {
            float viewHeight = MathF.Abs(camera.OrthographicSize);
            if (viewHeight <= 1e-6f) return count - 1;
            relative = _worldSize / viewHeight;
        }
        else
        {
            Float3 toReference = _worldReferencePoint - camera.Transform.Position;
            float viewHeightAtDistance = 2f * Float3.Length(toReference)
                * MathF.Abs(Maths.Tan(Maths.ToRadians(camera.FieldOfView) * 0.5f));
            if (viewHeightAtDistance <= 1e-6f) return count - 1;
            relative = _worldSize / viewHeightAtDistance;
        }
        relative *= QualitySettings.LodBias;

        for (int i = 0; i < count; i++)
        {
            float lower = Levels[i].ScreenRelativeTransitionHeight;
            if (relative < lower) continue;
            crossFade = ComputeCrossFade(i, relative, lower);
            return i;
        }
        // Below the last level's positive ScreenRelativeTransitionHeight the group is
        // culled (-1). A threshold <= 0 explicitly keeps the last level visible at any distance.
        return Levels[count - 1].ScreenRelativeTransitionHeight > 0f ? -1 : count - 1;
    }

    private float ComputeCrossFade(int level, float relative, float lower)
    {
        if (FadeMode != LODFadeMode.CrossFade) return 0f;
        float width = Levels[level].FadeTransitionWidth;
        if (!(width > 0f)) return 0f;
        float upper = level == 0 ? 1f : Levels[level - 1].ScreenRelativeTransitionHeight;
        float range = upper - lower;
        if (!(range > 1e-6f)) return 0f;
        float band = Math.Clamp(width, 0f, 1f) * range;
        float into = relative - lower;
        if (into >= band) return 0f;
        return Math.Clamp(1f - into / band, 0f, 0.999f);
    }

    /// <summary>
    /// Applies the dither cross-fade for <paramref name="level"/>: the outgoing level keeps
    /// <c>1 - progress</c> of its pixels and the next level (when it exists) draws the complement.
    /// Called after <see cref="ShowLevel"/>; progress 0 ends any fade in flight.
    /// </summary>
    internal void ApplyCrossFade(int level, float progress, bool notifyStaticBatches = true, Camera? camera = null)
    {
        int count = Levels.Count;
        // Fade into the next level, or fade out into Culled (sentinel == count) when the last level
        // has a positive cull threshold.
        bool canFadeOut = progress > 0f && level >= 0 && level < count
            && (level + 1 < count || Levels[level].ScreenRelativeTransitionHeight > 0f);
        int fadingIn = canFadeOut ? level + 1 : -1;
        bool changedTopology = fadingIn != FadingInLevel;

        // End the previous fade: reset fades and re-hide a no-longer-fading incoming level.
        if (changedTopology)
        {
            for (int i = 0; i < count; i++)
                SetFade(Levels[i], 0f);
            if (FadingInLevel >= 0 && FadingInLevel < count && FadingInLevel != level)
                SetHidden(Levels[FadingInLevel], true);
        }

        FadingInLevel = fadingIn;
        CrossFadeProgress = fadingIn >= 0 ? progress : 0f;
        if (fadingIn >= 0)
        {
            SetFade(Levels[level], 1f - progress);
            if (fadingIn < count)
            {
                SetHidden(Levels[fadingIn], false);
                SetFade(Levels[fadingIn], -progress);
            }
        }

        if (changedTopology && notifyStaticBatches && camera == null)
        {
            ClearCameraLodCache();
            Scene?.MarkStaticLodChanged(this);
        }
    }

    private static void SetFade(LODLevel level, float fade)
    {
        List<MonoBehaviour> renderers = level.Renderers;
        for (int i = 0; i < renderers.Count; i++)
        {
            MonoBehaviour renderer = renderers[i];
            if (renderer == null || renderer.IsDisposed) continue;
            renderer._lodFade = fade;
        }
    }

    /// <summary>Leaves only this level's renderers visible (-1 shows every level again).</summary>
    internal void ShowLevel(int level, bool notifyStaticBatches = true, Camera? camera = null)
    {
        if (level == AppliedLevel && FadingInLevel < 0) return;
        int count = Levels.Count;
        if (level < 0)
        {
            ShowAll(notifyStaticBatches, camera);
            return;
        }
        // Hide non-target levels BEFORE showing the target level so a renderer shared across
        // two LOD levels remains visible instead of being re-hidden by the second pass.
        for (int i = 0; i < count; i++)
        {
            if (i == level) continue;
            SetHidden(Levels[i], true);
            SetFade(Levels[i], 0f);
        }
        if (level < count)
        {
            SetHidden(Levels[level], false);
            SetFade(Levels[level], 0f);
        }
        FadingInLevel = -1;
        CrossFadeProgress = 0f;
        AppliedLevel = level;
        if (notifyStaticBatches && camera == null)
        {
            ClearCameraLodCache();
            Scene?.MarkStaticLodChanged(this);
        }
    }

    /// <summary>Hides every renderer of every level (the LOD culled state).</summary>
    internal void CullAll(bool notifyStaticBatches = true, Camera? camera = null)
    {
        if (AppliedLevel == CulledAppliedLevel && FadingInLevel < 0)
            return;
        for (int i = 0; i < Levels.Count; i++)
        {
            SetHidden(Levels[i], true);
            SetFade(Levels[i], 0f);
        }
        FadingInLevel = -1;
        CrossFadeProgress = 0f;
        AppliedLevel = CulledAppliedLevel;
        if (notifyStaticBatches && camera == null)
        {
            ClearCameraLodCache();
            Scene?.MarkStaticLodChanged(this);
        }
    }

    /// <summary>Shows every renderer of every level again.</summary>
    internal void ShowAll(bool notifyStaticBatches = true, Camera? camera = null)
    {
        if (AppliedLevel == UnappliedLevel && AppliedForCamera == null && HiddenRendererCount == 0 && FadingInLevel < 0)
            return;
        for (int i = 0; i < Levels.Count; i++)
        {
            SetHidden(Levels[i], false);
            SetFade(Levels[i], 0f);
        }
        FadingInLevel = -1;
        CrossFadeProgress = 0f;
        AppliedLevel = UnappliedLevel;
        AppliedForCamera = null;
        HiddenRendererCount = 0;
        if (notifyStaticBatches && camera == null)
        {
            ClearCameraLodCache();
            Scene?.MarkStaticLodChanged(this);
        }
    }

    /// <summary>Hides (or shows) a level, counting the renderers it hides.</summary>
    private void SetHidden(LODLevel level, bool hidden)
    {
        List<MonoBehaviour> renderers = level.Renderers;
        for (int i = 0; i < renderers.Count; i++)
        {
            MonoBehaviour renderer = renderers[i];
            if (renderer == null || renderer.IsDisposed) continue;
            if (hidden && !renderer._lodHidden) HiddenRendererCount++;
            else if (!hidden && renderer._lodHidden) HiddenRendererCount--;
            renderer._lodHidden = hidden;
        }
    }

    [HotPath]
    private void UpdateWorldValues()
    {
        Float4x4 matrix = Transform.LocalToWorldMatrix;
        if (_hasWorldValues && matrix == _matrixOfWorldValues) return;

        Float3 lossy = Transform.LossyScale;
        float scale = MathF.Max(MathF.Abs(lossy.X), MathF.Max(MathF.Abs(lossy.Y), MathF.Abs(lossy.Z)));
        _worldSize = Size * scale;
        _worldReferencePoint = Float4x4.TransformPoint(LocalReferencePoint, matrix);
        _matrixOfWorldValues = matrix;
        _hasWorldValues = true;
    }

    public override void OnAddedToScene() => LodGroupRegistry.Register(this);
    public override void OnEnable() => LodGroupRegistry.Register(this);
    public override void OnDisable()
    {
        LodGroupRegistry.Unregister(this);
        ShowAll();
    }
    public override void OnRemovedFromScene()
    {
        LodGroupRegistry.Unregister(this);
        ShowAll();
    }

    public override void DrawGizmosSelected()
    {
        // A vertical bar of the group's height over the reference point, as the classic LOD gizmo.
        UpdateWorldValues();
        Debug.DrawLine(_worldReferencePoint - new Float3(0f, _worldSize * 0.5f, 0f),
            _worldReferencePoint + new Float3(0f, _worldSize * 0.5f, 0f), new Color(1f, 0.6f, 0.1f, 1f));
    }
}

/// <summary>
/// The LOD groups at work, by scene. Before a camera collects what to draw, <see cref="UpdateForCamera"/>
/// lets every group of the camera's scene choose its level for that camera.
/// </summary>
public static class LodGroupRegistry
{
    private static readonly Dictionary<Scene, List<LODGroup>> Groups = new();

    internal static void Register(LODGroup group)
    {
        Scene? scene = group.Scene;
        if (scene == null || group.IsDisposed) return;
        if (!Groups.TryGetValue(scene, out List<LODGroup>? list))
            Groups[scene] = list = new List<LODGroup>(16);
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], group)) return;
        list.Add(group);
    }

    internal static void Unregister(LODGroup group)
    {
        Scene? scene = group.Scene;
        if (scene != null && Groups.TryGetValue(scene, out List<LODGroup>? list) && list.Remove(group))
        {
            if (list.Count == 0) Groups.Remove(scene);
            return;
        }
        // The scene may drop the component's back-reference before the lifecycle callback runs.
        Scene? found = null;
        foreach (KeyValuePair<Scene, List<LODGroup>> entry in Groups)
        {
            if (!entry.Value.Remove(group)) continue;
            found = entry.Key;
            break;
        }
        if (found != null && Groups[found].Count == 0) Groups.Remove(found);
    }

    /// <summary>How many groups are registered, across every scene. For tests and tooling.</summary>
    public static int GroupCount
    {
        get
        {
            int count = 0;
            foreach (KeyValuePair<Scene, List<LODGroup>> entry in Groups) count += entry.Value.Count;
            return count;
        }
    }

    /// <summary>
    /// Lets every LOD group of the camera's scene choose its level as this camera sees it, hiding
    /// the renderers of the other levels. Called for each camera right before its renderables are
    /// collected, so what a camera draws is consistent with its own choice. A group whose
    /// component is switched off shows everything again here (its OnDisable may not run outside
    /// play mode). A null camera (headless collect) skips the pass.
    /// </summary>
    [HotPath]
    public static void UpdateForCamera(Camera? camera)
        => UpdateForCameraInternal(camera, notifyStaticBatches: true, recordStats: true);

    /// <summary>Restores the camera's active LOD state after a temporary GI LOD collection without
    /// dirtying static batches or double-counting LOD stats.</summary>
    internal static void RestoreForCameraSilently(Camera? camera)
        => UpdateForCameraInternal(camera, notifyStaticBatches: false, recordStats: false);

    [HotPath]
    private static void UpdateForCameraInternal(Camera? camera, bool notifyStaticBatches, bool recordStats)
    {
        if (camera == null) return;
        Scene? scene = camera.RenderScene;
        if (scene == null || !Groups.TryGetValue(scene, out List<LODGroup>? list)) return;

        int hidden = 0;
        for (int i = 0; i < list.Count; i++)
        {
            LODGroup group = list[i];
            if (group.IsDisposed)
            {
                list.RemoveAt(i);
                i--;
                continue;
            }
            if (!group.EnabledInHierarchy || group.Levels.Count == 0)
            {
                group.ShowAll(notifyStaticBatches, camera: null);
                continue;
            }
            int level = group.SelectLevel(camera, out float crossFade);
            int appliedTarget = level < 0 ? LODGroup.CulledAppliedLevel : level;
            if (group.AppliedLevel == appliedTarget && ReferenceEquals(group.AppliedForCamera, camera))
            {
                if (crossFade > 0f || group.FadingInLevel >= 0)
                {
                    group.ApplyCrossFade(level, crossFade, notifyStaticBatches, camera);
                    if (notifyStaticBatches && group.RecordCameraLodState(camera, group.AppliedLevel, group.FadingInLevel))
                        scene.MarkStaticLodChanged(group, camera);
                }
                hidden += group.HiddenRendererCount;
                continue;
            }
            if (level < 0)
                group.CullAll(notifyStaticBatches, camera);
            else
                group.ShowLevel(level, notifyStaticBatches, camera);
            if (crossFade > 0f || group.FadingInLevel >= 0)
            {
                // ShowLevel/CullAll hid the previous incoming level; restart the fade bookkeeping.
                group.FadingInLevel = -2;
                group.ApplyCrossFade(level, crossFade, notifyStaticBatches, camera);
            }
            group.AppliedForCamera = camera;
            if (notifyStaticBatches && group.RecordCameraLodState(camera, group.AppliedLevel, group.FadingInLevel))
                scene.MarkStaticLodChanged(group, camera);
            hidden += group.HiddenRendererCount;
        }
        if (recordStats)
            RenderStats.AddLodRenderersHidden(hidden);
    }

    /// <summary>
    /// Applies each group's <see cref="LODGroup.GlobalIlluminationLOD"/> (coarse stable proxy by
    /// default) without notifying static batches, so world-space GI raytracing is decoupled from
    /// camera movement and camera LOD culling.
    /// </summary>
    internal static void UpdateForGlobalIllumination(Scene? scene)
    {
        if (scene == null || !Groups.TryGetValue(scene, out List<LODGroup>? list)) return;

        for (int i = 0; i < list.Count; i++)
        {
            LODGroup group = list[i];
            if (group.IsDisposed)
            {
                list.RemoveAt(i);
                i--;
                continue;
            }
            if (!group.EnabledInHierarchy || group.Levels.Count == 0)
            {
                group.ShowAll(notifyStaticBatches: false);
                continue;
            }
            int giLevel = group.ResolveGlobalIlluminationLevel();
            if (giLevel < 0)
                group.CullAll(notifyStaticBatches: false);
            else
                group.ShowLevel(giLevel, notifyStaticBatches: false);
            if (group.FadingInLevel >= 0)
                group.ApplyCrossFade(giLevel, 0f, notifyStaticBatches: false);
            group.AppliedForCamera = null;
        }
    }

    /// <summary>
    /// Lightweight fingerprint of GI LOD configuration in <paramref name="scene"/> so
    /// <see cref="SurfaceCacheGeometrySynchronizer"/> detects edits to
    /// <see cref="LODGroup.GlobalIlluminationLOD"/> or group enable/level counts without reacting
    /// to camera-driven LOD switches.
    /// </summary>
    internal static ulong ComputeGiLodFingerprint(Scene? scene)
    {
        if (scene == null || !Groups.TryGetValue(scene, out List<LODGroup>? list))
            return 0UL;
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < list.Count; i++)
        {
            LODGroup group = list[i];
            if (group.IsDisposed) continue;
            hash ^= (ulong)(uint)group.InstanceID;
            hash *= 1099511628211UL;
            hash ^= group.EnabledInHierarchy ? 1UL : 0UL;
            hash *= 1099511628211UL;
            hash ^= (ulong)(uint)(group.GlobalIlluminationLOD + 2);
            hash *= 1099511628211UL;
            hash ^= (ulong)(uint)group.Levels.Count;
            hash *= 1099511628211UL;
        }
        return hash;
    }
}
