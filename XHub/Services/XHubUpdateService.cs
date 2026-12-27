using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using XHub.Infrastructure;
using XHub.Platform;

namespace XHub.Services;

public enum XHubUpdateState
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    ReadyToInstall,
    Installing,
    Failed,
}

public sealed record XHubUpdateInfo(
    string Version,
    string CanonicalVersion,
    string DisplayVersion,
    string DownloadUrl,
    long Size,
    string AssetName,
    string NotesUrl,
    DateTime PublishedAtUtc,
    string Sha256 = "");

public sealed record XHubUpdateCheckResult(
    bool Succeeded,
    XHubUpdateInfo? Update,
    string ErrorMessage = "");

/// <summary>
/// Checks GitHub Releases for newer XHub installer assets (<c>XHubSetup-&lt;ver&gt;-win-x64.exe</c>),
/// downloads the installer with progress/integrity checks, and performs an out-of-process silent
/// upgrade and relaunch on Windows.
/// </summary>
public sealed class XHubUpdateService : IDisposable
{
    public const string DefaultFeedUrl = ReleaseFeedService.GitHubReleasesUrl;

    private const int MaxAtomTagsForUpdateCheck = 8;

    private static readonly Regex WindowsInstallerRegex = new(
        @"^XHubSetup-(?<ver>[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.]+)?)-win-x64\.exe$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AssetHtmlInstallerRegex = new(
        @"XHubSetup-(?<ver>[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.]+)?)-win-x64\.exe",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string? _feedOverride;
    private readonly string _updatesDir;
    private readonly EngineVersion _currentVersion;

    public XHubUpdateService(
        string? feedOverride = null,
        HttpClient? http = null,
        string? updatesDir = null,
        EngineVersion? currentVersion = null)
    {
        _feedOverride = feedOverride ?? Environment.GetEnvironmentVariable("XHUB_UPDATE_FEED_URL");
        _ownsHttp = http == null;
        _http = http ?? new HttpClient();
        _http.DefaultRequestHeaders.UserAgent.TryParseAdd(
            $"XEngine-XHub/{(currentVersion ?? VersionInfo.CurrentVersion).Canonical}");
        if (_http.Timeout == TimeSpan.FromSeconds(100))
            _http.Timeout = TimeSpan.FromSeconds(30);
        _updatesDir = updatesDir ?? AppPaths.UpdatesDir;
        _currentVersion = currentVersion ?? VersionInfo.CurrentVersion;
    }

    public EngineVersion CurrentVersion => _currentVersion;

    public static bool CanSelfInstall => OperatingSystem.IsWindows();

    /// <summary>Checks the release feed for an XHub version newer than <see cref="CurrentVersion"/>.</summary>
    public async Task<XHubUpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(_feedOverride))
            return await CheckViaJsonApiAsync(_feedOverride, ct);

        // Primary: rate-limit-free releases.atom + expanded_assets/<tag> (no 60 req/hr quota).
        XHubUpdateCheckResult atomResult = await CheckViaAtomAsync(ct);
        if (atomResult.Succeeded)
            return atomResult;

