// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Build;

/// <summary>Base interface for ordered build pipeline callbacks (lowest <see cref="CallbackOrder"/> runs first).</summary>
public interface IOrderedCallback
{
    int CallbackOrder { get; }
}

/// <summary>
/// Exception thrown by any build callback to cleanly abort the current build with an explicit error.
/// </summary>
public sealed class BuildFailedException : Exception
{
    public BuildFailedException(string message) : base(message) { }
    public BuildFailedException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>Runs before a player build starts.</summary>
public interface IPreprocessBuildWithReport : IOrderedCallback
{
    void OnPreprocessBuild(BuildReport report);
}

/// <summary>Runs after a player build completes successfully.</summary>
public interface IPostprocessBuildWithReport : IOrderedCallback
{
    void OnPostprocessBuild(BuildReport report);
}

/// <summary>Runs on each build-only scene copy (after <c>EditorOnly</c> stripping) prior to asset packaging.</summary>
public interface IProcessSceneWithReport : IOrderedCallback
{
    void OnProcessScene(Scene scene, BuildReport report);
}

/// <summary>Metadata describing one graphics shader pass being evaluated for build stripping.</summary>
public readonly record struct ShaderSnippetData(
    Guid ShaderAssetGuid,
    string ShaderName,
    string PassName,
    string PassStableId,
    string Backend);

/// <summary>Mutable variant descriptor handed to <see cref="IPreprocessShaders"/> and <see cref="IPreprocessComputeShaders"/>.</summary>
public sealed class ShaderCompilerData
{
    public string CanonicalKeywordSet { get; init; } = string.Empty;
    public IReadOnlyList<string> Keywords { get; init; } = Array.Empty<string>();
    public string PassStableId { get; init; } = string.Empty;
    public string Backend { get; init; } = string.Empty;
    public IReadOnlyList<string> Reasons { get; init; } = Array.Empty<string>();

    public bool HasKeyword(string keyword)
    {
        for (int i = 0; i < Keywords.Count; i++)
            if (string.Equals(Keywords[i], keyword, StringComparison.Ordinal))
                return true;
        return false;
    }
}

/// <summary>Allows project scripts and packages to strip unwanted graphics shader variants during builds.</summary>
public interface IPreprocessShaders : IOrderedCallback
{
    void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data);
}

/// <summary>Allows project scripts and packages to strip unwanted compute shader kernel variants during builds.</summary>
public interface IPreprocessComputeShaders : IOrderedCallback
{
    void OnProcessComputeShader(Shader shader, string kernelName, IList<ShaderCompilerData> data);
}

/// <summary>Options flags passed to <see cref="IFilterBuildAssemblies"/>.</summary>
[Flags]
public enum BuildAssemblyFilterOptions
{
    None = 0,
    Development = 1 << 0,
    StripEngineCode = 1 << 1,
}

/// <summary>Allows project scripts and packages to exclude assemblies from a player build.</summary>
public interface IFilterBuildAssemblies : IOrderedCallback
{
    string[] OnFilterAssemblies(BuildAssemblyFilterOptions options, string[] assemblies);
}

/// <summary>Runs after player script assemblies are compiled and staged for a build.</summary>
public interface IPostBuildPlayerScriptDLLs : IOrderedCallback
{
    void OnPostBuildPlayerScriptDLLs(BuildReport report);
}

/// <summary>Runs after Android project files (Manifest, Gradle/MSBuild, resources) are materialized, before APK/AAB packaging.</summary>
public interface IPostGenerateAndroidProject : IOrderedCallback
{
    void OnPostGenerateAndroidProject(string projectDirectory, BuildReport report);
}

/// <summary>Runs after iOS project files (<c>Info.plist</c>, <c>.csproj</c>) are materialized, before app build/signing.</summary>
public interface IPostGenerateIosProject : IOrderedCallback
{
    void OnPostGenerateIosProject(string projectDirectory, BuildReport report);
}

/// <summary>Runs after Web/MiniGame host project files are materialized, before publish/packaging.</summary>
public interface IPostGenerateWebProject : IOrderedCallback
{
    void OnPostGenerateWebProject(string projectDirectory, BuildReport report);
}

/// <summary>Marks a static method to run after a player build completes. Signature: <c>(BuildTarget, string)</c> or <c>(BuildReport)</c>.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class PostProcessBuildAttribute : Attribute
{
    public int CallbackOrder { get; }
    public PostProcessBuildAttribute(int callbackOrder = 0) => CallbackOrder = callbackOrder;
}

/// <summary>Marks a static method to run while processing each scene during a build. Signature: <c>()</c> or <c>(Scene, BuildReport)</c>.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class PostProcessSceneAttribute : Attribute
{
    public int CallbackOrder { get; }
    public PostProcessSceneAttribute(int callbackOrder = 0) => CallbackOrder = callbackOrder;
}

