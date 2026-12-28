using System.IO;

using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Scripting;

namespace XEngine.Editor.Importers;

/// <summary>
/// Tracks .cs script files. Does not produce an EngineObject -
/// scripts are compiled externally. Requests a recompile check whenever a
/// script is imported; <see cref="ScriptAssemblyManager"/> performs the
/// authoritative staleness and on-disk assembly change checks.
/// </summary>
[ImporterFor(".cs")]
public class ScriptImporter : AssetImporter
{
    /// <summary>Main-thread importer: touches main-only editor state / user code.</summary>
    public override bool RequiresMainThread => true;

    public override int Version => 1;

    public override bool IsEditorOnlyAsset => true;

    public override bool Import(ImportContext ctx)
    {
        // Always notify ScriptAssemblyManager instead of comparing only against
        // project.GameAssemblyPath: an external build can make the DLL newer than
        // the edited .cs (while still unloaded in memory), and non-Game assemblies
        // (.asmdef / Editor / Tests) have their own DLL paths.
        if (Project.Current != null && File.Exists(ctx.AbsolutePath))
            ScriptAssemblyManager.RequestRecompile();

        return true;
    }
}
