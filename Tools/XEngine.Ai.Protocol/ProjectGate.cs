using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XEngine.Ai.Protocol;

/// <summary>Short-lived file locks coordinate independent hosts and the editor. Only the
/// editor acquires the exclusive project lease. No marker is deleted to take ownership.</summary>
public static class ProjectGate
{
    public static async Task<FileStream> AcquireAsync(string root, string purpose, CancellationToken ct)
    {
        string key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root)));
        string dir = purpose == "create" ? Path.GetTempPath() : Path.Combine(root, "Temp");
        if (purpose != "create")
        {
            if (new DirectoryInfo(dir).LinkTarget != null) throw new IOException("Refusing a linked project Temp directory.");
            Directory.CreateDirectory(dir);
        }
        string file = Path.Combine(dir, $"xengine-{purpose}-{key}.lock");
        if (new FileInfo(file).LinkTarget != null) throw new IOException("Refusing a linked coordination file.");
        long start = Environment.TickCount64;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (File.Exists(file) && Environment.TickCount64 - start < 120000) { await Task.Delay(80, ct); }
        }
    }

    public static bool Occupied(string root)
    {
        string path = Path.Combine(root, "Temp", "EditorProject.lock");
        if (!File.Exists(path)) return false;
        try
        {
            using var probe = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return false;
        }
        catch (IOException) { return true; }
    }
}
