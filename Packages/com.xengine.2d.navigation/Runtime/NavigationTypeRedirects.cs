// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Runtime.CompilerServices;

namespace XEngine.Runtime;

internal static class NavigationTypeRedirects
{
    [ModuleInitializer]
    [OnAssemblyLoad(Order = -1000)]
    internal static void Register()
    {
        const string oldName = "XEngine.Tilemaps.NavMeshAgent2D";
        var type = typeof(NavMeshAgent2D);
        string target = type.FullName + ", " + type.Assembly.GetName().Name;
        RuntimeTypeRegistry.RegisterAlias(oldName + ", XEngine.2D.Tilemap.Runtime", target);
        RuntimeTypeRegistry.RegisterAlias(oldName, target);
    }
}
