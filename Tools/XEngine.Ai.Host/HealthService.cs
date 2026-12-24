using ModelContextProtocol.Protocol;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host;

/// <summary>Bounded, read-only discovery. A stale or unresponsive endpoint never prevents
/// offline inspection and does not trigger a launch.</summary>
internal sealed class HealthService(ProjectDescriptor project, AiEdition edition, EditorOptions? options = null)
{
    internal sealed record Probe(EditorInstance? Instance, Tool[] Tools, string? Error = null);

    internal static async Task<Probe> ProbeAsync(ProjectDescriptor project, CancellationToken ct = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await using var session = await EditorConnection.ConnectAsync(project, deadline.Token);
            if (session == null) return new(null, [], EditorConnection.Offline(project.ProjectRoot).Code);
            return new(session.State, await ToolRouter.ReadToolsAsync(session, deadline.Token));
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { return new(null, [], e.Message); }
    }

    public HostHealthSnapshot GetSnapshot()
    {
        Probe probe = options?.Mode == "off" ? new(null, []) : ProbeAsync(project).GetAwaiter().GetResult();
        string[] names = probe.Tools.Select(t => t.Name).Order(StringComparer.Ordinal).ToArray();
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", names))));
        return new("healthy", "0.1.0", ProtocolConstants.CurrentVersion, edition.ToWireName(), project,
            probe.Instance != null, probe.Instance is { } s
                ? new(s.InstanceId, null, s.ProjectId, hash, s, names, names.Where(n => ToolRouter.Callable(s, n)).ToArray())
                : null, DateTimeOffset.UtcNow);
    }
}
