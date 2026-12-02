using System.IO;
using System.Text.Json;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;

internal static class SourceFolderChecks
{
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "ReleaseBuilder-folder-plan-" + Guid.NewGuid().ToString("N"), "02_РД", "Volume");
        string Folder(string name) { var path = Path.GetFullPath(Path.Combine(root, name)); Directory.CreateDirectory(path); return path; }
        string FileIn(string folder, string name) { var path = Path.Combine(folder, name); File.WriteAllText(path, "fixture"); return path; }
        Folder("PDF"); Folder("РЕД");
        var oldWord = Folder("РЕД/01_DOC"); var oldExcel = Folder("РЕД/02_ВОР"); var oldCad = Folder("РЕД/03_CAD");
        var oldDocument = FileIn(oldWord, "00_Original.docx"); FileIn(oldExcel, "Old.ВР.xlsx"); FileIn(oldCad, "Old.dst"); FileIn(oldCad, "01_Original.dwg");
        var before = WorkspaceInspector.Inspect(root); var options = PlanService.Create(before);
        options.Code = "ПР-100-РД-КЖ1"; options.PlotStyle = "custom.ctb"; options.StampPositions["saved"] = new(.2, .3);
        var customPdf = FileIn(Folder("Вставки"), "Приложение.pdf"); options.Blocks.Insert(1, new() { Kind = BlockKind.Pdf, Source = customPdf });
        var word = Folder("РЕД/Тексты"); FileIn(word, "010_Appendix.docx"); FileIn(word, "00_Cover.docx");
        var excel = Folder("РЕД/Таблицы"); var expert = FileIn(excel, "Для экспертизы.xlsx"); var estimator = FileIn(excel, "New.ВР.xlsx"); var summary = FileIn(excel, "New.СВР.xlsx");
        var cad = Folder("РЕД/Модельные файлы"); var drawing = FileIn(cad, "01_New.dxf");
        var after = WorkspaceInspector.Inspect(root, null, new(word, excel, cad));
        PlanService.ReconfigureSourceFolders(before, options, after);
        void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message + " Fixtures: " + root); }
        Require(options.Blocks.Where(b => b.Kind == BlockKind.Word).Select(b => Path.GetFileName(b.Source)).SequenceEqual(new[] { "00_Cover.docx", "010_Appendix.docx" }), "Wrong replacement Word order");
        Require(options.Blocks.All(b => b.Source != oldDocument) && options.Blocks.Any(b => b.Source == customPdf), "Old sources or custom insert handled incorrectly");
        Require(options.ExpertWorkbook == expert && options.EstimatorWorkbook == estimator && options.SummaryWorkbook == summary && options.Blocks.Any(b => b.Kind == BlockKind.Svr), "Excel roles did not refresh");
        Require(options.SheetSet == "" && options.PreferredCadFormat == "DXF" && PlanService.CadFiles(after, options).Single() == drawing, "CAD selection did not refresh");
        Require(options.PlotStyle == "custom.ctb" && options.StampPositions["saved"] == new StampPosition(.2, .3) && options.Code == "ПР-100-РД-КЖ1", "Printing or manually entered code was lost");
        var store = new ProfileStore(Path.Combine(root, "profile.json")); store.Save(new(root, Stage.Rd, true, false, "", "2026-12-02", options));
        var restored = store.Load().Single().Release!;
        var reopened = WorkspaceInspector.Inspect(root, Stage.Rd, restored.SourceFolders);
        Require(PlanService.CadFiles(reopened, restored).Single() == drawing && restored.ExpertWorkbook == expert, "Reopening forgot selected sources");
        var unchanged = JsonSerializer.Serialize(restored);
        PlanService.ReconfigureSourceFolders(reopened, restored, reopened);
        Require(JsonSerializer.Serialize(restored) == unchanged, "Reapplying identical folders changed the plan");
        PlanService.ReconfigureSourceFolders(reopened, restored, before);
        Require(restored.SourceFolders == new SourceFolders() && restored.SheetSet.EndsWith("Old.dst") && restored.Blocks.Any(b => b.Source == oldDocument) && restored.Blocks.Any(b => b.Source == customPdf), "Returning to auto lost sources or inserts");
        Console.WriteLine("PASS manual folders: Word order, Excel roles, CAD files, saved profile, custom inserts, printing settings and Auto. Fixtures: " + root);
    }
}
