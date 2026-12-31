// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.GUI;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Editor.Projects.Settings;
using XEngine.Editor.Projects.Scripting;

namespace XEngine.Editor.Build;

/// <summary>Runtime execution model for Desktop Player builds.</summary>
public enum DesktopRuntimeBackend
{
    /// <summary>CoreCLR with JIT, whether framework-dependent, self-contained or single-file.</summary>
    CoreCLR = 0,

    /// <summary>Self-contained native executable compiled ahead of time.</summary>
    NativeAOT = 1,
}

/// <summary>
/// Desktop specific build profile. This is used for builds targeting Windows, MacOSX and Linux.
/// Other platforms should inherit from PlatformBuildProfile and implement their own profile details.
/// </summary>
public class DesktopBuildProfile : PlatformBuildProfile
{
    // Only offer backends with an offline shader packaging path. Existing custom flag
    // combinations are preserved until the user explicitly chooses a different backend.
    private static readonly BuildTarget[] DesktopTargets = [BuildTarget.Windows, BuildTarget.Linux, BuildTarget.MacOS];
    private static readonly DesktopGraphicsBackends[] WindowsBackends =
    [
        DesktopGraphicsBackends.Auto,
        DesktopGraphicsBackends.Vulkan,
        DesktopGraphicsBackends.Direct3D12,
        DesktopGraphicsBackends.Direct3D11,
        DesktopGraphicsBackends.WebGPU,
        DesktopGraphicsBackends.WebGPU | DesktopGraphicsBackends.Vulkan,
        DesktopGraphicsBackends.Vulkan | DesktopGraphicsBackends.Direct3D11,
        DesktopGraphicsBackends.Direct3D12 | DesktopGraphicsBackends.Direct3D11,
    ];
    private static readonly DesktopGraphicsBackends[] MacBackends =
        [DesktopGraphicsBackends.Auto, DesktopGraphicsBackends.Metal, DesktopGraphicsBackends.Vulkan];
    private static readonly DesktopGraphicsBackends[] LinuxBackends =
        [DesktopGraphicsBackends.Auto, DesktopGraphicsBackends.Vulkan];

    internal static IReadOnlyList<DesktopGraphicsBackends> BackendOptions(BuildTarget target) => target switch
    {
        BuildTarget.Windows => WindowsBackends,
        BuildTarget.MacOS => MacBackends,
        _ => LinuxBackends,
    };

    private static string BackendLabel(DesktopGraphicsBackends backend) => backend switch
    {
        DesktopGraphicsBackends.Auto => XEngine.Rosetta.Loc.Get("pref.auto"),
        DesktopGraphicsBackends.Direct3D12 => "Direct3D 12",
        DesktopGraphicsBackends.Direct3D11 => "Direct3D 11",
        DesktopGraphicsBackends.WebGPU => "WebGPU (wgpu-native)",
        DesktopGraphicsBackends.WebGPU | DesktopGraphicsBackends.Vulkan => "WebGPU + Vulkan (Compat)",
        DesktopGraphicsBackends.Vulkan | DesktopGraphicsBackends.Direct3D11 => "Vulkan + Direct3D 11 (Compat)",
        DesktopGraphicsBackends.Direct3D12 | DesktopGraphicsBackends.Direct3D11 => "Direct3D 12 + Direct3D 11 (Compat)",
        DesktopGraphicsBackends.Vulkan => "Vulkan",
        DesktopGraphicsBackends.Metal => "Metal",
        _ => backend.ToString(),
    };

    public Type pipelineType => typeof(DesktopBuildPipeline);

    public override Type GetPipelineType()
    {
        return pipelineType;
    }

    // New profiles default to the host platform so a first build on a Mac/Linux workstation
    // does not silently cross-compile a Windows apphost that cannot run locally.
    public BuildTarget Platform = OperatingSystem.IsMacOS() ? BuildTarget.MacOS
        : OperatingSystem.IsLinux() ? BuildTarget.Linux
        : BuildTarget.Windows;
    /// <summary>Player file name without its platform extension. Empty follows the project name.</summary>
    public string OutputName = "";
    public DesktopRuntimeBackend RuntimeBackend = DesktopRuntimeBackend.CoreCLR;
    public bool SelfContained = false;
    public bool PublishSingleFile = true;
    public bool PublishTrimmed = false;
    public bool InvariantGlobalization = true;
    internal bool IsNativeAot => RuntimeBackend == DesktopRuntimeBackend.NativeAOT;
    internal bool IsSingleFile => !IsNativeAot && SelfContained && PublishSingleFile;
    public VideoCodecPackagingMode VideoCodecs = VideoCodecPackagingMode.Auto;
    public DesktopGraphicsBackends GraphicsBackends = DesktopGraphicsBackends.Auto;
    public bool StripDebugSymbolsInRelease = true;
    public int WindowWidth = 1280;
    public int WindowHeight = 720;

    /// <summary>macOS CPU architecture (Apple Silicon is the current dev host; Intel persists).</summary>
    public MacOSArchitecture MacOSArch = MacOSArchitecture.Arm64;

    public enum MacOSArchitecture
    {
        /// <summary>Apple Silicon (osx-arm64) — M1 and later.</summary>
        Arm64 = 0,
        /// <summary>Intel Macs (osx-x64).</summary>
        X64 = 1,
    }

    public string RuntimeIdentifier
    {
        get => Platform switch
        {
            BuildTarget.Linux => "linux-x64",
            BuildTarget.MacOS => MacOSArch == MacOSArchitecture.X64 ? "osx-x64" : "osx-arm64",
            _ => "win-x64",
        };
    }

    public override void OnGUI(Paper paper)
        => OnGUI(paper, onChanged: null);

