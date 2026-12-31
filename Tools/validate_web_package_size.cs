#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_web_package_size.cs
using System.Text.Json;
using XEngine.Editor.Build.Web;

var scratch = Directory.CreateTempSubdirectory("xengine-web-budget-");
try
{
    string export = scratch.FullName;
    string framework = scratch.CreateSubdirectory("publish/wwwroot/_framework").FullName;
    string report = Path.Combine(export, "verification", WebPackageSizeReport.FileName);
    const long limit = 4 * 1024 * 1024;
    void Put(string path, long bytes)
    {
        string file = Path.Combine(export, "wechat", path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var output = File.Create(file);
        output.SetLength(bytes);
    }
    Put("game.js", 1);
    Put("cdn/game.js", 11);
    Put("cdn/Shaders/shaders.xshaderpack.bin", limit - 19);
    Put("cdn/package-index.json", 8);
    Put("dotnet2/runtime.br", 449);
    Put("dotnet-lazy/optional.bin", 500);
    Put("sub-start/Settings/Boot.bin", 115);
    var ok = WebPackageSizeReport.MeasureAndWrite(export, framework);
    ok.Enforce(report);
    using var document = JsonDocument.Parse(File.ReadAllBytes(report));
    var budget = document.RootElement.GetProperty("targets").GetProperty("wechat");
    var roots = budget.GetProperty("subpackages");
    if (roots.GetProperty("cdn/").GetInt64() != limit || budget.GetProperty("mainBytes").GetInt64() != 1 ||
        roots.GetProperty("dotnet2/").GetInt64() != 449 || roots.GetProperty("dotnet-lazy/").GetInt64() != 500 ||
        roots.GetProperty("sub-start/").GetInt64() != 115 ||
        budget.GetProperty("subpackageBytes").GetInt64() != limit + 1064 ||
        !budget.GetProperty("subpackagesWithinBudget").GetBoolean() ||
        !budget.GetProperty("withinBudget").GetBoolean())
        throw new Exception("Subpackage totals or roots do not match the emitted files.");

    // The total still fits. Only a per-root budget can catch this change.
    Put("cdn/Content/payload.gz", 1);
    var over = WebPackageSizeReport.MeasureAndWrite(export, framework);
    if (!over.WeChatMainWithinBudget || !over.WeChatTotalWithinDefaultBudget ||
        over.WithinBudget || over.AllTargetsWithinBudget)
        throw new Exception("Oversized single package passed the size report.");
    try
    {
        over.Enforce(report);
        throw new Exception("Missing per-package failure.");
    }
    catch (WebPackageSizeBudgetExceededException ex)
        when (ex.ReportPath == report && ex.Message.Contains("wechat/cdn/ 4194305 > 4194304"))
    {
    }
    Console.WriteLine("PASS separate asset and code package sizes, inclusive 4 MiB limit and one-byte overflow.");
}
finally
{
    scratch.Delete(recursive: true);
}
