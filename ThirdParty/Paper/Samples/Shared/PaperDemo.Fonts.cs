using System.Reflection;

using XEngine.PaperUI;
using XEngine.Scribe;

namespace Shared
{
    public static class Fonts
    {
        // Geist Regular (SIL OFL 1.1, licence text embedded next to the font in
        // this folder and registered in THIRD_PARTY_NOTICES.md). Replaces the
        // Microsoft-supplied Arial/Consolas files that were previously vendored here.
        public static FontFile sans;

        public static void Initialize(Paper gui)
        {
            sans = LoadEmbeddedFont("Geist-Regular");

            // Add FontAwesome as a Fallback font
            var faReg = LoadEmbeddedFont("fa-regular-400");
            var faSolid = LoadEmbeddedFont("fa-solid-900");

            gui.AddFallbackFont(faReg);
            gui.AddFallbackFont(faSolid);
        }

        private static FontFile LoadEmbeddedFont(string fontName)
        {
            using (Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Shared.EmbeddedResources.{fontName}.ttf"))
            {
                if (stream == null) throw new Exception("Could not load font resource");
                return new FontFile(stream);
            }
        }
    }
}
