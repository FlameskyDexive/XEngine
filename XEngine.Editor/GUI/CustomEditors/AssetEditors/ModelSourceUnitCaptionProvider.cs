using System;
using System.Globalization;
using System.IO;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Inspector;

/// <summary>All host callbacks are made on the editor thread, never on a file-watcher thread.</summary>
internal interface IModelSourceUnitUiHost
{
    Project? CurrentProject { get; }
    EditorAssetBackend? Backend { get; }
    AssetWatcher? Watcher(EditorAssetBackend backend);
    bool IsVisible(DockPanel panel);
    void Register(ModelSourceUnitCaptionProvider provider);
    void Unregister(ModelSourceUnitCaptionProvider provider);
    void RequestRepaint(DockPanel panel);
}

internal sealed class EditorModelSourceUnitUiHost(EditorApplication editor) : IModelSourceUnitUiHost
{
    public Project? CurrentProject => Project.Current;
    public EditorAssetBackend? Backend => EditorAssetBackend.Instance;
    public AssetWatcher? Watcher(EditorAssetBackend backend) => backend.SourceUnitWatcher;
    public bool IsVisible(DockPanel panel) => editor.IsModelUnitPanelVisible(panel);
    public void Register(ModelSourceUnitCaptionProvider provider) => editor.RegisterModelUnitProvider(provider);
    public void Unregister(ModelSourceUnitCaptionProvider provider) => editor.UnregisterModelUnitProvider(provider);
    public void RequestRepaint(DockPanel panel) => editor.RequestContinuousRedraw(panel);
}

/// <summary>
/// One panel's active source caption. The worker owns all file I/O. The host calls Tick on the
/// editor thread even when on-demand rendering retains the surface; only state changes repaint.
/// </summary>
internal sealed class ModelSourceUnitCaptionProvider : IModelSourceUnitCaptionProvider
{
    private readonly DockPanel _panel;
    private readonly IModelSourceUnitUiHost _host;
    private readonly Func<ModelSourceUnitProbeValue, string?> _formatter;
    private Project? _project;
    private EditorAssetBackend? _backend;
    private AssetWatcher? _watcher;
    private ModelSourceUnitWatchSession? _session;
    private Guid _guid;
    private string? _relativePath, _absolutePath;
    private ModelSourceUnitProbeValue? _lastDrawnValue, _formattedValue;
    private long _lastDrawnVersion = -1, _formattedVersion = -1;
    private CultureSnapshot _lastDrawnCulture, _formattedCulture;
    private bool _formatted, _registered, _disposed;
    private string? _caption;

    internal ModelSourceUnitCaptionProvider(DockPanel panel, IModelSourceUnitUiHost host,
        Func<ModelSourceUnitProbeValue, string?>? formatter = null)
    {
        _panel = panel ?? throw new ArgumentNullException(nameof(panel));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _formatter = formatter ?? FormatSourceUnit;
    }
    private static string? FormatSourceUnit(ModelSourceUnitProbeValue value)
        => UnitySourceUnitCaptionFormatter.TryFormatFbx(value.FbxScaleCentimeters, value.Origin,
            provider: null, out var caption) ? caption : null;

