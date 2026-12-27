// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

namespace XEngine.PackageRegistry;

/// <summary>Project-owned packages must not be replaced by an Editor or CLI version change.</summary>
public static class EmbeddedPackage
{
    /// <summary>Recognizes explicit embed pins and packages discovered directly under Packages/.</summary>
    public static bool Exists(string packagesPath, string name, string? specifier)
        => specifier?.TrimStart().StartsWith("embed:", StringComparison.OrdinalIgnoreCase) == true
            || File.Exists(Path.Combine(packagesPath, name, "package.json"));
}
