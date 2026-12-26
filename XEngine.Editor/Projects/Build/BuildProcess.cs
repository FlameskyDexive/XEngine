using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace XEngine.Editor.Build;

/// <summary>Owns the lifetime of a tool started for a player build.</summary>
internal static class BuildProcess
{
    // Canceling a pipe read or WaitForExitAsync alone leaves the tool writing into the
    // staging directory. Terminate the process tree before that directory can be reused.
    internal static void Stop(Process process)
    {
        if (process.HasExited) return;
        try { process.Kill(entireProcessTree: true); }
        catch (System.InvalidOperationException) when (process.HasExited) { return; }
        process.WaitForExit();
    }

    internal static async Task<(string Stdout, string Stderr)> ReadOutputAsync(
        Process process, CancellationToken cancellation)
    {
        try
        {
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellation);
            Task<string> stderr = process.StandardError.ReadToEndAsync(cancellation);
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            return (await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }
        finally
        {
            Stop(process);
        }
    }
}
