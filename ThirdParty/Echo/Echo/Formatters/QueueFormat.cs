// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;

namespace XEngine.Echo.Formatters;

internal sealed class QueueFormat : ISerializationFormat
{
    private static readonly ConcurrentDictionary<Type, MethodInfo> _enqueueCache = new();

    internal static void ClearCache() => _enqueueCache.Clear();

    private static MethodInfo GetEnqueueMethod(Type queueType, Type elementType) =>
        _enqueueCache.GetOrAdd(queueType, t =>
            t.GetMethod("Enqueue", [elementType])
            ?? throw new InvalidOperationException($"Enqueue({elementType}) method not found on type: {t}"));
    public bool CanHandle(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Queue<>);

    public EchoObject Serialize(Type? targetType, object value, SerializationContext context)
    {
        var reference = CollectionReferences.TryWriteReference(value, context, out int id);
        if (reference != null) return reference;

        var elementType = targetType!.GetGenericArguments()[0];
        var queue = value as IEnumerable ?? throw new InvalidOperationException("Expected Queue type");

        List<EchoObject> tags = new();
        foreach (var item in queue)
            tags.Add(Serializer.Serialize(elementType, item, context));

        return CollectionReferences.WrapListBody(new EchoObject(tags), id);
    }

    public object? Deserialize(EchoObject value, Type targetType, SerializationContext context)
    {
        if (CollectionReferences.TryReadReference(value, context, out var existing))
            return existing;

        Type elementType = targetType.GetGenericArguments()[0];

        object queue = Activator.CreateInstance(targetType)
            ?? throw new InvalidOperationException($"Failed to create instance of type: {targetType}");
        CollectionReferences.Register(value, queue, context);

        MethodInfo enqueue = GetEnqueueMethod(targetType, elementType);
        object?[] args = new object?[1];
        foreach (var tag in CollectionReferences.ListItems(value))
        {
            args[0] = Serializer.Deserialize(tag, elementType, context);
            enqueue.Invoke(queue, args);
        }

        return queue;
    }
}
