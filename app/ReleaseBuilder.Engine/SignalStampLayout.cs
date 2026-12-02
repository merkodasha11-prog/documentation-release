using System.Globalization;
using System.Text.RegularExpressions;
using PdfSharp.Drawing;
using ReleaseBuilder.Core;

namespace ReleaseBuilder.Engine;

public sealed record SignalStampLayout(double FontSize, double LineHeight, IReadOnlyList<string> Lines)
{
    public const double Width = 65 * 72 / 25.4;
    public const double Height = 20 * 72 / 25.4;
    public const double Padding = 2 * 72 / 25.4;
    public const double TextWidth = Width - 2 * Padding;
    public double Top => (Height - Lines.Count * LineHeight) / 2;

    public static SignalStampLayout Create(string? value)
    {
        var text = SignalStampText.Normalize(value);
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Введите текст штампа.");
        using var measure = XGraphics.CreateMeasureContext(new XSize(Width, Height), XGraphicsUnit.Point, XPageDirection.Downwards, null);
        SignalStampLayout AtSize(double size)
        {
            var font = new XFont("Times New Roman", size, XFontStyleEx.Bold);
            bool Fits(string line) => measure.MeasureString(line, font).Width <= TextWidth + 0.000001;
            var lines = new List<string>();
            foreach (var paragraph in text.Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(paragraph)) { lines.Add(""); continue; }
                var current = "";
                foreach (var token in Regex.Split(paragraph.Trim(), @"\s+"))
                {
                    if (current != "" && Fits(current + " " + token)) { current += " " + token; continue; }
                    if (current != "") { lines.Add(current); current = ""; }
                    var remaining = token;
                    while (!Fits(remaining))
                    {
                        var elements = StringInfo.ParseCombiningCharacters(remaining);
                        int low = 1, high = elements.Length, count = 0;
                        while (low <= high)
                        {
                            var mid = (low + high) / 2;
                            var end = mid == elements.Length ? remaining.Length : elements[mid];
                            if (Fits(remaining[..end])) { count = mid; low = mid + 1; } else high = mid - 1;
                        }
                        if (count == 0) throw new ArgumentException("Текст не помещается в штамп 65 × 20 мм.");
                        var split = count == elements.Length ? remaining.Length : elements[count];
                        lines.Add(remaining[..split]); remaining = remaining[split..];
                    }
                    current = remaining;
                }
                if (current != "") lines.Add(current);
            }
            return new(size, 5.2 * 72 / 25.4 * size / 10, lines);
        }
        bool FitsHeight(SignalStampLayout layout) => layout.Lines.Count * layout.LineHeight <= Height - 2 * Padding + 0.000001;
        var normal = AtSize(10);
        if (FitsHeight(normal)) return normal;
        var best = AtSize(0.5);
        if (!FitsHeight(best)) throw new ArgumentException("Слишком много текста для штампа 65 × 20 мм. Сократите текст или число переносов строк.");
        double lower = 0.5, upper = 10;
        for (var iteration = 0; iteration < 24; iteration++)
        {
            var candidate = AtSize((lower + upper) / 2);
            if (FitsHeight(candidate)) { lower = candidate.FontSize; best = candidate; } else upper = candidate.FontSize;
        }
        return best;
    }
}
