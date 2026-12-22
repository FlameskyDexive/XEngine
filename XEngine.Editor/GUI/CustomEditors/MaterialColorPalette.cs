using XEngine.Editor.Projects.Settings;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Inspector;

internal static class MaterialColorPalette
{
    private static ProjectsEditorSettings? s_settings;
    private static ColorPalette? s_palette;

    internal static ColorPalette Get()
    {
        var settings = EditorRegistries.GetSettings<ProjectsEditorSettings>();
        if (ReferenceEquals(settings, s_settings) && ReferenceEquals(settings.MaterialColorSwatches, s_palette?.Colors)) return s_palette!;
        s_settings = settings;
        return s_palette = new ColorPalette(settings.MaterialColorSwatches)
        {
            MaxRows = 0,
            OnAddColor = color =>
            {
                if (!ReferenceEquals(settings, EditorRegistries.GetSettings<ProjectsEditorSettings>())
                    || settings.MaterialColorSwatches.Contains(color)) return;
                settings.MaterialColorSwatches.Add(color);
                EditorRegistries.SaveSettings();
            },
            OnRemoved = _ =>
            {
                if (ReferenceEquals(settings, EditorRegistries.GetSettings<ProjectsEditorSettings>())) EditorRegistries.SaveSettings();
            },
        };
    }
}
