// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

using XEngine.Editor.Projects.Build;

namespace XEngine.Editor.Build.Web;

internal sealed record WebToolchainReport(
    bool DotNetAvailable,
    string DotNetVersion,
    bool WasmToolsInstalled,
    string? WeChatCliPath,
    string? DouyinCliPath,
    bool ReadyForPublish,
    IReadOnlyList<string> Guidance);

/// <summary>
/// Locates .NET <c>wasm-tools</c>, WeChat DevTools CLI, and Douyin DevTools CLI on the host
/// without redistributing proprietary DevTools.
/// </summary>
internal static class WebToolchainLocator
{
    internal const string WeChatCliEnvVar = "WECHAT_DEVTOOLS_CLI";
    internal const string DouyinCliEnvVar = "DOUYIN_DEVTOOLS_CLI";
    internal const string AlipayCliEnvVar = "ALIPAY_DEVTOOLS_CLI";
    internal const string BaiduCliEnvVar = "BAIDU_DEVTOOLS_CLI";
    internal const string TaobaoCliEnvVar = "TAOBAO_DEVTOOLS_CLI";
    internal const string KuaishouCliEnvVar = "KUAISHOU_DEVTOOLS_CLI";
    internal const string QqCliEnvVar = "QQ_DEVTOOLS_CLI";
    internal const string XiaomiQuickGameCliEnvVar = "XIAOMI_QUICKGAME_CLI";
    internal const string OppoQuickGameCliEnvVar = "OPPO_QUICKGAME_CLI";
    internal const string VivoQuickGameCliEnvVar = "VIVO_QUICKGAME_CLI";
    internal const string HuaweiQuickGameCliEnvVar = "HUAWEI_QUICKGAME_CLI";
    internal const string HonorQuickGameCliEnvVar = "HONOR_QUICKGAME_CLI";

    internal static string? LocateCliForPlatform(
        WebSubTarget subTarget,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? getEnv = null) => subTarget switch
    {
        WebSubTarget.WeChat or WebSubTarget.WeChatMiniProgram => LocateWeChatCli(fileExists, getEnv),
        WebSubTarget.Douyin => LocateDouyinCli(fileExists, getEnv),
        WebSubTarget.Alipay => LocateFromEnv(AlipayCliEnvVar, fileExists, getEnv),
        WebSubTarget.Baidu => LocateFromEnv(BaiduCliEnvVar, fileExists, getEnv),
        WebSubTarget.Taobao => LocateFromEnv(TaobaoCliEnvVar, fileExists, getEnv),
        WebSubTarget.Kuaishou => LocateFromEnv(KuaishouCliEnvVar, fileExists, getEnv),
        WebSubTarget.QQ => LocateFromEnv(QqCliEnvVar, fileExists, getEnv),
        WebSubTarget.XiaomiQuickGame => LocateFromEnv(XiaomiQuickGameCliEnvVar, fileExists, getEnv),
        WebSubTarget.OppoQuickGame => LocateFromEnv(OppoQuickGameCliEnvVar, fileExists, getEnv),
        WebSubTarget.VivoQuickGame => LocateFromEnv(VivoQuickGameCliEnvVar, fileExists, getEnv),
        WebSubTarget.HuaweiQuickGame => LocateFromEnv(HuaweiQuickGameCliEnvVar, fileExists, getEnv),
        WebSubTarget.HonorQuickGame => LocateFromEnv(HonorQuickGameCliEnvVar, fileExists, getEnv),
        _ => null,
    };

    private static string? LocateFromEnv(
        string envVar,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? getEnv = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;
        Func<string, string?> env = getEnv ?? Environment.GetEnvironmentVariable;
        string? raw = env(envVar);
        return !string.IsNullOrWhiteSpace(raw) && exists(raw.Trim()) ? raw.Trim() : null;
    }

    internal static WebToolchainReport Probe(
        Func<string, string, (int ExitCode, string Stdout)>? runTool = null,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? getEnv = null)
    {
        Func<string, string, (int ExitCode, string Stdout)> runner = runTool ?? RunProcess;
        Func<string, bool> exists = fileExists ?? File.Exists;
        Func<string, string?> env = getEnv ?? Environment.GetEnvironmentVariable;

        (int verExit, string verOut) = runner("dotnet", "--version");
        bool dotnetOk = verExit == 0 && !string.IsNullOrWhiteSpace(verOut);
        string dotnetVersion = dotnetOk ? verOut.Trim().Split('\n')[0].Trim() : string.Empty;

        bool wasmTools = false;
        if (dotnetOk)
        {
            (int wlExit, string wlOut) = runner("dotnet", "workload list");
            if (wlExit == 0)
                wasmTools = ParseWasmToolsInstalled(wlOut);
        }

        string? wechatCli = LocateWeChatCli(exists, env);
        string? douyinCli = LocateDouyinCli(exists, env);

        var guidance = new List<string>();
        if (!dotnetOk)
            guidance.Add("Install .NET 10 SDK and ensure `dotnet` is on PATH.");
        else if (!wasmTools)
            guidance.Add("Install the WebAssembly workload: `dotnet workload install wasm-tools` (run in an elevated terminal on Windows).");

        if (string.IsNullOrEmpty(wechatCli))
            guidance.Add($"WeChat DevTools CLI not detected. Install WeChat DevTools or set {WeChatCliEnvVar} to cli.bat / cli.");
        if (string.IsNullOrEmpty(douyinCli))
            guidance.Add($"Douyin DevTools CLI not detected. Install Douyin Developer Tools or set {DouyinCliEnvVar}.");

        return new WebToolchainReport(
            DotNetAvailable: dotnetOk,
            DotNetVersion: dotnetVersion,
            WasmToolsInstalled: wasmTools,
            WeChatCliPath: wechatCli,
            DouyinCliPath: douyinCli,
            ReadyForPublish: dotnetOk && wasmTools,
            Guidance: guidance);
    }

