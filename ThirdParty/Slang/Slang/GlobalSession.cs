// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Linq;

using XEngine.Slang.Native;


namespace XEngine.Slang;


/// <summary>
/// <para>
/// A global session for interaction with the Slang library.
/// </para>
/// <para>
/// An application may create and re-use a single global session across
/// multiple sessions, in order to amortize startups costs (in current
/// Slang this is mostly the cost of loading the Slang standard library).
/// </para>
/// <para>
/// The global session is currently *not* thread-safe and objects created from
/// a single global session should only be used from a single thread at
/// a time.
/// </para>
/// </summary>
public static unsafe class GlobalSession
{
    internal static readonly IGlobalSession s_session = CreateSession();

    private static IGlobalSession CreateSession()
    {
        GlobalSessionDescription description;

#if SLANG_CONSUME_GLSL
        description.EnableGLSL = true;
#endif

        SlangResult result = SlangNative.slang_createGlobalSession2(&description, out IGlobalSession* globalSessionPtr);

        if (!result.IsOk())
            throw new InitializationException("Failed to initialize Global Session", result.GetException()!);

        IGlobalSession session = new NativeGlobalSession(globalSessionPtr);
        ConfigureDownstreamCompilerSearchPaths(session);
        return session;
    }

    /// <summary>
    /// Slang composes companion-module names (libslang-glslang-*.dylib/.so) and by default
    /// resolves them relative to the process executable. Windows finds them through the default
    /// DLL search order (application directory) — which is the editor directory only when the
    /// apphost executable is the process; a <c>dotnet XEngine.Editor.dll</c> launch (headless
    /// builds, the CLI) makes the dotnet install the application directory, so the DXC downstream
    /// compiler was not found and every offline shader compile failed on a cold cache. On
    /// macOS/Linux dyld/ld.so search only system paths for bare names, so pass-through compiles
    /// fail with E52002 unless the host points slang at the directory that actually holds
    /// libslang-compiler.
    /// </summary>
    private static void ConfigureDownstreamCompilerSearchPaths(IGlobalSession session)
    {
        string? slangDirectory = ResolveSlangLibraryDirectory();
        if (slangDirectory == null)
            return;

        if (OperatingSystem.IsWindows())
        {
            using U8Str dxcPath = U8Str.Alloc(slangDirectory);
            session.SetDownstreamCompilerPath(PassThrough.DXC, dxcPath);
            using U8Str glslangPath = U8Str.Alloc(slangDirectory);
            session.SetDownstreamCompilerPath(PassThrough.Glslang, glslangPath);

            // The downstream compilers load their own companions (dxil, the GLSL module) by bare
            // name. Preload every companion from the Slang directory so those lookups resolve
            // regardless of how the process was started; a failure here falls back to the default
            // search order, which still works for the apphost launch.
            foreach (string name in new[] { "dxil.dll", "dxcompiler.dll", "slang-glslang.dll", "slang-glsl-module.dll" })
            {
                string library = Path.Combine(slangDirectory, name);
                if (!File.Exists(library))
                    continue;
                try
                {
                    System.Runtime.InteropServices.NativeLibrary.Load(library);
                }
                catch (Exception)
                {
                    // Leave the default lookup in place.
                }
            }
            return;
        }

        using U8Str path = U8Str.Alloc(slangDirectory);
        session.SetDownstreamCompilerPath(PassThrough.Glslang, path);

        // MetalLib emission shells out to Xcode's `metal`/`metallib` tools, which slang resolves
        // through the PROCESS PATH (a SetDownstreamCompilerPath(Metal, dir) does not affect this
        // lookup). Make sure a directory hosting both tools is on the process PATH. In the same
        // pass, point the Metal pass-through at the located directory for slang builds that do
        // consult it.
        if (OperatingSystem.IsMacOS())
        {
            string? metalBinDir = ResolveMetalToolchainBinDir();
            if (metalBinDir != null)
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                if (!pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Contains(metalBinDir, StringComparer.Ordinal))
                {
                    Environment.SetEnvironmentVariable("PATH", metalBinDir + ":" + pathEnv);
                }

                using U8Str metalPath = U8Str.Alloc(metalBinDir);
                session.SetDownstreamCompilerPath(PassThrough.Metal, metalPath);
            }
        }
    }

    /// <summary>
    /// Locates the directory holding Xcode's <c>metal</c>/<c>metallib</c> tools: DEVELOPER_DIR,
    /// the standard /Applications install, then any mounted volume's Applications folder.
    /// </summary>
    private static string? ResolveMetalToolchainBinDir()
    {
        string? developerDir = Environment.GetEnvironmentVariable("DEVELOPER_DIR");
        string[] developerDirCandidates = developerDir is { Length: > 0 }
            ? [developerDir]
            : ["/Applications/Xcode.app/Contents/Developer"];
        // The metal downstream needs BOTH `metal` and `metallib`: recent Xcode releases removed
        // the standalone `metallib` tool (merged into the `metal` driver), and a directory with
        // only `metal` makes slang hard-fail (E52002) instead of degrading to source emission.
        // A directory that hosts both wins outright (e.g. a user shim dir on PATH).
        static bool HasMetalTools(string dir) =>
            File.Exists(Path.Combine(dir, "metal")) && File.Exists(Path.Combine(dir, "metallib"));

        foreach (string developer in developerDirCandidates)
        {
            string bin = Path.Combine(developer, "Toolchains", "XcodeDefault.xctoolchain", "usr", "bin");
            if (Directory.Exists(bin) && HasMetalTools(bin))
                return bin;
        }

        // xcode-select may point elsewhere (external volumes); ask the system.
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "/usr/bin/xcode-select",
                Arguments = "-p",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var process = System.Diagnostics.Process.Start(psi);
            string output = process!.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(10_000);
            if (process.ExitCode == 0 && output.Length > 0 && !output.Contains("CommandLineTools", StringComparison.Ordinal))
            {
                string bin = Path.Combine(output, "Toolchains", "XcodeDefault.xctoolchain", "usr", "bin");
                if (Directory.Exists(bin) && HasMetalTools(bin))
                    return bin;
            }
        }
        catch
        {
            // xcode-select unavailable — fall through
        }

        foreach (string volumesRoot in new[] { "/Volumes" })
        {
            if (!Directory.Exists(volumesRoot))
                continue;
            foreach (string volume in Directory.EnumerateDirectories(volumesRoot))
            {
                string bin = Path.Combine(volume, "Applications", "Xcode.app", "Contents", "Developer",
                    "Toolchains", "XcodeDefault.xctoolchain", "usr", "bin");
                if (Directory.Exists(bin) && HasMetalTools(bin))
                    return bin;
            }
        }

        // Last resorts: an explicit override, then the conventional shim directory, then any
        // directory on PATH that hosts both tools (user-provided shims).
        string? explicitDir = Environment.GetEnvironmentVariable("XENGINE_METAL_BIN_DIR");
        if (!string.IsNullOrWhiteSpace(explicitDir) && HasMetalTools(explicitDir))
            return explicitDir;

        string conventionalShim = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".xengine", "xcode-metal-shim");
        if (HasMetalTools(conventionalShim))
            return conventionalShim;

        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string dir in pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (HasMetalTools(dir))
                return dir;
        }

        return null;
    }

    private static string? ResolveSlangLibraryDirectory()
    {
        string baseDir = AppContext.BaseDirectory;
        if (Directory.Exists(baseDir) && ContainsSlangCompiler(baseDir))
            return baseDir;

        string runtimesDir = Path.Combine(baseDir, "runtimes");
        if (Directory.Exists(runtimesDir))
        {
            foreach (string ridDir in Directory.EnumerateDirectories(runtimesDir))
            {
                string nativeDir = Path.Combine(ridDir, "native");
                if (Directory.Exists(nativeDir) && ContainsSlangCompiler(nativeDir))
                    return nativeDir;
            }
        }

        return null;
    }

    private static bool ContainsSlangCompiler(string directory)
    {
        return File.Exists(Path.Combine(directory, "slang-compiler.dll"))
            || File.Exists(Path.Combine(directory, "libslang-compiler.dylib"))
            || File.Exists(Path.Combine(directory, "libslang-compiler.so"));
    }


    /// <summary>
    /// Create a new session for loading and compiling code.
    /// </summary>
    public static Session CreateSession(in SessionDescription description)
    {
        Native.SessionDescription nativeDesc = new();

        nativeDesc.Allocate(description, out FileSystem? fsAllocation);

        s_session.CreateSession(&nativeDesc, out ISession* sessionPtr);

        nativeDesc.Free(fsAllocation);

        return new Session(new NativeSession(sessionPtr));
    }


    /// <summary>
    /// <para>
    /// Look up the internal ID of a profile by its `name`.
    /// </para>
    /// <para>
    /// Profile IDs are *not* guaranteed to be stable across versions
    /// of the Slang library, so clients are expected to look up
    /// profiles by name at runtime.
    /// </para>
    /// </summary>
    public static ProfileID FindProfile(string name)
    {
        using U8Str str = U8Str.Alloc(name);

        ProfileID ID = s_session.FindProfile(str);

        return ID;
    }


    /// <summary>
    /// Set the path that downstream compilers (aka back end compilers) will
    /// be looked from.
    /// </summary>
    /// <param name="passThrough">Identifies the downstream compiler.</param>
    /// <param name="path">The path to find the downstream compiler(shared library/dll/executable).</param>
    /// <remarks>
    /// For back ends that are dlls/shared libraries, it will mean the path will
    /// be prefixed with the path when calls are made out to ISlangSharedLibraryLoader.
    /// For executables - it will look for executables along the path
    /// </remarks>
    public static void SetDownstreamCompilerPath(PassThrough passThrough, string path)
    {
        using U8Str str = U8Str.Alloc(path);

        s_session.SetDownstreamCompilerPath(passThrough, str);
    }

    /// <summary>
    /// Get the build version 'tag' string. The string is the same as produced via `git describe
    /// --tags` for the project. If Slang is built separately from the automated build scripts the
    /// contents will by default be 'unknown'.
    /// </summary>
    public static string GetBuildTagString()
    {
        return s_session.GetBuildTagString().String;
    }

    /// <summary>
    /// For a given source language set the default compiler.
    /// If a default cannot be chosen (for example the target cannot be achieved by the default),
    /// the default will not be used.
    /// </summary>
    /// <param name="sourceLanguage">The source language.</param>
    /// <param name="defaultCompiler">The default compiler for that language.</param>
    public static void SetDefaultDownstreamCompiler(SourceLanguage sourceLanguage, PassThrough defaultCompiler)
    {
        s_session.SetDefaultDownstreamCompiler(sourceLanguage, defaultCompiler)
            .Throw($"Failed to set default downstream compiler '{defaultCompiler}' for source language '{sourceLanguage}'");
    }

    /// <summary>
    /// For a source type get the default compiler.
    /// </summary>
    /// <param name="sourceLanguage">The source language.</param>
    /// <returns>The downstream compiler for that source language.</returns>
    public static PassThrough GetDefaultDownstreamCompiler(SourceLanguage sourceLanguage)
    {
        return s_session.GetDefaultDownstreamCompiler(sourceLanguage);
    }

    /// <summary>
    /// /* Set the 'prelude' placed before generated code for a specific language type.
    /// </summary>
    /// <param name="sourceLanguage">The language the prelude should be inserted on.</param>
    /// <param name="preludeText">The text added pre-pended verbatim before the generated source.</param>
    /// <remarks>
    /// Note: For pass-through usage, prelude is not pre-pended, preludes are for code generation
    /// only.
    /// </remarks>
    public static void SetLanguagePrelude(SourceLanguage sourceLanguage, string preludeText)
    {
        using U8Str str = U8Str.Alloc(preludeText);

        s_session.SetLanguagePrelude(sourceLanguage, str);
    }

    /// <summary>
    /// Get the 'prelude' associated with a specific source language.
    /// </summary>
    /// <param name="sourceLanguage">The language the prelude should be inserted on.</param>
    /// <returns>A string that holds the language prelude.</returns>
    public static string GetLanguagePrelude(SourceLanguage sourceLanguage)
    {
        s_session.GetLanguagePrelude(sourceLanguage, out ISlangBlob* blobPtr);
        ISlangBlob blob = new NativeSlangBlob(blobPtr);

        return blob.GetString();
    }

    /// <summary>
    /// Add new builtin declarations to be used in subsequent compiles.
    /// </summary>
    /// <param name="sourcePath">The source path for the builtin declaration to use.</param>
    /// <param name="sourceString">The source string of the declaration.</param>
    public static void AddBuiltins(string sourcePath, string sourceString)
    {
        using U8Str strA = U8Str.Alloc(sourcePath);
        using U8Str strB = U8Str.Alloc(sourceString);

        s_session.AddBuiltins(strA, strB);
    }

    /// <summary>
    /// Set the session shared library loader. If this changes the loader, it may cause shared
    /// libraries to be unloaded
    /// </summary>
    /// <param name="loader">The loader to set. Setting null sets the default loader.</param>
    internal static void SetSharedLibraryLoader(SharedLibraryLoader loader)
    {
        s_session.SetSharedLibraryLoader(loader);
    }

    /// <summary>
    /// Gets the currently set shared library loader.
    /// </summary>
    /// <returns>Gets the currently set loader. If returns null, it's the default loader</returns>
    internal static ISlangSharedLibraryLoader? GetSharedLibraryLoader()
    {
        ISlangSharedLibraryLoader* loaderPtr = s_session.GetSharedLibraryLoader();

        if (loaderPtr != null)
            return new NativeSlangSharedLibraryLoader(loaderPtr);

        return null;
    }


    /// <summary>
    /// Checks if the compilation target is supported for this session
    /// </summary>
    /// <param name="target">The compilation target to test.</param>
    /// <param name="notImplemented">True if not implemented in this build.</param>
    /// <param name="notFound">True if other resources (such as shared libraries) required to make target work could not be found.</param>
    /// <returns>True if the target is available, false otherwise.</returns>
    public static bool CheckCompileTargetSupport(CompileTarget target, out bool notImplemented, out bool notFound)
    {
        SlangResult result = s_session.CheckCompileTargetSupport(target);

        notImplemented = result == SlangResult.NotImplemented;
        notFound = result == SlangResult.NotFound;

        return result.IsOk();
    }


    /// <summary>
    /// Checks if the pass through support is supported for this session
    /// </summary>
    /// <param name="passThrough">The pass through type to test.</param>
    /// <param name="notImplemented">True if not implemented in this build.</param>
    /// <param name="notFound">True if other resources(such as shared libraries) required to make target work could not be found.</param>
    /// <returns>Trie if passthroughs are supported, false otherwise.</returns>
    public static bool CheckPassThroughSupport(PassThrough passThrough, out bool notImplemented, out bool notFound)
    {
        SlangResult result = s_session.CheckPassThroughSupport(passThrough);

        notImplemented = result == SlangResult.NotImplemented;
        notFound = result == SlangResult.NotFound;

        return result.IsOk();
    }


    /// <summary>
    /// Look up the internal ID of a capability by its `name`.
    /// Capability IDs are *not* guaranteed to be stable across versions
    /// of the Slang library, so clients are expected to look up
    /// capabilities by name at runtime.
    /// </summary>
    /// <param name="name">The capability name to search for.</param>
    /// <returns>The internal capability ID.</returns>
    public static CapabilityID FindCapability(string name)
    {
        using U8Str str = U8Str.Alloc(name);

        CapabilityID id = s_session.FindCapability(str);

        return id;
    }


    /// <summary>
    /// Set the downstream/pass through compiler to be used for a transition from the source type to
    /// the target type.
    /// </summary>
    /// <param name="source">The source 'code gen target'</param>
    /// <param name="target">The target 'code gen target'</param>
    /// <param name="compiler">The compiler/pass through to use for the transition from source to target.</param>
    public static void SetDownstreamCompilerForTransition(CompileTarget source, CompileTarget target, PassThrough compiler)
    {
        s_session.SetDownstreamCompilerForTransition(source, target, compiler);
    }


    /// <summary>
    /// Get the downstream/pass through compiler for a transition specified by source and target.
    /// </summary>
    /// <param name="source">The source 'code gen target'</param>
    /// <param name="target">The target 'code gen target'</param>
    /// <returns>The compiler that is used for the transition. Returns 'None' if is not defined.</returns>
    public static PassThrough GetDownstreamCompilerForTransition(CompileTarget source, CompileTarget target)
    {
        return s_session.GetDownstreamCompilerForTransition(source, target);
    }


    /// <summary>
    /// Get the time in seconds spent in the slang and downstream compiler.
    /// </summary>
    /// <param name="outTotalTime">Total time in seconds spent in the slang compiler.</param>
    /// <param name="outDownstreamTime">Total time in seconds spent by the downstream compiler.</param>
    public static void GetCompilerElapsedTime(out double outTotalTime, out double outDownstreamTime)
    {
        s_session.GetCompilerElapsedTime(out outTotalTime, out outDownstreamTime);
    }

    /// <summary>
    /// Specify a spirv.core.grammar.json file to load and use when
    /// parsing and checking any SPIR-V code
    /// </summary>
    /// <param name="jsonPath">JSON source grammar path.</param>
    public static void SetSPIRVCoreGrammar(string jsonPath)
    {
        using U8Str str = U8Str.Alloc(jsonPath);

        s_session.SetSPIRVCoreGrammar(str)
            .Throw($"Failed to set SPIR-V core grammar file at path '{jsonPath}'");
    }


    // <summary>
    // Parse slangc command line options into a SessionDesc that can be used to create a session
    // with all the compiler options specified in the command line.
    // </summary>
    // <param name="args">The command line arguments.</param>
    // <returns>The resulting parsed session description.</returns>
    // public static SessionDescription ParseCommandLineArguments(string[] args)
    // {
    //     U8Str[] strs = [.. args.Select(U8Str.Alloc)];

    //     ConstU8Str* strsPtr = stackalloc ConstU8Str[strs.Length];

    //     for (int i = 0; i < strs.Length; i++)
    //         strsPtr[i] = strs[i];

    //     try
    //     {
    //         Native.SessionDescription* outSession = null;

    //         s_session.ParseCommandLineArguments(strs.Length, strsPtr, outSession, out IUnknown* allocationPtr)
    //             .Throw($"Failure to parse command-line arguments. (Arguments: \'{string.Join(" ", args)}\')");

    //         IUnknown allocation = NativeComProxy.Create(allocationPtr);

    //         return outSession->Read();
    //     }
    //     finally
    //     {
    //         Array.ForEach(strs, U8Str.Free);
    //     }
    // }

    /// <summary>
    /// Computes a digest that uniquely identifies the session description.
    /// </summary>
    public static Memory<byte> GetSessionDescDigest(in SessionDescription sessionDesc)
    {
        Native.SessionDescription nativeDesc = new();

        nativeDesc.Allocate(sessionDesc, out FileSystem? fsAllocation);

        s_session.GetSessionDescDigest(&nativeDesc, out ISlangBlob* outBlobPtr);

        nativeDesc.Free(fsAllocation);

        return new NativeSlangBlob(outBlobPtr).ReadBytes();
    }
}
