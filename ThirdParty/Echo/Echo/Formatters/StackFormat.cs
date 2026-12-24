// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;

namespace XEngine.Echo.Formatters;

internal sealed class StackFormat : ISerializationFormat
{
    private static readonly ConcurrentDictionary<Type, MethodInfo> _pushCache = new();

    internal static void ClearCache() => _pushCache.Clear();

    private static MethodInfo GetPushMethod(Type stackType, Type elementType) =>
        _pushCache.GetOrAdd(stackType, t =>
            t.GetMethod("Push", [elementType])
            ?? throw new InvalidOperationException($"Push({elementType}) method not found on type: {t}"));
    public bool CanHandle(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Stack<>);

    public EchoObject Serialize(Type? targetType, object value, SerializationContext context)
    {
        var reference = CollectionReferences.TryWriteReference(value, context, out int id);
        if (reference != null) return reference;

        var elementType = targetType!.GetGenericArguments()[0];
        var stack = (IEnumerable)value;
        List<EchoObject> tags = new();

        // Convert stack to array to preserve order
        var array = stack.Cast<object>().ToArray();
        // Serialize in reverse order so we can maintain order when deserializing
        for (int i = array.Length - 1; i >= 0; i--)
        {
            tags.Add(Serializer.Serialize(elementType, array[i], context));
        }

        return CollectionReferences.WrapListBody(new EchoObject(tags), id);
    }

    public object? Deserialize(EchoObject value, Type targetType, SerializationContext context)
    {
        if (CollectionReferences.TryReadReference(value, context, out var existing))
            return existing;

        Type elementType = targetType.GetGenericArguments()[0];
        object stack = Activator.CreateInstance(targetType)
            ?? throw new InvalidOperationException($"Failed to create instance of type: {targetType}");
        CollectionReferences.Register(value, stack, context);

        // Process elements in order - they were serialized in reverse,
        // so this will maintain proper order
        MethodInfo push = GetPushMethod(targetType, elementType);
        object?[] args = new object?[1];
        foreach (var tag in CollectionReferences.ListItems(value))
        {
            args[0] = Serializer.Deserialize(tag, elementType, context);
            push.Invoke(stack, args);
        }

        return stack;
    }
}