/// <summary>
/// Central ordered discovery and invocation engine for all build pipeline callbacks.
/// Automatically purges collectible script-assembly references on <see cref="OnAssemblyUnloadAttribute"/>
/// so hot-reload never leaks an <see cref="AssemblyLoadContext"/>.
/// </summary>
public static class BuildCallbackDispatcher
{
    private static readonly object s_gate = new();
    private static readonly List<IOrderedCallback> s_registered = new();
    private static bool s_scanLoadedAssemblies = true;

    /// <summary>
    /// Controls whether <see cref="AppDomain.CurrentDomain"/> assemblies are scanned in addition to
    /// explicitly registered callbacks (useful for isolated tests).
    /// </summary>
    internal static bool ScanLoadedAssemblies
    {
        get { lock (s_gate) return s_scanLoadedAssemblies; }
        set { lock (s_gate) s_scanLoadedAssemblies = value; }
    }

    public static void Register(IOrderedCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (s_gate)
        {
            if (!s_registered.Contains(callback))
                s_registered.Add(callback);
        }
    }

    public static void Unregister(IOrderedCallback callback)
    {
        if (callback == null) return;
        lock (s_gate)
            s_registered.Remove(callback);
    }

    [OnAssemblyUnload]
    internal static void ClearCollectibleForReload()
    {
        lock (s_gate)
        {
            for (int i = s_registered.Count - 1; i >= 0; i--)
            {
                AssemblyLoadContext? alc = AssemblyLoadContext.GetLoadContext(s_registered[i].GetType().Assembly);
                if (alc != null && alc.IsCollectible)
                    s_registered.RemoveAt(i);
            }
        }
    }

