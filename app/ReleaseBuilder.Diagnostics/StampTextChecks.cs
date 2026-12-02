using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;
using PigDocument = UglyToad.PdfPig.PdfDocument;

internal static class StampTextChecks
{
    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        var normal = SignalStampLayout.Create(SignalStampText.Default);
        Require(normal.FontSize == 10 && normal.Lines.SequenceEqual(SignalStampText.Default.Split('\n')), "Default text changed");
        var custom = "Сигнальный комплект\nДля согласования с заказчиком и техническими специалистами\n\nВерсия 12 от 02.12.2026\nШИФР-ОЧЕНЬДЛИННОГОПРОЕКТАБЕЗПРОБЕЛОВ-1234567890";
        var fitted = SignalStampLayout.Create(custom);
        Require(fitted.FontSize < 10 && fitted.Lines.Contains(""), "Font did not shrink or blank line was lost");
        using (var measure = XGraphics.CreateMeasureContext(new XSize(SignalStampLayout.Width, SignalStampLayout.Height), XGraphicsUnit.Point, XPageDirection.Downwards, null))
        {
            var font = new XFont("Times New Roman", fitted.FontSize, XFontStyleEx.Bold);
            Require(fitted.Top >= SignalStampLayout.Padding - .00001 && fitted.Lines.All(line => measure.MeasureString(line, font).Width <= SignalStampLayout.TextWidth + .00001), "Text overflows fixed frame");
        }
        var emptyRejected = false;
        try { SignalStampLayout.Create("\n "); } catch (ArgumentException) { emptyRejected = true; }
        Require(emptyRejected, "Empty stamp was accepted");
        double margin = 5 * 72 / 25.4, pageWidth = SignalStampLayout.Width + 2 * margin, pageHeight = SignalStampLayout.Height + 2 * margin;
        string Source(string name, bool rotate)
        {
            var path = Path.Combine(directory, name); using var pdf = new PdfDocument(); var page = pdf.AddPage();
            page.Width = XUnit.FromPoint(rotate ? pageHeight : pageWidth); page.Height = XUnit.FromPoint(rotate ? pageWidth : pageHeight);
            if (rotate) page.Rotate = 270;
            pdf.Save(path); return path;
        }
        var source = Source("blank.pdf", false); var rotated = Source("rotated.pdf", true);
        var parts = new[] { new PdfPart(new() { Kind = BlockKind.Word, Source = "document.docx", Name = "Титул" }, source),
            new PdfPart(new() { Kind = BlockKind.Vr, Name = "ВР" }, source), new PdfPart(new() { Kind = BlockKind.Svr, Name = "СВР" }, source),
            new PdfPart(new() { Kind = BlockKind.Graphics, Name = "Графика" }, rotated) };
        string Compact(string value) => Regex.Replace(value, @"\s+", "");
        bool SameColor(UglyToad.PdfPig.Graphics.Colors.IColor color, SignalStampColor expected)
        {
            var actual = color.ToRGBValues(); var rgb = SignalStampColors.Rgb(expected);
            return Math.Abs(actual.r - rgb.R / 255d) < .001 && Math.Abs(actual.g - rgb.G / 255d) < .001 && Math.Abs(actual.b - rgb.B / 255d) < .001;
        }
        foreach (var sample in new[] {
            (Name: "default", Text: SignalStampText.Default, Frame: SignalStampColor.Red, Ink: SignalStampColor.Red),
            (Name: "custom", Text: custom, Frame: SignalStampColor.Red, Ink: SignalStampColor.Red),
            (Name: "green-blue", Text: SignalStampText.Default, Frame: SignalStampColor.Green, Ink: SignalStampColor.Blue),
            (Name: "black-red", Text: SignalStampText.Default, Frame: SignalStampColor.Black, Ink: SignalStampColor.Red),
            (Name: "blue-black", Text: custom, Frame: SignalStampColor.Blue, Ink: SignalStampColor.Black) })
        {
            var options = new ReleaseOptions { Code = "Stamp-check", NumberPages = false, StampText = sample.Text, StampFrameColor = sample.Frame, StampTextColor = sample.Ink };
            foreach (var part in parts) options.StampPositions[PdfService.StampKey(part.Block, 0)] = new(.5, .5);
            var output = Path.Combine(directory, sample.Name + ".pdf");
            PdfService.Assemble(parts, output, options, true, false, "", DateTime.Today, _ => { }, CancellationToken.None);
            using var read = PigDocument.Open(output);
            Require(read.NumberOfPages == 4, "Page count changed");
            foreach (var number in new[] { 1, 4 })
            {
                var page = read.GetPage(number);
                Require(Compact(string.Concat(page.Letters.Select(letter => letter.Value))) == Compact(sample.Text), "PDF lost text on page " + number);
                var boxes = page.Paths.Where(p => p.IsStroked).SelectMany(p => p).Select(p => p.GetBoundingRectangle()).OfType<UglyToad.PdfPig.Core.PdfRectangle>().ToArray();
                Require(boxes.Any(b => Math.Abs(b.Width - SignalStampLayout.Width) < .02 && Math.Abs(b.Height - SignalStampLayout.Height) < .02), "Frame dimensions changed");
                Require(page.Letters.All(l => SameColor(l.Color, sample.Ink)), "Wrong PDF text color");
                Require(page.Letters.All(l => l.GlyphRectangle.Left >= margin - .1 && l.GlyphRectangle.Right <= pageWidth - margin + .1
                    && l.GlyphRectangle.Bottom >= margin - .1 && l.GlyphRectangle.Top <= pageHeight - margin + .1), "PDF text is outside frame");
            }
            Require(read.GetPage(2).Letters.Count == 0 && read.GetPage(3).Letters.Count == 0, "VR/SVR unexpectedly stamped");
        }
        File.WriteAllText(Path.Combine(directory, "custom.txt"), custom);
        File.WriteAllText(Path.Combine(directory, "verification.json"), JsonSerializer.Serialize(new { DefaultFont = normal.FontSize, CustomFont = fitted.FontSize,
            Lines = fitted.Lines, WidthMm = 65, HeightMm = 20, PdfTextAndBoundsVerified = true, TextColorsVerified = true, RotatedPageVerified = true, VrSvrSkipped = true }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("PASS fixed frame, default/custom text, line breaks, font fitting, independent colors, PDF readback, rotated sheet and VR/SVR exclusions. Output: " + directory);
    }
}
