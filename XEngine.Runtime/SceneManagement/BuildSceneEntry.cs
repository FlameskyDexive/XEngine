// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime.SceneManagement;

/// <summary>
/// Entry describing a scene registered in Build Settings (or resolved from the asset database).
/// </summary>
public readonly record struct BuildSceneEntry(int BuildIndex, string Path, string Name, Guid Guid);