    public static List<T> Discover<T>() where T : class, IOrderedCallback
    {
        var result = new List<T>();
        var seenTypes = new HashSet<Type>();

        lock (s_gate)
        {
            for (int i = 0; i < s_registered.Count; i++)
            {
                if (s_registered[i] is T typed)
                {
                    result.Add(typed);
                    seenTypes.Add(typed.GetType());
                }
            }
            if (!s_scanLoadedAssemblies)
            {
                result.Sort(static (a, b) => a.CallbackOrder.CompareTo(b.CallbackOrder));
                return result;
            }
        }

        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.IsDynamic) continue;
            Type[] types;
            try { types = asm.GetTypes(); }
            catch { continue; }
            for (int i = 0; i < types.Length; i++)
            {
                Type t = types[i];
                if (t.IsAbstract || t.IsInterface || t.ContainsGenericParameters) continue;
                if (!typeof(T).IsAssignableFrom(t) || !seenTypes.Add(t)) continue;
                try
                {
                    if (t.GetConstructor(Type.EmptyTypes) != null && Activator.CreateInstance(t) is T inst)
                        result.Add(inst);
                }
                catch { }
            }
        }

        result.Sort(static (a, b) =>
        {
            int cmp = a.CallbackOrder.CompareTo(b.CallbackOrder);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.GetType().FullName, b.GetType().FullName);
        });
        return result;
    }

    public static void RunPreprocessBuild(BuildReport report, CancellationToken cancellation = default)
    {
        List<IPreprocessBuildWithReport> hooks = Discover<IPreprocessBuildWithReport>();
        for (int i = 0; i < hooks.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            hooks[i].OnPreprocessBuild(report);
        }
    }

    public static void RunPostprocessBuild(BuildReport report, CancellationToken cancellation = default)
    {
        List<IPostprocessBuildWithReport> hooks = Discover<IPostprocessBuildWithReport>();
        for (int i = 0; i < hooks.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            hooks[i].OnPostprocessBuild(report);
        }

        // Static [PostProcessBuild] attribute methods
        if (ScanLoadedAssemblies)
        {
            List<(int Order, MethodInfo Method)> methods = DiscoverAttributedStaticMethods<PostProcessBuildAttribute>(
                static attr => attr.CallbackOrder);
            for (int i = 0; i < methods.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                MethodInfo m = methods[i].Method;
                ParameterInfo[] ps = m.GetParameters();
                try
                {
                    if (ps.Length == 2 && ps[0].ParameterType == typeof(BuildTarget) && ps[1].ParameterType == typeof(string))
                        m.Invoke(null, [report.Summary.Target, report.Summary.OutputPath]);
                    else if (ps.Length == 1 && ps[0].ParameterType == typeof(BuildReport))
                        m.Invoke(null, [report]);
                }
                catch (TargetInvocationException tie) when (tie.InnerException != null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                }
            }
        }
    }

    public static void RunProcessScene(Scene scene, BuildReport report, CancellationToken cancellation = default)
    {
        List<IProcessSceneWithReport> hooks = Discover<IProcessSceneWithReport>();
        for (int i = 0; i < hooks.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            hooks[i].OnProcessScene(scene, report);
        }

        if (ScanLoadedAssemblies)
        {
            List<(int Order, MethodInfo Method)> methods = DiscoverAttributedStaticMethods<PostProcessSceneAttribute>(
                static attr => attr.CallbackOrder);
            for (int i = 0; i < methods.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                MethodInfo m = methods[i].Method;
                ParameterInfo[] ps = m.GetParameters();
                try
                {
                    if (ps.Length == 0)
                        m.Invoke(null, null);
                    else if (ps.Length == 2 && ps[0].ParameterType == typeof(Scene) && ps[1].ParameterType == typeof(BuildReport))
                        m.Invoke(null, [scene, report]);
                }
                catch (TargetInvocationException tie) when (tie.InnerException != null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                }
            }
        }
    }

    public static int RunPreprocessShaders(
        Shader shader,
        ShaderSnippetData snippet,
        IList<ShaderCompilerData> variants,
        BuildReport? report = null)
    {
        int before = variants.Count;
        List<IPreprocessShaders> hooks = Discover<IPreprocessShaders>();
        for (int i = 0; i < hooks.Count; i++)
        {
            if (variants.Count == 0) break;
            hooks[i].OnProcessShader(shader, snippet, variants);
        }
        int stripped = Math.Max(0, before - variants.Count);
        if (report != null)
        {
            report.Stripping.ShaderVariantsCollected += before;
            report.Stripping.ShaderVariantsStripped += stripped;
        }
        return stripped;
    }

    public static int RunPreprocessComputeShaders(
        Shader shader,
        string kernelName,
        IList<ShaderCompilerData> variants,
        BuildReport? report = null)
    {
        int before = variants.Count;
        List<IPreprocessComputeShaders> hooks = Discover<IPreprocessComputeShaders>();
        for (int i = 0; i < hooks.Count; i++)
        {
            if (variants.Count == 0) break;
            hooks[i].OnProcessComputeShader(shader, kernelName, variants);
        }
        int stripped = Math.Max(0, before - variants.Count);
        if (report != null)
            report.Stripping.ShaderVariantsStripped += stripped;
        return stripped;
    }

    public static string[] RunFilterBuildAssemblies(
        BuildAssemblyFilterOptions options,
        string[] assemblies,
        BuildReport? report = null)
    {
        string[] current = assemblies ?? Array.Empty<string>();
        var beforeSet = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
        List<IFilterBuildAssemblies> hooks = Discover<IFilterBuildAssemblies>();
        for (int i = 0; i < hooks.Count; i++)
            current = hooks[i].OnFilterAssemblies(options, current) ?? Array.Empty<string>();

        if (report != null && hooks.Count > 0)
        {
            var afterSet = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
            foreach (string asm in beforeSet)
            {
                if (!afterSet.Contains(asm))
                {
                    report.Stripping.FilteredAssembliesCount++;
                    report.Stripping.StrippedAssemblyNames.Add(asm);
                }
            }
        }
        return current;
    }

    public static void RunPostBuildPlayerScriptDLLs(BuildReport report, CancellationToken cancellation = default)
    {
        List<IPostBuildPlayerScriptDLLs> hooks = Discover<IPostBuildPlayerScriptDLLs>();
        for (int i = 0; i < hooks.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            hooks[i].OnPostBuildPlayerScriptDLLs(report);
        }
    }

    public static void RunPostGenerateAndroidProject(string projectDirectory, BuildReport report, CancellationToken cancellation = default)
    {
        List<IPostGenerateAndroidProject> hooks = Discover<IPostGenerateAndroidProject>();
        for (int i = 0; i < hooks.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            hooks[i].OnPostGenerateAndroidProject(projectDirectory, report);
        }
    }

    public static void RunPostGenerateIosProject(string projectDirectory, BuildReport report, CancellationToken cancellation = default)
    {
        List<IPostGenerateIosProject> hooks = Discover<IPostGenerateIosProject>();
        for (int i = 0; i < hooks.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            hooks[i].OnPostGenerateIosProject(projectDirectory, report);
        }
    }

    public static void RunPostGenerateWebProject(string projectDirectory, BuildReport report, CancellationToken cancellation = default)
    {
        List<IPostGenerateWebProject> hooks = Discover<IPostGenerateWebProject>();
        for (int i = 0; i < hooks.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            hooks[i].OnPostGenerateWebProject(projectDirectory, report);
        }
    }

    private static List<(int Order, MethodInfo Method)> DiscoverAttributedStaticMethods<TAttr>(Func<TAttr, int> orderSelector)
        where TAttr : Attribute
    {
        var list = new List<(int Order, MethodInfo Method)>();
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.IsDynamic) continue;
            Type[] types;
            try { types = asm.GetTypes(); }
            catch { continue; }
            for (int i = 0; i < types.Length; i++)
            {
                MethodInfo[] methods;
                try { methods = types[i].GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); }
                catch { continue; }
                for (int m = 0; m < methods.Length; m++)
                {
                    TAttr? attr = methods[m].GetCustomAttribute<TAttr>(inherit: false);
                    if (attr != null)
                        list.Add((orderSelector(attr), methods[m]));
                }
            }
        }
        list.Sort(static (a, b) => a.Order.CompareTo(b.Order));
        return list;
    }
}