    /// <summary>Draw desktop profile settings; <paramref name="onChanged"/> persists the owning .buildprofile asset when hosted in the Build panel.</summary>
    public override void OnGUI(Paper paper, Action? onChanged)
    {
        void Persist()
        {
            if (onChanged != null) onChanged();
            else EditorRegistries.SaveSettings();
        }

        EditorGUI.SettingsRow(paper, "bld_platform", XEngine.Rosetta.Loc.Get("build.platform"), () =>
            Origami.Dropdown(paper, "bld_platform_v", Platform,
                v =>
                {
                    Platform = v;
                    GraphicsBackends = BuildFeatureDetector.FilterDesktopBackends(GraphicsBackends, v);
                    Persist();
                    ScriptAssemblyManager.RequestRecompile();
                }, DesktopTargets).Show(), separator: false);

        PlayerOutputName.Draw(paper, OutputName, v => { OutputName = v; Persist(); });

        if (Platform == BuildTarget.MacOS)
        {
            EditorGUI.SettingsRow(paper, "bld_macos_arch", XEngine.Rosetta.Loc.Get("build.architecture"), () =>
                Origami.EnumDropdown(paper, "bld_macos_arch_v", MacOSArch,
                    v => { MacOSArch = v; Persist(); }).Show(), separator: false);
        }

        EditorGUI.SettingsRow(paper, "bld_graphics_backend", XEngine.Rosetta.Loc.Get("pref.graphics_backend"), () =>
            Origami.Dropdown(paper, "bld_graphics_backend_v", GraphicsBackends,
                v => { GraphicsBackends = v; Persist(); }, BackendOptions(Platform))
                .Display(BackendLabel).Placeholder(BackendLabel(GraphicsBackends)).Show(), separator: false);

        EditorGUI.SettingsRow(paper, "bld_runtime_backend", XEngine.Rosetta.Loc.Get("build.runtime_backend"), () =>
            Origami.EnumDropdown(paper, "bld_runtime_backend_v", RuntimeBackend,
                v => { RuntimeBackend = v; Persist(); })
                .Display(static backend => backend == DesktopRuntimeBackend.CoreCLR ? "CoreCLR (JIT)" : "NativeAOT")
                .Show(), separator: false);

        if (RuntimeBackend == DesktopRuntimeBackend.CoreCLR)
        {
            EditorGUI.SettingsToggle(paper, "bld_selfcontained", XEngine.Rosetta.Loc.Get("build.self_contained"), SelfContained,
                v => { SelfContained = v; Persist(); }, separator: false);

            if (SelfContained)
            {
                EditorGUI.SettingsToggle(paper, "bld_singlefile", XEngine.Rosetta.Loc.Get("build.single_file"), PublishSingleFile,
                    v => { PublishSingleFile = v; Persist(); }, separator: false);
            }

            EditorGUI.SettingsToggle(paper, "bld_trimmed", XEngine.Rosetta.Loc.Get("build.publish_trimmed"), PublishTrimmed,
                v => { PublishTrimmed = v; Persist(); }, separator: false);
        }

        if (SelfContained || IsNativeAot)
        {
            EditorGUI.SettingsToggle(paper, "bld_invariant_glob", "Invariant Globalization (Smaller)", InvariantGlobalization,
                v => { InvariantGlobalization = v; Persist(); }, separator: false);
        }

        EditorGUI.SettingsRow(paper, "bld_video_codecs", "Video Codecs (FFmpeg)", () =>
            Origami.EnumDropdown(paper, "bld_video_codecs_v", VideoCodecs,
                v => { VideoCodecs = v; Persist(); }).Show(), separator: false);

        EditorGUI.SettingsToggle(paper, "bld_strip_symbols", "Strip Debug Symbols (Release)", StripDebugSymbolsInRelease,
            v => { StripDebugSymbolsInRelease = v; Persist(); }, separator: false);

        EditorGUI.SectionHeader(paper, "bld_window_h", XEngine.Rosetta.Loc.Get("build.window"));

        EditorGUI.SettingsRow(paper, "bld_width", XEngine.Rosetta.Loc.Get("build.width"), () =>
            Origami.NumericField<int>(paper, "bld_width_v", WindowWidth,
                v => { WindowWidth = Math.Max(320, v); Persist(); })
                .Min(320).Show(), separator: false);

        EditorGUI.SettingsRow(paper, "bld_height", XEngine.Rosetta.Loc.Get("build.height"), () =>
            Origami.NumericField<int>(paper, "bld_height_v", WindowHeight,
                v => { WindowHeight = Math.Max(240, v); Persist(); })
                .Min(240).Show(), separator: false);
    }

    public override void ModifyDefines(List<string> defines)
    {
        defines.Add("XENGINE_DESKTOP");
        defines.Add(Platform switch
        {
            BuildTarget.Windows => "XENGINE_WINDOWS",
            BuildTarget.Linux => "XENGINE_LINUX",
            BuildTarget.MacOS => "XENGINE_MACOS",
            _ => "XENGINE_WINDOWS",
        });
    }

    public override void ToDefault()
    {
        OutputName = "";
        Platform = OperatingSystem.IsMacOS() ? BuildTarget.MacOS
            : OperatingSystem.IsLinux() ? BuildTarget.Linux
            : BuildTarget.Windows;
        MacOSArch = MacOSArchitecture.Arm64;
        RuntimeBackend = DesktopRuntimeBackend.CoreCLR;
        SelfContained = false;
        PublishSingleFile = true;
        PublishTrimmed = false;
        InvariantGlobalization = true;
        VideoCodecs = VideoCodecPackagingMode.Auto;
        GraphicsBackends = DesktopGraphicsBackends.Auto;
        StripDebugSymbolsInRelease = true;
        WindowWidth = 1280;
        WindowHeight = 720;
    }
}
