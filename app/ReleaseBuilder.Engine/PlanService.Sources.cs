using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ReleaseBuilder.Core;

namespace ReleaseBuilder.Engine;

public static partial class PlanService
{
    private const string WordGroup = "Документы Word", ExcelGroup = "Ведомости Excel", CadGroup = "Редактируемая графика";
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static bool Same(string? a, string? b) => Paths.Equals(a, b);
    private static string FileIdentity(string path) => Path.GetExtension(path) + "|" +
        Regex.Replace(Path.GetFileNameWithoutExtension(path), @"^\s*\d{1,3}[.\s_-]+", "").Trim();
    private static bool Within(string path, string folder) => !string.IsNullOrWhiteSpace(path) &&
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static string Fingerprint(string path)
    {
        try { using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return Convert.ToHexString(SHA256.HashData(stream)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }
    private static void Change(ReleaseOptions options, string key, string description)
    {
        if (!options.PendingSourceChanges.Any(c => Same(c.Key, key))) options.PendingSourceChanges.Add(new(key, description));
    }

    // Only relocate a missing folder when its files identify a single replacement.
    // A surviving manual folder is never replaced by an automatic guess.
    public static WorkspaceInspection InspectSources(string root, Stage? stage, ReleaseOptions? options)
    {
        var result = WorkspaceInspector.Inspect(root, stage, options?.SourceFolders);
        if (options is null || result.EditableFolder is null) return result;
        var selection = options.SourceFolders;
        foreach (var title in new[] { WordGroup, ExcelGroup, CadGroup })
        {
            var chosen = selection.ForGroup(title);
            var known = options.KnownSourceFolders.GetValueOrDefault(title) ?? [];
            if (chosen != "" && Directory.Exists(Path.GetFullPath(chosen, result.Root))) continue;
            if (chosen == "" && (known.Length == 0 || known.Any(Directory.Exists) || result.Groups.Any(g => g.Title == title))) continue;
            var oldFiles = options.SourceInventory.Where(s => s.Group == title).ToArray();
            if (oldFiles.Length == 0) continue;
            var parents = known.Append(chosen).Where(p => p != "").Select(p => Path.GetDirectoryName(Path.GetFullPath(p, result.Root)))
                .Append(result.EditableFolder).OfType<string>().Where(Directory.Exists).Distinct(Paths);
            var candidates = parents.SelectMany(Directory.GetDirectories).Distinct(Paths)
                .Where(p => (File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0).ToArray();
            var matches = candidates.Where(dir => Directory.EnumerateFiles(dir).Any(file => oldFiles.Any(old =>
                Same(Path.GetFileName(old.Path), Path.GetFileName(file)) || Same(FileIdentity(old.Path), FileIdentity(file)) ||
                (old.Fingerprint != "" && Same(Path.GetExtension(old.Path), Path.GetExtension(file)) && old.Fingerprint == Fingerprint(file))))).ToArray();
            if (matches.Length != 1) continue;
            selection = title switch { WordGroup => selection with { Word = matches[0] }, ExcelGroup => selection with { Excel = matches[0] }, _ => selection with { Graphics = matches[0] } };
            Change(options, "folder:" + title + ":" + matches[0], $"Перемещена папка «{title}»: {string.Join(", ", known.Append(chosen).Where(p => p != "").Distinct(Paths))} → {matches[0]}");
        }
        if (selection != options.SourceFolders)
        {
            options.SourceFolders = selection;
            result = WorkspaceInspector.Inspect(root, stage, selection);
        }
        return result;
    }

    internal static void CaptureSources(WorkspaceInspection inspection, ReleaseOptions options)
    {
        var records = ReadSources(inspection);
        options.SourceInventory = records.Select(s => s with { Omitted = s.Group == WordGroup && !options.Blocks.Any(b => b.Kind == BlockKind.Word && Same(b.Source, s.Path)) }).ToList();
        options.KnownSourceFolders = inspection.Groups.Where(g => g.Title is WordGroup or ExcelGroup or CadGroup)
            .GroupBy(g => g.Title).ToDictionary(g => g.Key, g => g.Select(p => p.Folder).Order(Paths).ToArray());
        options.SourceTrackingInitialized = true;
    }
    private static List<TrackedSource> ReadSources(WorkspaceInspection inspection) => inspection.Groups
        .Where(g => g.Title is WordGroup or ExcelGroup or CadGroup).SelectMany(g => g.Files.Select(p => new TrackedSource(g.Title, p, g.Title == CadGroup ? "" : Fingerprint(p))))
        .DistinctBy(s => s.Path, Paths).ToList();

    public static void ReconcileSources(WorkspaceInspection inspection, ReleaseOptions options, bool includeNewDocuments = false)
    {
        var legacy = !options.SourceTrackingInitialized;
        var current = ReadSources(inspection);
        var previous = options.SourceInventory.Select(s => s.Group == WordGroup ? s with {
            Omitted = !options.Blocks.Any(b => b.Kind == BlockKind.Word && Same(b.Source, s.Path)) } : s).ToList();
        // Bootstrap old profiles without fingerprints using the saved paths. Never
        // substitute an arbitrary single file for an unknown, fully renamed file.
        foreach (var block in options.Blocks.Where(b => b.Kind == BlockKind.Word && b.Source != ""))
            if (!previous.Any(s => Same(s.Path, block.Source))) previous.Add(new(WordGroup, block.Source, ""));
        foreach (var path in new[] { options.ExpertWorkbook, options.EstimatorWorkbook, options.SummaryWorkbook }.Where(p => p != ""))
            if (!previous.Any(s => Same(s.Path, path))) previous.Add(new(ExcelGroup, path, ""));

        var mapping = new Dictionary<string, string>(Paths);
        foreach (var group in new[] { WordGroup, ExcelGroup })
        {
            var missing = previous.Where(s => s.Group == group && !File.Exists(s.Path)).ToArray();
            var available = current.Where(s => s.Group == group && !previous.Any(old => Same(old.Path, s.Path))).ToArray();
            // Each pass requires uniqueness in both directions; duplicates stay unresolved.
            foreach (var mode in new[] { 0, 1, 2 })
            {
                bool Matches(TrackedSource old, TrackedSource next) => mode switch {
                    0 => Same(Path.GetFileName(old.Path), Path.GetFileName(next.Path)),
                    1 => Same(FileIdentity(old.Path), FileIdentity(next.Path)),
                    _ => old.Fingerprint != "" && old.Fingerprint == next.Fingerprint && Same(Path.GetExtension(old.Path), Path.GetExtension(next.Path)) };
                var remaining = missing.Where(s => !mapping.ContainsKey(s.Path)).ToArray();
                var unused = available.Where(s => !mapping.Values.Contains(s.Path, Paths)).ToArray();
                foreach (var old in remaining)
                {
                    var candidates = unused.Where(next => Matches(old, next)).ToArray();
                    if (candidates.Length == 1 && remaining.Count(other => Matches(other, candidates[0])) == 1) mapping[old.Path] = candidates[0].Path;
                }
            }
        }

        var managed = options.Blocks.Where(b => b.Kind == BlockKind.Word && previous.Any(s => s.Group == WordGroup && Same(s.Path, b.Source))).ToArray();
        var numberingChanged = false;
        // Migrate positions together so swapping numeric prefixes cannot overwrite them.
        var positions = options.StampPositions.ToArray(); var migrated = new List<KeyValuePair<string, StampPosition>>();
        foreach (var block in managed)
            if (mapping.TryGetValue(block.Source, out var next))
            {
                var old = block.Source;
                MigrateStampPositions(options, block, next, positions, migrated);
                numberingChanged |= Regex.Match(Path.GetFileName(old), @"^\s*\d+").Value != Regex.Match(Path.GetFileName(next), @"^\s*\d+").Value;
                ReplaceBlockPath(block, next);
                Change(options, "rename:" + old + ":" + next, $"Word: {Path.GetFileName(old)} → {Path.GetFileName(next)}");
            }
        foreach (var position in migrated) options.StampPositions.TryAdd(position.Key, position.Value);
        var used = options.Blocks.Where(b => b.Kind is BlockKind.Word or BlockKind.Pdf).Select(b => b.Source).ToHashSet(Paths);
        var omitted = previous.Where(s => s.Group == WordGroup && s.Omitted).Select(s => mapping.GetValueOrDefault(s.Path, s.Path)).ToHashSet(Paths);
        var added = current.Where(s => s.Group == WordGroup && !used.Contains(s.Path) && (includeNewDocuments || !omitted.Contains(s.Path)))
            .Select(s => new ReleaseBlock { Kind = BlockKind.Word, Source = s.Path, Name = Path.GetFileNameWithoutExtension(s.Path) }).ToArray();
        foreach (var block in added) Change(options, "added:" + block.Source, (legacy ? "Ранее не учтённый Word (проверьте включение): " : "Добавлен Word: ") + Path.GetFileName(block.Source));
        if (numberingChanged || includeNewDocuments)
        {
            var ordered = managed.Concat(added).OrderBy(b => Path.GetFileName(b.Source), NaturalNameComparer.Instance).ToArray();
            var slots = options.Blocks.Select((b, index) => (b, index)).Where(p => managed.Contains(p.b)).Select(p => p.index).ToArray();
            for (var i = 0; i < slots.Length; i++) options.Blocks[slots[i]] = ordered[i];
            var insert = slots.Length > 0 ? slots[^1] + 1 : options.Blocks.FindIndex(b => b.Kind is BlockKind.Graphics or BlockKind.Vr or BlockKind.Svr);
            options.Blocks.InsertRange(insert < 0 ? options.Blocks.Count : insert, ordered.Skip(slots.Length));
        }
        else foreach (var block in added.OrderBy(b => Path.GetFileName(b.Source), NaturalNameComparer.Instance))
        {
            // Insert new documents without changing the relative manual order of existing rows.
            var insert = options.Blocks.FindIndex(b => b.Kind == BlockKind.Word && managed.Contains(b) && NaturalNameComparer.Instance.Compare(Path.GetFileName(b.Source), Path.GetFileName(block.Source)) > 0);
            if (insert < 0) { insert = options.Blocks.FindLastIndex(b => b.Kind == BlockKind.Word); insert = insert < 0 ? options.Blocks.FindIndex(b => b.Kind is BlockKind.Graphics or BlockKind.Vr or BlockKind.Svr) : insert + 1; }
            options.Blocks.Insert(insert < 0 ? options.Blocks.Count : insert, block);
        }
        string RecoverWorkbook(string old, string role, Func<string, bool> isRole)
        {
            if (File.Exists(old)) return old;
            var next = mapping.GetValueOrDefault(old, "");
            if (next == "")
            {
                var candidates = current.Where(s => s.Group == ExcelGroup && s.Path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) && isRole(Path.GetFileNameWithoutExtension(s.Path))).ToArray();
                // An empty optional role remains an intentional omission once tracked.
                if (candidates.Length == 1 && (old != "" || role != "СВР" || !options.SourceTrackingInitialized)) next = candidates[0].Path;
            }
            if (next == "") return old;
            Change(options, "excel:" + role + ":" + old + ":" + next, $"{role}: {(old == "" ? "не назначена" : Path.GetFileName(old))} → {Path.GetFileName(next)}");
            return next;
        }
        options.ExpertWorkbook = RecoverWorkbook(options.ExpertWorkbook, "ВР для экспертизы", s => Regex.IsMatch(s, "экспертиз", RegexOptions.IgnoreCase) && !Regex.IsMatch(s, "повтор|СВР", RegexOptions.IgnoreCase));
        options.EstimatorWorkbook = RecoverWorkbook(options.EstimatorWorkbook, "ВР для сметчика", s => Regex.IsMatch(s, @"[._]ВР$", RegexOptions.IgnoreCase));
        options.SummaryWorkbook = RecoverWorkbook(options.SummaryWorkbook, "СВР", s => Regex.IsMatch(s, @"[._]СВР$", RegexOptions.IgnoreCase));
        if (options.SummaryWorkbook != "" && !options.Blocks.Any(b => b.Kind == BlockKind.Svr)) options.Blocks.Add(new() { Kind = BlockKind.Svr, Name = "Сопоставительная ведомость" });
        foreach (var path in options.Blocks.Where(b => b.Included && b.Kind is BlockKind.Word or BlockKind.Pdf).Select(b => b.Source)
            .Concat(new[] { options.ExpertWorkbook, options.EstimatorWorkbook, options.SummaryWorkbook }).Where(p => p != "" && !File.Exists(p)).Distinct(Paths))
            Change(options, "missing:" + path, "Не найден исходник: " + path + ". Замените его в настройках состава или исключите документ.");

        foreach (var record in current)
        {
            var old = previous.FirstOrDefault(s => Same(s.Path, record.Path));
            if (old is { Fingerprint.Length: > 0 } && record.Fingerprint != "" && old.Fingerprint != record.Fingerprint &&
                (options.Blocks.Any(b => b.Included && Same(b.Source, record.Path)) || new[] { options.ExpertWorkbook, options.EstimatorWorkbook, options.SummaryWorkbook }.Contains(record.Path, Paths)))
                Change(options, "modified:" + record.Path + ":" + record.Fingerprint, "Изменён исходник: " + Path.GetFileName(record.Path));
        }
        foreach (var group in inspection.Groups.Where(g => g.Title is WordGroup or ExcelGroup or CadGroup).GroupBy(g => g.Title))
        {
            var folders = group.Select(g => g.Folder).Order(Paths).ToArray();
            if (options.KnownSourceFolders.TryGetValue(group.Key, out var old) && !old.ToHashSet(Paths).SetEquals(folders))
                Change(options, "folder:" + group.Key + ":" + string.Join("|", folders), $"Папка «{group.Key}»: {string.Join(", ", old)} → {string.Join(", ", folders)}");
            options.KnownSourceFolders[group.Key] = folders;
        }
        // Retain missing records (including omissions) for later restoration/renames.
        options.SourceInventory = current.Select(s => s with { Omitted = s.Group == WordGroup && !options.Blocks.Any(b => b.Kind == BlockKind.Word && Same(b.Source, s.Path)) })
            .Concat(previous.Where(s => !current.Any(c => Same(c.Path, s.Path)) && !mapping.ContainsKey(s.Path))).ToList();
        options.SourceTrackingInitialized = true;
        ReconcileCode(inspection, options);
        options.SheetSet = options.SheetSet.Trim();
        var sets = inspection.Groups.SelectMany(g => g.Files).Where(p => p.EndsWith(".dst", StringComparison.OrdinalIgnoreCase)).Distinct(Paths).ToArray();
        if (!File.Exists(options.SheetSet) && sets.Length == 1)
        {
            Change(options, "dst:" + options.SheetSet + ":" + sets[0], "Выбрана подшивка: " + Path.GetFileName(sets[0])); options.SheetSet = sets[0];
        }
        if (options.ReadyGraphicsPdf != "" && !File.Exists(options.ReadyGraphicsPdf) && (File.Exists(options.SheetSet) || CadFiles(inspection, options).Length > 0))
        {
            Change(options, "pdf:" + options.ReadyGraphicsPdf, "Удалён готовый PDF графики; графика будет опубликована заново при отсутствии актуального кэша.");
            options.ReadyGraphicsPdf = ""; options.AcceptReadyGraphics = options.ReadyGraphicsAlreadyFormatted = false;
        }
    }

    private static void ReconcileCode(WorkspaceInspection inspection, ReleaseOptions options)
    {
        if (options.LastDetectedCode is not null && !Same(options.Code, options.LastDetectedCode)) options.ManualCode = true;
        if (inspection.Code is { Length: > 0 } detected)
        {
            if (!Same(options.Code, detected))
            {
                if (options.ManualCode == false || options.Code == "")
                {
                    Change(options, "code:" + options.Code + ":" + detected, $"Шифр из обложки: {options.Code} → {detected}"); options.Code = detected;
                }
                else if (!Same(options.LastDetectedCode, detected))
                    Change(options, "code-conflict:" + options.Code + ":" + detected, $"Проверьте шифр: в настройках «{options.Code}», на обложке «{detected}». Можно выбрать шифр обложки в окне сверки.");
            }
            options.LastDetectedCode = detected;
        }
        else if (options.LastDetectedCode is { Length: > 0 } && options.ManualCode != true)
            Change(options, "code-unreadable:" + options.LastDetectedCode, "Шифр больше не определяется однозначно по обложкам. Проверьте имя итогового PDF и ZIP.");
        options.ManualCode ??= !Same(options.Code, inspection.Code);
    }
    private static void ReplaceBlockPath(ReleaseBlock block, string next)
    {
        if (block.Name == "" || Same(block.Name, Path.GetFileNameWithoutExtension(block.Source))) block.Name = Path.GetFileNameWithoutExtension(next);
        block.Source = next;
    }
    private static void MigrateStampPositions(ReleaseOptions options, ReleaseBlock block, string next, KeyValuePair<string, StampPosition>[] saved, List<KeyValuePair<string, StampPosition>> migrated)
    {
        var oldPrefix = block.Kind + ":" + Path.GetFileName(block.Source).ToUpperInvariant() + ":";
        var newPrefix = block.Kind + ":" + Path.GetFileName(next).ToUpperInvariant() + ":";
        foreach (var position in saved.Where(p => p.Key.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase)))
        { options.StampPositions.Remove(position.Key); migrated.Add(new(newPrefix + position.Key[oldPrefix.Length..], position.Value)); }
    }
    public static void ReplaceDocument(ReleaseOptions options, ReleaseBlock block, string next)
    {
        var migrated = new List<KeyValuePair<string, StampPosition>>();
        MigrateStampPositions(options, block, next, options.StampPositions.ToArray(), migrated);
        var old = block.Source; ReplaceBlockPath(block, next);
        foreach (var position in migrated) options.StampPositions.TryAdd(position.Key, position.Value);
        options.SourceInventory.RemoveAll(s => Same(s.Path, old));
        // Keep the old file omitted if it still exists; a manual replacement must
        // not make automatic discovery add it back on the next inspection.
        if (File.Exists(old)) options.SourceInventory.Add(new(WordGroup, old, Fingerprint(old), true));
        Change(options, "manual:" + old + ":" + next, $"Выбран исходник: {Path.GetFileName(old)} → {Path.GetFileName(next)}");
    }
}
