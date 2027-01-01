// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

namespace XEngine.Ai.Host.ConfigExport;

/// <summary>
/// Standalone CLI handler for <c>xengine-cli config-export</c>.
/// Runs without requiring a <c>.xengine</c> project directory.
/// </summary>
internal static class ConfigExportCli
{
    public static bool TryRunStandalone(HostCommand command, IReadOnlyList<string> args, out object? result)
    {
        result = null;
        if (command != HostCommand.ConfigExport)
            return false;

        result = Run(args);
        return true;
    }

    public static object Run(IReadOnlyList<string> args)
    {
        string? initSample = CliRunner.GetOptionalOption(args, "--init-sample");
        if (!string.IsNullOrWhiteSpace(initSample))
        {
            string samplePath = Path.GetFullPath(initSample);
            ConfigTableExporter.WriteSampleWorkbook(samplePath);
            return new
            {
                initialized = true,
                workbook = samplePath,
                sheets = new[] { "Item", "Drop" },
            };
        }

        string input = CliRunner.GetRequiredOption(args, "--input");
        string codeOut = CliRunner.GetRequiredOption(args, "--code-out");
        string dataOut = CliRunner.GetRequiredOption(args, "--data-out");
        string ns = CliRunner.GetOptionalOption(args, "--namespace") ?? "Game.Config";
        string dbClass = CliRunner.GetOptionalOption(args, "--class") ?? "GameConfigDatabase";
        bool checkOnly = CliRunner.GetFlag(args, "--check");

        return ConfigTableExporter.Export(new ConfigExportOptions(
            input, codeOut, dataOut, ns, dbClass, checkOnly));
    }
}
