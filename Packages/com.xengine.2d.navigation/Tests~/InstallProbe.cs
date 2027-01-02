// Loaded only in a disposable editor project before installing a package.
using System.Linq;

using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Runtime;

[ExecuteAlways]
public sealed class InstallProbe : MonoBehaviour
{
    public string Result = "";

    public override void OnEnable()
    {
        if (Result.Length != 0) return;
        var project = Project.Current!;
        if (PackageManager.Resolve(project).Any(p =>
            p.Name is "com.xengine.2d.tilemap" or "com.xengine.2d.navigation"))
        {
            Result = "Unexpected default dependency";
            return;
        }

        var operation = PackageOperations.Install(project, "__PACKAGE__", "__VERSION__");
        Result = operation.Success ? string.Join(",", PackageManager.Resolve(project).Select(p => p.Name))
            : operation.Message;
    }
}
