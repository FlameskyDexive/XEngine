#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_script_inputs.cs (use an isolated TMPDIR).
using XEngine.Editor;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Editor.Projects.Scripting;
using XEngine.Runtime;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

Environment.SetEnvironmentVariable("XENGINE_NPM_DISABLE", "1");
Application.IsEditor = true;
Application.IsPlaying = false;
Application.IsHeadless = true;
var root = Directory.CreateTempSubdirectory("script-inputs-");
try
{
    string Write(string relative, string text)
    {
        string path = Path.Combine(root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    PackageManager.BuiltInPackagesPathOverride = root.CreateSubdirectory("BuiltIns").FullName;
    Write("NuGet.Config", "<configuration><packageSources><clear /></packageSources></configuration>");
    Write("Game/Assets/Probe.cs", "public static class Probe { public static int Value() => Logic.Value() + Label.Offset; }");
    Write("Game/Assets/Editor/Other.cs", "public class Other { }");
    var project = Project.Open(Path.Combine(root.FullName, "Game"));
    project.SetActive(addToRecent: false);
    EditorRegistries.Initialize();
    Write("Game/Directory.Build.props", $$"""
        <Project>
          <ItemGroup Condition="'$(MSBuildProjectName)' == '{{project.Name}}.Game'">
            <ProjectReference Include="$(MSBuildThisFileDirectory)../src/Logic/Logic.csproj" />
            <Compile Include="$(MSBuildThisFileDirectory)../src/View/**/*.cs" />
          </ItemGroup>
        </Project>
        """);
    Write("src/Logic/Logic.csproj", """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
          <ItemGroup><ProjectReference Include="../Core/Core.csproj" /></ItemGroup>
        </Project>
        """);
    Write("src/Logic/Logic.cs", "public static class Logic { public static int Value() => Rule.Value(); }");
    Write("src/Core/Core.csproj", """
        <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>
        """);
    Write("src/Core/Rule.cs", "#error initial build should fail");
    Write("src/View/Sub/Label.cs", "public static class Label { public const int Offset = 3; }");
    Check(!ScriptCompiler.CompileAll(project).Success, "Broken source unexpectedly compiled");
    using var retry = new ManualResetEventSlim();
    var initialWatchers = ScriptBuildInputs.Watch(project, retry.Set);
    try
    {
        Write("src/Core/Rule.cs", "public static class Rule { public static int Value() => 1; }");
        Check(retry.Wait(TimeSpan.FromSeconds(5)), "Fixing the first compile error did not notify the editor");
    }
    finally { foreach (var watcher in initialWatchers) watcher.Dispose(); }
    var first = ScriptCompiler.CompileAll(project);
    Check(first.Success && first.RequiresReload, first.Errors + first.Output);
    Write("src/Core/obj/Generated.cs", "// not an input");
    Write("src/Core/bin/Generated.cs", "// not an input");
    Check(!ScriptCompiler.IsCompilationStale(project), "Generated outputs triggered a rebuild");
    using var changed = new ManualResetEventSlim();
    var watchers = ScriptBuildInputs.Watch(project, changed.Set);
    try
    {
        Write("src/Core/Rule.cs", "public static class Rule { public static int Value() => 22; }");
        Check(changed.Wait(TimeSpan.FromSeconds(5)), "No notification for transitive input");
        Check(ScriptCompiler.IsCompilationStale(project), "Transitive source ignored");
        var compiled = new List<string>();
        var update = ScriptCompiler.CompileAll(project, p => compiled.Add(p.AssemblyName));
        Check(update.Success && compiled.Count == 1 && compiled[0] == project.Name + ".Game", update.Output + string.Join(',', compiled));
        string added = Write("src/View/New/Extra.cs", "// added");
        Check(ScriptCompiler.IsCompilationStale(project), "New linked file ignored");
        File.Move(added, added + ".disabled");
        Check(!ScriptCompiler.IsCompilationStale(project), "Reverted file list is stale");
        Write("src/View/Sub/Label.cs", "public static class Label { public const int Offset = 44; }");
        Check(ScriptCompiler.IsCompilationStale(project), "Linked source ignored");
        ScriptAssemblyManager.LoadAssemblies(project);
        var type = ScriptAssemblyManager.GetScriptAssemblies()[0].GetType("Probe")!;
        Check((int)type.GetMethod("Value")!.Invoke(null, null)! == 66, "Editor loaded old code");
        Check(ScriptAssemblyManager.CanEnterPlayMode(), "Fresh assemblies blocked Play");
        var clean = ScriptCompiler.CompileAll(project);
        Check(clean.Success && !clean.RequiresReload, "Unchanged input caused reload");
        Write("src/Core/Rule.cs", "public static class Rule { public static int Value() => 33; }");
        Check(!ScriptAssemblyManager.CanEnterPlayMode(), "Play accepted stale code before watcher debounce");
        Console.WriteLine("PASS transitive and linked sources, watcher, incremental scope, loaded code and no-op compile");
    }
    finally { foreach (var watcher in watchers) watcher.Dispose(); }
}
finally { root.Delete(recursive: true); }
