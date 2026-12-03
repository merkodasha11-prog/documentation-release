using System.IO;
using System.IO.Compression;
using System.Text.Json;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;

internal static class SourceReconciliationChecks
{
    private const string Code = "ПРИМЕР-100-ПР-Р-КЖ1", NewCode = "ПРИМЕР-200-ПР-Р-КЖ2";
    private static int assertions;
    private static string sandbox = "";
    private static void Require(bool value, string message)
    { assertions++; if (!value) throw new InvalidOperationException(message + " Fixtures: " + sandbox); }
    private static void Cover(string file, string code)
    {
        using var stream = File.Create(file); using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
        writer.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>" + code + "</w:t></w:r></w:p></w:body></w:document>");
    }
    private static (string Root, string Word, string Excel, ReleaseOptions Options) Fixture(string name)
    {
        var root = Path.Combine(sandbox, name, "02_РД", "Том"); var word = Path.Combine(root, "РЕД", "01_DOC"); var excel = Path.Combine(root, "РЕД", "02_ВОР");
        foreach (var path in new[] { word, excel, Path.Combine(root, "PDF") }) Directory.CreateDirectory(path);
        Cover(Path.Combine(word, "00. Обложка.docx"), Code);
        File.WriteAllText(Path.Combine(excel, "Для экспертизы.xlsx"), "expert");
        File.WriteAllText(Path.Combine(excel, "Проект.ВР.xlsx"), "estimator");
        File.WriteAllText(Path.Combine(excel, "Проект.СВР.xlsx"), "summary");
        return (root, word, excel, PlanService.Create(WorkspaceInspector.Inspect(root)));
    }
    private static WorkspaceInspection Reconcile(string root, ReleaseOptions options)
    {
        var inspection = PlanService.InspectSources(root, null, options);
        PlanService.ReconcileSources(inspection, options); return inspection;
    }
    private static ReleaseOptions Reopen(ReleaseOptions options) => JsonSerializer.Deserialize<ReleaseOptions>(JsonSerializer.Serialize(options))!;
    internal static void Run()
    {
        sandbox = Path.Combine(Path.GetTempPath(), "ReleaseBuilder-reconciliation-" + Guid.NewGuid().ToString("N"));
        var f = Fixture("new-and-omitted");
        var title = Path.Combine(f.Word, "01. Титул.docx"); File.WriteAllText(title, "title");
        Reconcile(f.Root, f.Options);
        Require(f.Options.Blocks.Any(b => b.Source == title), "New Word was omitted");
        Require(f.Options.PendingSourceChanges.Any(c => c.Key.StartsWith("added:")), "New Word has no review entry");
        f.Options.Blocks.RemoveAll(b => b.Source == title);
        var options = Reopen(f.Options); Reconcile(f.Root, options);
        Require(options.Blocks.All(b => b.Source != title), "Removed row reappeared after reopening");
        var movedTitle = Path.Combine(f.Word, "09. Исключённый.docx"); File.Move(title, movedTitle);
        Reconcile(f.Root, options); Require(options.Blocks.All(b => b.Source != movedTitle), "Renamed omitted row reappeared");
        PlanService.ReconcileSources(WorkspaceInspector.Inspect(f.Root), options, true);
        Require(options.Blocks.Any(b => b.Source == movedTitle), "Explicit refresh cannot restore an omitted row");
        var excluded = options.Blocks.Single(b => b.Source == movedTitle); excluded.Included = false;
        File.Move(movedTitle, title); Reconcile(f.Root, options);
        Require(excluded.Source == title && !excluded.Included, "Included flag lost on rename");

        var e = Fixture("excel-roles"); options = Reopen(e.Options);
        var expert = Path.Combine(e.Excel, "Совершенно новое название.xlsx"); File.Move(options.ExpertWorkbook, expert);
        var estimator = Path.Combine(e.Excel, "01. Новый.ВР.xlsx"); File.Move(options.EstimatorWorkbook, estimator);
        var summary = Path.Combine(e.Excel, "02. Новый.СВР.xlsx"); File.Move(options.SummaryWorkbook, summary);
        var ei = Reconcile(e.Root, options);
        Require(options.ExpertWorkbook == expert && options.EstimatorWorkbook == estimator && options.SummaryWorkbook == summary, "Excel roles did not follow renames");
        Require(PlanService.Validate(ei, options, false, "").Count == 0, "Recovered Excel roles fail validation");
        options.SummaryWorkbook = ""; options.Blocks.RemoveAll(b => b.Kind == BlockKind.Svr); Reconcile(e.Root, options);
        Require(options.SummaryWorkbook == "", "Cleared optional role was reselected");

        foreach (var manual in new[] { false, true })
        {
            var p = Fixture("folder-" + manual); options = p.Options;
            if (manual) options.SourceFolders = new(p.Word, p.Excel);
            var newWord = Path.Combine(Path.GetDirectoryName(p.Word)!, manual ? "Мои тексты" : "02_DOC");
            var newExcel = Path.Combine(Path.GetDirectoryName(p.Excel)!, "Мои таблицы");
            Directory.Move(p.Word, newWord); Directory.Move(p.Excel, newExcel);
            var pi = Reconcile(p.Root, options);
            Require(pi.Errors.Count == 0, "Relocated source folder fails inspection");
            Require(options.Blocks.Where(b => b.Kind == BlockKind.Word).All(b => File.Exists(b.Source)), "Word paths retain old directory");
            Require(options.ExpertWorkbook.StartsWith(newExcel) && File.Exists(options.ExpertWorkbook), "Excel directory relocation lost role");
            Require(options.PendingSourceChanges.Any(c => c.Key.StartsWith("folder:")), "Relocation not reported");
            options = Reopen(options); var before = JsonSerializer.Serialize(options); Reconcile(p.Root, options);
            Require(JsonSerializer.Serialize(options) == before, "Relocated project is not idempotent on reopening");
        }

        var full = Fixture("full-rename"); options = full.Options; var oldBlock = options.Blocks.First();
        oldBlock.Name = "Моё название"; options.StampPositions[PdfService.StampKey(oldBlock, 0)] = new(.31, .42);
        var newName = Path.Combine(full.Word, "00. Совсем другое.docx"); File.Move(oldBlock.Source, newName);
        Reconcile(full.Root, options);
        Require(oldBlock.Source == newName && oldBlock.Name == "Моё название", "Full rename lost source or custom label");
        Require(options.StampPositions[PdfService.StampKey(oldBlock, 0)] == new StampPosition(.31, .42), "Stamp not migrated");

        var order = Fixture("manual-order"); var last = Path.Combine(order.Word, "02. Приложение.docx"); File.WriteAllText(last, "appendix");
        Reconcile(order.Root, order.Options); options = order.Options;
        var words = options.Blocks.Where(b => b.Kind == BlockKind.Word).Reverse().ToArray(); options.Blocks.RemoveAll(b => b.Kind == BlockKind.Word); options.Blocks.InsertRange(0, words);
        var extra = Path.Combine(order.Word, "01. Описание.docx"); File.WriteAllText(extra, "text"); Reconcile(order.Root, options);
        Require(options.Blocks.IndexOf(words[0]) < options.Blocks.IndexOf(words[1]), "Adding a Word file replaced manual order");
        var renamed = Path.Combine(order.Word, "02. Новое приложение.docx"); File.Move(last, renamed); Reconcile(order.Root, options);
        Require(options.Blocks.IndexOf(words[0]) < options.Blocks.IndexOf(words[1]), "Non-numeric rename replaced manual order");

        var c = Fixture("code-change"); options = c.Options; Cover(Path.Combine(c.Word, "00. Обложка.docx"), NewCode); Reconcile(c.Root, options);
        Require(options.Code == NewCode && options.PendingSourceChanges.Any(v => v.Key.StartsWith("code:")), "Automatic code not refreshed/reported");
        options.PendingSourceChanges.Clear(); var unchanged = JsonSerializer.Serialize(options); Reconcile(c.Root, options);
        Require(JsonSerializer.Serialize(options) == unchanged, "Confirmed code change reappeared");
        var m = Fixture("manual-code"); options = m.Options; options.Code = "МОЙ-100-ПР-Р-ТОМ"; options.ManualCode = true;
        Cover(Path.Combine(m.Word, "00. Обложка.docx"), NewCode); Reconcile(m.Root, options);
        Require(options.Code == "МОЙ-100-ПР-Р-ТОМ" && options.PendingSourceChanges.Any(v => v.Key.StartsWith("code-conflict:")), "Manual code overwritten or conflict hidden");
        var l = Fixture("legacy-code"); options = l.Options; options.LastDetectedCode = null; options.ManualCode = null; options.SourceInventory.Clear(); options.SourceTrackingInitialized = false;
        Cover(Path.Combine(l.Word, "00. Обложка.docx"), NewCode); Reconcile(l.Root, options);
        Require(options.Code == Code && options.PendingSourceChanges.Any(v => v.Key.StartsWith("code-conflict:")), "Legacy code conflict silently resolved");

        var a = Fixture("ambiguous"); options = a.Options; var source = options.Blocks.First().Source;
        File.Move(source, Path.Combine(a.Word, "04. Другое.docx")); File.Copy(Path.Combine(a.Word, "04. Другое.docx"), Path.Combine(a.Word, "05. Ещё.docx"));
        var ai = Reconcile(a.Root, options);
        Require(options.Blocks.Any(b => b.Source == source), "Ambiguous fingerprint guessed a source");
        Require(options.PendingSourceChanges.Any(v => v.Key.StartsWith("missing:")), "Deleted/unresolved source absent from review");
        Require(PlanService.Validate(ai, options, false, "").Any(s => s.StartsWith("Не найден документ")), "Ambiguous missing Word allowed into export");
        var target = Path.Combine(a.Word, "04. Другое.docx"); var original = options.Blocks.Single(b => b.Source == source);
        options.Blocks.RemoveAll(b => b.Source == target); PlanService.ReplaceDocument(options, original, target); Reconcile(a.Root, options);
        Require(original.Source == target && options.Blocks.Count(b => b.Source == target) == 1, "Manual replacement did not resolve ambiguity");

        // Race guard runs before Office, AutoCAD, output jobs or user-file writes.
        var race = Fixture("race-after-confirm"); options = race.Options;
        File.WriteAllText(Path.Combine(race.Word, "01. Добавлен после подтверждения.docx"), "race");
        try
        {
            new ReleaseEngine().PrepareAsync(new(WorkspaceInspector.Inspect(race.Root), options, false, false, "", DateTime.Today), new Progress<ReleaseProgress>(), CancellationToken.None).GetAwaiter().GetResult();
            throw new InvalidOperationException("Engine exported unreviewed changes");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("после подтверждения")) { Require(true, "Race rejected"); }
        options = Reopen(options); Require(options.PendingSourceChanges.Count > 0 && options.SourceInventory.Count > 0, "Review/inventory not persisted");
        Console.WriteLine($"PASS {assertions} source reconciliation assertions: new files, omissions, roles, folders, full renames, order, stamps, code, legacy conflicts, ambiguity, persistence, race guard. Fixtures: {sandbox}");
    }
}
