using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.Editor.GUI.Registries;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Unity 7 ColumnOne metrics. TV Line has margin-left 3 and text padding-left 1.</summary>
internal static class ProjectTreeStyle
{
    internal const float RowHeight = 16, BaseIndent = 2, Indent = 14, ArrowWidth = 11;
    internal const float ContentInset = 3, NameInset = 3, SectionGap = 15;
}

public partial class ProjectPanel
{
    // States come from the cached folder/file index at rebuild time; painting never scans disk.
    // Every row glyph is an original vector: the favorites header and the saved-search rows are
    // theme-ink glyphs (IP-A3.5a), folders paint the duotone type icons (IP-A3.1).
    /// <summary>Resolves the folder-tree row glyph.</summary>
    internal IOrigamiIcon FolderTreeIcon(TreeNode node, bool expanded)
    {
        if (node.UserData == null) return EditorProjectIcons.Favorite;
        if (node.UserData is Projects.ProjectSavedSearches.Search) return EditorProjectIcons.TreeSearch;
        if (node.UserData is FavoriteNode) return AssetTypeStyles.FolderFavorite.Icon!;
        if (node.UserData is not string path) return AssetTypeStyles.Folder.Icon!;
        if (_emptyFolderTreePaths.Contains(path)) return AssetTypeStyles.FolderEmpty.Icon!;
        return expanded ? AssetTypeStyles.FolderOpen.Icon! : AssetTypeStyles.Folder.Icon!;
    }

    private AssetTypeStyle FolderStyle(string path) =>
        IsPackageRoot(path) ? AssetTypeStyles.Package :
        _emptyFolderTreePaths.Contains(path) ? AssetTypeStyles.FolderEmpty : AssetTypeStyles.Folder;

    /// <summary>Tint for <see cref="FolderTreeIcon"/>: the theme-ink markers and the vector folder
    /// icons carry their own colours and only follow the alpha; unavailable folders fade.</summary>
    internal Color FolderTreeIconTint(TreeNode node, bool available)
    {
        if (node.UserData == null || node.UserData is Projects.ProjectSavedSearches.Search)
            return Color.White;
        if (!available) return EditorTheme.InkFaint;
        return AssetTypeStyles.FolderFavorite.Color;
    }
}
