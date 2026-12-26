#!/usr/bin/env dotnet
#:include ../XEngine.Editor/Projects/Packages/SemanticVersion.cs
#:include ../XEngine.Editor/Projects/Packages/VersionRange.cs

// From the repo root: dotnet run --file Tools/validate_builtin_packages.cs
// Check the offline bundle with the same version rules used by PackageOperations.Install.
using System.Text.Json;
using XEngine.Editor.Projects.Packages;

string root = args.Length == 0 ? "Packages" : args[0];
var packages = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
foreach (string directory in Directory.EnumerateDirectories(root, "com.xengine.*"))
{
    string path = Path.Combine(directory, "package.json");
    JsonElement package = JsonElement.Parse(File.ReadAllText(path));
    packages.Add(package.GetProperty("name").GetString()!, package);
}

if (packages.Count == 0)
    throw new InvalidDataException($"No built-in packages found in {root}.");

int errors = 0;
foreach (var (name, package) in packages)
{
    if (!package.TryGetProperty("dependencies", out JsonElement dependencies))
        continue;

    foreach (JsonProperty dependency in dependencies.EnumerateObject())
    {
        if (!dependency.Name.StartsWith("com.xengine.", StringComparison.OrdinalIgnoreCase))
            continue;

        string spec = dependency.Value.GetString()!;
        if (!packages.TryGetValue(dependency.Name, out JsonElement target))
        {
            Console.Error.WriteLine($"{name} requires {dependency.Name} {spec}, which is missing from the bundle.");
            errors++;
            continue;
        }

        string version = target.GetProperty("version").GetString()!;
        if (VersionRange.TryParse(spec) is { } range && !range.Satisfies(SemanticVersion.Parse(version)))
        {
            Console.Error.WriteLine($"{name} requires {dependency.Name} {spec}, but the Editor ships {version}.");
            errors++;
        }
    }
}

Console.WriteLine($"Checked {packages.Count} built-in packages, {errors} incompatible dependencies.");
return errors == 0 ? 0 : 1;
