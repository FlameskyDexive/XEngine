// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Follows a weighted grid path, using an attached CharacterController2D when available.</summary>
[AddComponentMenu("AI/NavMesh Agent 2D")]
[Preserve]
public sealed partial class NavMeshAgent2D : MonoBehaviour, INavigationMotion2D
{
    /// <summary>Walkable layer. Assign a NavigationGrid2D, Tilemap or custom GridLayer2D.</summary>
    [FormerlySerializedAs("Tilemap")]
    public GridLayer2D? Grid;

    /// <summary>Compatible with earlier scripts that assigned a Tilemap directly.</summary>
    public GridLayer2D? Tilemap { get => Grid; set => Grid = value; }
    /// <summary>Maximum movement in world units per second.</summary>
    public float Speed = 3.5f;
    /// <summary>Stop this many world units before the destination along the path.</summary>
    public float StoppingDistance;
    /// <summary>Permit diagonal steps between two unblocked side cells. Hexagon grids always use six neighbors.</summary>
    public bool AllowDiagonal;
    /// <summary>Recalculate active routes when tiles change, including after a blockage clears.</summary>
    public bool AutoRepath = true;
    /// <summary>Use the sibling CharacterController2D in FixedUpdate when present.</summary>
    public bool UseCharacterController = true;
    /// <summary>Minimum seconds between attempts to route around a physical obstruction.</summary>
    public float RepathInterval = .25f;

    private readonly List<CharacterController2D> _controllers = new(1);
    private int _componentCount = -1;
    private CharacterController2D? _controller;
    private uint _controllerMoveVersion;
    private readonly HashSet<Int2> _avoid = [];
    private float _repathDelay;

    /// <summary>Physical motion was blocked before reaching the next waypoint.</summary>
    public bool IsBlocked { get; private set; }
    public RaycastHit2D LastHit { get; private set; }

    private readonly List<Int2> _path = [];
    private GridLayer2D? _map;
    private uint _version;
    private bool _diagonal, _requested;
    private int _next;
    private double _tailLength;
    private Float4x4 _world;
    private Float3 _size;
    private GridLayout _layout;

    /// <summary>Pause or resume following the current route.</summary>
    public bool IsStopped { get; set; }
    /// <summary>True while there is a route left to follow.</summary>
    public bool HasPath => _next < _path.Count;
    /// <summary>Last requested world-space XY target at the agent's Z.</summary>
    public Float3 Destination { get; private set; }
    /// <summary>World-space velocity calculated in the last update.</summary>
    public Float3 Velocity { get; private set; }
    /// <summary>Measured velocity of the last nonzero path segment, retained after stopping.</summary>
    public Float3 LastMoveVelocity { get; private set; }

    bool INavigationMotion2D.OwnsMotion(CharacterController2D controller) =>
        ReferenceEquals(controller, _controller) && controller.MoveVersion == _controllerMoveVersion;

    /// <summary>Remaining distance along the current path in world units.</summary>
    public float RemainingDistance
    {
        get
        {
            if (!HasPath || _map is not { IsDisposed: false }) return 0;
            return DistanceLeft(Transform.Position);
        }
    }

    /// <summary>Query the route without changing the current destination.</summary>
    public bool CalculatePath(Float3 target, List<Int2> path)
    {
        if (Grid is not { IsDisposed: false } map) { path.Clear(); return false; }
        float radius = EffectiveRadius;
        if (!ValidTarget(map, target, radius)) { path.Clear(); return false; }
        return map.CalculatePath(map.WorldToCell(Transform.Position), map.WorldToCell(target), path, radius, AllowDiagonal);
    }

    /// <summary>Returns the cell count, zero if unreachable, or negative required capacity.</summary>
    public int CalculatePath(Float3 target, Span<Int2> path)
    {
        if (Grid is not { IsDisposed: false } map) return 0;
        float radius = EffectiveRadius;
        if (!ValidTarget(map, target, radius)) return 0;
        return map.CalculatePath(map.WorldToCell(Transform.Position), map.WorldToCell(target), path, radius, AllowDiagonal);
    }

