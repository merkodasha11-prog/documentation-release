using System.Windows.Media;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace ReleaseBuilder.Engine;

internal static class NumberingFont
{
    private static readonly Lazy<(string Family, bool NoSubsetting)> Selected = new(Find);
    private static (string Family, bool NoSubsetting) Find()
    {
        // Use installed drawing fonts; do not redistribute third-party font files.
        var names = new[] { "GOST type A Standard", "GOST 2.304 type A", "GOST type AU", "GOST type A", "ESKD", "ЕСКД", "GOST type A Tekla", "GOST type B Standard", "GOST type B Tekla" };
        var families = Fonts.SystemFontFamilies.ToArray();
        foreach (var name in names)
        {
            var family = families.FirstOrDefault(f => string.Equals(f.Source, name, StringComparison.OrdinalIgnoreCase));
            if (family is null) continue;
            var face = new Typeface(family, System.Windows.FontStyles.Normal, System.Windows.FontWeights.Normal, System.Windows.FontStretches.Normal);
            if (!face.TryGetGlyphTypeface(out var glyph) || "0123456789".Any(c => !glyph.CharacterToGlyphMap.ContainsKey(c))) continue;
            var rights = (int)glyph.EmbeddingRights;
            if ((rights & (2 | 512)) != 0) continue; // Restricted or bitmap-only embedding.
            return (family.Source, (rights & 256) != 0);
        }
        throw new InvalidOperationException("Для нумерации установите чертёжный TTF-шрифт ЕСКД: GOST type A Standard, GOST type AU или ESKD с разрешённым встраиванием в PDF.");
    }
    internal static XFont Create()
    {
        var selected = Selected.Value;
        return new XFont(selected.Family, 8, XFontStyleEx.Regular,
            new XPdfFontOptions(PdfFontEncoding.Unicode, selected.NoSubsetting ? PdfFontEmbedding.EmbedCompleteFontFile : PdfFontEmbedding.TryComputeSubset));
    }
}
