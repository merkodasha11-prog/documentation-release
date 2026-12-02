using System.Text.RegularExpressions;
using ReleaseBuilder.Core;

namespace ReleaseBuilder.Engine;

public static class PlanService
{
    public static ReleaseOptions Create(WorkspaceInspection inspection)
    {
        var options = new ReleaseOptions { Code = inspection.Code ?? "", SourceFolders = inspection.FolderSelection ?? new() };
        var all = inspection.Groups.SelectMany(g => g.Files).ToArray();
        string Unique(IEnumerable<string> files) { var items = files.ToArray(); return items.Length == 1 ? items[0] : ""; }
        var excel = inspection.Groups.Where(g => g.Title == "Ведомости Excel").SelectMany(g => g.Files)
            .Where(p => p.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)).ToArray();
        options.ExpertWorkbook = Unique(excel.Where(p => Regex.IsMatch(Path.GetFileName(p), "экспертиз", RegexOptions.IgnoreCase) && !Regex.IsMatch(Path.GetFileName(p), "повтор|СВР", RegexOptions.IgnoreCase)));
        options.SummaryWorkbook = Unique(excel.Where(p => Regex.IsMatch(Path.GetFileNameWithoutExtension(p), @"[._]СВР$", RegexOptions.IgnoreCase)));
        options.EstimatorWorkbook = Unique(excel.Where(p => Regex.IsMatch(Path.GetFileNameWithoutExtension(p), @"[._]ВР$", RegexOptions.IgnoreCase)));
        options.SheetSet = Unique(all.Where(p => p.EndsWith(".dst", StringComparison.OrdinalIgnoreCase)));
        var pdfs = inspection.Groups.Where(g => g.Title == "Готовые PDF").SelectMany(g => g.Files).ToArray();
        options.ReadyGraphicsPdf = Unique(pdfs.Where(p => Regex.IsMatch(Path.GetFileNameWithoutExtension(p), @"[._]ГЧ$|графическ", RegexOptions.IgnoreCase)));
        var cad = inspection.Groups.Where(g => g.Title == "Редактируемая графика").SelectMany(g => g.Files).ToArray();
        options.PreferredCadFormat = cad.Any(p => p.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) ? "DWG" : "DXF";
        options.Blocks.AddRange(inspection.Groups.Where(g => g.Title == "Документы Word").SelectMany(g => g.Files)
            .OrderBy(p => Path.GetFileName(p), NaturalNameComparer.Instance)
            .Select(p => new ReleaseBlock { Kind = BlockKind.Word, Source = p, Name = Path.GetFileNameWithoutExtension(p) }));
        if (cad.Length > 0 || options.ReadyGraphicsPdf != "")
            options.Blocks.Add(new ReleaseBlock { Kind = BlockKind.Graphics, Name = options.ReadyGraphicsPdf != "" ? Path.GetFileNameWithoutExtension(options.ReadyGraphicsPdf) : "Графическая часть" });
        options.Blocks.Add(new ReleaseBlock { Kind = BlockKind.Vr, Name = "Ведомость объёмов работ" });
        if (options.SummaryWorkbook != "") options.Blocks.Add(new ReleaseBlock { Kind = BlockKind.Svr, Name = "Сопоставительная ведомость" });
        return options;
    }

    public static void ReconfigureSourceFolders(WorkspaceInspection previous, ReleaseOptions options, WorkspaceInspection next)
    {
        var detected = Create(next);
        bool Changed(string title) => !previous.Groups.Where(g => g.Title == title).Select(g => g.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase)
            .SetEquals(next.Groups.Where(g => g.Title == title).Select(g => g.Folder));
        if (Changed("Документы Word"))
        {
            var documents = detected.Blocks.Where(b => b.Kind == BlockKind.Word).ToArray();
            var tracked = previous.Groups.Where(g => g.Title == "Документы Word").SelectMany(g => g.Files)
                .Concat(documents.Select(b => b.Source)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var insert = options.Blocks.FindIndex(b => b.Kind == BlockKind.Word && tracked.Contains(b.Source));
            var replacements = documents.Select(b => options.Blocks.FirstOrDefault(old => old.Kind == BlockKind.Word && string.Equals(old.Source, b.Source, StringComparison.OrdinalIgnoreCase)) ?? b).ToArray();
            options.Blocks.RemoveAll(b => b.Kind == BlockKind.Word && tracked.Contains(b.Source));
            if (insert < 0) insert = options.Blocks.FindIndex(b => b.Kind is BlockKind.Graphics or BlockKind.Vr or BlockKind.Svr);
            options.Blocks.InsertRange(insert < 0 ? options.Blocks.Count : Math.Min(insert, options.Blocks.Count), replacements);
            if (string.IsNullOrWhiteSpace(options.Code) || string.Equals(options.Code, previous.Code, StringComparison.OrdinalIgnoreCase)) options.Code = detected.Code;
        }
        if (Changed("Ведомости Excel"))
        {
            options.ExpertWorkbook = detected.ExpertWorkbook; options.SummaryWorkbook = detected.SummaryWorkbook; options.EstimatorWorkbook = detected.EstimatorWorkbook;
            if (options.SummaryWorkbook == "") options.Blocks.RemoveAll(b => b.Kind == BlockKind.Svr);
            else if (!options.Blocks.Any(b => b.Kind == BlockKind.Svr)) options.Blocks.Add(new() { Kind = BlockKind.Svr, Name = "Сопоставительная ведомость" });
        }
        if (Changed("Редактируемая графика"))
        {
            options.SheetSet = detected.SheetSet; options.PreferredCadFormat = detected.PreferredCadFormat;
            options.AcceptReadyGraphics = options.ReadyGraphicsAlreadyFormatted = false;
            if (!options.Blocks.Any(b => b.Kind == BlockKind.Graphics) && detected.Blocks.FirstOrDefault(b => b.Kind == BlockKind.Graphics) is { } graphics)
            {
                var insert = options.Blocks.FindIndex(b => b.Kind is BlockKind.Vr or BlockKind.Svr);
                options.Blocks.Insert(insert < 0 ? options.Blocks.Count : insert, graphics);
            }
        }
        options.SourceFolders = next.FolderSelection ?? new();
        ReconcileSources(next, options);
    }

    public static string[] CadFiles(WorkspaceInspection inspection, ReleaseOptions options) => inspection.Groups
        .Where(g => g.Title == "Редактируемая графика").SelectMany(g => g.Files)
        .Where(p => p.EndsWith("." + (options.SheetSet != "" ? "DWG" : options.PreferredCadFormat), StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(p => Regex.IsMatch(Path.GetFileName(p), @"^\d+"))
        .ThenBy(p => Path.GetFileName(p), NaturalNameComparer.Instance).ToArray();

    // Saved choices describe sources; previously generated PDFs may be deleted between runs.
    // Recover only unambiguous sources, leaving custom order and workbook roles intact.
    public static void ReconcileSources(WorkspaceInspection inspection, ReleaseOptions options)
    {
        options.SheetSet = options.SheetSet.Trim();
        var sets = inspection.Groups.SelectMany(g => g.Files)
            .Where(p => p.EndsWith(".dst", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (!File.Exists(options.SheetSet) && sets.Length == 1) options.SheetSet = sets[0];
        if (!string.IsNullOrEmpty(options.ReadyGraphicsPdf) && !File.Exists(options.ReadyGraphicsPdf)
            && (File.Exists(options.SheetSet) || CadFiles(inspection, options).Length > 0))
        {
            options.ReadyGraphicsPdf = "";
            options.AcceptReadyGraphics = options.ReadyGraphicsAlreadyFormatted = false;
        }
    }

    public static IReadOnlyList<string> Validate(WorkspaceInspection inspection, ReleaseOptions options, bool addVersion, string version)
    {
        var errors = inspection.Errors.ToList();
        if (!inspection.CanPrepare) errors.Add("Проверьте рабочую папку и стадию документации.");
        if (string.IsNullOrWhiteSpace(options.Code) || options.Code.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || options.Code.Contains('/') || options.Code.Contains('\\') || options.Code.EndsWith('.') || options.Code.EndsWith(' '))
            errors.Add("Укажите полный шифр комплекта, допустимый для имени файла.");
        var blocks = options.Blocks.Where(b => b.Included).ToArray();
        if (blocks.Length == 0) errors.Add("В составе не выбран ни один документ.");
        foreach (var block in blocks.Where(b => b.Kind is BlockKind.Word or BlockKind.Pdf))
            if (!File.Exists(block.Source)) errors.Add("Не найден документ: " + block.Source);
        foreach (var item in new[] { ("ВР для экспертизы", options.ExpertWorkbook), ("ВР для сметчика", options.EstimatorWorkbook) })
            if (!File.Exists(item.Item2)) errors.Add("Назначьте готовый Excel: " + item.Item1 + ".");
        if (options.SummaryWorkbook != "" && !File.Exists(options.SummaryWorkbook)) errors.Add("Не найден Excel СВР.");
        var workbooks = new[] { options.ExpertWorkbook, options.EstimatorWorkbook, options.SummaryWorkbook }.Where(p => p != "").Select(Path.GetFullPath).ToArray();
        if (workbooks.Distinct(StringComparer.OrdinalIgnoreCase).Count() != workbooks.Length) errors.Add("Для разных ролей ВОР должны быть назначены разные готовые книги.");
        if (workbooks.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != workbooks.Length) errors.Add("У готовых книг совпадают имена. Назначьте книги с разными именами для папки ВОР передачи.");
        if (blocks.Any(b => b.Kind == BlockKind.Svr) && options.SummaryWorkbook == "") errors.Add("В составе есть СВР, но её Excel не выбран.");
        if (blocks.Count(b => b.Kind == BlockKind.Graphics) > 1) errors.Add("В составе может быть только один блок графической части.");
        if (blocks.Any(b => b.Kind == BlockKind.Graphics))
        {
            if (options.SheetSet != "" && !File.Exists(options.SheetSet)) errors.Add("Подшивка не найдена.");
            if (options.ReadyGraphicsPdf != "" && !File.Exists(options.ReadyGraphicsPdf)) errors.Add("Выбранный готовый PDF графики не найден.");
            if (options.SheetSet == "" && CadFiles(inspection, options).Length == 0 && options.ReadyGraphicsPdf == "") errors.Add("Нет исходников или готового PDF графики.");
            if (options.SheetSet == "" && CadFiles(inspection, options).Length == 0) errors.Add("Для полного архива передачи добавьте редактируемые DXF/DWG в папку графики или назначьте подшивку. Одного PDF недостаточно для редактируемого комплекта.");
            if (options.SheetSet != "" && !options.SheetSet.EndsWith(".dst", StringComparison.OrdinalIgnoreCase)) errors.Add("Для публикации и eTransmit назначьте подшивку .dst.");
            var sets = inspection.Groups.SelectMany(g => g.Files).Where(p => p.EndsWith(".dst", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (sets.Length > 0 && options.SheetSet == "") errors.Add("Найдено несколько подшивок. Выберите нужную в настройках графики.");
        }
        var outputNames = blocks.Select(b => OutputName(b, options)).ToArray();
        if (outputNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() != outputNames.Length) errors.Add("У отдельных PDF совпадают имена. Исключите дубли или измените состав.");
        if (outputNames.Any(p => string.Equals(p, options.Code + ".pdf", StringComparison.OrdinalIgnoreCase))) errors.Add("Имя отдельного PDF совпадает с именем общего комплекта. Для графики выберите файл с отдельным именем, например «шифр.ГЧ.pdf».");
        if (options.NumberRightMm < 0 || options.NumberTopMm < 0 || options.StampRightMm < 0 || options.StampBottomMm < 0 || options.VersionTopMm < 0) errors.Add("Отступы оформления должны быть неотрицательными.");
        if (options.FirstGraphicsNumber < 0) errors.Add("Первый номер графического листа: 0 — автоматически, либо положительное число.");
        if (options.FallbackMissingPlotStyles && (string.IsNullOrWhiteSpace(options.PlotStyle) || !options.PlotStyle.EndsWith(".ctb",StringComparison.OrdinalIgnoreCase))) errors.Add("Для замены отсутствующих CTB укажите таблицу стилей .ctb.");
        foreach (var image in options.OptionalMissingImages.Split([';', '\r', '\n'],StringSplitOptions.RemoveEmptyEntries).Select(p=>p.Trim()))
            if (Path.GetFileName(image)!=image || image.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || !new[]{".png",".jpg",".jpeg",".tif",".tiff",".bmp",".gif"}.Contains(Path.GetExtension(image),StringComparer.OrdinalIgnoreCase))
                errors.Add("В разрешённых отсутствующих изображениях укажите имена файлов без пути, разделяя их точкой с запятой.");
        if (addVersion && string.IsNullOrWhiteSpace(version)) errors.Add("Укажите номер версии.");
        return errors.Distinct().ToArray();
    }

    public static string OutputName(ReleaseBlock block, ReleaseOptions options) => block.Kind switch
    {
        BlockKind.Word or BlockKind.Pdf => Path.GetFileNameWithoutExtension(block.Source) + ".pdf",
        BlockKind.Graphics => options.ReadyGraphicsPdf != "" ? Path.GetFileName(options.ReadyGraphicsPdf) : options.Code + ".ГЧ.pdf",
        BlockKind.Vr => options.Code + ".ВР.pdf",
        BlockKind.Svr => options.Code + ".СВР.pdf",
        _ => throw new InvalidOperationException()
    };
}