    /// <summary>Begin following a route to the requested XY point. Returns false if unreachable.</summary>
    public bool SetDestination(Float3 target)
    {
        var position = Transform.Position;
        target.Z = position.Z;
        if (_requested && HasPath && Grid is { IsDisposed: false } map && !RouteChanged(map)
            && map.WorldToCell(target) == _path[^1] && ValidTarget(map, target, _pathRadius))
        {
            // The actor can enter the next cell before reaching its center. A teleport
            // elsewhere invalidates this segment, even if the target has not moved.
            var cell = map.WorldToCell(position);
            if (cell == _path[_next] || (_next > 0 && cell == _path[_next - 1]))
            {
                if (_next < _path.Count - 1 && target != Destination)
                {
                    var penultimate = Waypoint(_path.Count - 2, position.Z);
                    var previous = Destination;
                    previous.Z = position.Z;
                    _tailLength += (double)Float3.Distance(penultimate, target) - Float3.Distance(penultimate, previous);
                }
                Destination = target;
                return true;
            }
        }
        ResetPath();
        Destination = target;
        _requested = Recalculate();
        return _requested;
    }

    private bool Recalculate(bool detour = false)
    {
        _map = Grid;
        _version = _map?.GridVersion ?? default;
        _diagonal = AllowDiagonal;
        _next = 0;
        _tailLength = 0;
        if (_map is not { IsDisposed: false }) { _path.Clear(); return false; }
        _pathRadius = EffectiveRadius;
        if (!ValidTarget(_map, Destination, _pathRadius)) { _path.Clear(); return false; }
        var grid = _map.LayoutGrid;
        _world = _map.Transform.LocalToWorldMatrix;
        _size = grid?.CellSize ?? Float3.One;
        _layout = grid?.Layout ?? GridLayout.Rectangle;
        if (!detour) _avoid.Clear();
        var start = _map.WorldToCell(Transform.Position);
        var end = _map.WorldToCell(Destination);
        if (!GridNavigation2D.CalculatePath(_map, start, end, _path, AllowDiagonal, detour ? _avoid : null, _pathRadius))
        {
            // Keep trying the original route if there is no alternative. A moving
            // obstacle may clear without ever modifying the grid version.
            if (!detour) return false;
            _avoid.Clear();
            if (!CalculatePath(Destination, _path)) return false;
            detour = false;
        }
        CacheRouteBounds(_map);
        Steering = false;
        // Before turning onto a detour, return to the current cell centre for corner clearance.
        if (_path.Count > 1 && !detour) _next = 1;

        // Cache the length beyond the next waypoint. Stopping distance and
        // RemainingDistance then require only a single segment per tick.
        var point = Destination;
        for (int i = _path.Count - 2; i >= _next; i--)
        {
            var previous = Waypoint(i, point.Z);
            _tailLength += Float3.Distance(previous, point);
            point = previous;
        }
        return true;
    }

    /// <summary>Discard the route and cancel automatic retries.</summary>
    public void ResetPath()
    {
        _path.Clear();
        _map = null;
        _version = default;
        _next = 0;
        _requested = false;
        _repathFrame = 0;
        Steering = false;
        IsBlocked = false;
        _avoid.Clear();
        LastHit = default;
        _repathDelay = 0;
        Velocity = default;
    }

    private Float3 Waypoint(int index, float z)
    {
        var cell = _path[index];
        var point = index == _path.Count - 1 ? Destination : _map!.GetCellCenterWorld(cell.X, cell.Y);
        point.Z = z;
        return point;
    }

    private float DistanceLeft(Float3 position) =>
        (float)(_tailLength + Float3.Distance(position, Waypoint(_next, position.Z)));

    private bool RouteChanged(GridLayer2D map)
    {
        if (!ReferenceEquals(_map, map) || _diagonal != AllowDiagonal || EffectiveRadius != _pathRadius ||
            _world != map.Transform.LocalToWorldMatrix) return true;
        uint version = map.GridVersion;
        if (_version != version)
        {
            if (!HasPath || map.HasGridChangesSince(_version, _min, _max)) return true;
            _version = version;
        }
        var grid = map.LayoutGrid;
        return _size != (grid?.CellSize ?? Float3.One) || _layout != (grid?.Layout ?? GridLayout.Rectangle);
    }

