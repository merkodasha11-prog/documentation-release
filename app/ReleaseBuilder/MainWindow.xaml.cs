using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;

namespace ReleaseBuilder;

public partial class MainWindow : Window
{
    private readonly ProfileStore store;
    private readonly List<WorkspaceProfile> profiles = [];
    private WorkspaceInspection? inspection;
    private ReleaseOptions? options;
    private ReleaseEngine? engine;
    private CancellationTokenSource? cancellation;
    private bool ready, busy;
    private bool updatingStampControls, updatingVersionDate;
    private readonly ReleaseDateSelection releaseDate = new();
    private readonly DispatcherTimer dateTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private string? loadedProfileRoot, resultPdf, resultFolder;

    public MainWindow(bool loadProfiles = true, ProfileStore? profileStore = null)
    {
        store = profileStore ?? new();
        InitializeComponent(); VersionDate.SelectedDate = DateTime.Today;
        Title = "Выпуск документации — " + typeof(App).Assembly.GetName().Version!.ToString(3);
        if (loadProfiles)
        {
            try { profiles.AddRange(store.Load()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { SetMessage("Не удалось прочитать настройки: " + ex.Message, true); }
            PathInput.ItemsSource = profiles.Take(20).Select(p => p.Root).ToArray();
            if (profiles.Count > 0) PathInput.Text = profiles[0].Root;
        }
        ready = true;
        PathInput.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) =>
        {
            if (!ready || busy || inspection is null || SamePath(PathInput.Text, inspection.Root)) return;
            inspection = null; options = null; loadedProfileRoot = null; UpdateButtons();
            StageResult.Text = "Путь изменён"; TransferPath.Text = "Нажмите «Проверить папку»";
            TransferState.Text = ""; StageEvidence.Text = ""; SourceGrid.ItemsSource = null; CodeText.Text = "";
            ClearResults();
        }));
        dateTimer.Tick += (_, _) => RefreshVersionDate();
        Loaded += async (_, _) => { dateTimer.Start(); if (!string.IsNullOrWhiteSpace(PathInput.Text)) await InspectAsync(); };
        Closed += (_, _) => dateTimer.Stop();
        Closing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = true; SetMessage("Дождитесь завершения операции или нажмите «Отменить сборку». Отмена применяется после текущего экспорта.", false);
        };
    }

    private Stage? ManualStage => StageInput.SelectedIndex switch { 1 => Stage.Pd, 2 => Stage.Rd, _ => null };
    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Выберите папку комплекта с подпапками PDF и РЕД", Multiselect = false };
        if (Directory.Exists(PathInput.Text)) dialog.InitialDirectory = PathInput.Text;
        if (dialog.ShowDialog(this) != true) return;
        PathInput.Text = dialog.FolderName; await InspectAsync();
    }
    private async void Recheck_Click(object sender, RoutedEventArgs e) => await InspectAsync();
    private async void PathInput_KeyDown(object sender, KeyEventArgs e)
    { if (e.Key == Key.Enter) { e.Handled = true; await InspectAsync(); } }
    private async void PathInput_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || busy || PathInput.SelectedItem is not string selected) return;
        PathInput.Text = selected; await InspectAsync();
    }
    private async void StageInput_SelectionChanged(object sender, SelectionChangedEventArgs e)
    { if (ready && !busy && !string.IsNullOrWhiteSpace(PathInput.Text)) await InspectAsync(false); }
    private void VersionOption_Changed(object sender, RoutedEventArgs e)
    { if (VersionFields is not null) VersionFields.Visibility = AddVersion.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; }
    private void RefreshVersionDate()
    {
        updatingVersionDate = true;
        try { if (VersionDate.SelectedDate != releaseDate.Current) VersionDate.SelectedDate = releaseDate.Current; }
        finally { updatingVersionDate = false; }
    }
    private void VersionDate_Changed(object sender, SelectionChangedEventArgs e)
    { if (ready && !updatingVersionDate) releaseDate.Select(VersionDate.SelectedDate); }
    private void RestoreProfile(WorkspaceProfile? profile)
    {
        StageInput.SelectedIndex = profile?.ManualStage switch { Stage.Pd => 1, Stage.Rd => 2, _ => 0 };
        SignalStamp.IsChecked = profile?.SignalStamp ?? false; AddVersion.IsChecked = profile?.AddVersion ?? false;
        VersionInput.Text = profile?.Version ?? "";
        options = profile?.Release is null ? null : Clone(profile.Release);
        if (options is not null) options.AcceptReadyGraphics = false;
    }

    private async Task InspectAsync(bool restoreProfile = true)
    {
        if (busy) return;
        if (string.IsNullOrWhiteSpace(PathInput.Text)) { SetMessage("Выберите папку тома или комплекта.", true); return; }
        busy = true; UpdateButtons();
        try
        {
            if (restoreProfile && !SamePath(PathInput.Text, loadedProfileRoot))
            {
                var profile = profiles.FirstOrDefault(p => SamePath(p.Root, PathInput.Text));
                RestoreProfile(profile);
                releaseDate.Activate(PathInput.Text); RefreshVersionDate();
                loadedProfileRoot = PathInput.Text; ClearResults();
            }
            var path = PathInput.Text; var stage = ManualStage; var sourceOptions = options;
            ApplyInspection(await Task.Run(() => PlanService.InspectSources(path, stage, sourceOptions)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { inspection = null; SetMessage("Не удалось проверить комплект: " + ex.Message, true); }
        finally { busy = false; UpdateButtons(); }
    }
    private void ApplyInspection(WorkspaceInspection result)
    {
        if (!SamePath(PathInput.Text, result.Root))
        {
            // The inspector may descend from a project/stage wrapper to its sole volume.
            // Restore that volume's settings rather than keep a plan for the wrapper.
            var resolvedProfile = profiles.FirstOrDefault(p => SamePath(p.Root, result.Root));
            if (resolvedProfile is not null)
            {
                RestoreProfile(resolvedProfile);
                result = PlanService.InspectSources(result.Root, resolvedProfile.ManualStage, options);
            }
            else options = null;
            PathInput.Text = result.Root; loadedProfileRoot = result.Root;
        }
        inspection = result; options ??= result.HasValidStructure ? PlanService.Create(result) : null;
        releaseDate.Activate(result.Root); RefreshVersionDate();
        if (options is not null) PlanService.ReconcileSources(result, options);
        UpdateStampPreview();
        StageResult.Text = result.Stage is null ? "Нужно выбрать стадию" : WorkspaceInspector.StageLabel(result.Stage.Value);
        StageEvidence.Text = result.StageEvidence; TransferPath.Text = result.TransferFolder ?? "Выберите ПД или РД";
        TransferState.Text = result.TransferFolder is null ? "" : result.TransferExists ? "Используется существующая папка передачи." : "Папка будет создана после успешной сборки.";
        var rows = result.Groups.Select(g => new { g.Title, Count = g.Files.Count, Folder = Path.GetRelativePath(result.Root, g.Folder) }).ToList();
        foreach (var title in new[] { "Документы Word", "Ведомости Excel", "Редактируемая графика" })
            if (!rows.Any(g => g.Title == title)) rows.Add(new { Title = title, Count = 0, Folder = "Не найдена — выберите папку" });
        SourceGrid.ItemsSource = rows;
        UpdatePlanText(); UpdateButtons();
        var messages = result.Errors.Concat(result.Warnings).ToList();
        if (options?.PendingSourceChanges.Count > 0) messages.Add($"Обнаружены изменения исходников: {options.PendingSourceChanges.Count}. Перед сборкой появится окно сверки.");
        if (result.Errors.Count == 0) messages.Insert(0, result.CanPrepare ? "Проверьте состав, роли Excel и источник графики в настройках." : "Структура проверена. Выберите ПД или РД.");
        SetMessage(string.Join(Environment.NewLine, messages), result.Errors.Count > 0);
    }
    private void UpdatePlanText()
    {
        CodeText.Text = string.IsNullOrWhiteSpace(options?.Code) ? "Укажите шифр в настройках состава" : "Шифр тома/комплекта: " + options.Code;
    }
    private void UpdateButtons()
    {
        var valid = inspection?.CanPrepare == true;
        PathInput.IsEnabled = StageInput.IsEnabled = RecheckButton.IsEnabled = BrowseButton.IsEnabled = !busy;
        SaveButton.IsEnabled = PrepareButton.IsEnabled = ConfigureButton.IsEnabled = !busy && valid;
        SourceFoldersButton.IsEnabled = !busy && inspection?.PdfFolder is not null && inspection.EditableFolder is not null;
        SignalStamp.IsEnabled = AddVersion.IsEnabled = VersionFields.IsEnabled = !busy;
        StampSettings.IsEnabled = !busy && options is not null;
    }
    private bool SaveProfile(bool requireReady = true)
    {
        RefreshVersionDate();
        if (inspection is null || !SamePath(PathInput.Text, inspection.Root)
            || (requireReady ? !inspection.CanPrepare : inspection.PdfFolder is null || inspection.EditableFolder is null)) return false;
        if (requireReady && AddVersion.IsChecked == true && (string.IsNullOrWhiteSpace(VersionInput.Text) || VersionDate.SelectedDate is null))
        { SetMessage("Для добавления версии и даты заполните оба поля.", true); return false; }
        try
        {
            var saved = options is null ? null : Clone(options);
            if (saved is not null) saved.AcceptReadyGraphics = false;
            var profile = new WorkspaceProfile(inspection.Root, ManualStage, SignalStamp.IsChecked == true, AddVersion.IsChecked == true,
                VersionInput.Text.Trim(), (VersionDate.SelectedDate ?? DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), saved);
            store.Save(profile); profiles.RemoveAll(p => SamePath(p.Root, profile.Root)); profiles.Insert(0, profile); return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { SetMessage("Настройки не сохранены: " + ex.Message, true); return false; }
    }
    private void Save_Click(object sender, RoutedEventArgs e)
    { if (SaveProfile()) SetMessage("Настройки документации сохранены.", false); }
    private void StampText_Click(object sender, RoutedEventArgs e)
    {
        if (options is null || busy) return;
        var dialog = new StampTextWindow(options.StampText, options.StampFrameColor, options.StampTextColor) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        options.StampText = dialog.Value;
        UpdateStampPreview();
        if (SaveProfile(false)) SetMessage("Текст сигнального штампа сохранён для этого тома или комплекта.", false);
    }
    private void UpdateStampPreview()
    {
        updatingStampControls = true;
        try
        {
            MainStampPreview.Text = options?.StampText ?? SignalStampText.Default;
            FrameColorPicker.SelectedColor = MainStampPreview.FrameColor = options?.StampFrameColor ?? SignalStampColor.Red;
            TextColorPicker.SelectedColor = MainStampPreview.TextColor = options?.StampTextColor ?? SignalStampColor.Red;
        }
        finally { updatingStampControls = false; }
    }
    private void StampColor_Changed(object? sender, EventArgs e)
    {
        if (!ready || busy || updatingStampControls || options is null) return;
        options.StampFrameColor = FrameColorPicker.SelectedColor; options.StampTextColor = TextColorPicker.SelectedColor;
        MainStampPreview.FrameColor = options.StampFrameColor; MainStampPreview.TextColor = options.StampTextColor;
        SaveProfile(false);
    }
    private async void SourceFolders_Click(object sender, RoutedEventArgs e)
    {
        if (busy || inspection is null) return;
        var previous = inspection;
        var dialog = new SourceFoldersWindow(previous, options?.SourceFolders ?? previous.FolderSelection ?? new()) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        busy = true; UpdateButtons();
        try
        {
            var stage = ManualStage;
            var updated = await Task.Run(() => WorkspaceInspector.Inspect(previous.Root, stage, dialog.Selection));
            options ??= PlanService.Create(previous);
            PlanService.ReconfigureSourceFolders(previous, options, updated);
            ApplyInspection(updated); ClearResults();
            if (SaveProfile(false) && updated.Errors.Count == 0) SetMessage("Папки исходников сохранены для этого тома или комплекта. Проверьте состав документов и роли Excel.", false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        { SetMessage("Не удалось сохранить выбор папок: " + ex.Message, true); }
        finally { busy = false; UpdateButtons(); }
    }
    private void Configure_Click(object sender, RoutedEventArgs e)
    {
        if (inspection is null || options is null) return;
        var dialog = new PlanWindow(inspection, options) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        options = dialog.Options; UpdatePlanText();
        if (SaveProfile()) SetMessage("Состав сохранён. Нажмите «Собрать PDF и архив», чтобы начать выпуск.", false);
    }
    private async void Prepare_Click(object sender, RoutedEventArgs e)
    {
        if (inspection is null || options is null) return;
        // Refresh immediately before validation: users may remove printed parts while the window is open.
        try { ApplyInspection(PlanService.InspectSources(PathInput.Text, ManualStage, options)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { SetMessage("Не удалось проверить комплект: " + ex.Message, true); return; }
        if (inspection is null || options is null) return;
        while (options.PendingSourceChanges.Count > 0)
        {
            var review = new SourceReviewWindow(inspection, options, PlanService.Validate(inspection, options, AddVersion.IsChecked == true, VersionInput.Text)) { Owner = this };
            if (review.ShowDialog() != true) { SaveProfile(); SetMessage("Сборка отменена. Изменения исходников сохранены для следующей сверки.", false); return; }
            if (!review.ConfigureRequested) break;
            var plan = new PlanWindow(inspection, options) { Owner = this };
            if (plan.ShowDialog() != true) continue;
            options = plan.Options;
            try { ApplyInspection(PlanService.InspectSources(PathInput.Text, ManualStage, options)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { SetMessage("Не удалось проверить комплект: " + ex.Message, true); return; }
        }
        var errors = PlanService.Validate(inspection, options, AddVersion.IsChecked == true, VersionInput.Text);
        if (errors.Count > 0) { SetMessage(string.Join(Environment.NewLine, errors) + Environment.NewLine + "Откройте «Настроить состав и печать».", true); return; }
        options.PendingSourceChanges.Clear(); UpdatePlanText();
        if (!SaveProfile()) return;
        busy = true; UpdateButtons(); ClearResults(); BuildLog.Clear(); BuildProgress.Value = 0;
        CancelButton.IsEnabled = ShowCadButton.IsEnabled = true;
        cancellation = new(); engine = new();
        var runOptions = Clone(options);
        var progress = new Progress<ReleaseProgress>(p =>
        {
            if (p.Percent >= 0) BuildProgress.Value = p.Percent;
            else { BuildLog.AppendText($"{DateTime.Now:HH:mm:ss} {p.Message}{Environment.NewLine}"); BuildLog.ScrollToEnd(); }
            SetMessage(p.Message, false);
        });
        try
        {
            var prepared = await engine.PrepareAsync(new(inspection, runOptions, SignalStamp.IsChecked == true, AddVersion.IsChecked == true,
                VersionInput.Text.Trim(), VersionDate.SelectedDate ?? DateTime.Today), progress, cancellation.Token,
                preview=>Dispatcher.InvokeAsync(()=>
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    var dialog=new StampWindow(preview,runOptions){Owner=this};
                    if(dialog.ShowDialog()!=true)return false;
                    options.StampPositions=new(runOptions.StampPositions);options.StampText=runOptions.StampText;UpdateStampPreview();SaveProfile();
                    return true;
                }).Task);
            cancellation.Token.ThrowIfCancellationRequested();
            resultPdf = prepared.Pdf; resultFolder = Path.GetDirectoryName(prepared.Pdf);
            OpenPdfButton.IsEnabled = OpenFolderButton.IsEnabled = true;
            if (prepared.NeedsReplacement && System.Windows.MessageBox.Show(this,
                $"Новая сборка готова: {prepared.PageCount} стр.\n\nВ папке уже есть выдача за эту дату:\n{prepared.TransferDirectory}\n\nЗаменить PDF и ZIP? Старые файлы будут перезаписаны без создания копий.",
                "Обновить выдачу за сегодня?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                SetMessage("Замена отменена. Новые PDF и ZIP оставлены во временной папке; рабочая выдача сохранена. Кнопки результата открывают подготовленную сборку."
                    +(prepared.MissingFiles.Count>0?"\n\n"+prepared.WarningSummary:""), false); return;
            }
            CancelButton.IsEnabled = ShowCadButton.IsEnabled = false;
            SetMessage("Сохранение подготовленного выпуска…", false);
            var committed=await engine.CommitAsync(prepared);
            options = runOptions; options.ForceGraphics = options.AcceptReadyGraphics = false;
            resultPdf = Path.Combine(prepared.TransferDirectory, options.Code + ".pdf"); resultFolder = prepared.TransferDirectory;
            SaveProfile(); UpdatePlanText();
            BuildLog.AppendText(Environment.NewLine+"Журнал: "+committed.Log);
            SetMessage($"Выпуск сохранён: {prepared.PageCount} страниц.\n{prepared.TransferDirectory}\n{options.Code}.pdf\n{options.Code}.zip"+(committed.CleanupWarning is null?"\nВременные файлы сборки очищены.":"\n"+committed.CleanupWarning), false);
            if(prepared.MissingFiles.Count>0)
            {
                StatusText.Text+="\n\n"+prepared.WarningSummary;
            }
        }
        catch (OperationCanceledException) { SetMessage("Сборка отменена. Файлы выдачи не заменены.", false); }
        catch (Exception ex)
        { SetMessage("Сборка не завершена: " + ex.Message, true); BuildLog.AppendText(Environment.NewLine + ex); }
        finally
        {
            if (options is not null) options.AcceptReadyGraphics = false;
            cancellation.Dispose(); cancellation = null; engine = null; busy = false;
            CancelButton.IsEnabled = ShowCadButton.IsEnabled = false; UpdateButtons();
        }
    }
    private void Cancel_Click(object sender, RoutedEventArgs e)
    { cancellation?.Cancel(); CancelButton.IsEnabled = false; SetMessage("Запрошена отмена. Завершается текущая операция экспорта…", false); }
    private void ShowCad_Click(object sender, RoutedEventArgs e) => engine?.RequestShowAutoCad();
    private void OpenPdf_Click(object sender, RoutedEventArgs e) => OpenPath(resultPdf);
    private void OpenFolder_Click(object sender, RoutedEventArgs e) => OpenPath(resultFolder);
    private void OpenPath(string? path)
    {
        if (path is null) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { SetMessage("Не удалось открыть результат: " + ex.Message, true); }
    }
    private void ClearResults()
    { resultPdf = resultFolder = null; OpenPdfButton.IsEnabled = OpenFolderButton.IsEnabled = false; }
    private void SetMessage(string message, bool error)
    { StatusText.Text = message; MessageBox.SetResourceReference(Border.BackgroundProperty,error?"ErrorBackground":"InfoBackground"); }
    private static ReleaseOptions Clone(ReleaseOptions value) => JsonSerializer.Deserialize<ReleaseOptions>(JsonSerializer.Serialize(value))!;
    private static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try { return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a.Trim().Trim('"'))), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b.Trim().Trim('"'))), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return false; }
    }
    internal void InspectForPreview(string root, bool restoreProfile = false)
    {
        ready = false; PathInput.Text = root;
        if (restoreProfile) RestoreProfile(profiles.FirstOrDefault(p => SamePath(p.Root, root)));
        ApplyInspection(PlanService.InspectSources(root, ManualStage, options)); ready = true;
    }
}
