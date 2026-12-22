// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

public partial class PropertyState
{
    /// <summary>Store sRGB input as a linear instance color, preserving alpha.
    /// Unlike SetColor (raw), this explicitly requests conversion at the setter;
    /// shader material metadata never converts instance properties a second time.</summary>
    public void SetSrgbColor(string name, Color value)
    {
        Color decoded = MaterialColorConversion.DecodeSrgb(value);
        if (!_vectors4.ContainsKey(name) && _colors.TryGetValue(name, out Color existing) && existing.Equals(decoded))
            return;
        InvalidateBatchHash();
        _vectors4.Remove(name);
        _colors[name] = decoded;
    }

    // Only call on the rented, command-owned MATERIAL snapshot. Keep authored
    // state raw and normalize before backends overlay the per-instance state.
    [HotPath]
    internal void ApplyMaterialColorEncoding(Shader shader)
    {
        ShaderProperty[] declarations = shader.SrgbMaterialProperties;
        for (int i = 0; i < declarations.Length; i++)
        {
            ShaderProperty property = declarations[i];
            string name = property.Name;
            Color authored;
            if (_vectors4.TryGetValue(name, out Float4 vector))
                authored = new Color(vector.X, vector.Y, vector.Z, vector.W);
            else if (!_colors.TryGetValue(name, out authored))
                authored = new Color(property.Value.X, property.Value.Y, property.Value.Z, property.Value.W);
            _vectors4.Remove(name);
            _colors[name] = MaterialColorConversion.DecodeSrgb(authored);
        }
    }
}
