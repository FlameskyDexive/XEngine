// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace XEngine.LocalSql.Native;

/// <summary>
/// Native P/Invoke declarations for <c>xengine_sqlite3mc</c> (SQLite3 Multiple Ciphers v2.8.0 / SQLite 3.54.1).
/// NativeAOT-compatible (<see cref="DllImportAttribute"/> + custom <see cref="NativeLibrary.SetDllImportResolver"/>).
/// </summary>
internal static unsafe class SqliteMcInterop
{
    internal const string LibraryName = "xengine_sqlite3mc";

    internal const int SQLITE_OPEN_READONLY = 0x00000001;
    internal const int SQLITE_OPEN_READWRITE = 0x00000002;
    internal const int SQLITE_OPEN_CREATE = 0x00000004;
    internal const int SQLITE_OPEN_URI = 0x00000040;
    internal const int SQLITE_OPEN_MEMORY = 0x00000080;
    internal const int SQLITE_OPEN_FULLMUTEX = 0x00010000;

    internal const int SQLITE_INTEGER = 1;
    internal const int SQLITE_FLOAT = 2;
    internal const int SQLITE_TEXT = 3;
    internal const int SQLITE_BLOB = 4;
    internal const int SQLITE_NULL = 5;

    internal static readonly nint SQLITE_TRANSIENT = new(-1);

    private static int s_resolverInstalled;

    internal static void EnsureResolverInstalled()
    {
        if (System.Threading.Interlocked.Exchange(ref s_resolverInstalled, 1) != 0)
            return;

        NativeLibrary.SetDllImportResolver(typeof(SqliteMcInterop).Assembly, ResolveLibrary);
    }

    private static nint ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibraryName, StringComparison.Ordinal))
            return nint.Zero;

        // iOS links static libxengine_sqlite3mc.a into the app binary.
        if (OperatingSystem.IsIOS())
            return NativeLibrary.GetMainProgramHandle();

        if (NativeLibrary.TryLoad(libraryName, assembly, searchPath, out nint handle))
            return handle;

        string platformFile = OperatingSystem.IsWindows()
            ? "xengine_sqlite3mc.dll"
            : OperatingSystem.IsMacOS()
                ? "libxengine_sqlite3mc.dylib"
                : "libxengine_sqlite3mc.so";

        string rid = GetCurrentRid();
        string baseDir = AppContext.BaseDirectory;

        // 1. Standard player layout: runtimes/{rid}/native/<lib>
        string candidate = Path.Combine(baseDir, "runtimes", rid, "native", platformFile);
        if (TryLoadPath(candidate, out handle))
            return handle;

        // 2. Side-by-side next to executable / test host
        candidate = Path.Combine(baseDir, platformFile);
        if (TryLoadPath(candidate, out handle))
            return handle;

        // 3. Editor / PackageCache / source tree plugin layout
        string pluginSubPath = GetPluginSubPath();
        string? assemblyDir = Path.GetDirectoryName(assembly.Location);
        if (TrySearchParents(assemblyDir, pluginSubPath, platformFile, out handle))
            return handle;
        if (TrySearchParents(baseDir, pluginSubPath, platformFile, out handle))
            return handle;

        return nint.Zero;
    }

    private static bool TrySearchParents(string? startDir, string pluginSubPath, string platformFile, out nint handle)
    {
        handle = nint.Zero;
        string? dir = startDir;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string direct = Path.Combine(dir, pluginSubPath, platformFile);
            if (TryLoadPath(direct, out handle))
                return true;

            string inPackages = Path.Combine(dir, "Packages", "com.xengine.localsql", pluginSubPath, platformFile);
            if (TryLoadPath(inPackages, out handle))
                return true;

            dir = Path.GetDirectoryName(dir);
        }
        return false;
    }

    private static bool TryLoadPath(string path, out nint handle)
    {
        handle = nint.Zero;
        return File.Exists(path) && NativeLibrary.TryLoad(path, out handle);
    }

    private static string GetCurrentRid()
    {
        string arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            Architecture.X86 => "x86",
            _ => "x64",
        };
        if (OperatingSystem.IsWindows()) return "win-" + arch;
        if (OperatingSystem.IsMacOS()) return "osx-" + arch;
        if (OperatingSystem.IsAndroid()) return "android-" + arch;
        return "linux-" + arch;
    }

    private static string GetPluginSubPath()
    {
        string arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        if (OperatingSystem.IsWindows())
            return Path.Combine("Plugins", "Windows", arch);
        if (OperatingSystem.IsMacOS())
            return Path.Combine("Plugins", "macOS");
        if (OperatingSystem.IsAndroid())
            return Path.Combine("Plugins", "Android", arch == "arm64" ? "arm64-v8a" : "armeabi-v7a");
        return Path.Combine("Plugins", "Linux", arch);
    }

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint sqlite3_libversion();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint sqlite3mc_version();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_open_v2(byte* filenameUtf8, out nint ppDb, int flags, byte* zVfs);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_close_v2(nint db);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_busy_timeout(nint db, int ms);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_errcode(nint db);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_extended_errcode(nint db);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint sqlite3_errmsg(nint db);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint sqlite3_errstr(int code);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_changes(nint db);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern long sqlite3_last_insert_rowid(nint db);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_exec(nint db, byte* sqlUtf8, nint callback, nint arg, out nint errmsg);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void sqlite3_free(nint ptr);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_prepare_v2(nint db, byte* sqlUtf8, int nByte, out nint ppStmt, out byte* pzTail);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_finalize(nint stmt);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_reset(nint stmt);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_clear_bindings(nint stmt);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_step(nint stmt);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_bind_parameter_count(nint stmt);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_bind_parameter_index(nint stmt, byte* nameUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_bind_null(nint stmt, int index);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_bind_int64(nint stmt, int index, long value);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_bind_double(nint stmt, int index, double value);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_bind_text(nint stmt, int index, byte* utf8, int length, nint destructor);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_bind_blob(nint stmt, int index, byte* data, int length, nint destructor);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_column_count(nint stmt);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint sqlite3_column_name(nint stmt, int col);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_column_type(nint stmt, int col);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern long sqlite3_column_int64(nint stmt, int col);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern double sqlite3_column_double(nint stmt, int col);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint sqlite3_column_text(nint stmt, int col);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint sqlite3_column_blob(nint stmt, int col);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_column_bytes(nint stmt, int col);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_key_v2(nint db, byte* zDbName, byte* pKey, int nKey);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3_rekey_v2(nint db, byte* zDbName, byte* pKey, int nKey);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3mc_config(nint db, byte* paramName, int newValue);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int sqlite3mc_config_cipher(nint db, byte* cipherName, byte* paramName, int newValue);

    internal static string ReadUtf8(nint ptr)
        => ptr == nint.Zero ? string.Empty : Marshal.PtrToStringUTF8(ptr) ?? string.Empty;
}
