// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.OrigamiUI;

/// <summary>Optional immutable disclosure images supplied by a desktop editor host.</summary>
public interface IOrigamiFoldoutIcons
{
    /// <summary>Return the icon for the current expanded, pressed and focused state.</summary>
    IOrigamiIcon? GetIcon(bool expanded, bool pressed, bool focused);
}

/// <summary>Optional foldout image provider that selects a source bitmap for the display scale.</summary>
public interface IOrigamiDpiAwareFoldoutIcons : IOrigamiFoldoutIcons
{
    /// <summary>Return the disclosure image best suited to <paramref name="dpiScale"/>.</summary>
    IOrigamiIcon? GetIcon(bool expanded, bool pressed, bool focused, float dpiScale);
}
