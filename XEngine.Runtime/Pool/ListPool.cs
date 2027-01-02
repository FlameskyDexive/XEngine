// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;

namespace XEngine.Pool;

/// <summary>Static pool of reusable <see cref="List{T}"/> instances.</summary>
/// <typeparam name="T">List element type.</typeparam>
public class ListPool<T> : CollectionPool<List<T>, T>
{
}
