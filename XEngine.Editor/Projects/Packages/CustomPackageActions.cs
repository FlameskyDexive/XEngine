// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using XEngine.Async;
using XEngine.Editor.Theming;
using XEngine.Editor.Utils;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using TextWrapMode = XEngine.Scribe.TextWrapMode;

namespace XEngine.Editor.Projects.Packages;

/// <summary>Shared by the package manager and the project's package settings.</summary>
internal static class CustomPackageActions
{
    internal static bool Removing { get; private set; }
    internal static int RemovalRevision { get; private set; }

    internal static void Draw(Paper paper, ResolvedPackage package, bool disabled = false)
    {
        Origami.Button(paper, "custom_show_files", "Show Files", () => EditorUtils.OpenFileSystemPath(package.ResolvedRoot))
            .Width(92).Height(26).Disabled(Removing).Tooltip(package.ResolvedRoot).Show();
        Origami.Button(paper, "custom_remove", "Remove", () =>
        {
            if (Project.Current is { } project && !Removing)
                ConfirmRemoval(project, package, static (owner, target) => RemoveAsync(owner, target).Forget());
        }).Width(92).Height(26).Disabled(disabled || Removing).Show();
    }

    internal static DialogModal ConfirmRemoval(Project project, ResolvedPackage package, Action<Project, ResolvedPackage> remove)
    {
        string folder = Path.GetRelativePath(project.RootPath, package.ResolvedRoot).Replace('\\', '/');
        string message = $"Remove the custom copy of {package.Name}?\n\n"
            + $"The editor will move {folder}/ and your edits to Library/RemovedPackages/. "
            + "Clearing Library will delete this backup.\n\n"
            + "If the editor loads this package by default, its built-in version will be used again.";
        var dialog = Origami.Dialog("Remove Custom Package", paper =>
            paper.Box("custom_remove_message").Width(UnitValue.StretchOne).Height(UnitValue.Auto)
                .Text(message, EditorTheme.DefaultFont).TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSize)
                .Alignment(TextAlignment.Left).Wrap(TextWrapMode.Wrap).IsNotInteractable(), 440);
        dialog.Button("Cancel", () => Modal.Remove(dialog));
        dialog.Button("Remove", () =>
        {
            if (!Modal.Contains(dialog)) return;
            Modal.Remove(dialog);
            if (Project.Current == project && !Removing) remove(project, package);
        }, OrigamiVariant.Danger);
        return dialog;
    }

    private static async XTaskVoid RemoveAsync(Project project, ResolvedPackage package)
    {
        Removing = true;
        PackageOperationResult result;
        try
        {
            await XTask.SwitchToThreadPool();
            result = PackageOperations.RemoveCustom(project, package);
        }
        catch (Exception ex)
        {
            result = PackageOperationResult.Fail($"Could not remove '{package.Name}'. {ex.Message}");
        }
        await XTask.SwitchToMainThread();
        Removing = false;
        if (Project.Current != project) return;
        if (!result.Success)
        {
            Toasts.Error("Package not removed", result.Message);
            return;
        }
        RemovalRevision++;
        Toasts.Show("Custom package removed", result.Message, ToastType.Success, 6f,
            () => EditorUtils.OpenFileSystemPath(Path.Combine(project.LibraryPath, "RemovedPackages")));
    }
}