    public string? GetCaption(Project project, AssetEntry entry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!ReferenceEquals(project, _host.CurrentProject) || entry.Guid == Guid.Empty
            || !Path.GetExtension(entry.Path.AsSpan()).Equals(".fbx".AsSpan(), StringComparison.OrdinalIgnoreCase))
        { Clear(); return null; }
        if (!ReferenceEquals(project, _project) || entry.Guid != _guid
            || !string.Equals(entry.Path, _relativePath, StringComparison.Ordinal))
        {
            Clear();
            _project = project; _guid = entry.Guid; _relativePath = entry.Path;
            _absolutePath = AssetPath(project, entry.Path);
        }
        if (_absolutePath == null) return null;
        if (!_registered) { _registered = true; _host.Register(this); }
        RefreshSession();
        var value = _session?.Value;
        var key = _session?.Coordinator.Key;
        if (value is not { IsValid: true } valid || key == null)
        { ResetCaption(); return null; }
        long version = key.Value.SourceVersion;
        var culture = CultureSnapshot.Current();
        if (!_formatted || _formattedVersion != version || !Nullable.Equals(_formattedValue, valid)
            || !_formattedCulture.Matches(culture))
        {
            _caption = _formatter(valid);
            _formatted = true; _formattedValue = valid; _formattedVersion = version; _formattedCulture = culture;
        }
        // The watcher may invalidate during formatting. Do not return the old cached label if
        // the final guard observes it; source events never call UI code from the watcher thread.
        if (!Nullable.Equals(_session!.Value, valid)) { ResetCaption(); return null; }
        _lastDrawnValue = valid; _lastDrawnVersion = version; _lastDrawnCulture = culture;
        return _caption;
    }

    internal void Tick()
    {
        if (_disposed || !_registered) return;
        if (!_host.IsVisible(_panel)) { Clear(); return; }
        if (!ReferenceEquals(_project, _host.CurrentProject))
        {
            Clear(); _host.RequestRepaint(_panel); return;
        }
        bool bindingChanged = RefreshSession();
        var value = _session?.Value;
        var key = _session?.Coordinator.Key;
        long version = value != null && key != null ? key.Value.SourceVersion : -1;
        if (bindingChanged || !Nullable.Equals(value, _lastDrawnValue) || version != _lastDrawnVersion
            || (value is { IsValid: true } && !_lastDrawnCulture.Matches(CultureSnapshot.Current())))
            _host.RequestRepaint(_panel);
    }

    private bool RefreshSession()
    {
        if (_project == null || _absolutePath == null) return false;
        var backend = _host.Backend;
        var watcher = backend != null && backend.OwnsProject(_project) ? _host.Watcher(backend) : null;
        bool changed = !ReferenceEquals(backend, _backend) || !ReferenceEquals(watcher, _watcher);
        if (changed)
        {
            _session?.Dispose(); _session = null; ResetCaption();
            _backend = backend; _watcher = watcher;
        }
        bool currentEntry = watcher != null && backend!.GetEntry(_guid) is { } entry
            && string.Equals(entry.Path, _relativePath, StringComparison.Ordinal);
        if (!currentEntry && _session != null)
        { _session.Dispose(); _session = null; ResetCaption(); changed = true; }
        if (currentEntry && _session == null)
        {
            _session = new ModelSourceUnitWatchSession(watcher!, _project, _guid, _absolutePath,
                new object(), _project.TempPath);
            changed = true;
        }
        _session?.Update();
        return changed;
    }

    // This is pure path manipulation, only on selection change. The watched reader validates
    // the source handles/root on a worker. Package paths are not observed by the Assets watcher.
    private static string? AssetPath(Project project, string relative)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)
                || relative.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith("Packages\\", StringComparison.OrdinalIgnoreCase)) return null;
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.AssetsPath)) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(Path.Combine(root, relative));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return full.StartsWith(root, comparison) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private void ResetCaption()
    {
        _lastDrawnValue = null; _lastDrawnVersion = -1;
        _formattedValue = null; _formattedVersion = -1; _formatted = false; _caption = null;
        _lastDrawnCulture = default; _formattedCulture = default;
    }

    // G-format numbers depend on culture, including mutable NumberFormat properties. Retain only
    // the identity and relevant strings so idle ticks detect in-place changes without formatting.
    private readonly record struct CultureSnapshot(CultureInfo Culture, string DecimalSeparator,
        string PositiveSign, string NegativeSign)
    {
        public static CultureSnapshot Current()
        {
            var culture = CultureInfo.CurrentCulture;
            var number = culture.NumberFormat;
            return new(culture, number.NumberDecimalSeparator, number.PositiveSign, number.NegativeSign);
        }
        public bool Matches(CultureSnapshot other)
            => ReferenceEquals(Culture, other.Culture) && DecimalSeparator == other.DecimalSeparator
                && PositiveSign == other.PositiveSign && NegativeSign == other.NegativeSign;
    }

    public void Clear()
    {
        _session?.Dispose(); _session = null;
        _project = null; _backend = null; _watcher = null; _guid = Guid.Empty;
        _relativePath = null; _absolutePath = null; ResetCaption();
        if (_registered) { _registered = false; _host.Unregister(this); }
    }
    public void Dispose() { if (_disposed) return; Clear(); _disposed = true; }
}
