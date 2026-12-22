namespace XEngine.Editor;
public partial class EditorAssetBackend
{
    // Null until the project's asset watcher starts, and after disposal. Inspector sessions must
    // remain unbound/unknown then, rather than implicitly creating a second watcher.
    internal AssetWatcher? SourceUnitWatcher => _watcher;
    internal bool OwnsProject(Projects.Project project) => ReferenceEquals(_project, project);
}
