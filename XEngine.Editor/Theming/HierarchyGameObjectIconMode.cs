using System;

namespace XEngine.Editor.Theming;

/// <summary>Unity 7 General Preferences → Hierarchy window → GameObject Icons modes.</summary>
internal enum HierarchyGameObjectIconMode
{
    ComponentsAndGizmos = 0,
    ComponentsOnly = 1,
    GameObjectOnly = 2
}

internal readonly record struct HierarchyGameObjectIconPolicy(bool ShowUserDefinedIcons, bool ShowComponentIcons)
{
    internal static HierarchyGameObjectIconPolicy For(HierarchyGameObjectIconMode mode) => mode switch
    {
        HierarchyGameObjectIconMode.ComponentsAndGizmos => new(true, true),
        HierarchyGameObjectIconMode.ComponentsOnly => new(false, true),
        HierarchyGameObjectIconMode.GameObjectOnly => new(false, false),
        _ => new(true, true)
    };

    internal static HierarchyGameObjectIconMode Normalize(HierarchyGameObjectIconMode mode)
        => mode is HierarchyGameObjectIconMode.ComponentsAndGizmos
            or HierarchyGameObjectIconMode.ComponentsOnly
            or HierarchyGameObjectIconMode.GameObjectOnly
                ? mode
                : HierarchyGameObjectIconMode.ComponentsAndGizmos;
}

/// <summary>
/// Current Hierarchy icon policy. Preferences UI/storage binds to this property; the default
/// preserves XEngine's previous component-and-gizmo presentation until a user selects a mode.
/// </summary>
internal static class HierarchyGameObjectIconModeState
{
    private static HierarchyGameObjectIconMode _current = HierarchyGameObjectIconMode.ComponentsAndGizmos;
    private static bool _initialized;

    internal static HierarchyGameObjectIconMode Current
    {
        get
        {
            if (!_initialized) LoadFrom(EditorSettings.Instance);
            return _current;
        }
        set
        {
            _current = HierarchyGameObjectIconPolicy.Normalize(value);
            _initialized = true;
        }
    }

    internal static void LoadFrom(EditorSettings settings)
    {
        _current = Enum.TryParse(settings.HierarchyGameObjectIconMode, ignoreCase: true,
            out HierarchyGameObjectIconMode mode)
            ? HierarchyGameObjectIconPolicy.Normalize(mode)
            : HierarchyGameObjectIconMode.ComponentsAndGizmos;
        _initialized = true;
    }

    internal static void SetPreference(EditorSettings settings, HierarchyGameObjectIconMode mode)
    {
        ApplyPreference(settings, mode);
        settings.Save();
    }

    internal static void ApplyPreference(EditorSettings settings, HierarchyGameObjectIconMode mode)
    {
        _current = HierarchyGameObjectIconPolicy.Normalize(mode);
        settings.HierarchyGameObjectIconMode = _current.ToString();
        _initialized = true;
    }
}
