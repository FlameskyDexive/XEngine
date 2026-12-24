// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;

namespace XEngine.Echo.Formatters;

internal sealed class CollectionFormat : ISerializationFormat
{
    private static readonly ConcurrentDictionary<Type, MethodInfo> _addMethodCache = new();

    internal static void ClearCache() => _addMethodCache.Clear();

    private static MethodInfo GetAddMethod(Type collectionType, Type elementType) =>
        _addMethodCache.GetOrAdd(collectionType, t =>
            t.GetMethod("Add", [elementType])
            ?? typeof(ICollection<>).MakeGenericType(elementType).GetMethod("Add", [elementType])
            ?? throw new InvalidOperationException($"Add({elementType}) method not found on collection type: {t}"));
    public bool CanHandle(Type type)
        => type.IsGenericType
        && typeof(IEnumerable).IsAssignableFrom(type)
        && type.GetInterface("ICollection`1") != null
        && !typeof(IDictionary).IsAssignableFrom(type);

    public EchoObject Serialize(Type? targetType, object value, SerializationContext context)
    {
        var reference = CollectionReferences.TryWriteReference(value, context, out int id);
        if (reference != null) return reference;

        var elementType = targetType!.GetGenericArguments()[0];
        var enumerable = (IEnumerable)value;
        List<EchoObject> tags = new();
        foreach (var item in enumerable)
            tags.Add(Serializer.Serialize(elementType, item, context));
        return CollectionReferences.WrapListBody(new EchoObject(tags), id);
    }

    public object? Deserialize(EchoObject value, Type targetType, SerializationContext context)
    {
        if (CollectionReferences.TryReadReference(value, context, out var existing))
            return existing;

        Type elementType = targetType.GetGenericArguments()[0];

        // Mutable collection with a parameterless ctor: create it and register it first so a self
        // reference resolves, then fill it via Add.
        if (targetType.GetConstructor(Type.EmptyTypes) != null)
        {
            object collection = Activator.CreateInstance(targetType)!;
            CollectionReferences.Register(value, collection, context);

            if (collection is IList list)
            {
                foreach (var tag in CollectionReferences.ListItems(value))
                    list.Add(Serializer.Deserialize(tag, elementType, context));
            }
            else
            {
                MethodInfo addMethod = GetAddMethod(targetType, elementType);
                object?[] args = new object?[1];
                foreach (var tag in CollectionReferences.ListItems(value))
                {
                    args[0] = Serializer.Deserialize(tag, elementType, context);
                    addMethod.Invoke(collection, args);
                }
            }
            return collection;
        }

        // No parameterless ctor (e.g. ReadOnlyCollection<T>): build the items, then construct from them
        // via a single-argument constructor that takes the item list.
        var items = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType))!;
        foreach (var tag in CollectionReferences.ListItems(value))
            items.Add(Serializer.Deserialize(tag, elementType, context));

        var built = ConstructFromItems(targetType, items)
            ?? throw new InvalidOperationException($"No usable constructor to build {targetType} from its items");
        CollectionReferences.Register(value, built, context);
        return built;
    }

    private static object? ConstructFromItems(Type targetType, IList items)
    {
        foreach (var ctor in targetType.GetConstructors())
        {
            var ps = ctor.GetParameters();
            if (ps.Length == 1 && ps[0].ParameterType.IsInstanceOfType(items))
                return ctor.Invoke(new object[] { items });
        }
        return null;
    }
}
