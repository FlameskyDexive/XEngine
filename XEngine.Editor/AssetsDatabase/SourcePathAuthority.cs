using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace XEngine.Editor;

/// <summary>Background/initialization-only binding of a watcher root and a real open source file.
/// Unknown platforms, symlinks and paths whose handle identity cannot be established fail closed.</summary>
internal static class SourcePathAuthority
{
    internal readonly record struct NativeIdentity(ulong Device, ulong Inode);
    internal readonly record struct RootBinding(string LogicalRoot, string FinalRoot, NativeIdentity Identity);

    internal static bool TryBindRoot(string root, out RootBinding binding)
    {
        binding = default;
        try
        {
            string logical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if ((File.GetAttributes(logical) & FileAttributes.ReparsePoint) != 0) return false;
            using SafeFileHandle? handle = OpenDirectory(logical);
            if (handle == null || handle.IsInvalid || !TryIdentity(handle,out var id) || !TryFinalPath(handle,out string? path)) return false;
            binding = new(logical, Path.TrimEndingDirectorySeparator(path), id);
            return true;
        }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    internal static bool CheckSource(RootBinding binding, string path, SafeFileHandle source)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string relative = Path.GetRelativePath(binding.LogicalRoot, full);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return false;
            if (!TryBindRoot(binding.LogicalRoot, out var current) || current != binding) return false;
            string segment = binding.LogicalRoot;
            foreach (string part in relative.Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.RemoveEmptyEntries))
            {
                if (part is "." or "..") return false;
                segment = Path.Combine(segment,part);
                if ((File.GetAttributes(segment) & FileAttributes.ReparsePoint) != 0) return false;
            }
            if (!TryFinalPath(source,out string? actual)) return false;
            string expected = Path.GetFullPath(Path.Combine(binding.FinalRoot,relative));
            return string.Equals(actual,expected,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    internal static bool TryIdentity(SafeFileHandle handle, out NativeIdentity id)
    {
        id = default;
        if (OperatingSystem.IsWindows())
        {
            if (!GetFileInformationByHandle(handle, out var info)) return false;
            ulong fileIndex = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
            if (fileIndex == 0) return false;
            id = new(info.VolumeSerialNumber, fileIndex);
            return true;
        }
        if (OperatingSystem.IsLinux())
        {
            IntPtr buf = Marshal.AllocHGlobal(256);
            try
            {
                int fd = checked((int)handle.DangerousGetHandle());
                if (statx(fd, "", 0x1000, 0x100, buf) != 0 || (Marshal.ReadInt32(buf) & 0x100) == 0) return false;
                ulong device = ((ulong)(uint)Marshal.ReadInt32(buf, 136) << 32) | (uint)Marshal.ReadInt32(buf, 140);
                ulong inode = unchecked((ulong)Marshal.ReadInt64(buf, 32));
                if (inode == 0) return false;
                id = new(device, inode);
                return true;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or OverflowException) { return false; }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return false;
    }

    private static SafeFileHandle? OpenDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) return CreateFileW(path,0x80,7,IntPtr.Zero,3,0x02000000|0x00200000,IntPtr.Zero);
        if (OperatingSystem.IsLinux())
        {
            int fd=open(path,0x10000|0x20000|0x80000); // O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC
            return fd < 0 ? null : new SafeFileHandle((IntPtr)fd,ownsHandle:true);
        }
        return null;
    }

    private static bool TryFinalPath(SafeFileHandle handle, out string path)
    {
        path = "";
        if (OperatingSystem.IsWindows())
        {
            var sb=new StringBuilder(512); uint n=GetFinalPathNameByHandleW(handle,sb,(uint)sb.Capacity,0);
            if (n==0 || n>=32768) return false;
            if (n>=sb.Capacity) { sb.EnsureCapacity(checked((int)n+1)); n=GetFinalPathNameByHandleW(handle,sb,(uint)sb.Capacity,0); }
            if (n==0 || n>=sb.Capacity) return false;
            path=sb.ToString(); return true;
        }
        if (OperatingSystem.IsLinux())
        {
            byte[] buffer=new byte[8192]; int fd=checked((int)handle.DangerousGetHandle());
            long n=readlink("/proc/self/fd/"+fd,buffer,(nuint)buffer.Length);
            if (n<=0 || n>=buffer.Length) return false;
            path=Encoding.UTF8.GetString(buffer,0,(int)n);
            return path.StartsWith('/') && !path.EndsWith(" (deleted)",StringComparison.Ordinal);
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes, CreationTimeLow, CreationTimeHigh, LastAccessTimeLow, LastAccessTimeHigh,
            LastWriteTimeLow, LastWriteTimeHigh, VolumeSerialNumber, FileSizeHigh, FileSizeLow,
            NumberOfLinks, FileIndexHigh, FileIndexLow;
    }
    [DllImport("kernel32.dll", SetLastError=true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out ByHandleFileInformation info);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder path,uint length,uint flags);
    [DllImport("libc", SetLastError=true, EntryPoint="statx")]
    private static extern int statx(int fd,string pathname,int flags,uint mask,IntPtr buffer);
    [DllImport("libc", SetLastError=true, EntryPoint="open")]
    private static extern int open(string path,int flags);
    [DllImport("libc", SetLastError=true, EntryPoint="readlink")]
    private static extern long readlink(string path,byte[] buffer,nuint size);
}
