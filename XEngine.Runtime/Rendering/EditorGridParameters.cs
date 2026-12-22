using System;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>The local axis used as the normal of the Scene view grid plane.</summary>
public enum EditorGridAxis
{
    X,
    Y,
    Z,
}

/// <summary>Immutable parameters for one editor grid render invocation, in world units.</summary>
public readonly struct EditorGridParameters
{
    public const float MinimumCellSize = 0.001f;
    public const float MaximumCellSize = 1024f;
    private const float MeshHalfExtent = 500f;

    private readonly Float3 _cellSize;
    private readonly Float3 _position;
    private readonly Float3 _rotationEuler;
    private readonly Float3 _handlePosition;
    private readonly float _opacity;
    private readonly EditorGridAxis _axis;
    private readonly bool _nearestPlaneToHandle;
    private readonly bool _hasHandle;

    /// <summary>Grid-cell size along world-grid X/Y/Z. Invalid components fall back to one unit.</summary>
    private bool IsDefault => _cellSize == default;

    public Float3 CellSizes => IsDefault ? Float3.One : _cellSize;

    /// <summary>Compatibility scalar for the linked one-cell grid.</summary>
    public float CellSize => CellSizes.X;

    public EditorGridAxis Axis => IsDefault ? EditorGridAxis.Y : _axis;
    public float Opacity => IsDefault ? 0.5f : _opacity;
    public bool NearestPlaneToHandle => _nearestPlaneToHandle;
    public Float3 Position => _position;
    public Float3 RotationEuler => _rotationEuler;
    public Float3 HandlePosition => _handlePosition;
    public bool HasHandle => _hasHandle;

    /// <summary>Default render data retains the historical one-unit world XZ grid.</summary>
    public EditorGridParameters(float cellSize)
        : this(new Float3(cellSize, cellSize, cellSize), EditorGridAxis.Y, 0.5f,
            false, Float3.Zero, Float3.Zero, Float3.Zero, false)
    {
    }

    public EditorGridParameters(Float3 cellSizes, EditorGridAxis axis, float opacity,
        bool nearestPlaneToHandle, Float3 position, Float3 rotationEuler,
        Float3 handlePosition, bool hasHandle)
    {
        _cellSize = new Float3(ValidateCell(cellSizes.X), ValidateCell(cellSizes.Y), ValidateCell(cellSizes.Z));
        _axis = axis is >= EditorGridAxis.X and <= EditorGridAxis.Z ? axis : EditorGridAxis.Y;
        _opacity = float.IsFinite(opacity) ? Math.Clamp(opacity, 0f, 1f) : 0.5f;
        _nearestPlaneToHandle = nearestPlaneToHandle;
        _position = IsFinite(position) ? position : Float3.Zero;
        _rotationEuler = IsFinite(rotationEuler) ? rotationEuler : Float3.Zero;
        _handlePosition = IsFinite(handlePosition) ? handlePosition : Float3.Zero;
        _hasHandle = hasHandle && IsFinite(handlePosition);
    }

    /// <summary>
    /// Places the finite preview mesh around the camera while preserving grid alignment. UVs use
    /// local grid coordinates so a translated/rotated custom grid keeps a stable origin.
    /// </summary>
    public Float4x4 CreateModelMatrix(Float3 cameraPosition, out Float4 uvData)
    {
        Float3 cellSizes = CellSizes;
        EditorGridAxis axis = Axis;
        (float cellX, float cellZ) = PlaneCellSizes(cellSizes, axis);
        Quaternion baseRotation = Quaternion.NormalizeSafe(Quaternion.FromEuler(_rotationEuler));
        Quaternion planeRotation = Quaternion.NormalizeSafe(baseRotation * AxisPlaneRotation(axis));
        Float3 planePosition = _position;

        if (_nearestPlaneToHandle && _hasHandle)
        {
            Float3 handleLocal = Quaternion.Inverse(baseRotation) * (_handlePosition - _position);
            Float3 normalOffset = axis switch
            {
                EditorGridAxis.X => new Float3(handleLocal.X, 0f, 0f),
                EditorGridAxis.Z => new Float3(0f, 0f, handleLocal.Z),
                _ => new Float3(0f, handleLocal.Y, 0f),
            };
            planePosition += baseRotation * normalOffset;
        }

        Float3 cameraLocal = Quaternion.Inverse(planeRotation) * (cameraPosition - planePosition);
        float centerX = MathF.Round(cameraLocal.X / cellX) * cellX;
        float centerZ = MathF.Round(cameraLocal.Z / cellZ) * cellZ;
        float meshScale = MathF.Max(1f, MathF.Max(cellX, cellZ) * 4f / MeshHalfExtent);
        Float3 drawPosition = planePosition + planeRotation * new Float3(centerX, 0f, centerZ);

        // x scales local mesh coordinates into world units; y/z offset the UV origin to the
        // snapped camera center. The fragment shader reconstructs custom-grid UV coordinates.
        uvData = new Float4(meshScale, centerX, centerZ, 0f);
        return Float4x4.CreateTRS(drawPosition, planeRotation, new Float3(meshScale, meshScale, meshScale));
    }

    /// <summary>Writes per-view grid uniforms without mutating the shared grid material.</summary>
    internal void ApplyTo(PropertyState properties, Float4 uvData)
    {
        (float cellX, float cellZ) = PlaneCellSizes(CellSizes, Axis);
        properties.SetVector("_PrimaryGridSize", new Float2(1f / cellX, 1f / cellZ));
        properties.SetVector("_SecondaryGridSize", new Float2(0.25f / cellX, 0.25f / cellZ));
        properties.SetFloat("_GridOpacity", Opacity);
        properties.SetVector("_GridUVData", uvData);
    }

    // Keep the simple API used by the renderer parameter tests and legacy callers.
    internal void ApplyTo(PropertyState properties)
        => ApplyTo(properties, new Float4(1f, 0f, 0f, 0f));

    private static (float X, float Z) PlaneCellSizes(Float3 size, EditorGridAxis axis) => axis switch
    {
        EditorGridAxis.X => (size.Y, size.Z),
        EditorGridAxis.Z => (size.X, size.Y),
        _ => (size.X, size.Z),
    };

    private static Quaternion AxisPlaneRotation(EditorGridAxis axis) => axis switch
    {
        EditorGridAxis.X => Quaternion.FromEuler(0f, 0f, -90f),
        EditorGridAxis.Z => Quaternion.FromEuler(90f, 0f, 0f),
        _ => Quaternion.Identity,
    };

    private static float ValidateCell(float value)
        => float.IsFinite(value) && value > 0f
            ? Math.Clamp(value, MinimumCellSize, MaximumCellSize)
            : 1f;

    private static bool IsFinite(Float3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
