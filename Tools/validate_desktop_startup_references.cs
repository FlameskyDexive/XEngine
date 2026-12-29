#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_desktop_startup_references.cs
using XEngine.Editor.Build;
using XEngine.Editor.Projects.Scripting;

var root = Directory.CreateTempSubdirectory("xengine-player-refs-");
try
{
    File.WriteAllText(Path.Combine(root.FullName, "NuGet.Config"),
        "<configuration><packageSources><clear /></packageSources></configuration>");

    WriteProject("Deferred", "public static class Deferred { public static int Read() => 42; }");
    WriteProject("Startup", """
        public static class Startup
        {
            public static void Initialize() => System.Console.WriteLine("Initializing");
            public static int ReadAfterStartup() => Deferred.Read();
        }
        """, reference: "Deferred");
    WriteProject("Player", """
        using System;
        using System.IO;
        using System.Runtime.CompilerServices;
        using System.Runtime.Loader;

        return Startup.ReadAfterStartup() == 42 ? 0 : 1;

        internal static class Bootstrap
        {
            // A package can emit an initializer before the player's own resolver is registered.
            [ModuleInitializer]
            internal static void First() => Startup.Initialize();

            [ModuleInitializer]
            internal static void InstallResolver()
            {
                AssemblyLoadContext.Default.Resolving += (context, name) =>
                    context.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "runtimes", name.Name + ".dll"));
            }
        }
        """, reference: "Startup", executable: true);

    string output = Path.Combine(root.FullName, "publish");
    Run("publish Player/Player.csproj --no-self-contained -o publish", root.FullName);
    DesktopBuildPipeline.OrganizePublishOutput(output, "Player", []);
    Run("Player.dll", output);
    foreach (string extension in new[] { ".dll", ".pdb" })
    {
        if (!File.Exists(Path.Combine(output, "Startup" + extension)) ||
            !File.Exists(Path.Combine(output, "runtimes", "Deferred" + extension)))
            throw new InvalidOperationException($"Unexpected player layout for {extension} files.");
    }
    Console.WriteLine("Desktop startup reference checks passed.");
}
finally
{
    root.Delete(recursive: true);
}

void WriteProject(string name, string source, string? reference = null, bool executable = false)
{
    string folder = Directory.CreateDirectory(Path.Combine(root.FullName, name)).FullName;
    string item = reference == null ? "" :
        $"<ItemGroup><ProjectReference Include=\"../{reference}/{reference}.csproj\" /></ItemGroup>";
    File.WriteAllText(Path.Combine(folder, name + ".csproj"), $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework>
            <OutputType>{(executable ? "Exe" : "Library")}</OutputType>
          </PropertyGroup>
          {item}
        </Project>
        """);
    File.WriteAllText(Path.Combine(folder, name + ".cs"), source);
}

static void Run(string arguments, string workingDirectory)
{
    var result = ScriptCompiler.RunDotnetCommand(arguments, workingDirectory);
    if (result.exitCode != 0) throw new InvalidOperationException(result.stdout + result.stderr);
}
