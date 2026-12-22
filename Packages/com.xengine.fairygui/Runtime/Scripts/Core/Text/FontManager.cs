// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace FairyGUI
{
    /// <summary>
    /// Registry and resolver for FairyGUI fonts (both <see cref="DynamicFont"/> and <see cref="BitmapFont"/>).
    /// </summary>
    public static class FontManager
    {
        public static Dictionary<string, BaseFont> sFontFactory = new();

        public static void RegisterFont(BaseFont font, string? alias = null)
        {
            sFontFactory[font.name] = font;
            if (!string.IsNullOrEmpty(alias))
                sFontFactory[alias] = font;
        }

        public static void RegisterFont(string name, FontAsset fontAsset, string? alias = null)
        {
            DynamicFont font = new DynamicFont(name, fontAsset);
            RegisterFont(font, alias);
        }

        public static void UnregisterFont(BaseFont font)
        {
            List<string> toDelete = new();
            foreach (KeyValuePair<string, BaseFont> kv in sFontFactory)
            {
                if (ReferenceEquals(kv.Value, font))
                    toDelete.Add(kv.Key);
            }

            for (int i = 0; i < toDelete.Count; i++)
                sFontFactory.Remove(toDelete[i]);
        }

        public static BaseFont GetFont(string? name)
        {
            name ??= string.Empty;

            if (name.StartsWith("ui://") && FairyRuntimeSettings.resolvePackageFont != null)
            {
                BaseFont? pkgFont = FairyRuntimeSettings.resolvePackageFont(name);
                if (pkgFont != null)
                    return pkgFont;
            }

            if (sFontFactory.TryGetValue(name, out BaseFont? font))
                return font;

            if (name.Length == 0 && !string.IsNullOrEmpty(FairyRuntimeSettings.defaultFont)
                && sFontFactory.TryGetValue(FairyRuntimeSettings.defaultFont, out font))
            {
                return font;
            }

            DynamicFont dyn = new DynamicFont(name, FairyScribeAtlas.Shared.ResolveFontFile(name), FairyScribeAtlas.Shared);
            sFontFactory[name] = dyn;
            return dyn;
        }

        public static void Clear()
        {
            foreach (KeyValuePair<string, BaseFont> kv in sFontFactory)
                kv.Value.Dispose();

            sFontFactory.Clear();
            FairyScribeAtlas.ResetShared();
        }

        [OnAssemblyUnload]
        internal static void ResetStatics()
        {
            Clear();
        }
    }
}
