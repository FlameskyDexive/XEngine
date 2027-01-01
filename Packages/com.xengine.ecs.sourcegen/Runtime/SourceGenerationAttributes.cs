using System;

namespace XEngine.Ecs.SourceGen;

[AttributeUsage(AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
public sealed class GenerateComponentAttribute : Attribute { }

[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class GenerateSystemAttribute : Attribute { }

[AttributeUsage(AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
public sealed class GenerateAspectAttribute : Attribute { }

public static class SourceGenerationContract
{
    public const int Version = 1;
}
