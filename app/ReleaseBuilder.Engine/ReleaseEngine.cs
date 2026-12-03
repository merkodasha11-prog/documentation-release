using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReleaseBuilder.Core;

namespace ReleaseBuilder.Engine;

public sealed record ReleaseRequest(WorkspaceInspection Workspace, ReleaseOptions Options, bool SignalStamp, bool AddVersion, string Version, DateTime VersionDate);
public sealed record ReleaseProgress(string Message, int Percent);
public sealed record FileUpdate(string Source, string Target, string? PreviousHash, bool Transfer);
public sealed record PreparedRelease(string Pdf, string Zip, string TransferDirectory, string Log, int PageCount, IReadOnlyList<FileUpdate> Updates)
{
    public bool NeedsReplacement => Updates.Any(p => p.Transfer && p.PreviousHash is not null);
    public IReadOnlyList<MissingReference> MissingFiles { get; init; } = [];
    public string WarningSummary => MissingReferenceWarnings.Summary(MissingFiles);
}

internal sealed record GraphicsManifest(string Signature, string CleanHash, string ExposedPath, string ExposedHash, string[] Dependencies, bool Formatted, MissingReference[]? MissingFiles = null);

public sealed class ReleaseEngine
{
    private volatile bool showCad;
    public void RequestShowAutoCad() => showCad = true;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly string Storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReleaseBuilder");