    private CharacterController2D? Controller()
    {
        // Adding a controller to an existing actor need not change scene topology.
        int count = GameObject.GetComponents() is IReadOnlyCollection<MonoBehaviour> components ? components.Count : 0;
        if (_componentCount != count || _controller is { IsDisposed: true })
        {
            GameObject.GetComponents(_colliders);
            GameObject.GetComponents(_controllers);
            _controller = _controllers.Count > 0 ? _controllers[0] : null;
            _componentCount = count;
        }
        return UseCharacterController ? _controller : null;
    }

    [HotPath]
    public override void Update()
    {
        SyncAvoidance();
        if (!_requested) { Velocity = default; return; }
        if (Controller() is null) Follow(Time.DeltaTime, null);
    }

    [HotPath]
    public override void FixedUpdate()
    {
        if (_requested && Controller() is { } controller)
        {
            SyncAvoidance();
            Follow(Time.FixedDeltaTime, controller);
        }
    }

    [HotPath]
    private void Follow(float dt, CharacterController2D? controller)
    {
        Velocity = default;
        IsBlocked = false;
        LastHit = default;
        if (!_requested || IsStopped) return;
        if (Grid is not { IsDisposed: false } map) { ResetPath(); return; }
        if (RouteChanged(map))
        {
            if (!AutoRepath) { ResetPath(); return; }
            if (!NavigationSpace2D.Get(map).TryRepath(ref _repathFrame) || !Recalculate()) return;
        }
        _repathFrame = 0;
        if (!HasPath || dt <= 0 || Speed <= 0 || controller is { EnabledInHierarchy: false }) return;
        _repathDelay -= dt;
        var start = Transform.Position;
        var position = start;
        var space = NavigationSpace2D.Find(map);
        float budget = Speed * dt;
        bool stopping = false;
        if (StoppingDistance > 0)
        {
            float left = DistanceLeft(start) - StoppingDistance;
            if (left <= budget) { budget = MathF.Max(0, left); stopping = true; }
        }
        while (HasPath && budget > 0)
        {
            var previous = position;
            if (Steering) SkipPassedWaypoint(position);
            var point = Waypoint(_next, position.Z);
            float distance = Float3.Distance(position, point);
            var target = distance > budget ? position + (point - position) * (budget / distance) : point;
            bool steered = false;
            if (space != null && (AvoidanceEnabled || space.Obstacles.Count != 0) && distance > 1e-6f)
            {
                BodyRadius = _pathRadius;
                var step = NavigationQuery2D.XY(target - position);
                var safe = space.Steer(this, map, position, step, dt);
                if (safe != step)
                {
                    Steering = steered = true;
                    stopping = false;
                    if (safe == Float2.Zero) { IsBlocked = true; break; }
                    target = position + new Float3(safe.X, safe.Y, 0);
                }
            }
            if (controller is not null && distance > 1e-6f)
            {
                var step = target - position;
                controller.MoveTopDown(new Float2(step.X, step.Y), dt);
                _controllerMoveVersion = controller.MoveVersion;
                position = Transform.Position;
            }
            else position = target;
            // A fast agent can turn and arrive within a single tick. The net displacement
            // is useful for speed, but its direction may differ from the last segment.
            if (position.X != previous.X || position.Y != previous.Y)
                LastMoveVelocity = (position - previous) / dt;
            if (controller is not null && Float3.Distance(position, target) > 1e-5f)
            {
                IsBlocked = true;
                LastHit = controller.LastSlide.SlideHit;
                if (AutoRepath && _repathDelay <= 0)
                {
                    _repathDelay = MathF.Max(.05f, RepathInterval);
                    if (_avoid.Count >= 16) _avoid.Clear();
                    var blocked = _path[_next];
                    if (blocked != map.WorldToCell(position) && _avoid.Add(blocked))
                        Recalculate(detour: true);
                }
                break;
            }
            if (steered || distance > budget) break;
            Steering = false;
            budget -= distance;
            _next++;
            if (HasPath) _tailLength = Math.Max(0, _tailLength - Float3.Distance(point, Waypoint(_next, point.Z)));
        }
        if (!IsBlocked && (stopping || !HasPath)) ResetPath();
        if (controller is null)
        {
            Transform.Position = position;
            _controllerMoveVersion = _controller?.MoveVersion ?? 0;
        }
        Space?.Track(this, NavigationQuery2D.XY(position));
        Velocity = (position - start) / dt;
    }
}
