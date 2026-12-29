#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_script_project_references.cs
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Editor.Projects.Scripting;

Environment.SetEnvironmentVariable("XENGINE_NPM_DISABLE", "1");
var root = Directory.CreateTempSubdirectory("xengine-script-refs-");
try
{
    string path = root.FullName;
    PackageManager.BuiltInPackagesPathOverride = Directory.CreateDirectory(Path.Combine(path, "BuiltIns")).FullName;
    Directory.CreateDirectory(Path.Combine(path, "Game", "Assets"));
    var project = Project.Open(Path.Combine(path, "Game"));
    string props = Path.Combine(project.RootPath, "Directory.Build.props");
    File.WriteAllText(props, """
        <Project><!--
          <PackageReference Include="Example" />
          <ProjectReference Include="../Example.csproj" />
        --></Project>
        """);
    if (ScriptCompiler.ProjectDeclaresPackages(project))
        throw new InvalidOperationException("Commented template references must not trigger a restore.");
    File.WriteAllText(props, """
        <Project><ItemGroup><PackageReference Include="Example" Version="1.0.0" /></ItemGroup></Project>
        """);
    if (!ScriptCompiler.ProjectDeclaresPackages(project))
        throw new InvalidOperationException("Direct package references must trigger a restore.");

    // Build a local feed so the test exercises real NuGet assets without an external registry.
    Directory.CreateDirectory(Path.Combine(path, "feed"));
    Environment.SetEnvironmentVariable("NUGET_PACKAGES", Path.Combine(path, "cache"));
    File.WriteAllText(Path.Combine(path, "NuGet.Config"), """
        <configuration>
          <packageSources><clear /><add key="local" value="feed" /></packageSources>
        </configuration>
        """);
    string dependency = Directory.CreateDirectory(Path.Combine(path, "Dependency")).FullName;
    File.WriteAllText(Path.Combine(dependency, "Probe.Dependency.csproj"), """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
        </Project>
        """);
    File.WriteAllText(Path.Combine(dependency, "Marker.cs"), "public class Marker { }");
    var pack = ScriptCompiler.RunDotnetCommand("pack -o ../feed", dependency);
    if (pack.exitCode != 0) throw new InvalidOperationException(pack.stdout + pack.stderr);

    string shared = Directory.CreateDirectory(Path.Combine(path, "Shared")).FullName;
    File.WriteAllText(Path.Combine(shared, "Probe.Shared.csproj"), """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
          <ItemGroup><PackageReference Include="Probe.Dependency" Version="1.0.0" /></ItemGroup>
        </Project>
        """);
    File.WriteAllText(Path.Combine(shared, "Shared.cs"), "public class Shared : Marker { }");
    File.WriteAllText(props, """
        <Project>
          <ItemGroup><ProjectReference Include="../Shared/Probe.Shared.csproj" /></ItemGroup>
        </Project>
        """);
    File.WriteAllText(Path.Combine(project.AssetsPath, "Game.cs"), "public class Game : Shared { }");
    var result = ScriptCompiler.CompileAll(project);
    if (!result.Success) throw new InvalidOperationException(result.Output + result.Errors);
    foreach (string dll in new[] { "Game.Game.dll", "Probe.Shared.dll", "Probe.Dependency.dll" })
        if (!File.Exists(Path.Combine(project.ScriptAssemblyPath, dll)))
            throw new InvalidOperationException($"Missing {dll} in the script assembly folder.");
    Console.WriteLine("Script project reference checks passed.");
}
finally
{
    root.Delete(recursive: true);
}
