// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;

using XEngine.Runtime;

namespace XEngine.GeometryBuilder;

/// <summary>
/// Echo <c>$type</c> aliases for the 0.1.0 "probuilder"-era names of this package's types. Scenes
/// and prefabs saved by 0.1.0 store <c>XEngine.ProBuilder.ProBuilderMesh</c> /
/// <c>XEngine.ProBuilder.ProBuilderShape</c> (bare or <c>, XEngine.ProBuilder.Runtime</c>-qualified);
/// both forms resolve here to the current <see cref="GeometryBuilderMesh"/> /
/// <see cref="GeometryBuilderShape"/> so old projects load without a rewrite.
/// </summary>
internal static class GeometryBuilderTypeRedirects
{
    [ModuleInitializer]
    [OnAssemblyLoad(Order = -1000)]
    internal static void Register()
    {
        Alias("XEngine.ProBuilder.ProBuilderMesh", typeof(GeometryBuilderMesh));
        Alias("XEngine.ProBuilder.ProBuilderShape", typeof(GeometryBuilderShape));
    }

    /// <summary>Registers both Echo forms of <paramref name="legacyFullName"/> for one current type.</summary>
    private static void Alias(string legacyFullName, Type target)
    {
        string targetName = target.FullName + ", " + target.Assembly.GetName().Name;
        RuntimeTypeRegistry.RegisterAlias(legacyFullName + ", XEngine.ProBuilder.Runtime", targetName);
        RuntimeTypeRegistry.RegisterAlias(legacyFullName, targetName);
    }
}
