using System.Windows.Media;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using ReleaseBuilder.Core;

namespace ReleaseBuilder.Engine;

internal static class NumberingFont
{
    private static readonly Lazy<(string Family, bool NoSubsetting, double DigitHeightEm)> Selected = new(Find);
    private static (string Family, bool NoSubsetting, double DigitHeightEm) Find()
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
            var digitHeight = "0123456789".Max(c => glyph.GetGlyphOutline(glyph.CharacterToGlyphMap[c], 1000, 0).Bounds.Height) / 1000;
            if (!double.IsFinite(digitHeight) || digitHeight <= 0) continue;
            return (family.Source, (rights & 256) != 0, digitHeight);
        }
        throw new InvalidOperationException("Для нумерации установите чертёжный TTF-шрифт ЕСКД: GOST type A Standard, GOST type AU или ESKD с разрешённым встраиванием в PDF.");
    }
    internal static XFont Create(double digitHeightMm = ReleaseOptions.DefaultNumberHeightMm)
    {
        if (!ReleaseOptions.IsValidNumberHeight(digitHeightMm)) throw new ArgumentOutOfRangeException(nameof(digitHeightMm), "Высота цифр должна быть больше 0 и не более 50 мм.");
        var selected = Selected.Value;
        // Calibrate the visible glyph height, not the em square/font line height.
        var size = digitHeightMm * 72 / 25.4 / selected.DigitHeightEm;
        return new XFont(selected.Family, size, XFontStyleEx.Regular,
            new XPdfFontOptions(PdfFontEncoding.Unicode, selected.NoSubsetting ? PdfFontEmbedding.EmbedCompleteFontFile : PdfFontEmbedding.TryComputeSubset));
    }
}
