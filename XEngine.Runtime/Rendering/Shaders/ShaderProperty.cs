// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Echo;
using XEngine.Vector;

using Cubemap = XEngine.Runtime.Resources.Cubemap;
using Texture2D = XEngine.Runtime.Resources.Texture2D;
using Texture2DArray = XEngine.Runtime.Resources.Texture2DArray;
using Texture3D = XEngine.Runtime.Resources.Texture3D;

namespace XEngine.Runtime.Rendering.Shaders;

public enum ShaderPropertyType { Float, Vector2, Vector3, Vector4, Color, Matrix, Texture2D, Texture3D, Int, Texture2DArray, TextureCube }

/// <summary>Authoring encoding for material Color values. Legacy shaders use Linear.</summary>
public enum ShaderColorEncoding { Linear = 0, Srgb = 1 }

public class ShaderProperty
{
    public string Name;
    public string DisplayName;

    /// <summary>Raw bracket attributes preceding the declaration, e.g. <c>"HDR"</c>,
    /// <c>"Toggle(_RIM_ON)"</c>, <c>"Header(Main Light)"</c>. Kept verbatim so the inspector can
    /// apply the compatible decorators and drawers; see <see cref="ShaderPropertyAttributes"/>.
    /// Only written when non-empty, so shaders without attributes keep their cached text.</summary>
    [SerializeIf(nameof(HasAttributes))]
    public List<string> Attributes = new();

    private bool HasAttributes() => Attributes != null && Attributes.Count != 0;

    [field: SerializeField]
    public ShaderPropertyType PropertyType { get; private set; }

    /// <summary>Only applies to material/default Color values, before instance overrides.
    /// Encoding is shader metadata; rebuild the Shader after changing declarations.</summary>
    [field: SerializeField]
    public ShaderColorEncoding ColorEncoding { get; internal set; }

    /// <summary>Authoring UI hint; independent of color-space encoding and uniform values.</summary>
    [field: SerializeField]
    public bool IsHdr { get; internal set; }

    public Float4 Value;
    public Float4x4 MatrixValue;

    public Texture2D Texture2DValue;
    public Texture3D Texture3DValue;
    public Texture2DArray Texture2DArrayValue;
    public Cubemap TextureCubeValue;

    /// <summary>
    /// Optional [min, max] hint for inspector UI. Populated by the shader parser when a
    /// property is declared as <c>Range(min, max)</c>; the inspector reads this to draw
    /// a slider instead of a plain number field. Always zero for non-Range properties
    /// use <see cref="HasRange"/> to distinguish "unset" from "range 0..0".
    /// </summary>
    public Float2 Range;

    /// <summary>True when the parser saw a <c>Range(min, max)</c> type keyword.</summary>
    public bool HasRange;

    public ShaderProperty() { }

    public void Set(ShaderProperty other)
    {
        if (other.PropertyType != PropertyType)
            return;

        Value = other.Value;
        MatrixValue = other.MatrixValue;
        Texture2DValue = other.Texture2DValue;
        Texture3DValue = other.Texture3DValue;
        Texture2DArrayValue = other.Texture2DArrayValue;
        TextureCubeValue = other.TextureCubeValue;
    }

    /// <summary>Suffix appended to a texture property name for its tiling/offset vector
    /// (<c>xy</c> = tiling, <c>zw</c> = offset), mirroring the <c>_MainTex_ST</c> convention.</summary>
    public const string ScaleOffsetSuffix = "_ST";

    [SerializeIgnore]
    private ShaderAttribute[]? _parsedAttributes;

    /// <summary><see cref="Attributes"/> parsed once; shader definitions are immutable after import.</summary>
    internal ShaderAttribute[] ParsedAttributes
        => _parsedAttributes ??= ShaderPropertyAttributes.ParseAll(Attributes);

    /// <summary>True when a bracket attribute with this name precedes the declaration
    /// (name compared ordinally, ignoring case; arguments are not considered).</summary>
    public bool HasAttribute(string name)
        => Attributes.Count != 0 && ShaderPropertyAttributes.TryFind(this, name, out _);

    public ShaderProperty(float value)
    {
        Value = new(value);
        PropertyType = ShaderPropertyType.Float;
    }

    public static implicit operator ShaderProperty(float value)
        => new(value);

    public static implicit operator float(ShaderProperty value)
        => value.Value.X;

    public ShaderProperty(int value)
    {
        Value = new(value);
        PropertyType = ShaderPropertyType.Int;
    }

    public static implicit operator ShaderProperty(int value)
        => new(value);

    public static implicit operator int(ShaderProperty value)
        => (int)value.Value.X;

    public ShaderProperty(Float2 value)
    {
        Value = new(value, 0, 0);
        PropertyType = ShaderPropertyType.Vector2;
    }

    public static implicit operator ShaderProperty(Float2 value)
        => new(value);

    public static implicit operator Float2(ShaderProperty value)
        => new(value.Value.X, value.Value.Y);

    public ShaderProperty(Float3 value)
    {
        Value = new(value, 0);
        PropertyType = ShaderPropertyType.Vector3;
    }

    public static implicit operator ShaderProperty(Float3 value)
        => new(value);

    public static implicit operator Float3(ShaderProperty value)
        => new(value.Value.X, value.Value.Y, value.Value.Z);

    public ShaderProperty(Float4 value)
    {
        Value = value;
        PropertyType = ShaderPropertyType.Vector4;
    }

    public static implicit operator ShaderProperty(Float4 value)
        => new(value);

    public static implicit operator Float4(ShaderProperty value)
        => value.Value;

    public ShaderProperty(Color value)
    {
        Value = new(value.R, value.G, value.B, value.A);
        PropertyType = ShaderPropertyType.Color;
    }

    public static implicit operator ShaderProperty(Color value)
        => new(value);

    public static implicit operator Color(ShaderProperty value)
        => new((float)value.Value.X, (float)value.Value.Y, (float)value.Value.Z, (float)value.Value.W);

    public ShaderProperty(Float4x4 value)
    {
        MatrixValue = value;
        PropertyType = ShaderPropertyType.Matrix;
    }

    public static implicit operator ShaderProperty(Float4x4 value)
        => new(value);

    public static implicit operator Float4x4(ShaderProperty value)
        => value.MatrixValue;

    public ShaderProperty(Texture2D value)
    {
        Texture2DValue = value;
        PropertyType = ShaderPropertyType.Texture2D;
    }

    public static implicit operator ShaderProperty(Texture2D value)
        => new(value);

    public static implicit operator Texture2D(ShaderProperty value)
        => value.Texture2DValue;

    public ShaderProperty(Texture3D value)
    {
        Texture3DValue = value;
        PropertyType = ShaderPropertyType.Texture3D;
    }

    public static implicit operator ShaderProperty(Texture3D value)
        => new(value);

    public static implicit operator Texture3D(ShaderProperty value)
        => value.Texture3DValue;

    public ShaderProperty(Texture2DArray value)
    {
        Texture2DArrayValue = value;
        PropertyType = ShaderPropertyType.Texture2DArray;
    }

    public static implicit operator ShaderProperty(Texture2DArray value)
        => new(value);

    public static implicit operator Texture2DArray(ShaderProperty value)
        => value.Texture2DArrayValue;

    public ShaderProperty(Cubemap value)
    {
        TextureCubeValue = value;
        PropertyType = ShaderPropertyType.TextureCube;
    }

    public static implicit operator ShaderProperty(Cubemap value)
        => new(value);

    public static implicit operator Cubemap(ShaderProperty value)
        => value.TextureCubeValue;
}
