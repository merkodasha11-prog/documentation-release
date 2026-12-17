using System.IO;
using System.Text.Json;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;
using PigDocument = UglyToad.PdfPig.PdfDocument;

internal static class NumberingChecks
{
    internal static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var checks = 0;
        void Require(bool value, string message) { checks++; if (!value) throw new InvalidOperationException(message); }
        var legacy = JsonSerializer.Deserialize<ReleaseOptions>("{\"NumberPages\":true}")!;
        Require(legacy.NumberVrPages is null && legacy.NumberSvrPages is null, "Legacy numbering overrides were invented");
        Require(!legacy.ShouldNumber(BlockKind.Vr, Stage.Pd) && !legacy.ShouldNumber(BlockKind.Svr, Stage.Pd), "PD defaults must be off");
        Require(legacy.ShouldNumber(BlockKind.Vr, Stage.Rd) && legacy.ShouldNumber(BlockKind.Svr, Stage.Rd), "RD defaults must be on");
        Require(legacy.NumberHeightMm == 3.5, "Old profiles must default to 3.5 mm");
        var saved = new ReleaseOptions { NumberVrPages = true, NumberSvrPages = false, NumberHeightMm = 4.5 };
        var store = new ProfileStore(Path.Combine(directory, "profiles.json"));
        store.Save(new(directory, Stage.Pd, false, false, "", "2026-12-17", saved));
        var restored = store.Load().Single().Release!;
        Require(restored.ShouldNumber(BlockKind.Vr, Stage.Pd) && !restored.ShouldNumber(BlockKind.Svr, Stage.Rd), "Explicit choices were not persisted");
        var otherRoot = Path.Combine(directory, "other-project");
        store.Save(new(otherRoot, Stage.Rd, false, false, "", "2026-12-17", new() { NumberHeightMm = 2.5 }));
        Require(store.Load().Single(p => p.Root == directory).Release!.NumberHeightMm == 4.5, "Project size was overwritten by another project");
        Require(store.Load().Single(p => p.Root == otherRoot).Release!.NumberHeightMm == 2.5, "Second project size was not saved");
        foreach (var invalid in new[] { 0, -1, 50.1, double.NaN, double.PositiveInfinity })
        {
            Require(!ReleaseOptions.IsValidNumberHeight(invalid), "Invalid height was accepted");
            var rejected = false;
            try { NumberingFont.Create(invalid); } catch (ArgumentOutOfRangeException) { rejected = true; }
            Require(rejected, "PDF numbering accepted an invalid height");
            var errors = PlanService.Validate(WorkspaceInspector.Inspect(directory), new() { NumberHeightMm = invalid }, false, "");
            Require(errors.Any(e => e.Contains("Высота цифр")), "Release validation did not reject invalid height before export");
        }
        saved.NumberPages = false;
        Require(!saved.ShouldNumber(BlockKind.Vr, Stage.Rd) && !saved.ShouldNumber(BlockKind.Graphics, Stage.Rd), "Master switch ignored");
        string Source(string name, int pages, bool rotate = false)
        {
            var file = Path.Combine(directory, name + ".pdf"); using var pdf = new PdfDocument();
            for (var i = 0; i < pages; i++)
            {
                var page = pdf.AddPage(); page.Width = XUnit.FromPoint(rotate ? 842 : 595); page.Height = XUnit.FromPoint(rotate ? 595 : 842);
                if (rotate) page.Rotate = 270;
                using var gfx = XGraphics.FromPdfPage(page);
                if (!rotate) gfx.DrawRectangle(XPens.Black, 560, 10, 25, 15);
            }
            pdf.Save(file); return file;
        }
        var parts = new[] { new PdfPart(new() { Kind = BlockKind.Word, Name = "Cover", Source = "cover.docx" }, Source("cover", 2)),
            new PdfPart(new() { Kind = BlockKind.Graphics, Name = "Graphics" }, Source("graphics", 1, true)),
            new PdfPart(new() { Kind = BlockKind.Vr, Name = "VR" }, Source("vr", 2)),
            new PdfPart(new() { Kind = BlockKind.Svr, Name = "SVR" }, Source("svr", 1)) };
        void Check(string name, Stage stage, ReleaseOptions options, string[] expected)
        {
            var output = Path.Combine(directory, name + ".pdf");
            PdfService.Assemble(parts, output, options, false, false, "", DateTime.Today, _ => { }, CancellationToken.None, stage);
            using var text = PigDocument.Open(output);
            Require(text.NumberOfPages == expected.Length, name + ": changed physical page count");
            var letters = text.GetPages().SelectMany(p => p.Letters).ToArray();
            for (var i = 0; i < expected.Length; i++) Require(text.GetPage(i + 1).Text.Trim() == expected[i], name + ": unexpected number on page " + (i + 1));
            Require(letters.All(l => l.FontName?.Contains("GOST", StringComparison.OrdinalIgnoreCase) == true || l.FontName?.Contains("ESKD", StringComparison.OrdinalIgnoreCase) == true), name + ": non-ESKD font");
            Require(letters.All(l => Math.Abs(l.GlyphRectangle.Height * 25.4 / 72 - options.NumberHeightMm) < 0.02), name + ": visible digit height differs from project settings");
            using var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Modify);
            if (letters.Length > 0) Require(pdf.Internals.GetAllObjects().OfType<PdfDictionary>().Any(d => d.Elements.ContainsKey("/FontFile2") || d.Elements.ContainsKey("/FontFile3")), name + ": font is not embedded");
            using var source = PigDocument.Open(parts[2].Path);
            Require(text.GetPage(4).Paths.Count == source.GetPage(1).Paths.Count, name + ": numbering added an extra frame");
        }
        Check("pd-default", Stage.Pd, new(), ["", "", "2", "", "", ""]);
        Check("rd-default", Stage.Rd, new(), ["", "", "2", "3", "4", "5"]);
        Check("pd-vr-only", Stage.Pd, new() { NumberVrPages = true, NumberSvrPages = false }, ["", "", "2", "3", "4", ""]);
        Check("rd-svr-only", Stage.Rd, new() { NumberVrPages = false, NumberSvrPages = true, FirstGraphicsNumber = 40 }, ["", "", "40", "", "", "43"]);
        Check("disabled", Stage.Rd, new() { NumberPages = false }, ["", "", "", "", "", ""]);
        Check("formatted-graphics", Stage.Rd, new() { ReadyGraphicsAlreadyFormatted = true, FirstGraphicsNumber = 40 }, ["", "", "", "41", "42", "43"]);
        Check("height-2.5", Stage.Rd, new() { NumberHeightMm = 2.5 }, ["", "", "2", "3", "4", "5"]);
        Check("height-5", Stage.Rd, new() { NumberHeightMm = 5 }, ["", "", "2", "3", "4", "5"]);
        Check("height-default-after-custom", Stage.Rd, new(), ["", "", "2", "3", "4", "5"]);
        var sampleSource = Path.Combine(directory, "font-sample-source.pdf");
        using (var sample = new PdfDocument()) { var page = sample.AddPage(); page.Width = XUnit.FromMillimeter(60); page.Height = XUnit.FromMillimeter(30); sample.Save(sampleSource); }
        PdfService.Assemble([new(new() { Kind = BlockKind.Graphics, Name = "Number font" }, sampleSource)], Path.Combine(directory, "font-sample.pdf"),
            new() { FirstGraphicsNumber = 128 }, false, false, "", DateTime.Today, _ => { }, CancellationToken.None, Stage.Rd);
        File.WriteAllText(Path.Combine(directory, "verification.json"), JsonSerializer.Serialize(new { Checks = checks, DefaultDigitHeightMm = 3.5, CustomDigitHeightsMm = new[] { 2.5, 5 }, ProjectSizesPersistedIndependently = true, InvalidSizesRejectedBeforeExport = true, FontSizePoints = NumberingFont.Create().Size, PdDefaultsOff = true, RdDefaultsOn = true, ExplicitChoicesPersisted = true, FontEmbedded = true, ContinuousPageCount = true, ExtraFrameAdded = false }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"PASS {checks} numbering checks: stage defaults, stored overrides, independent VR/SVR, page sequence, rotation, ESKD font embedding and no extra frame.");
    }
}
