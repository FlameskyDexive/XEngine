// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Echo;
using XEngine.Runtime;

namespace XEngine.Animation;

/// <summary>A single state behaviour component and its serialized field payload.</summary>
public sealed class StateMachineBehaviourSlot
{
    /// <summary>Stable identity used by editor callbacks and clipboard operations.</summary>
    public string Id = Guid.NewGuid().ToString("N");

    /// <summary>Assembly-qualified or legacy full type name. Missing types remain loadable.</summary>
    public string TypeName = string.Empty;

    /// <summary>Echo field data is retained without resolving or instantiating the behaviour type.</summary>
    public EchoObject? Fields;

    /// <summary>Asset references embedded in <see cref="Fields"/>, tracked by import and build.</summary>
    public List<StateMachineBehaviourAssetDependency> Dependencies = new();

    /// <summary>Creates a slot from the current default values of a loaded behaviour type.</summary>
    public static StateMachineBehaviourSlot Create(string typeName)
    {
        Type? type = RuntimeUtils.FindType(typeName);
        if (type == null || type.IsAbstract || !typeof(StateMachineBehaviour).IsAssignableFrom(type))
            return new StateMachineBehaviourSlot { TypeName = typeName ?? string.Empty };

        string identity = type.AssemblyQualifiedName ?? type.FullName ?? typeName;
        try
        {
            if (Activator.CreateInstance(type) is StateMachineBehaviour behaviour)
                return Capture(behaviour);
        }
        catch
        {
            // A behaviour without a usable public parameterless constructor remains a valid slot;
            // runtime creation follows the same rule and leaves its script unresolved.
        }

        return new StateMachineBehaviourSlot { TypeName = identity };
    }

    /// <summary>Captures one already-created behaviour using an isolated Echo/dependency context.</summary>
    public static StateMachineBehaviourSlot Capture(StateMachineBehaviour behaviour)
    {
        ArgumentNullException.ThrowIfNull(behaviour);
        Type type = behaviour.GetType();
        var context = new DependencySerializationContext();
        EchoObject fields = Serializer.Serialize(type, behaviour, context);
        var dependencies = new List<StateMachineBehaviourAssetDependency>(context.Dependencies.Count);
        foreach (DependencySerializationContext.Dependency dependency in context.Dependencies)
            dependencies.Add(new StateMachineBehaviourAssetDependency
            {
                AssetId = dependency.Guid,
                Role = dependency.Role,
            });
        dependencies.Sort(static (left, right) =>
        {
            int guid = left.AssetId.CompareTo(right.AssetId);
            return guid != 0 ? guid : string.CompareOrdinal(left.Role, right.Role);
        });

        return new StateMachineBehaviourSlot
        {
            TypeName = type.AssemblyQualifiedName ?? type.FullName ?? type.Name,
            Fields = fields,
            Dependencies = dependencies,
        };
    }
}

/// <summary>A typed asset edge referenced by one behaviour payload.</summary>
public sealed class StateMachineBehaviourAssetDependency
{
    public Guid AssetId;
    public string Role = string.Empty;
}

internal static class StateMachineBehaviourSlotSerialization
{
    private static readonly ISerializationFormat s_format = new SlotFormat();

    [ModuleInitializer]
    internal static void RegisterFormat()
        => Serializer.RegisterFormat(s_format);

    private sealed class SlotFormat : ISerializationFormat
    {
        public bool CanHandle(Type type) => type == typeof(StateMachineBehaviourSlot);

        public EchoObject Serialize(Type? targetType, object value, SerializationContext context)
        {
            var slot = (StateMachineBehaviourSlot)value;
            Track(slot.Dependencies, context);

            var result = EchoObject.NewCompound();
            result["Id"] = new EchoObject(slot.Id ?? string.Empty);
            result["TypeName"] = new EchoObject(slot.TypeName ?? string.Empty);
            result["Fields"] = slot.Fields?.Clone() ?? new EchoObject(EchoType.Null, null);
            result["Dependencies"] = Serializer.Serialize(
                typeof(List<StateMachineBehaviourAssetDependency>),
                slot.Dependencies ?? new List<StateMachineBehaviourAssetDependency>(), context);
            return result;
        }

        public object? Deserialize(EchoObject value, Type targetType, SerializationContext context)
        {
            // Legacy AnimatorController.State.Behaviours entries were plain strings. Echo strips
            // both compact Auto/Aggressive string envelopes before this formatter is called.
            if (value.TagType == EchoType.String)
                return new StateMachineBehaviourSlot { TypeName = value.StringValue };
            if (value.TagType != EchoType.Compound)
                throw new InvalidOperationException("Animator behaviour slot must be a string or compound.");

            string id = ReadString(value, "Id", context);
            string typeName = ReadString(value, "TypeName", context);
            var slot = new StateMachineBehaviourSlot
            {
                Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id,
                TypeName = typeName,
            };

            if (value.TryGet("Fields", out EchoObject? fields) && fields.TagType != EchoType.Null)
                slot.Fields = fields.Clone();
            if (value.TryGet("Dependencies", out EchoObject? dependencies)
                && dependencies.TagType != EchoType.Null)
            {
                slot.Dependencies = Serializer.Deserialize<List<StateMachineBehaviourAssetDependency>>(
                    dependencies, context) ?? new List<StateMachineBehaviourAssetDependency>();
            }
            Track(slot.Dependencies, context);
            return slot;
        }

        private static string ReadString(EchoObject value, string name, SerializationContext context)
        {
            if (!value.TryGet(name, out EchoObject? field) || field.TagType == EchoType.Null)
                return string.Empty;
            return Serializer.Deserialize<string>(field, context) ?? string.Empty;
        }

        private static void Track(List<StateMachineBehaviourAssetDependency>? dependencies, SerializationContext context)
        {
            if (context is not DependencySerializationContext tracker || dependencies == null) return;
            for (int i = 0; i < dependencies.Count; i++)
            {
                StateMachineBehaviourAssetDependency? dependency = dependencies[i];
                if (dependency == null || dependency.AssetId == Guid.Empty || string.IsNullOrWhiteSpace(dependency.Role))
                    continue;
                tracker.Dependencies.Add(new DependencySerializationContext.Dependency(
                    dependency.AssetId, dependency.Role));
            }
        }
    }
}
