using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ReleaseBuilder.Core;

if (args is ["--inspect", var selected])
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var report = WorkspaceInspector.Inspect(selected);
    Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() } }));
    return report.HasValidStructure ? 0 : 1;
}

var sandbox = Path.Combine(Path.GetTempPath(), "ReleaseBuilder-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(sandbox);
var passed = 0;
void Check(string name, Action test)
{
    test(); passed++; Console.WriteLine("PASS " + name);
}
void Require(bool condition, string message)
{ if (!condition) throw new Exception(message); }
string Fixture(string relative)
{
    var root = Path.GetFullPath(Path.Combine(sandbox, relative));
    Directory.CreateDirectory(Path.Combine(root, "PDF"));
    Directory.CreateDirectory(Path.Combine(root, "РЕД"));
    return root;
}
void Cover(string path, string code)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
    using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
    writer.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>Договор ТЕСТ-2026-001</w:t></w:r></w:p><w:p><w:r><w:t>" + code[..8] + "</w:t></w:r><w:r><w:t>" + code[8..] + "</w:t></w:r></w:p></w:body></w:document>");
}

try
{
    Check("nested PD path, inspection has no directory side effects", () =>
    {
        var root = Fixture("project/01_КОМПЛЕКТ/01_ПД/Участок 9");
        var report = WorkspaceInspector.Inspect(root);
        Require(report.Stage == Stage.Pd && report.CanPrepare, "PD was not resolved");
        Require(report.TransferFolder == Path.Combine(root, "00_ПД для передачи"), "Wrong destination");
        Require(!Directory.Exists(report.TransferFolder), "Inspect created a folder");
    });
    Check("nested RD path and idempotent preparation inside selected root", () =>
    {
        var root = Fixture("example/02_РД/КЖ2. Фундаменты");
        var report = WorkspaceInspector.Inspect(root);
        var first = WorkspaceInspector.EnsureTransferDirectory(report);
        var second = WorkspaceInspector.EnsureTransferDirectory(report);
        Require(first == second && Directory.Exists(first), "Preparation is not idempotent");
        Require(Directory.GetParent(first)!.FullName == root, "Destination escaped root");
        Require(Directory.GetDirectories(root).Length == 3, "Unexpected additional folders");
    });
    Check("existing transfer identifies stage when path has no stage", () =>
    {
        var root = Fixture("no-stage/existing");
        Directory.CreateDirectory(Path.Combine(root, "00_РД для передачи"));
        var report = WorkspaceInspector.Inspect(root);
        Require(report.Stage == Stage.Rd && report.TransferExists, "Existing handoff was ignored");
    });
    Check("unknown stage requires explicit choice", () =>
    {
        var root = Fixture("no-stage/unknown");
        var automatic = WorkspaceInspector.Inspect(root);
        Require(automatic.Stage is null && !automatic.CanPrepare, "Unknown stage was guessed");
        Require(WorkspaceInspector.Inspect(root, Stage.Rd).CanPrepare, "Manual stage does not work");
    });
    Check("PDF or RED child is not accepted as a complete workspace", () =>
    {
        var root = Fixture("wrong-child/01_ПД/Volume");
        var report = WorkspaceInspector.Inspect(Path.Combine(root, "PDF"));
        Require(!report.CanPrepare && report.Errors.Count > 0, "Wrong child was accepted");
    });
    Check("parent containing several volumes is not silently selected", () =>
    {
        Fixture("parent/01_ПД/One"); Fixture("parent/01_ПД/Two");
        Require(!WorkspaceInspector.Inspect(Path.Combine(sandbox, "parent/01_ПД")).CanPrepare, "Parent was accepted");
    });
    Check("ambiguous path requires manual stage", () =>
    {
        var root = Fixture("ПД_РД/Volume");
        Require(WorkspaceInspector.Inspect(root).Stage is null, "Ambiguous stage was guessed");
        Require(WorkspaceInspector.Inspect(root, Stage.Pd).CanPrepare, "Explicit choice was rejected");
    });
    Check("stage tokens are not taken from words", () =>
    {
        var root = Fixture("Подготовка/Редактор/Volume");
        Require(WorkspaceInspector.Inspect(root).Stage is null, "Substring stage was incorrectly matched");
    });
    Check("nearest stage wins", () =>
    {
        var root = Fixture("01_ПД/archive-branch/02_РД/Volume");
        Require(WorkspaceInspector.Inspect(root).Stage == Stage.Rd, "Wrong ancestor was used");
    });
    Check("conflicting handoff is not silently followed", () =>
    {
        var root = Fixture("conflict/01_ПД/Volume");
        Directory.CreateDirectory(Path.Combine(root, "00_РД для передачи"));
        Require(!WorkspaceInspector.Inspect(root).CanPrepare, "Conflict was ignored");
        Require(WorkspaceInspector.Inspect(root, Stage.Pd).CanPrepare, "Explicit resolution was rejected");
    });
    Check("file at handoff location blocks preparation", () =>
    {
        var root = Fixture("blocked/02_РД/Volume");
        File.WriteAllText(Path.Combine(root, "00_РД для передачи"), "existing content");
        Require(!WorkspaceInspector.Inspect(root).CanPrepare, "File collision was ignored");
    });
    Check("structure is revalidated before creation", () =>
    {
        var root = Fixture("changed/02_РД/Volume");
        var report = WorkspaceInspector.Inspect(root);
        Directory.Move(Path.Combine(root, "PDF"), Path.Combine(root, "PDF-renamed"));
        var failed = false;
        try { WorkspaceInspector.EnsureTransferDirectory(report); } catch (InvalidOperationException) { failed = true; }
        Require(failed && !Directory.Exists(Path.Combine(root, "00_РД для передачи")), "Stale inspection was trusted");
    });
    Check("00..010 order preserves original names", () =>
    {
        var original = new[] { "010_Appendix.docx", "02_Text.docx", "00_Cover.docx", "09_Notes.docx", "01_Title.docx" };
        var ordered = original.OrderBy(p => p, NaturalNameComparer.Instance).ToArray();
        Require(ordered.SequenceEqual(new[] { "00_Cover.docx", "01_Title.docx", "02_Text.docx", "09_Notes.docx", "010_Appendix.docx" }), "Wrong numeric ordering");
    });
    Check("cover code across Word runs, archives and lock files excluded", () =>
    {
        var root = Fixture("codes/02_РД/Volume");
        var docs = Path.Combine(root, "РЕД/01_DOC");
        var file = Path.Combine(docs, "00_Обложка.docx");
        Cover(file, "ПРИМЕР-100-ПР-Р-КЖ2");
        var before = File.ReadAllBytes(file);
        Cover(Path.Combine(docs, "_Архив/00_Обложка.docx"), "ПРИМЕР-100-ПР-Р-КЖ3");
        File.WriteAllText(Path.Combine(docs, "~$00_Обложка.docx"), "lock");
        var report = WorkspaceInspector.Inspect(root);
        Require(report.Code == "ПРИМЕР-100-ПР-Р-КЖ2", "Wrong code");
        Require(report.Groups.Single(g => g.Title == "Документы Word").Files.Count == 1, "Archive/lock was included");
        Require(before.SequenceEqual(File.ReadAllBytes(file)), "Source was modified");
    });
    Check("conflicting cover codes remain unresolved", () =>
    {
        var root = Fixture("code-conflict/02_РД/Volume");
        Cover(Path.Combine(root, "РЕД/01_DOC/00_Обложка.docx"), "ПРИМЕР-100-ПР-Р-КЖ1");
        Cover(Path.Combine(root, "РЕД/01_DOC/01_Титул.docx"), "ПРИМЕР-100-ПР-Р-КЖ2");
        var report = WorkspaceInspector.Inspect(root);
        Require(report.Code is null && report.Warnings.Any(w => w.Contains("разные шифры")), "Code conflict was hidden");
    });
    Check("profile stores roots, stage and both independent options", () =>
    {
        var store = new ProfileStore(Path.Combine(sandbox, "settings/profiles.json"));
        var profile = new WorkspaceProfile("C:/Example", Stage.Pd, true, false, "3", "2026-11-30");
        store.Save(profile);
        store.Save(profile with { SignalStamp = false, AddVersion = true });
        var loaded = store.Load();
        Require(loaded.Count == 1 && !loaded[0].SignalStamp && loaded[0].AddVersion && loaded[0].ManualStage == Stage.Pd, "Profile did not round-trip");
    });
    Check("manual folders override automatic matches and preserve file filtering", () =>
    {
        var root = Fixture("manual/02_РД/Volume");
        Cover(Path.Combine(root, "РЕД/01_DOC/00_Обложка.docx"), "ПРИМЕР-100-ПР-Р-КЖ1");
        var word = Path.Combine(root, "РЕД/Текстовая часть"); var excel = Path.Combine(root, "РЕД/Таблицы"); var cad = Path.Combine(root, "Модели/Готовые чертёжные файлы");
        Cover(Path.Combine(word, "00_Обложка.docx"), "ПРИМЕР-100-ПР-Р-КЖ2");
        Cover(Path.Combine(word, "_Архив/01_Титул.docx"), "ПРИМЕР-100-ПР-Р-КЖ3");
        Directory.CreateDirectory(excel); Directory.CreateDirectory(cad);
        File.WriteAllText(Path.Combine(excel, "Готовая ВР.xlsx"), "fixture"); File.WriteAllText(Path.Combine(excel, "Не книга.pdf"), "fixture");
        File.WriteAllText(Path.Combine(cad, "01_Лист.dxf"), "fixture"); File.WriteAllText(Path.Combine(cad, "Описание.txt"), "fixture");
        var report = WorkspaceInspector.Inspect(root, null, new(word, excel, cad));
        Require(report.CanPrepare && report.Code!.EndsWith("КЖ2"), "Manual Word folder or code was ignored");
        Require(report.Groups.Single(g => g.Title == "Документы Word").Files.Count == 1, "Automatic or archived Word files leaked in");
        Require(report.Groups.Single(g => g.Title == "Ведомости Excel").Files.Single().EndsWith(".xlsx"), "Wrong Excel files");
        Require(report.Groups.Single(g => g.Title == "Редактируемая графика").Files.Single().EndsWith(".dxf"), "Wrong CAD files");
        Require(WorkspaceInspector.Inspect(root).Code!.EndsWith("КЖ1"), "Returning to auto did not restore automatic folder");
    });
    Check("missing saved folder blocks release instead of falling back", () =>
    {
        var root = Fixture("missing-manual/02_РД/Volume");
        Cover(Path.Combine(root, "РЕД/01_DOC/00_Обложка.docx"), "ПРИМЕР-100-ПР-Р-КЖ1");
        var report = WorkspaceInspector.Inspect(root, null, new(Word: Path.Combine(root, "Deleted")));
        Require(!report.CanPrepare && report.Errors.Any(e => e.Contains("не найдена")), "Missing folder was hidden");
        Require(!report.Groups.Any(g => g.Title == "Документы Word"), "Automatic Word folder was silently substituted");
    });
    Check("manual folder selection survives profile round-trip and stays project-specific", () =>
    {
        var root = Fixture("profiles/manual"); var other = Fixture("profiles/other");
        var store = new ProfileStore(Path.Combine(sandbox, "manual-settings/profiles.json"));
        var selection = new SourceFolders(Path.Combine(root, "Тексты"), Path.Combine(root, "Таблицы"), Path.Combine(root, "Графика"));
        store.Save(new(root, null, false, false, "", "2026-12-02", new() { SourceFolders = selection }));
        store.Save(new(other, Stage.Rd, true, true, "2", "2026-12-02", new()));
        var loaded = store.Load();
        Require(loaded.Single(p => p.Root == root).Release!.SourceFolders == selection, "Folder paths did not round-trip");
        Require(loaded.Single(p => p.Root == other).Release!.SourceFolders == new SourceFolders(), "Folders leaked into another project");
        for (var index = 0; index < 21; index++) store.Save(new(Path.Combine(sandbox, "later-" + index), Stage.Rd, false, false, "", "2026-12-02"));
        Require(store.Load().Single(p => p.Root == root).Release!.SourceFolders == selection, "Recent-project limit deleted older folder settings");
        var legacy = JsonSerializer.Deserialize<WorkspaceProfile>("{\"Root\":\"C:/Old\",\"Release\":{\"Code\":\"Old\"}}");
        Require(legacy!.Release!.SourceFolders == new SourceFolders(), "Old profile lost automatic lookup");
    });
    Check("handoff revalidation retains manual selection", () =>
    {
        var root = Fixture("recheck-manual/02_РД/Volume"); var cad = Path.Combine(root, "Нестандартная графика"); Directory.CreateDirectory(cad);
        var report = WorkspaceInspector.Inspect(root, null, new(Graphics: cad));
        Directory.Move(cad, cad + "-renamed");
        var blocked = false;
        try { WorkspaceInspector.EnsureTransferDirectory(report); } catch (InvalidOperationException) { blocked = true; }
        Require(blocked && !Directory.Exists(report.TransferFolder), "Revalidation forgot missing selected folder");
    });
    Check("multiline stamp text survives saving and old profiles keep the default", () =>
    {
        var custom = "Для согласования\n\nКомплект № 2\n02.12.2026";
        Require(SignalStampText.Normalize("Первая\r\n\r\nВторая\rТретья") == "Первая\n\nВторая\nТретья", "Line breaks were changed");
        var store = new ProfileStore(Path.Combine(sandbox, "stamp-settings/profiles.json"));
        store.Save(new("C:/StampA", Stage.Rd, true, false, "", "2026-12-02", new() { StampText = custom }));
        store.Save(new("C:/StampB", Stage.Pd, true, false, "", "2026-12-02", new()));
        Require(store.Load().Single(p => p.Root == "C:/StampA").Release!.StampText == custom, "Saved stamp text lost blank lines");
        Require(store.Load().Single(p => p.Root == "C:/StampB").Release!.StampText == SignalStampText.Default, "Stamp text leaked into another project");
        Require(JsonSerializer.Deserialize<ReleaseOptions>("{}")!.StampText == SignalStampText.Default, "Old profile did not get the existing text");
    });
    Check("stamp frame and text colors are independent, project-specific and backward compatible", () =>
    {
        var store = new ProfileStore(Path.Combine(sandbox, "stamp-colors/profiles.json"));
        store.Save(new("C:/ColorsA", Stage.Rd, true, false, "", "2026-12-02", new() { StampFrameColor = SignalStampColor.Green, StampTextColor = SignalStampColor.Blue }));
        store.Save(new("C:/ColorsB", Stage.Pd, true, false, "", "2026-12-02", new()));
        var a = store.Load().Single(p => p.Root == "C:/ColorsA").Release!;
        var b = store.Load().Single(p => p.Root == "C:/ColorsB").Release!;
        Require(a.StampFrameColor == SignalStampColor.Green && a.StampTextColor == SignalStampColor.Blue, "Colors did not round-trip independently");
        var legacy = JsonSerializer.Deserialize<ReleaseOptions>("{}")!;
        Require(b.StampFrameColor == SignalStampColor.Red && b.StampTextColor == SignalStampColor.Red
            && legacy.StampFrameColor == SignalStampColor.Red && legacy.StampTextColor == SignalStampColor.Red, "Default red changed");
    });
    Check("release date follows today, preserves manual choice during work and resets for another project", () =>
    {
        var now = new DateTime(2026, 12, 2);
        var date = new ReleaseDateSelection(() => now); date.Activate("C:/VolumeA");
        Require(date.Current == now, "Initial date is stale");
        now = now.AddDays(1); Require(date.Current == now, "Automatic date did not follow midnight");
        var backdated = now.AddDays(-14); date.Select(backdated); now = now.AddDays(1);
        date.Activate("c:/volumea"); Require(date.Current == backdated, "Rechecking reset manual date");
        date.Select(null); Require(date.Current is null, "Empty manual date was silently replaced");
        date.Activate("C:/VolumeB"); Require(date.Current == now, "Another project inherited backdate");
        date.Select(now); now = now.AddDays(1); Require(date.Current == now, "Selecting today did not restore automatic date");
        Require(new ReleaseDateSelection(() => now).Current == now, "New session did not suggest today");
    });
    Console.WriteLine($"Passed {passed} checks. Fixtures: {sandbox}");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    Console.Error.WriteLine("Fixtures preserved: " + sandbox);
    return 1;
}
