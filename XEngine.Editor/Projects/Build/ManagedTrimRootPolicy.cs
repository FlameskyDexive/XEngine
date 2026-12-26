// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

using XEngine.Editor.Build.Android;
using XEngine.Editor.Projects.Scripting;

namespace XEngine.Editor.Build;

/// <summary>
/// Central policy deciding which managed assemblies actually need blanket trimmer rooting
/// (<c>&lt;TrimmerRootAssembly&gt;</c> / <c>preserve="all"</c>) versus which pure binding, codec,
/// physics, utility, or framework libraries should be trimmed freely by ILLink / ILC.
/// </summary>
internal static class ManagedTrimRootPolicy
{
    private static readonly string[] s_trimmablePrefixes =
    [
        "Silk.NET.",
        "Vortice.",
        "SharpGen.",
        "DotRecast.",
        "K4os.",
        "Magick.NET",
        "ImageMagick",
        "System.",
        "Microsoft.",
        "Newtonsoft.",
    ];

    private static readonly HashSet<string> s_trimmableExactNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "FFmpeg.AutoGen",
        "Jitter2",
        "Box2D.NET",
        "Unwrapper",
        "RectpackSharp",
        "StbImageSharp",
        "StbTrueTypeSharp",
        "Clay",
        "Scribe",
        "Quill",
        "Paper",
        "Vector",
        "Origami",
        "Photonic",
        "Rosetta",
        "mscorlib",
        "netstandard",
    };

    /// <summary>
    /// Returns <see langword="false"/> for pure native bindings, codecs, physics engines, math/UI
    /// helper libraries, and framework assemblies that never host reflection-discovered serialized
    /// user types. Excluding them from blanket <c>TrimmerRootAssembly</c> / <c>preserve="all"</c>
    /// allows ILLink and NativeAOT ILC to eliminate megabytes of unused Vulkan/physics/codec code.
    /// </summary>
    internal static bool ShouldRootAssembly(string? assemblyName)
    {
        if (string.IsNullOrWhiteSpace(assemblyName))
            return false;
        string trimmed = assemblyName.Trim();
        if (s_trimmableExactNames.Contains(trimmed))
            return false;
        for (int i = 0; i < s_trimmablePrefixes.Length; i++)
        {
            if (trimmed.StartsWith(s_trimmablePrefixes[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    /// <summary>
    /// NativeAOT builds emit exact <c>[DynamicDependency]</c> type roots in
    /// <c>XEnginePlayerRoots.Preserve()</c> for every serialized scene/prefab/asset type, so engine
    /// runtime assemblies (<c>XEngine.Runtime</c>, <c>Echo</c>, and built-in <c>XEngine.*</c>
    /// feature packages) must NOT be blanket-rooted via <c>&lt;TrimmerRootAssembly&gt;</c>. Only
    /// non-engine user game assemblies remain rooted for dynamic user-script reflection.
    /// </summary>
    internal static bool ShouldRootAssemblyForNativeAot(string? assemblyName)
    {
        if (!ShouldRootAssembly(assemblyName))
            return false;
        string trimmed = assemblyName!.Trim();
        if (trimmed.Equals("Echo", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("XEngine.Runtime", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("XEngine.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return true;
    }

    internal static bool IsFrameworkAssembly(string? assemblyName) =>
        !string.IsNullOrWhiteSpace(assemblyName) &&
        (assemblyName.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) ||
         assemblyName.Equals("netstandard", StringComparison.OrdinalIgnoreCase) ||
         assemblyName.Equals("System.Private.CoreLib", StringComparison.OrdinalIgnoreCase) ||
         assemblyName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
         assemblyName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Emits minimal, accurate <c>[DynamicDependency]</c> attributes for a collected player type
    /// root. Avoids putting <c>DynamicallyAccessedMemberTypes.All</c> on BCL types and open
    /// generic collections (<c>List`1</c>, <c>Dictionary`2</c>, <c>HashSet`1</c>), which would
    /// otherwise force NativeAOT ILC to instantiate tens of thousands of unused generic methods.
    /// </summary>
    internal static void AppendDynamicDependencyAttributes(
        StringBuilder source,
        string assemblyName,
        string typeName,
        IReadOnlyList<string> reasonSources,
        bool hasRootedNestedTypes = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        // DynamicDependencyAttribute(DynamicallyAccessedMemberTypes, typeName, assemblyName)
        // resolves CLR TypeName syntax ('+' for nested types) in both ILLink and NativeAOT ILC.
        string linkerType = JsonSerializer.Serialize(typeName);
        string asmLiteral = JsonSerializer.Serialize(assemblyName);

        if (IsFrameworkAssembly(assemblyName))
        {
            if (IsOpenGenericCollection(typeName))
            {
                source.Append("    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, ")
                    .Append(linkerType).Append(", ").Append(asmLiteral).AppendLine(")]");
                if (typeName.Equals("System.Collections.Generic.HashSet`1", StringComparison.Ordinal))
                {
                    source.Append("    [DynamicDependency(\"Add\", ").Append(linkerType).Append(", ").Append(asmLiteral).AppendLine(")]");
                    source.Append("    [DynamicDependency(\"Clear\", ").Append(linkerType).Append(", ").Append(asmLiteral).AppendLine(")]");
                }
                else if (typeName.Equals("System.Collections.Generic.Queue`1", StringComparison.Ordinal))
                {
                    source.Append("    [DynamicDependency(\"Enqueue\", ").Append(linkerType).Append(", ").Append(asmLiteral).AppendLine(")]");
                }
                else if (typeName.Equals("System.Collections.Generic.Stack`1", StringComparison.Ordinal))
                {
                    source.Append("    [DynamicDependency(\"Push\", ").Append(linkerType).Append(", ").Append(asmLiteral).AppendLine(")]");
                }
                else if (typeName.Equals("System.Collections.Generic.LinkedList`1", StringComparison.Ordinal))
                {
                    source.Append("    [DynamicDependency(\"AddLast\", ").Append(linkerType).Append(", ").Append(asmLiteral).AppendLine(")]");
                }
                return;
            }

            source.Append("    [DynamicDependency(DynamicallyAccessedMemberTypes.None, ")
                .Append(linkerType).Append(", ").Append(asmLiteral).AppendLine(")]");
            return;
        }

        string memberExpr = ResolveMemberExpression(reasonSources, hasRootedNestedTypes);
        source.Append("    [DynamicDependency(").Append(memberExpr).Append(", ")
            .Append(linkerType).Append(", ").Append(asmLiteral).AppendLine(")]");
    }

    /// <summary>
    /// Collects every enclosing type (<c>AssemblyName\0Outer</c>, <c>AssemblyName\0Outer+Middle</c>)
    /// that owns a nested root in <paramref name="roots"/> so NativeAOT preserves the nested-type
    /// metadata edge required by <c>Type.GetType("Outer+Middle+Inner, Asm")</c>.
    /// </summary>
    internal static HashSet<string> CollectEnclosingNestedRootKeys(IEnumerable<(string AssemblyName, string TypeName)> roots)
    {
        var enclosing = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string assemblyName, string typeName) in roots)
        {
            int plus = typeName.IndexOf('+');
            while (plus > 0)
            {
                enclosing.Add(assemblyName + "\0" + typeName[..plus]);
                plus = typeName.IndexOf('+', plus + 1);
            }
        }
        return enclosing;
    }

    internal static IEnumerable<(string AssemblyName, string TypeName)> EnumerateKeys(
        IReadOnlyList<AndroidManagedTypeRoot> types)
    {
        for (int i = 0; i < types.Count; i++)
            yield return (types[i].AssemblyName, types[i].TypeName);
    }

    private static bool IsOpenGenericCollection(string typeName) =>
        typeName.Equals("System.Collections.Generic.List`1", StringComparison.Ordinal) ||
        typeName.Equals("System.Collections.Generic.Dictionary`2", StringComparison.Ordinal) ||
        typeName.Equals("System.Collections.Generic.HashSet`1", StringComparison.Ordinal) ||
        typeName.Equals("System.Collections.Generic.Queue`1", StringComparison.Ordinal) ||
        typeName.Equals("System.Collections.Generic.Stack`1", StringComparison.Ordinal) ||
        typeName.Equals("System.Collections.Generic.LinkedList`1", StringComparison.Ordinal) ||
        typeName.Equals("System.Collections.Generic.SortedDictionary`2", StringComparison.Ordinal) ||
        typeName.Equals("System.Collections.Generic.SortedSet`1", StringComparison.Ordinal);

    private static string ResolveMemberExpression(IReadOnlyList<string> reasonSources, bool hasRootedNestedTypes)
    {
        bool preserveAll = false;
        bool needsSerializedMembers = false;
        bool needsSerializeIfMembers = false;
        bool needsLifecycleMethods = false;
        bool needsPublicParamlessCtor = false;

        for (int i = 0; i < reasonSources.Count; i++)
        {
            string s = reasonSources[i];
            if (s.Equals("preserve-attribute", StringComparison.Ordinal))
            {
                preserveAll = true;
                break;
            }
            if (s.Equals("serialize-if", StringComparison.Ordinal))
            {
                needsSerializeIfMembers = true;
            }
            else if (s.Equals("script-lifecycle-attribute", StringComparison.Ordinal))
            {
                needsLifecycleMethods = true;
            }
            else if (s.Equals("mesh-feature-registry", StringComparison.Ordinal) ||
                     s.Equals("require-component", StringComparison.Ordinal))
            {
                needsPublicParamlessCtor = true;
            }
            else
            {
                needsSerializedMembers = true;
            }
        }

        if (preserveAll)
            return "DynamicallyAccessedMemberTypes.All";

        var flags = new List<string>(8);
        if (needsSerializedMembers)
        {
            flags.Add("DynamicallyAccessedMemberTypes.PublicConstructors");
            flags.Add("DynamicallyAccessedMemberTypes.NonPublicConstructors");
            flags.Add("DynamicallyAccessedMemberTypes.PublicFields");
            flags.Add("DynamicallyAccessedMemberTypes.NonPublicFields");
        }
        else if (needsPublicParamlessCtor)
        {
            flags.Add("DynamicallyAccessedMemberTypes.PublicParameterlessConstructor");
        }

        if (needsSerializeIfMembers)
        {
            flags.Add("DynamicallyAccessedMemberTypes.PublicProperties");
            flags.Add("DynamicallyAccessedMemberTypes.NonPublicProperties");
            flags.Add("DynamicallyAccessedMemberTypes.PublicMethods");
            flags.Add("DynamicallyAccessedMemberTypes.NonPublicMethods");
        }
        else if (needsLifecycleMethods)
        {
            flags.Add("DynamicallyAccessedMemberTypes.PublicMethods");
            flags.Add("DynamicallyAccessedMemberTypes.NonPublicMethods");
        }

        if (flags.Count == 0)
        {
            flags.Add("DynamicallyAccessedMemberTypes.PublicConstructors");
            flags.Add("DynamicallyAccessedMemberTypes.NonPublicConstructors");
            flags.Add("DynamicallyAccessedMemberTypes.PublicFields");
            flags.Add("DynamicallyAccessedMemberTypes.NonPublicFields");
        }

        if (hasRootedNestedTypes)
        {
            flags.Add("DynamicallyAccessedMemberTypes.PublicNestedTypes");
            flags.Add("DynamicallyAccessedMemberTypes.NonPublicNestedTypes");
        }

        return string.Join(" | ", flags);
    }

    internal const string DesktopRootsSourceFileName = "XEngine.Desktop.PlayerRoots.g.cs";

    /// <summary>
    /// Collects exact serialized and dynamic-registry CLR type roots for a Desktop Player build
    /// (CoreCLR trimmed or NativeAOT) using the shared Echo/MetadataLoadContext analyzer.
    /// </summary>
    internal static AndroidManagedTypeRootCollection CollectDesktopTypeRoots(
        AssetCollector.CollectionResult assets,
        string engineDir,
        IReadOnlyList<ScriptCompiler.BuildAssembly> userAssemblies,
        string? runtimePayloadDir = null)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentException.ThrowIfNullOrWhiteSpace(engineDir);
        ArgumentNullException.ThrowIfNull(userAssemblies);

        string runtimeDir = !string.IsNullOrWhiteSpace(runtimePayloadDir) && Directory.Exists(runtimePayloadDir)
            ? runtimePayloadDir
            : engineDir;

        var inputs = new List<AndroidManagedAssemblyInput>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddAssembly(string path, string role)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return;
            string name = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
                return;
            inputs.Add(new AndroidManagedAssemblyInput(name, Path.GetFullPath(path), role, "desktop"));
        }

        AddAssembly(Path.Combine(runtimeDir, "XEngine.Runtime.dll"), "engine-runtime");
        string[] vendored = ["Vector", "Scribe", "Quill", "Paper", "Echo", "Clay", "Unwrapper"];
        for (int i = 0; i < vendored.Length; i++)
            AddAssembly(Path.Combine(runtimeDir, vendored[i] + ".dll"), "engine-runtime");

        foreach (string dll in Directory.EnumerateFiles(runtimeDir, "*.dll", SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileNameWithoutExtension(dll);
            if (name.StartsWith("Silk.NET.", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Jitter2", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Box2D.NET", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("StbImageSharp", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("K4os.Compression.LZ4", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("RectpackSharp", StringComparison.OrdinalIgnoreCase))
            {
                AddAssembly(dll, "engine-runtime");
            }
        }

        for (int i = 0; i < userAssemblies.Count; i++)
            AddAssembly(userAssemblies[i].DllPath, "user-script");

        var dependencies = new AndroidManagedDependencyCollection(inputs, Array.Empty<AndroidManagedAssemblyExclusion>());
        return AndroidManagedTypeRootCollector.Collect(assets, dependencies);
    }

    /// <summary>
    /// Emits <c>XEngine.Desktop.PlayerRoots.g.cs</c> with <c>[DynamicDependency]</c> attributes and
    /// <c>RuntimeTypeRegistry.ConfigureGenerated(...)</c> so Echo deserialization and dynamic
    /// component lookup work reliably under Desktop trimming and NativeAOT.
    /// </summary>
    internal static string CreateDesktopRootsSource(AndroidManagedTypeRootCollection collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        var source = new StringBuilder();
        source.AppendLine("// <auto-generated />");
        source.AppendLine("#nullable enable");
        source.AppendLine();
        source.AppendLine("using System.Diagnostics.CodeAnalysis;");
        source.AppendLine();
        source.AppendLine("namespace XEngine.Generated.Desktop;");
        source.AppendLine();
        source.AppendLine("internal static class XEnginePlayerRoots");
        source.AppendLine("{");
        var enclosingKeys = CollectEnclosingNestedRootKeys(EnumerateKeys(collection.Types));
        for (int i = 0; i < collection.Types.Count; i++)
        {
            AndroidManagedTypeRoot root = collection.Types[i];
            var reasons = new string[root.Reasons.Count];
            for (int r = 0; r < root.Reasons.Count; r++)
                reasons[r] = root.Reasons[r].Source;
            bool hasNested = enclosingKeys.Contains(root.AssemblyName + "\0" + root.TypeName);
            AppendDynamicDependencyAttributes(source, root.AssemblyName, root.TypeName, reasons, hasNested);
        }
        source.AppendLine("    internal static void Preserve()");
        source.AppendLine("    {");
        if (collection.Types.Count == 0)
        {
            source.AppendLine("        global::XEngine.Runtime.RuntimeTypeRegistry.ConfigureGenerated();");
        }
        else
        {
            source.AppendLine("        global::XEngine.Runtime.RuntimeTypeRegistry.ConfigureGenerated(");
            for (int i = 0; i < collection.Types.Count; i++)
            {
                AndroidManagedTypeRoot root = collection.Types[i];
                source.Append("            ");
                source.Append(JsonSerializer.Serialize(root.TypeName + ", " + root.AssemblyName));
                source.AppendLine(i + 1 == collection.Types.Count ? ");" : ",");
            }
        }
        source.AppendLine("    }");
        source.AppendLine("}");
        return source.ToString();
    }
}