        // Fallback: GitHub REST API.
        return await CheckViaJsonApiAsync(DefaultFeedUrl, ct);
    }

    private async Task<XHubUpdateCheckResult> CheckViaAtomAsync(CancellationToken ct)
    {
        try
        {
            using HttpRequestMessage atomRequest = GitHubReleaseFeed.CreateGet(
                GitHubReleaseFeed.ReleasesAtomUrl, accept: "application/atom+xml, application/xml, text/xml");
            using HttpResponseMessage atomResponse = await _http.SendAsync(atomRequest, ct);
            if (!atomResponse.IsSuccessStatusCode)
            {
                string msg = $"HTTP {(int)atomResponse.StatusCode}";
                HubLog.Warning($"XHub update Atom check failed: {msg}");
                return new XHubUpdateCheckResult(false, null, msg);
            }

            string atomXml = await atomResponse.Content.ReadAsStringAsync(ct);
            IReadOnlyList<ReleaseTagInfo> tags = GitHubReleaseFeed.ParseAtomFeed(atomXml, MaxAtomTagsForUpdateCheck);
            if (tags.Count == 0)
                return new XHubUpdateCheckResult(false, null, "Empty release feed");

            XHubUpdateInfo? best = null;
            EngineVersion? bestVersion = null;
            bool inspectedAny = false;

            foreach (ReleaseTagInfo tagInfo in tags)
            {
                using HttpRequestMessage assetsRequest = GitHubReleaseFeed.CreateGet(
                    GitHubReleaseFeed.ExpandedAssetsUrlForTag(tagInfo.Tag), accept: "text/html");
                using HttpResponseMessage assetsResponse = await _http.SendAsync(assetsRequest, ct);
                if (!assetsResponse.IsSuccessStatusCode)
                    continue;

                inspectedAny = true;
                string html = await assetsResponse.Content.ReadAsStringAsync(ct);
                XHubUpdateInfo? candidate = ParseLatestUpdateFromAssetHtml(
                    html, tagInfo.Tag, tagInfo.UpdatedUtc, _currentVersion);
                if (candidate == null)
                    continue;

                if (EngineVersion.TryParse(candidate.CanonicalVersion, out EngineVersion candidateVer)
                    && (bestVersion == null || candidateVer.CompareTo(bestVersion) > 0))
                {
                    bestVersion = candidateVer;
                    best = candidate;
                }
            }

            return inspectedAny
                ? new XHubUpdateCheckResult(true, best)
                : new XHubUpdateCheckResult(false, null, "Could not inspect release assets");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new XHubUpdateCheckResult(false, null, "Canceled");
        }
        catch (Exception ex)
        {
            HubLog.Warning($"XHub update Atom check failed: {ex.Message}");
            return new XHubUpdateCheckResult(false, null, ex.Message);
        }
    }

    private async Task<XHubUpdateCheckResult> CheckViaJsonApiAsync(string url, CancellationToken ct)
    {
        try
        {
            using HttpRequestMessage request = GitHubReleaseFeed.CreateGet(url, accept: "application/vnd.github+json");
            using HttpResponseMessage response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                string msg = $"HTTP {(int)response.StatusCode}";
                HubLog.Warning($"XHub update check failed: {msg}");
                return new XHubUpdateCheckResult(false, null, msg);
            }

            string json = await response.Content.ReadAsStringAsync(ct);
            XHubUpdateInfo? latest = ParseLatestUpdate(json, _currentVersion);
            return new XHubUpdateCheckResult(true, latest);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new XHubUpdateCheckResult(false, null, "Canceled");
        }
        catch (Exception ex)
        {
            HubLog.Warning($"XHub update check failed: {ex.Message}");
            return new XHubUpdateCheckResult(false, null, ex.Message);
        }
    }

    /// <summary>
    /// Extracts the highest semantic <c>XHubSetup-*-win-x64.exe</c> strictly newer than
    /// <paramref name="currentVersion"/> from GitHub's <c>expanded_assets/&lt;tag&gt;</c> HTML fragment.
    /// </summary>
    internal static XHubUpdateInfo? ParseLatestUpdateFromAssetHtml(
        string html, string tag, DateTime publishedAtUtc, EngineVersion currentVersion)
    {
        if (string.IsNullOrWhiteSpace(html) || string.IsNullOrWhiteSpace(tag))
            return null;

        XHubUpdateInfo? best = null;
        EngineVersion? bestVersion = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in AssetHtmlInstallerRegex.Matches(html))
        {
            string assetName = match.Value;
            if (!seen.Add(assetName))
                continue;

            string rawVersion = match.Groups["ver"].Value;
            if (!EngineVersion.TryParse(rawVersion, out EngineVersion candidateVersion))
                continue;

            if (candidateVersion.CompareTo(currentVersion) <= 0)
                continue;

            if (bestVersion != null && candidateVersion.CompareTo(bestVersion) <= 0)
                continue;

            bestVersion = candidateVersion;
            best = new XHubUpdateInfo(
                Version: rawVersion,
                CanonicalVersion: candidateVersion.Canonical,
                DisplayVersion: $"XHub {candidateVersion.Canonical}",
                DownloadUrl: GitHubReleaseFeed.AssetDownloadUrl(tag, assetName),
                Size: 0,
                AssetName: assetName,
                NotesUrl: GitHubReleaseFeed.ReleasePageUrl(tag),
                PublishedAtUtc: publishedAtUtc,
                Sha256: "");
        }

        return best;
    }

    /// <summary>
    /// Parses a GitHub Releases JSON array and returns the highest semantic
    /// <c>XHubSetup-*-win-x64.exe</c> asset strictly newer than <paramref name="currentVersion"/>.
    /// Draft releases and editor-only releases are ignored.
    /// </summary>
    internal static XHubUpdateInfo? ParseLatestUpdate(string releasesJson, EngineVersion currentVersion)
    {
        if (string.IsNullOrWhiteSpace(releasesJson))
            return null;

        using JsonDocument doc = JsonDocument.Parse(releasesJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return null;

        XHubUpdateInfo? best = null;
        EngineVersion? bestVersion = null;

        foreach (JsonElement release in doc.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out JsonElement draft) && draft.ValueKind == JsonValueKind.True)
                continue;

            if (!release.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
                continue;

            string notesUrl = GetString(release, "html_url");
            DateTime publishedAt = DateTime.MinValue;
            if (release.TryGetProperty("published_at", out JsonElement pubEl)
                && pubEl.ValueKind == JsonValueKind.String
                && pubEl.TryGetDateTime(out DateTime parsedDate))
            {
                publishedAt = parsedDate.ToUniversalTime();
            }

            foreach (JsonElement asset in assets.EnumerateArray())
            {
                string name = GetString(asset, "name");
                Match match = WindowsInstallerRegex.Match(name);
                if (!match.Success)
                    continue;

                string rawVersion = match.Groups["ver"].Value;
                if (!EngineVersion.TryParse(rawVersion, out EngineVersion candidateVersion))
                    continue;

                if (candidateVersion.CompareTo(currentVersion) <= 0)
                    continue;

                if (bestVersion != null && candidateVersion.CompareTo(bestVersion) <= 0)
                    continue;

                string downloadUrl = GetString(asset, "browser_download_url");
                if (string.IsNullOrWhiteSpace(downloadUrl))
                    continue;

                long size = 0;
                if (asset.TryGetProperty("size", out JsonElement sizeEl) && sizeEl.ValueKind == JsonValueKind.Number)
                    size = sizeEl.GetInt64();

                // GitHub API exposes "digest": "sha256:<hex>" on newer releases.
                string sha256 = ExtractSha256(GetString(asset, "digest"));

                bestVersion = candidateVersion;
                best = new XHubUpdateInfo(
                    Version: rawVersion,
                    CanonicalVersion: candidateVersion.Canonical,
                    DisplayVersion: $"XHub {candidateVersion.Canonical}",
                    DownloadUrl: downloadUrl,
                    Size: size,
                    AssetName: name,
                    NotesUrl: notesUrl,
                    PublishedAtUtc: publishedAt,
                    Sha256: sha256);
            }
        }

        return best;
    }

    /// <summary>Downloads the installer to the updates cache directory with progress and integrity checks.</summary>
    public async Task<string> DownloadUpdateAsync(
        XHubUpdateInfo update,
        IProgress<(long BytesDone, long BytesTotal)>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(_updatesDir);
        string safeName = Path.GetFileName(update.AssetName);
        string finalPath = Path.Combine(_updatesDir, safeName);
        string tempPath = finalPath + ".part";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, update.DownloadUrl);
            using HttpResponseMessage response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"HTTP {(int)response.StatusCode}");

            long totalBytes = response.Content.Headers.ContentLength ?? update.Size;
            long bytesDone = 0;

            await using (Stream source = await response.Content.ReadAsStreamAsync(ct))
            await using (var target = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                byte[] buffer = new byte[64 * 1024];
                var sw = Stopwatch.StartNew();
                TimeSpan lastEmit = TimeSpan.Zero;
                progress?.Report((0, totalBytes));

                while (true)
                {
                    int read = await source.ReadAsync(buffer, ct);
                    if (read == 0) break;
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                    bytesDone += read;

                    if (sw.Elapsed - lastEmit >= TimeSpan.FromMilliseconds(120))
                    {
                        progress?.Report((bytesDone, totalBytes));
                        lastEmit = sw.Elapsed;
                    }
                }
            }

            if (bytesDone <= 0)
                throw new InvalidOperationException("Downloaded installer is empty.");

            if (update.Size > 0 && bytesDone != update.Size)
                throw new InvalidOperationException($"Size mismatch: expected {update.Size}, got {bytesDone}.");

            if (!string.IsNullOrWhiteSpace(update.Sha256))
            {
                string actualHash = await ComputeSha256Async(tempPath, ct);
                if (!string.Equals(actualHash, update.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"SHA-256 mismatch: expected {update.Sha256}, got {actualHash}.");
            }

            progress?.Report((bytesDone, totalBytes > 0 ? totalBytes : bytesDone));
            File.Move(tempPath, finalPath, overwrite: true);
            return finalPath;
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    /// <summary>
    /// Spawns a detached helper script that waits for the current XHub process to exit, runs the
    /// downloaded Inno Setup installer silently into the current install directory, verifies the
    /// executable was actually replaced, and relaunches <c>XHub.exe</c>. Caller should immediately
    /// shut down the application after returning true.
    /// </summary>
    public bool ApplyUpdateAndRestart(string installerPath, string? expectedVersion = null)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        if (!File.Exists(installerPath))
            throw new FileNotFoundException("Downloaded installer not found.", installerPath);

        string? processDir = !string.IsNullOrWhiteSpace(Environment.ProcessPath)
            ? Path.GetDirectoryName(Environment.ProcessPath)
            : null;
        string installDir = (processDir ?? AppContext.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string exePath = Path.Combine(installDir, "XHub.exe");
        int pid = Environment.ProcessId;

        Directory.CreateDirectory(_updatesDir);
        Directory.CreateDirectory(AppPaths.LogsDir);
        string scriptPath = Path.Combine(_updatesDir, $"apply-update-{Guid.NewGuid():N}.ps1");
        string logPath = Path.Combine(AppPaths.LogsDir, "update-helper.log");
        string innoLogPath = Path.Combine(AppPaths.LogsDir, "inno-setup.log");

        string script = BuildWindowsUpdateScript(
            pid, installerPath, installDir, exePath, scriptPath, logPath, innoLogPath, expectedVersion);

        // Explicit UTF-8 with BOM so Windows PowerShell 5.1 always decodes non-ASCII paths cleanly.
        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        string shellExe = ResolvePowerShellExecutable();
        var startInfo = new ProcessStartInfo
        {
            FileName = shellExe,
            Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _updatesDir,
        };

        Process? spawned = Process.Start(startInfo);
        if (spawned == null)
        {
            TryDeleteFile(scriptPath);
            return false;
        }

        HubLog.Info($"Launched XHub updater helper (pid {spawned.Id}) for {installerPath} -> {installDir} (log: {logPath})");
        return true;
    }

    internal static string BuildWindowsUpdateScript(
        int targetPid,
        string installerPath,
        string installDir,
        string exePath,
        string scriptPath,
        string logPath,
        string innoLogPath,
        string? expectedVersion = null,
        bool relaunchApp = true)
    {
        string escapedInstaller = EscapePowerShellSingleQuoted(installerPath);
        string escapedInstallDir = EscapePowerShellSingleQuoted(installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string escapedExePath = EscapePowerShellSingleQuoted(exePath);
        string escapedScriptPath = EscapePowerShellSingleQuoted(scriptPath);
        string escapedLogPath = EscapePowerShellSingleQuoted(logPath);
        string escapedInnoLogPath = EscapePowerShellSingleQuoted(innoLogPath);
        string escapedExpectedVersion = EscapePowerShellSingleQuoted(expectedVersion?.Trim() ?? "");
        string relaunchLiteral = relaunchApp ? "$true" : "$false";

        return $$"""
            $ErrorActionPreference = 'Stop'
            $targetPid = {{targetPid}}
            $installer = '{{escapedInstaller}}'
            $installDir = '{{escapedInstallDir}}'
            $exePath = '{{escapedExePath}}'
            $selfScript = '{{escapedScriptPath}}'
            $helperLog = '{{escapedLogPath}}'
            $innoLog = '{{escapedInnoLogPath}}'
            $expectedVersion = '{{escapedExpectedVersion}}'
            $relaunchApp = {{relaunchLiteral}}

            function Write-UpdateLog([string]$message) {
                try {
                    $dir = Split-Path -Parent $helperLog
                    if ($dir -and -not (Test-Path -LiteralPath $dir)) {
                        New-Item -ItemType Directory -Path $dir -Force | Out-Null
                    }
                    $stamp = (Get-Date).ToUniversalTime().ToString('o')
                    Add-Content -LiteralPath $helperLog -Value "$stamp $message" -Encoding UTF8
                } catch { }
            }

            function Get-ExeVersionInfo([string]$path) {
                if (-not (Test-Path -LiteralPath $path)) { return @{ Product = ''; File = ''; WriteUtc = $null } }
                try {
                    $vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($path)
                    $item = Get-Item -LiteralPath $path
                    return @{
                        Product = [string]$vi.ProductVersion
                        File = [string]$vi.FileVersion
                        WriteUtc = $item.LastWriteTimeUtc
                    }
                } catch {
                    return @{ Product = ''; File = ''; WriteUtc = $null }
                }
            }

            function Test-DirWritable([string]$dir) {
                try {
                    if (-not (Test-Path -LiteralPath $dir)) { return $false }
                    $probe = Join-Path $dir ".xhub-write-test-$([Guid]::NewGuid().ToString('N'))"
                    [System.IO.File]::WriteAllText($probe, 'ok')
                    Remove-Item -LiteralPath $probe -Force -ErrorAction SilentlyContinue
                    return $true
                } catch {
                    return $false
                }
            }

            function Start-AppIfPresent {
                if ($relaunchApp -and (Test-Path -LiteralPath $exePath)) {
                    Start-Process -FilePath $exePath -WorkingDirectory $installDir
                }
            }

            Write-UpdateLog "Update helper started. targetPid=$targetPid expected='$expectedVersion' installer='$installer' installDir='$installDir'"
            try {
                $deadline = (Get-Date).AddSeconds(30)
                while ((Get-Date) -lt $deadline) {
                    $proc = Get-Process -Id $targetPid -ErrorAction SilentlyContinue
                    if (-not $proc) { break }
                    Start-Sleep -Milliseconds 200
                }

                # Ensure no other XHub instance running from the same installDir still locks DLLs.
                $siblingDeadline = (Get-Date).AddSeconds(10)
                while ((Get-Date) -lt $siblingDeadline) {
                    $locked = $false
                    $siblings = Get-Process -Name 'XHub' -ErrorAction SilentlyContinue
                    foreach ($s in $siblings) {
                        try {
                            if ($s.Path -and (Split-Path -Parent $s.Path) -ieq $installDir) {
                                $locked = $true
                                break
                            }
                        } catch { }
                    }
                    if (-not $locked) { break }
                    Start-Sleep -Milliseconds 250
                }

                $before = Get-ExeVersionInfo $exePath
                Write-UpdateLog "Before install: Product='$($before.Product)' File='$($before.File)' WriteUtc='$($before.WriteUtc)'"

                # Pass ONE pre-quoted command-line string so paths with spaces (e.g. "C:\Program Files\XEngine\XHub")
                # are NEVER split by PowerShell's Start-Process array joining bug.
                $setupArgs = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /SP- /NOCANCEL /LOG="' + $innoLog + '" /DIR="' + $installDir + '"'
                $needsElevation = -not (Test-DirWritable $installDir)
                Write-UpdateLog "Launching installer (elevate=$needsElevation): $setupArgs"

                $startParams = @{
                    FilePath = $installer
                    ArgumentList = $setupArgs
                    Wait = $true
                    PassThru = $true
                }
                if ($needsElevation) {
                    $startParams['Verb'] = 'RunAs'
                }

                $setup = Start-Process @startParams
                $exitCode = if ($null -ne $setup) { $setup.ExitCode } else { -1 }
                $after = Get-ExeVersionInfo $exePath
                Write-UpdateLog "Installer finished: ExitCode=$exitCode AfterProduct='$($after.Product)' AfterFile='$($after.File)' AfterWriteUtc='$($after.WriteUtc)'"

                $versionOk = ($expectedVersion.Length -eq 0) -or ($after.Product -like "*$expectedVersion*") -or ($after.File -like "$expectedVersion*")
                if ($exitCode -eq 0 -and $versionOk -and (Test-Path -LiteralPath $exePath)) {
                    Write-UpdateLog "Update verified successfully. Relaunching '$exePath'."
                    Start-AppIfPresent
                    Remove-Item -LiteralPath $installer -Force -ErrorAction SilentlyContinue
                } else {
                    Write-UpdateLog "ERROR: Update did not apply cleanly (ExitCode=$exitCode, versionOk=$versionOk). Keeping installer at '$installer'."
                    # Launch the interactive installer pointing at the exact directory so the user can see/complete the upgrade.
                    if ($relaunchApp -and (Test-Path -LiteralPath $installer)) {
                        $interactiveArgs = '/DIR="' + $installDir + '"'
                        Start-Process -FilePath $installer -ArgumentList $interactiveArgs
                    } else {
                        Start-AppIfPresent
                    }
                }
            } catch {
                Write-UpdateLog "EXCEPTION: $($_.Exception.Message)"
                Start-AppIfPresent
            } finally {
                Remove-Item -LiteralPath $selfScript -Force -ErrorAction SilentlyContinue
            }
            """;
    }

    private static string ResolvePowerShellExecutable()
    {
        string systemPowerShell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(systemPowerShell) ? systemPowerShell : "powershell.exe";
    }

    private static string EscapePowerShellSingleQuoted(string value) => value.Replace("'", "''");

    private static string ExtractSha256(string digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
            return "";
        const string prefix = "sha256:";
        if (digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return digest[prefix.Length..].Trim();
        return "";
    }

    private static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using FileStream stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        byte[] hash = await sha.ComputeHashAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            HubLog.Warning($"Failed to delete temp file {path}: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
