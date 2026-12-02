using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ReleaseBuilder.Core;

public enum Stage { Pd, Rd }

public sealed record SourceGroup(string Title, string Folder, IReadOnlyList<string> Files);

public sealed record WorkspaceInspection(
    string Root, string? PdfFolder, string? EditableFolder, Stage? Stage,
    string StageEvidence, string? TransferFolder, bool TransferExists,
    string? Code, string? CodeSource, IReadOnlyList<SourceGroup> Groups,
    IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings, SourceFolders? FolderSelection = null)
{
    public bool HasValidStructure => Errors.Count == 0 && PdfFolder is not null && EditableFolder is not null;
    public bool CanPrepare => HasValidStructure && Stage is not null && TransferFolder is not null;
}

public static class WorkspaceInspector
{
    private static readonly Regex StageToken = new(@"(?<![\p{L}\p{N}])(ПД|РД)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase);
    private static readonly Regex CodePattern = new(@"(?<![\p{L}\p{N}])[А-ЯA-Z][А-ЯA-Z0-9]*(?:-[А-ЯA-Z0-9]+){3,}(?:\.[А-ЯA-Z0-9]+)*", RegexOptions.IgnoreCase);
    private static readonly Regex ExcludedFolder = new(@"архив|temp|^_?old$|аналог|^refs$|шаблон|^fonts$|^plotcfgs$|шрифты", RegexOptions.IgnoreCase);

    public static string StageLabel(Stage stage) => stage == Core.Stage.Pd ? "ПД" : "РД";
    public static string TransferName(Stage stage) => $"00_{StageLabel(stage)} для передачи";

    public static WorkspaceInspection Inspect(string selectedPath, Stage? manualStage = null, SourceFolders? folderSelection = null)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var groups = new List<SourceGroup>();
        var selection = folderSelection ?? new SourceFolders();
        string root;
        try { root = Path.GetFullPath(selectedPath.Trim().Trim('"')); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return Invalid(selectedPath, "Укажите существующую папку комплекта."); }
        if (!Directory.Exists(root)) return Invalid(root, "Папка не найдена. Проверьте путь к комплекту.");

        var selectedRoot = root;
        string[] folders;
        string? navigationError;
        try { (root, folders, navigationError) = ResolveRoot(root, manualStage); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return Invalid(root, "Не удалось прочитать выбранную папку: " + ex.Message); }
        if (!string.Equals(selectedRoot, root, StringComparison.OrdinalIgnoreCase))
            warnings.Add("Автоматически открыта вложенная папка: " + Path.GetRelativePath(selectedRoot, root) + ".");

        string? Find(string name) => folders.FirstOrDefault(p => string.Equals(Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase));
        var pdf = Find("PDF");
        var editable = Find("РЕД");
        if (pdf is null || editable is null)
        {
            var missing = string.Join(" и ", new[] { pdf is null ? "PDF" : null, editable is null ? "РЕД" : null }.OfType<string>());
            errors.Add(navigationError ?? $"В папке «{root}» не найдена структура комплекта: отсутствует {missing}. Выберите папку с PDF и РЕД либо её родительскую папку с единственной веткой комплекта.");
        }

        Stage? detected = null;
        var evidence = "Стадия в пути не найдена. Выберите ПД или РД вручную.";
        bool ambiguous = false;
        for (var current = new DirectoryInfo(root); current is not null; current = current.Parent)
        {
            var stages = StageToken.Matches(current.Name).Select(m => m.Value.ToUpperInvariant()).Distinct().ToArray();
            if (stages.Length == 0) continue;
            if (stages.Length > 1)
            {
                ambiguous = true;
                evidence = $"В названии «{current.Name}» указаны обе стадии. Выберите стадию вручную.";
            }
            else
            {
                detected = stages[0] == "ПД" ? Core.Stage.Pd : Core.Stage.Rd;
                evidence = $"Определено по папке «{current.Name}» в выбранном пути.";
            }
            break;
        }

        var existing = new[] { Core.Stage.Pd, Core.Stage.Rd }
            .Select(s => (Stage: s, Folder: Find(TransferName(s))))
            .Where(x => x.Folder is not null).ToArray();
        if (detected is null && !ambiguous && existing.Length == 1)
        {
            detected = existing[0].Stage;
            evidence = $"Определено по существующей папке «{Path.GetFileName(existing[0].Folder)}».";
        }
        if (detected is null && existing.Length == 2)
            evidence = "Найдены папки передачи для ПД и РД. Выберите нужную стадию.";

        var stage = manualStage ?? detected;
        if (manualStage is not null) evidence = "Стадия выбрана вручную.";
        if (manualStage is not null && detected is not null && manualStage != detected)
            warnings.Add($"Выбранная стадия {StageLabel(manualStage.Value)} отличается от стадии {StageLabel(detected.Value)}, найденной автоматически.");
        if (manualStage is null && detected is not null && existing.Length == 1 && existing[0].Stage != detected)
            errors.Add($"Путь указывает на {StageLabel(detected.Value)}, но существует папка передачи для {StageLabel(existing[0].Stage)}. Проверьте комплект и выберите стадию явно.");

        var transfer = stage is null ? null : Find(TransferName(stage.Value)) ?? Path.Combine(root, TransferName(stage.Value));
        if (transfer is not null && File.Exists(transfer))
            errors.Add("На месте папки передачи существует файл. Выберите другой комплект или устраните конфликт имён.");

        string? code = null;
        string? codeSource = null;
        void AddGroup(string title, string folder)
        {
            var extensions = title == "Документы Word" ? new[] { ".docx", ".doc" }
                : title == "Ведомости Excel" ? new[] { ".xlsx", ".xlsm", ".xls" }
                : new[] { ".dwg", ".dxf", ".dst", ".dsd" };
            var files = EnumerateSources(folder).Where(p => extensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase))
                .OrderBy(p => Path.GetRelativePath(folder, p), NaturalNameComparer.Instance).ToArray();
            groups.Add(new(title, folder, files));
        }
        foreach (var chosen in selection.Enumerate().Where(p => !string.IsNullOrWhiteSpace(p.Path)))
        {
            try
            {
                var folder = Path.GetFullPath(chosen.Path, root);
                if (!Directory.Exists(folder)) errors.Add($"Выбранная папка «{chosen.Title}» не найдена: {folder}. Укажите другую папку или включите «Авто».");
                else AddGroup(chosen.Title, folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { errors.Add($"Не удалось прочитать выбранную папку «{chosen.Title}»: {ex.Message}"); }
        }
        if (editable is not null)
        {
            try
            {
                var dirs = Directory.GetDirectories(editable);
                foreach (var dir in dirs.Where(p => !ExcludedFolder.IsMatch(Path.GetFileName(p))))
                {
                    var name = Path.GetFileName(dir);
                    string? title = Regex.IsMatch(name, @"(^|[\d_\s-])DOC($|[_\s-])", RegexOptions.IgnoreCase) ? "Документы Word"
                        : Regex.IsMatch(name, @"(^|[_\s-])(ВОР|ВР)($|[_\s-])", RegexOptions.IgnoreCase) ? "Ведомости Excel"
                        : Regex.IsMatch(name, "редактируем|чертеж|CAD", RegexOptions.IgnoreCase) ? "Редактируемая графика" : null;
                    if (title is null || !string.IsNullOrWhiteSpace(selection.ForGroup(title))) continue;
                    AddGroup(title, dir);
                }
                var covers = groups.Where(g => g.Title == "Документы Word").SelectMany(g => g.Files)
                    .Where(p => p.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(Path.GetFileName(p), "облож|титул", RegexOptions.IgnoreCase)).ToArray();
                var codes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var cover in covers)
                {
                    try
                    {
                        foreach (var found in ReadCoverCodes(cover)) codes.TryAdd(found, cover);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException)
                    { warnings.Add($"Не удалось прочитать шифр из «{Path.GetFileName(cover)}»."); }
                }
                if (codes.Count == 1) { code = codes.Keys.Single(); codeSource = codes.Values.Single(); }
                else if (codes.Count > 1) warnings.Add("На обложках/титулах обнаружены разные шифры: " + string.Join(", ", codes.Keys));
                else warnings.Add("Шифр в обложках DOCX не найден. Его потребуется указать при настройке сборки.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { errors.Add("Не удалось прочитать часть папки РЕД: " + ex.Message); }
        }

        if (pdf is not null)
        {
            try { groups.Add(new("Готовые PDF", pdf, EnumerateSources(pdf).Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).OrderBy(p => Path.GetFileName(p), NaturalNameComparer.Instance).ToArray())); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { errors.Add("Не удалось прочитать папку PDF: " + ex.Message); }
        }
        return new(root, pdf, editable, stage, evidence, transfer, transfer is not null && Directory.Exists(transfer), code, codeSource, groups, errors, warnings, selection);
    }

    public static string EnsureTransferDirectory(WorkspaceInspection inspection)
    {
        if (!inspection.CanPrepare) throw new InvalidOperationException("Сначала выберите корректную папку комплекта и стадию ПД/РД.");
        // Reinspect: the source structure could have changed after the preview.
        var fresh = Inspect(inspection.Root, inspection.Stage, inspection.FolderSelection);
        if (!fresh.CanPrepare) throw new InvalidOperationException(string.Join(Environment.NewLine, fresh.Errors));
        var expected = Path.GetFullPath(Path.Combine(fresh.Root, TransferName(fresh.Stage!.Value)));
        if (!string.Equals(Path.GetDirectoryName(expected), Path.TrimEndingDirectorySeparator(fresh.Root), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Папка передачи должна находиться непосредственно внутри выбранного комплекта.");
        Directory.CreateDirectory(expected);
        return expected;
    }

    private static WorkspaceInspection Invalid(string root, string error) => new(root, null, null, null, "", null, false, null, null, [], [error], []);

    private static (string Root, string[] Folders, string? Error) ResolveRoot(string root, Stage? manualStage)
    {
        // Follow only an unambiguous folder chain; never choose a volume arbitrarily.
        // PDF/РЕД themselves are source directories, not wrappers around a volume.
        for (var depth = 0; depth < 32; depth++)
        {
            var folders = Directory.GetDirectories(root);
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
            bool IsSource(string value) => value.Equals("PDF", StringComparison.OrdinalIgnoreCase) || value.Equals("РЕД", StringComparison.OrdinalIgnoreCase);
            if (IsSource(name) || folders.Any(p => IsSource(Path.GetFileName(p)))) return (root, folders, null);
            var candidates = folders.Where(p => !ExcludedFolder.IsMatch(Path.GetFileName(p))
                && !Path.GetFileName(p).StartsWith('.')
                && !Regex.IsMatch(Path.GetFileName(p), @"для[\s_-]*передач", RegexOptions.IgnoreCase)
                && (File.GetAttributes(p) & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) == 0)
                .OrderBy(p => Path.GetFileName(p), NaturalNameComparer.Instance).ToArray();
            if (candidates.Length == 0) return (root, folders, null);
            if (candidates.Length > 1 && manualStage is not null)
            {
                var stageFolders = candidates.Where(p =>
                {
                    var tokens = StageToken.Matches(Path.GetFileName(p)).Select(m => m.Value.ToUpperInvariant()).Distinct().ToArray();
                    return tokens.Length == 1 && tokens[0] == StageLabel(manualStage.Value);
                }).ToArray();
                if (stageFolders.Length == 1) { root = stageFolders[0]; continue; }
            }
            if (candidates.Length > 1)
                return (root, folders, "Найдено несколько папок: " + string.Join(", ", candidates.Select(Path.GetFileName))
                    + ". Выберите нужную папку комплекта. В единственную вложенную папку программа переходит автоматически.");
            root = candidates[0];
        }
        return (root, Directory.GetDirectories(root), "Слишком много вложенных уровней. Выберите папку ближе к комплекту с PDF и РЕД.");
    }

    private static IEnumerable<string> EnumerateSources(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder))
            if (!Path.GetFileName(file).StartsWith("~$") && !Path.GetFileName(file).StartsWith("~WRL", StringComparison.OrdinalIgnoreCase)) yield return file;
        foreach (var dir in Directory.EnumerateDirectories(folder))
        {
            if (ExcludedFolder.IsMatch(Path.GetFileName(dir)) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
            foreach (var file in EnumerateSources(dir)) yield return file;
        }
    }

    private static IEnumerable<string> ReadCoverCodes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = zip.GetEntry("word/document.xml");
        if (entry is null) yield break;
        using var xmlStream = entry.Open();
        var doc = XDocument.Load(xmlStream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        foreach (var p in doc.Descendants(w + "p"))
        {
            var text = string.Concat(p.Descendants(w + "t").Select(t => t.Value)).ToUpperInvariant()
                .Replace('–', '-').Replace('‑', '-').Replace('−', '-');
            foreach (Match match in CodePattern.Matches(text)) yield return match.Value;
        }
    }
}

public sealed class NaturalNameComparer : IComparer<string>
{
    public static readonly NaturalNameComparer Instance = new();
    public int Compare(string? x, string? y)
    {
        x ??= ""; y ??= "";
        var a = Regex.Split(x, @"(\d+)");
        var b = Regex.Split(y, @"(\d+)");
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            int c;
            if (i % 2 == 1)
            {
                var an = a[i].TrimStart('0'); var bn = b[i].TrimStart('0');
                c = an.Length.CompareTo(bn.Length);
                if (c == 0) c = string.Compare(an, bn, StringComparison.Ordinal);
            }
            else c = string.Compare(a[i], b[i], StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
        }
        var length = a.Length.CompareTo(b.Length);
        return length != 0 ? length : string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
    }
}