    public Task<PreparedRelease> PrepareAsync(ReleaseRequest request, IProgress<ReleaseProgress> progress, CancellationToken cancellation,Func<StampPreview,Task<bool>>? placeStamps=null)
    {
        var completion = new TaskCompletionSource<PreparedRelease>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(Prepare(request, progress, cancellation,placeStamps)); }
            catch (OperationCanceledException) { completion.SetCanceled(cancellation); }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true, Name = "ReleaseBuilder export" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return completion.Task;
    }

    private PreparedRelease Prepare(ReleaseRequest request, IProgress<ReleaseProgress> progress, CancellationToken cancellation,Func<StampPreview,Task<bool>>? placeStamps)
    {
        var inspection = PlanService.InspectSources(request.Workspace.Root, request.Workspace.Stage, request.Options);
        var options = request.Options;
        PlanService.ReconcileSources(inspection, options);
        if (options.PendingSourceChanges.Count > 0)
            throw new InvalidOperationException("Исходники изменились после подтверждения состава. Повторите сборку и проверьте изменения в окне сверки.");
        var validation = PlanService.Validate(inspection, options, request.AddVersion, request.Version);
        if (validation.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, validation));
        if (request.SignalStamp) SignalStampLayout.Create(options.StampText);
        var now = DateTime.Now; // Local date of this workstation, frozen for the whole release.
        var job = Path.Combine(Storage, "Jobs", now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(job);
        var logPath = Path.Combine(job, "release.log");
        void Log(string message)
        {
            File.AppendAllText(logPath, $"{DateTime.Now:HH:mm:ss} {message}{Environment.NewLine}", Encoding.UTF8);
            progress.Report(new(message, -1));
        }
        void Phase(string message, int percent) { Log(message); progress.Report(new(message, percent)); cancellation.ThrowIfCancellationRequested(); }
        try
        {
            Phase("Подготовка комплекта " + options.Code, 3);
            File.WriteAllText(Path.Combine(job, "request.json"), JsonSerializer.Serialize(request, Json));
            var cache = Path.Combine(Storage, "Projects", HashText(Path.GetFullPath(inspection.Root).ToUpperInvariant()));
            var manifestPath = Path.Combine(cache, "graphics.json");
            var cachedGraphics = Path.Combine(cache, "graphics-clean.pdf");
            GraphicsManifest? previous = null;
            if (File.Exists(manifestPath))
            {
                try { previous = JsonSerializer.Deserialize<GraphicsManifest>(File.ReadAllText(manifestPath)); }
                catch (JsonException) { Log("Предыдущая запись графики не читается; потребуется новая публикация или принятие PDF."); }
            }
            var package = Path.Combine(job, "package");
            var redPackage = Path.Combine(package, "РЕД");
            var pdfPackage = Path.Combine(package, "PDF");
            var partsDirectory = Path.Combine(job, "parts");
            Directory.CreateDirectory(redPackage); Directory.CreateDirectory(pdfPackage); Directory.CreateDirectory(partsDirectory);
            var partsName = ExistingPartsName(inspection.PdfFolder!);
            var stagedParts = Path.Combine(pdfPackage, partsName); Directory.CreateDirectory(stagedParts);
            var included = options.Blocks.Where(b => b.Included).ToArray();
            var inputPaths = included.Where(b => b.Kind is BlockKind.Word or BlockKind.Pdf).Select(b => b.Source)
                .Concat(new[] { options.ExpertWorkbook, options.EstimatorWorkbook, options.SummaryWorkbook }.Where(p => p != "")).ToList();
            var baseline = inputPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(p => p, HashFile, StringComparer.OrdinalIgnoreCase);
            var parts = new List<PdfPart>();
            var separateGraphics = new List<string>();
            string? graphicsPdf = null;
            string[] dependencies = [];
            string? graphicsSignature = null;
            var rawFormatted = false;
            var hasGraphics = included.Any(b => b.Kind == BlockKind.Graphics);
            using var office = new OfficeExporter(Log);
            using var cad = new CadBridge(Log, () => showCad, options.ShowAutoCad);
            var completed = 0;

            foreach (var block in included.Where(b => b.Kind != BlockKind.Graphics))
            {
                Phase("Экспорт: " + block.Name, 5 + (int)(30.0 * completed++ / Math.Max(1, included.Length)));
                var target = Path.Combine(partsDirectory, PlanService.OutputName(block, options));
                if (block.Kind == BlockKind.Word) office.WordToPdf(block.Source, target);
                else if (block.Kind == BlockKind.Vr) office.ExcelToPdf(options.ExpertWorkbook, target);
                else if (block.Kind == BlockKind.Svr) office.ExcelToPdf(options.SummaryWorkbook, target);
                else if (block.Kind == BlockKind.Pdf) CopyFile(block.Source, target);
                PdfService.Count(target);
                parts.Add(new(block, target));
            }

            if (hasGraphics)
            {
                Phase("Проверка актуальности графики", 38);
                var graphGroup = inspection.Groups.FirstOrDefault(g => g.Title == "Редактируемая графика");
                var graphFolderName = graphGroup is null ? "Редактируемый формат" : Path.GetFileName(graphGroup.Folder);
                var graphPackage = Path.Combine(redPackage, graphFolderName);
                Directory.CreateDirectory(graphPackage);
                var sources = PlanService.CadFiles(inspection, options);
                // Without DST the existing DWG packaging path supplies bound copies
                // for plotting. A sheet set is always published before any packaging.
                if (options.SheetSet == "" && sources.Length > 0 && options.PreferredCadFormat == "DWG")
                {
                    if (options.SheetSet != "" && !Path.GetExtension(options.SheetSet).Equals(".dst", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Для полного пакета передачи выберите подшивку .dst. Для отдельных чертежей очистите поле подшивки.");
                    var result = cad.Execute("Package", graphPackage, options.SheetSet, sources, options.PdfDevice, options.PlotStyle, options.MediaOverride, job, cancellation, options);
                    dependencies = result.Element("Dependencies")?.Elements("File").Select(f => f.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
                    if (result.Element("Report") is { } report) File.WriteAllText(Path.Combine(job, "etransmit-report.txt"), report.Value);
                }
                else if(options.SheetSet == "")
                {
                    foreach (var source in sources)
                    {
                        var relative = graphGroup is not null && IsInside(source, graphGroup.Folder) ? Path.GetRelativePath(graphGroup.Folder, source) : Path.GetFileName(source);
                        CopyFile(source, Path.Combine(graphPackage, relative));
                    }
                }
                var localInputs = GraphicInputs(inspection, options);
                cad.Warnings.DropPackageAliases(job);
                dependencies = localInputs.Concat(dependencies).Concat(cad.Warnings.Files.Select(f=>f.Path).Where(p=>Path.IsPathRooted(p)&&!IsInside(p,job))).Concat(previous?.Dependencies ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                foreach(var source in dependencies.Where(File.Exists)) baseline.TryAdd(source,HashFile(source));
                graphicsSignature = Signature(dependencies, options);
                var readyExists = File.Exists(options.ReadyGraphicsPdf);
                var readyHash = readyExists ? HashFile(options.ReadyGraphicsPdf) : "";
                var readyMatches = !readyExists || (previous is not null && string.Equals(previous.ExposedPath, options.ReadyGraphicsPdf, StringComparison.OrdinalIgnoreCase) && previous.ExposedHash == readyHash);
                var cacheUsable = !options.ForceGraphics && previous is not null && previous.Signature == graphicsSignature && File.Exists(cachedGraphics) && HashFile(cachedGraphics) == previous.CleanHash && readyMatches;
                graphicsPdf = Path.Combine(partsDirectory, PlanService.OutputName(included.Single(b => b.Kind == BlockKind.Graphics), options));
                if (cacheUsable)
                {
                    Log("Графика актуальна: исходники, зависимости и параметры публикации совпадают.");
                    CopyFile(cachedGraphics, graphicsPdf); rawFormatted = previous!.Formatted;
                    foreach(var missing in previous.MissingFiles ?? []) cad.Warnings.Add(missing.Path,missing.ReferencedBy);
                }
                else if (!options.ForceGraphics && readyExists && options.AcceptReadyGraphics)
                {
                    Log("Используется PDF графики, явно принятый пользователем для текущих исходников.");
                    CopyFile(options.ReadyGraphicsPdf, graphicsPdf); rawFormatted = options.ReadyGraphicsAlreadyFormatted;
                }
                else
                {
                    if (options.SheetSet != "")
                    {
                        if(sources.Length==0) throw new InvalidOperationException("Рядом с подшивкой не найден DWG для открытия первого листа.");
                        Phase("Публикация исходной подшивки в один PDF", 45);
                        var published=cad.Execute("Publish", graphicsPdf, options.SheetSet, sources, options.PdfDevice, options.PlotStyle, options.MediaOverride, job, cancellation, options);
                        foreach(var file in published.Element("SourceHashes")?.Elements("File") ?? [])
                        {
                            var path=(string)file.Attribute("path")!;
                            var hash=((string)file.Attribute("sha256")!).Replace("-","");
                            if(baseline.TryGetValue(path,out var original) && original!=hash) throw new InvalidOperationException("Исходник изменился до печати: "+path);
                            baseline[path]=hash;
                        }
                    }
                    else
                    {
                        cad.ResetSession();
                        if (sources.Length == 0) throw new InvalidOperationException("Нет CAD-исходников для новой печати. Выберите и примите готовый PDF графики.");
                        Phase("Монохромная печать отдельных листов", 53);
                        var printed = Path.Combine(job, "graphic-sheets");
                        var plotSources = options.PreferredCadFormat == "DWG"
                            ? sources.Select(source => FindPackagedDrawing(graphPackage, source)).ToArray() : sources;
                        var result = cad.Execute("PlotFiles", printed, "", plotSources, options.PdfDevice, options.PlotStyle, options.MediaOverride, job, cancellation, options);
                        foreach(var file in result.Element("SourceHashes")?.Elements("File") ?? [])
                        {
                            var path=(string)file.Attribute("path")!;
                            if(IsInside(path,job)) continue;
                            baseline.TryAdd(path,((string)file.Attribute("sha256")!).Replace("-",""));
                            dependencies=dependencies.Append(path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        }
                        separateGraphics.AddRange(result.Element("Pdfs")!.Elements("Pdf").Select(p => (string)p.Attribute("path")!));
                        PdfService.MergeRaw(separateGraphics, graphicsPdf);
                    }
                    rawFormatted = false;
                }
                PdfService.Count(graphicsPdf);
                if(options.SheetSet!="")
                {
                    Phase("Формирование комплекта исходной подшивки", 60);
                    var graphicArchive=Path.Combine(job,"graphics-transmittal.zip");
                    var packaged=cad.Execute("PackageStandard",graphicArchive,options.SheetSet,sources,options.PdfDevice,options.PlotStyle,options.MediaOverride,job,cancellation,options);
                    foreach(var file in packaged.Element("SourceHashes")?.Elements("File") ?? []) baseline.TryAdd((string)file.Attribute("path")!,((string)file.Attribute("sha256")!).Replace("-",""));
                    ExtractGraphicsPackage(graphicArchive,graphPackage);
                    RestoreMissingPlotStyles(graphPackage,options,Log);
                    foreach(var missing in ValidateTransmittalAssets(graphPackage,options)) cad.Warnings.Add(missing,Path.Combine(graphPackage,"Отчёт eTransmit"));
                    cad.Execute("VerifyPackage",graphPackage,options.SheetSet,sources,options.PdfDevice,options.PlotStyle,options.MediaOverride,job,cancellation,options);
                    dependencies=dependencies.Concat(baseline.Keys.Where(p=>!inputPaths.Contains(p,StringComparer.OrdinalIgnoreCase))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    graphicsSignature=Signature(dependencies,options);
                }
                cad.Warnings.DropPackageAliases(job);
                dependencies=dependencies.Concat(cad.Warnings.Files.Select(f=>f.Path).Where(p=>Path.IsPathRooted(p)&&!IsInside(p,job))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                graphicsSignature=Signature(dependencies,options);
                if(cad.Warnings.Files.Count>0)
                {
                    File.WriteAllText(Path.Combine(graphPackage,"Readme_отсутствующие_ссылки.txt"),cad.Warnings.Details(),Encoding.UTF8);
                    Log(cad.Warnings.Details());
                }
                options.ReadyGraphicsAlreadyFormatted = rawFormatted;
                parts.Add(new(included.Single(b => b.Kind == BlockKind.Graphics), graphicsPdf));
            }

            Phase("Подготовка Word и ведомостей для архива", 70);
            var docGroup = inspection.Groups.FirstOrDefault(g => g.Title == "Документы Word");
            foreach (var block in included.Where(b => b.Kind == BlockKind.Word))
            {
                var folder = docGroup is null ? "DOC" : Path.GetFileName(docGroup.Folder);
                var relative = docGroup is not null && IsInside(block.Source, docGroup.Folder) ? Path.GetRelativePath(docGroup.Folder, block.Source) : Path.GetFileName(block.Source);
                CopyFile(block.Source, Path.Combine(redPackage, folder, relative));
            }
            var vorName = inspection.Groups.FirstOrDefault(g => g.Title == "Ведомости Excel") is { } vor ? Path.GetFileName(vor.Folder) : "ВОР";
            foreach (var workbook in new[] { options.ExpertWorkbook, options.SummaryWorkbook, options.EstimatorWorkbook }.Where(p => p != ""))
                CopyFile(workbook, Path.Combine(redPackage, vorName, Path.GetFileName(workbook)));
            foreach (var part in parts) CopyFile(part.Path, Path.Combine(stagedParts, Path.GetFileName(part.Path)));
            foreach (var sheet in separateGraphics) CopyFile(sheet, Path.Combine(stagedParts, Path.GetFileName(sheet)));
            var orderedParts = included.Select(block => parts.Single(p => ReferenceEquals(p.Block, block))).ToArray();
            if(request.SignalStamp)
            {
                Phase("Проверка положений сигнальных штампов",74);
                var previewPath=Path.Combine(job,"stamp-preview.pdf");
                PdfService.Assemble(orderedParts,previewPath,options,false,request.AddVersion,request.Version,request.VersionDate,Log,cancellation);
                var preview=PdfService.PreviewStamps(orderedParts,previewPath,options);
                if(placeStamps is not null)
                {
                    if(!placeStamps(preview).GetAwaiter().GetResult()) throw new OperationCanceledException("Расстановка штампов отменена.");
                }
                else if(preview.Pages.Any(p=>!options.StampPositions.ContainsKey(p.Key)))
                    throw new InvalidOperationException("Для сигнального комплекта задайте положения штампов в окне расстановки приложения.");
                File.WriteAllText(Path.Combine(job,"request.json"),JsonSerializer.Serialize(request,Json));
            }
            Phase("Сборка и оформление общего PDF", 78);
            var finalPdf = Path.Combine(pdfPackage, options.Code + ".pdf");
            var pages = PdfService.Assemble(orderedParts, finalPdf, options, request.SignalStamp, request.AddVersion, request.Version, request.VersionDate, Log, cancellation);
            Phase("Создание архива передачи", 88);
            var zip = Path.Combine(job, options.Code + ".zip");
            CreateEditableArchive(redPackage, zip, cancellation);
            Phase("Проверка исходников перед выдачей", 96);
            foreach (var input in baseline)
                if (!File.Exists(input.Key) || HashFile(input.Key) != input.Value) throw new InvalidOperationException("Исходник изменился во время сборки: " + input.Key + ". Сохраните изменения и повторите выпуск.");
            if (graphicsSignature is not null && Signature(dependencies, options) != graphicsSignature)
                throw new InvalidOperationException("Чертежи или зависимости изменились во время сборки. Повторите выпуск.");
            var transfer = Path.Combine(inspection.TransferFolder!, now.ToString("dd.MM.yyyy"));
            var updates = new List<FileUpdate>();
            void Add(string source, string target, bool isTransfer = false)
            {
                if (updates.Any(u => string.Equals(u.Target, target, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("Два результата претендуют на один файл: " + target);
                updates.Add(new(source, target, File.Exists(target) ? HashFile(target) : null, isTransfer));
            }
            foreach (var file in Directory.EnumerateFiles(stagedParts)) Add(file, Path.Combine(inspection.PdfFolder!, partsName, Path.GetFileName(file)));
            Add(finalPdf, Path.Combine(inspection.PdfFolder!, options.Code + ".pdf"));
            Add(finalPdf, Path.Combine(transfer, options.Code + ".pdf"), true);
            Add(zip, Path.Combine(transfer, options.Code + ".zip"), true);
            if (graphicsPdf is not null && graphicsSignature is not null)
            {
                var graphicOutput = Path.Combine(inspection.PdfFolder!, partsName, Path.GetFileName(graphicsPdf));
                var manifest = new GraphicsManifest(graphicsSignature, HashFile(graphicsPdf), graphicOutput, HashFile(graphicsPdf), dependencies, rawFormatted, cad.Warnings.Files.ToArray());
                var stagedManifest = Path.Combine(job, "graphics.json"); File.WriteAllText(stagedManifest, JsonSerializer.Serialize(manifest, Json));
                Add(graphicsPdf, cachedGraphics); Add(stagedManifest, manifestPath);
                options.ReadyGraphicsPdf = graphicOutput;
            }
            Phase($"Готово к сохранению: {pages} страниц", 100);
            return new(finalPdf, zip, transfer, logPath, pages, updates) { MissingFiles = cad.Warnings.Files.ToArray() };
        }
        catch (OperationCanceledException)
        {
            Log("Сборка отменена. Файлы выдачи не заменены.");
            throw;
        }
        catch (Exception ex)
        {
            Log("ОШИБКА: " + ex);
            throw new InvalidOperationException(ex.Message + Environment.NewLine + "Журнал: " + logPath, ex);
        }
    }

    internal static void CreateEditableArchive(string editableRoot, string output, CancellationToken cancellation)
    {
        using (var archive = ZipFile.Open(output, ZipArchiveMode.Create, Encoding.UTF8))
        {
            foreach (var file in Directory.EnumerateFiles(editableRoot, "*", SearchOption.AllDirectories))
            {
                cancellation.ThrowIfCancellationRequested();
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("В пакет попала файловая ссылка вместо обычного файла: " + file);
                archive.CreateEntryFromFile(file, "РЕД/" + Path.GetRelativePath(editableRoot, file).Replace('\\', '/'), CompressionLevel.Optimal);
            }
        }
        using var check = ZipFile.OpenRead(output);
        if (check.Entries.Count == 0 || check.Entries.Any(e => !e.FullName.StartsWith("РЕД/", StringComparison.Ordinal)))
            throw new InvalidOperationException("В архиве должны быть только редактируемые материалы.");
    }

    public Task<CommitResult> CommitAsync(PreparedRelease release,bool keepJobForDiagnostics=false) => Task.Run(() =>
    {
        var changed = release.Updates.FirstOrDefault(update => (File.Exists(update.Target) ? HashFile(update.Target) : null) != update.PreviousHash);
        if (changed is not null) throw new InvalidOperationException("Файл выдачи изменился после подготовки: " + changed.Target + ". Повторите сборку, чтобы не затереть чужие изменения.");
        var completed = new List<(FileUpdate Update, string Backup)>();
        var token = Guid.NewGuid().ToString("N");
        try
        {
            foreach (var update in release.Updates)
            {
                var parent = Path.GetDirectoryName(Path.GetFullPath(update.Target))!;
                Directory.CreateDirectory(parent);
                var temp = Path.Combine(parent, ".releasebuilder-" + token + "-" + Path.GetFileName(update.Target) + ".tmp");
                var backup = update.Target + ".releasebuilder-" + token + ".bak";
                File.Copy(update.Source, temp, true);
                try
                {
                    if (File.Exists(update.Target)) File.Replace(temp, update.Target, backup);
                    else File.Move(temp, update.Target);
                    completed.Add((update, backup));
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            foreach(var update in release.Updates)
                if(HashFile(update.Source)!=HashFile(update.Target)) throw new IOException("Не совпала проверка сохранённого файла: "+update.Target);
        }
        catch
        {
            foreach (var entry in completed.AsEnumerable().Reverse())
            {
                try
                {
                    if (File.Exists(entry.Backup)) File.Copy(entry.Backup, entry.Update.Target, true);
                    else if (entry.Update.PreviousHash is null && File.Exists(entry.Update.Target)) File.Delete(entry.Update.Target);
                }
                catch (Exception ex) { File.AppendAllText(release.Log, Environment.NewLine + "Не удалось восстановить " + entry.Update.Target + ": " + ex.Message); }
            }
            throw;
        }
        foreach (var entry in completed)
        {
            try { if (File.Exists(entry.Backup)) File.Delete(entry.Backup); }
            catch (IOException ex) { File.AppendAllText(release.Log, Environment.NewLine + "Выдача сохранена; не удалена служебная резервная копия: " + entry.Backup + ". " + ex.Message); }
        }
        File.AppendAllText(release.Log, Environment.NewLine + "Выдача сохранена: " + release.TransferDirectory);
        return new JobStorage(Storage).Complete(release,keepJobForDiagnostics);
    });

    private static string ExistingPartsName(string pdf) => Directory.EnumerateDirectories(pdf)
        .Select(Path.GetFileName).FirstOrDefault(n => n is not null && Regex.IsMatch(n, "отдельные листы|листы по отдельности", RegexOptions.IgnoreCase)) ?? "Отдельные листы";
    private static void ExtractGraphicsPackage(string archive,string directory)
    {
        using var zip=ZipFile.OpenRead(archive);
        foreach(var entry in zip.Entries)
        {
            if(entry.Name=="") continue;
            var target=Path.GetFullPath(Path.Combine(directory,entry.FullName.Replace('\\','/')));
            if(!IsInside(target,directory)) throw new InvalidOperationException("Некорректный путь в архиве графики: "+entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target,false);
        }
        if(!Directory.EnumerateFiles(directory,"*.dst",SearchOption.AllDirectories).Any() || !Directory.EnumerateFiles(directory,"*.dwg",SearchOption.AllDirectories).Any())
            throw new InvalidOperationException("Штатный архив графики не содержит подшивку и её DWG.");
    }
    private static void RestoreMissingPlotStyles(string directory,ReleaseOptions options,Action<string> log)
    {
        if(!options.FallbackMissingPlotStyles) return;
        var selected=Directory.EnumerateFiles(directory,"*.ctb",SearchOption.AllDirectories)
            .FirstOrDefault(p=>string.Equals(Path.GetFileName(p),Path.GetFileName(options.PlotStyle),StringComparison.OrdinalIgnoreCase));
        foreach(var report in Directory.EnumerateFiles(directory,"*.txt",SearchOption.AllDirectories).ToArray())
        foreach(Match match in Regex.Matches(File.ReadAllText(report),@"(?im)^[\t ]*(PlotCfgs[\\/][^\r\n]+\.ctb)[\t \r]*$"))
        {
            var relative=match.Groups[1].Value;
            var target=Path.GetFullPath(Path.Combine(directory,relative.Replace('\\','/')));
            if(!IsInside(target,directory)) throw new InvalidOperationException("Некорректный путь стиля печати в отчёте eTransmit.");
            if(File.Exists(target)) continue;
            if(selected is null) throw new InvalidOperationException("Не найден выбранный стиль для согласованной замены: "+options.PlotStyle);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(selected,target);
            var note="Вместо отсутствующего «"+Path.GetFileName(target)+"» включена таблица «"+Path.GetFileName(selected)+"» под именем, указанным в DWG. Исходники не изменялись.";
            File.AppendAllText(Path.Combine(directory,"Readme_подготовка.txt"),note+Environment.NewLine,Encoding.UTF8);
            log(note);
        }
    }
    internal static string[] ValidateTransmittalAssets(string directory,ReleaseOptions options)
    {
        var present=Directory.EnumerateFiles(directory,"*",SearchOption.AllDirectories).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var report in Directory.EnumerateFiles(directory,"*.txt",SearchOption.AllDirectories))
        {
            var text=File.ReadAllText(report).Replace("\r", "");
            var section=Regex.Match(text,@"(?ims)^(?:Не обнаружены следующие файлы:|Не найдены следующие файлы:|Missing files:|The following files could not be found:)\s*(.*?)(?=^(?:Примечания для пользователей:|Notes for users:)|\z)");
            if(!section.Success) continue;
            foreach(var line in section.Groups[1].Value.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(p=>p.Trim()).Where(p=>p!=""))
            {
                var name=Path.GetFileName(line.Replace('/', '\\'));
                if(present.Contains(name)) continue;
                missing.Add(line);
            }
        }
        return missing.OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private static string[] GraphicInputs(WorkspaceInspection inspection, ReleaseOptions options)
    {
        var extensions = new HashSet<string>([".dwg", ".dxf", ".dst", ".dsd", ".ctb", ".stb", ".pc3", ".pmp", ".shx", ".ttf", ".fmp", ".xlsx", ".xlsm", ".png", ".jpg", ".jpeg", ".pdf"], StringComparer.OrdinalIgnoreCase);
        var paths = new List<string>();
        foreach (var group in inspection.Groups.Where(g => g.Title == "Редактируемая графика"))
            paths.AddRange(EnumerateInputs(group.Folder).Where(p => extensions.Contains(Path.GetExtension(p))));
        if (options.SheetSet != "") paths.Add(options.SheetSet);
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private static IEnumerable<string> EnumerateInputs(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory)) if (!Path.GetFileName(file).StartsWith("~$")) yield return file;
        foreach (var dir in Directory.EnumerateDirectories(directory))
        {
            if (Regex.IsMatch(Path.GetFileName(dir), "архив|temp|^_?old$", RegexOptions.IgnoreCase) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
            foreach (var file in EnumerateInputs(dir)) yield return file;
        }
    }
    internal static string Signature(IEnumerable<string> files, ReleaseOptions options)
    {
        var text = JsonSerializer.Serialize(new { Module = CadBridge.ModuleFingerprint, options.SheetSet, options.PreferredCadFormat, options.PdfDevice, options.PlotStyle, options.MediaOverride, options.FallbackMissingPlotStyles, options.OptionalMissingImages });
        foreach (var file in files.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            text += "\n" + Path.GetFullPath(file).ToUpperInvariant() + "|" + (File.Exists(file) ? HashFile(file) : "MISSING");
        return HashText(text);
    }
    private static string HashText(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string FindPackagedDrawing(string package, string original)
    {
        var candidates = Directory.EnumerateFiles(package, "*.dwg", SearchOption.AllDirectories).Where(p => string.Equals(Path.GetFileName(p), Path.GetFileName(original), StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length != 1) throw new InvalidOperationException("Нельзя однозначно найти передаваемую копию DWG: " + Path.GetFileName(original));
        return candidates[0];
    }
    internal static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    private static void CopyFile(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(target)) throw new InvalidOperationException("Совпали имена файлов в пакете: " + target);
        File.Copy(source, target);
    }
    private static bool IsInside(string path, string root) => Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