    internal static bool ParseWasmToolsInstalled(string workloadListOutput)
    {
        if (string.IsNullOrWhiteSpace(workloadListOutput))
            return false;

        string[] lines = workloadListOutput.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0)
                continue;
            // Column 0 of `dotnet workload list` is the workload ID (e.g. "wasm-tools").
            int split = trimmed.IndexOfAny([' ', '\t']);
            string id = split > 0 ? trimmed[..split] : trimmed;
            if (id.Equals("wasm-tools", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static string? LocateWeChatCli(
        Func<string, bool>? fileExists = null,
        Func<string, string?>? getEnv = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;
        Func<string, string?> env = getEnv ?? Environment.GetEnvironmentVariable;

        string? fromEnv = env(WeChatCliEnvVar);
        if (!string.IsNullOrWhiteSpace(fromEnv) && exists(fromEnv.Trim()))
            return fromEnv.Trim();

        string[] candidates = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? [
                @"C:\Program Files (x86)\Tencent\微信web开发者工具\cli.bat",
                @"C:\Program Files\Tencent\微信web开发者工具\cli.bat",
                Path.Combine(env("LOCALAPPDATA") ?? string.Empty, "Tencent", "微信web开发者工具", "cli.bat"),
            ]
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? ["/Applications/wechatwebdevtools.app/Contents/MacOS/cli"]
                : ["/usr/local/bin/wechat-devtools-cli"];

        for (int i = 0; i < candidates.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(candidates[i]) && exists(candidates[i]))
                return candidates[i];
        }
        return null;
    }

    internal static string? LocateDouyinCli(
        Func<string, bool>? fileExists = null,
        Func<string, string?>? getEnv = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;
        Func<string, string?> env = getEnv ?? Environment.GetEnvironmentVariable;

        string? fromEnv = env(DouyinCliEnvVar);
        if (!string.IsNullOrWhiteSpace(fromEnv) && exists(fromEnv.Trim()))
            return fromEnv.Trim();

        string localAppData = env("LOCALAPPDATA") ?? string.Empty;
        string programFiles = env("ProgramFiles") ?? @"C:\Program Files";
        string programFilesX86 = env("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";

        string[] candidates = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? [
                Path.Combine(localAppData, "Microsoft", "WindowsApps", "douyinide.cmd"),
                Path.Combine(localAppData, "Programs", "@bytedminiprogram-ide", "resources", "douyin-ide-skill", "douyinide.cmd"),
                Path.Combine(localAppData, "Programs", "bytedanceide", "cli.bat"),
                Path.Combine(localAppData, "Programs", "douyin-devtools", "cli.bat"),
                Path.Combine(programFiles, "ByteDance", "开发者工具", "cli.bat"),
                Path.Combine(programFilesX86, "ByteDance", "开发者工具", "cli.bat"),
                Path.Combine(programFiles, "抖音开发者工具", "cli.bat"),
                Path.Combine(programFilesX86, "抖音开发者工具", "cli.bat"),
            ]
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? [
                    "/Applications/抖音开发者工具.app/Contents/Resources/douyin-ide-skill/douyinide",
                    "/Applications/bytedanceide.app/Contents/Resources/douyin-ide-skill/douyinide",
                    "/Applications/bytedanceide.app/Contents/MacOS/cli",
                    "/Applications/抖音开发者工具.app/Contents/MacOS/cli",
                ]
                : ["/usr/local/bin/douyinide", "/usr/local/bin/douyin-devtools-cli"];

        for (int i = 0; i < candidates.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(candidates[i]) && exists(candidates[i]))
                return candidates[i];
        }
        return null;
    }

    private static (int ExitCode, string Stdout) RunProcess(string fileName, string arguments)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };
            if (!proc.Start())
                return (-1, string.Empty);
            string stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(15000);
            return (proc.HasExited ? proc.ExitCode : -1, stdout);
        }
        catch
        {
            return (-1, string.Empty);
        }
    }
}
