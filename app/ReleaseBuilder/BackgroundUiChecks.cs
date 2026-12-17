using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;

namespace ReleaseBuilder;

internal static class BackgroundUiChecks
{
    internal static void Run(string directory)
    {
        directory = Path.GetFullPath(directory); Directory.CreateDirectory(directory);
        void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        var root = Path.Combine(directory, "fixture", "02_РД", "Тест");
        Directory.CreateDirectory(Path.Combine(root, "PDF")); Directory.CreateDirectory(Path.Combine(root, "РЕД"));
        var store = new ProfileStore(Path.Combine(directory, "profiles.json"));
        var numberingInspection = WorkspaceInspector.Inspect(root);
        var pdPlan = new PlanWindow(numberingInspection with { Stage = Stage.Pd }, new());
        var rdPlan = new PlanWindow(numberingInspection with { Stage = Stage.Rd }, new());
        Require(pdPlan.NumberVrInput.IsChecked == false && pdPlan.NumberSvrInput.IsChecked == false, "PD numbering defaults not shown");
        Require(rdPlan.NumberVrInput.IsChecked == true && rdPlan.NumberSvrInput.IsChecked == true, "RD numbering defaults not shown");
        pdPlan.NumberVrInput.IsChecked = true;
        pdPlan.NumberVrInput.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Require(pdPlan.Options.NumberVrPages == true && pdPlan.Options.NumberSvrPages is null, "VR click changed SVR default");
        rdPlan.NumberSvrInput.IsChecked = false;
        rdPlan.NumberSvrInput.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        var savedPlan = new PlanWindow(numberingInspection with { Stage = Stage.Rd }, rdPlan.Options);
        Require(savedPlan.NumberVrInput.IsChecked == true && savedPlan.NumberSvrInput.IsChecked == false, "Saved numbering overrides not restored");
        void HeightText(PlanWindow plan, string value)
        {
            var content = (System.Windows.Controls.Grid)plan.Content;
            content.Children.OfType<System.Windows.Controls.TabControl>().Single().SelectedIndex = 3;
            content.Measure(new Size(1000, 1250)); content.Arrange(new Rect(0, 0, 1000, 1250)); content.UpdateLayout();
            plan.NumberHeightInput.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)!.UpdateTarget();
            plan.NumberHeightInput.Text = value;
            plan.NumberHeightInput.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)!.UpdateSource();
        }
        Require(pdPlan.Options.NumberHeightMm == 3.5, "Default numbering height changed");
        HeightText(pdPlan, "4,5");
        Require(pdPlan.Options.NumberHeightMm == 4.5 && !System.Windows.Controls.Validation.GetHasError(pdPlan.NumberHeightInput), "Decimal comma was not accepted");
        HeightText(rdPlan, "2.5");
        Require(rdPlan.Options.NumberHeightMm == 2.5 && pdPlan.Options.NumberHeightMm == 4.5, "Decimal point failed or project sizes leaked");
        var sizeStore = new ProfileStore(Path.Combine(directory, "number-size-profiles.json"));
        sizeStore.Save(new(root, Stage.Pd, false, false, "", "", pdPlan.Options));
        sizeStore.Save(new(root + "-other", Stage.Rd, false, false, "", "", rdPlan.Options));
        var reopenedSize = new PlanWindow(numberingInspection, sizeStore.Load().Single(p => p.Root == root).Release!);
        Require(reopenedSize.Options.NumberHeightMm == 4.5, "Reopening lost the project height");
        foreach (var invalid in new[] { "0", "-1", "51", "NaN", "Infinity", "ошибка", "" })
        {
            HeightText(reopenedSize, invalid);
            Require(System.Windows.Controls.Validation.GetHasError(reopenedSize.NumberHeightInput), "Invalid size did not flag the field");
            ((System.Windows.Controls.Grid)reopenedSize.Content).Children.OfType<System.Windows.Controls.TabControl>().Single().SelectedIndex = 0;
            var saveButton = ((System.Windows.Controls.Grid)reopenedSize.Content).Children.OfType<System.Windows.Controls.StackPanel>()
                .SelectMany(p => p.Children.OfType<System.Windows.Controls.Button>()).Single(b => (string)b.Content == "Сохранить состав");
            saveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(reopenedSize.ErrorText.Text.Contains("Высота цифр"), "Invalid height was not blocked while another tab was selected");
        }
        HeightText(reopenedSize, "3,5");
        Require(!System.Windows.Controls.Validation.GetHasError(reopenedSize.NumberHeightInput) && reopenedSize.Options.NumberHeightMm == 3.5, "Corrected height remained invalid");
        var text = "Сигнальный экземпляр\nДля согласования\nБез заключения";
        store.Save(new(root, Stage.Rd, true, true, "2", "2020-01-01", new() { Code = "ТЕСТ-КЖ1", StampText = text }));
        store.Save(new("C:/Unrelated", Stage.Pd, false, false, "", "2020-01-01", new() { Code = "UNRELATED" }));
        // No Show/ShowDialog or native window handles: test only detached visual trees.
        var main = new MainWindow(true, store); main.InspectForPreview(root, true);
        Require(main.VersionDate.SelectedDate == DateTime.Today, "Saved date replaced today's default");
        Require(main.MainStampPreview.Text == text, "Preview did not load saved text");
        var chosenDate = DateTime.Today.AddDays(-14);
        main.VersionDate.SelectedDate = chosenDate;
        main.FrameColorPicker.SelectedColor = SignalStampColor.Green;
        main.TextColorPicker.SelectedColor = SignalStampColor.Blue;
        var saved = store.Load().Single(p => p.Root == root);
        Require(saved.Release!.StampFrameColor == SignalStampColor.Green && saved.Release.StampTextColor == SignalStampColor.Blue, "UI did not persist independent colors");
        Require(saved.VersionDate == chosenDate.ToString("yyyy-MM-dd"), "Changing colors replaced manual date");
        Require(main.MainStampPreview.FrameColor == SignalStampColor.Green && main.MainStampPreview.TextColor == SignalStampColor.Blue, "Preview colors differ from selection");
        main.InspectForPreview(root, true);
        Require(main.VersionDate.SelectedDate == chosenDate, "Same-project inspection replaced manual date");
        var reopened = new MainWindow(true, store); reopened.InspectForPreview(root, true);
        Require(reopened.VersionDate.SelectedDate == DateTime.Today, "Reopening did not suggest today");
        Require(reopened.FrameColorPicker.SelectedColor == SignalStampColor.Green && reopened.TextColorPicker.SelectedColor == SignalStampColor.Blue, "Reopening lost colors");
        Require(reopened.MainStampPreview.Text == text, "Reopening lost stamp text");
        Require(store.Load().Single(p => p.Root == "C:/Unrelated").Release!.Code == "UNRELATED", "Unrelated profile changed");
        foreach (var theme in new[] { AppTheme.Dark, AppTheme.Light })
        {
            ThemeManager.Apply(theme, false);
            var tabs = ((System.Windows.Controls.Grid)pdPlan.Content).Children.OfType<System.Windows.Controls.TabControl>().Single();
            tabs.SelectedIndex = 3;
            var numberingContent = (FrameworkElement)pdPlan.Content;
            numberingContent.Measure(new Size(1000, 1250)); numberingContent.Arrange(new Rect(0, 0, 1000, 1250)); numberingContent.UpdateLayout();
            Render(numberingContent, Path.Combine(directory, $"numbering-{theme}.png"));
            foreach (var width in new[] { 1120, 900 })
            {
                var content = (FrameworkElement)reopened.Content;
                content.Measure(new Size(width, 1200)); content.Arrange(new Rect(0, 0, width, 1200)); content.UpdateLayout();
                var card = reopened.ReleaseParametersCard;
                Require(card.ActualWidth > 0 && card.ActualHeight > 0, "Parameters card was not laid out");
                Render(card, Path.Combine(directory, $"parameters-{theme}-{width}.png"));
            }
            var reviewOptions = new ReleaseOptions { Code = "ПРИМЕР-100-ПР-Р-КЖ1", PendingSourceChanges = [
                new("rename", "Word: 01. Обложка.docx → 00. Обложка.docx"),
                new("added", "Добавлен Word: 010. Приложение.docx"),
                new("code", "Шифр из обложки: ПРИМЕР-100-ПР-Р-КЖ1 → ПРИМЕР-200-ПР-Р-КЖ2")],
                Blocks = [new() { Kind = BlockKind.Word, Name = "00. Обложка", Source = "00. Обложка.docx" },
                    new() { Kind = BlockKind.Word, Name = "010. Приложение", Source = "010. Приложение.docx" }] };
            var reviewInspection = WorkspaceInspector.Inspect(root) with { Code = "ПРИМЕР-200-ПР-Р-КЖ2" };
            var review = new SourceReviewWindow(reviewInspection, reviewOptions, []);
            var reviewContent = (FrameworkElement)review.Content;
            reviewContent.Measure(new Size(900, 660)); reviewContent.Arrange(new Rect(0, 0, 900, 660)); reviewContent.UpdateLayout();
            Require(review.Changes.Items.Count == 3 && review.Documents.Items.Count == 2, "Source review lost changes/documents");
            Render(reviewContent, Path.Combine(directory, $"source-review-{theme}.png"));
            review.CoverCodeButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            reviewOptions.Blocks[1].Included = false; review.AcceptEdits();
            Require(reviewOptions.Code == reviewInspection.Code && reviewOptions.ManualCode == false && !reviewOptions.Blocks[1].Included, "Review did not apply code choice/exclusion");
            Require(reviewOptions.PendingSourceChanges.Count == 3, "Review discarded pending changes before validation");
        }
        File.WriteAllText(Path.Combine(directory, "verification.json"), JsonSerializer.Serialize(new {
            Today = DateTime.Today, ManualDate = chosenDate, SavedColorsVerified = true,
            TodayOnReopeningVerified = true, ManualDateOnRecheckVerified = true, UnrelatedProfilePreserved = true,
            SourceReviewLayoutAndChoicesVerified = true, NumberingStageDefaultsAndOverridesVerified = true, NumberHeightCommaAndPointVerified = true,
            NumberHeightSavedPerProjectVerified = true, InvalidNumberHeightCannotBeSaved = true, DetachedRendering = true, NativeWindowsShown = false
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
    private static void Render(FrameworkElement element, string output)
    {
        var width = (int)Math.Ceiling(element.ActualWidth); var height = (int)Math.Ceiling(element.ActualHeight);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen()) drawing.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(output); png.Save(stream);
    }
}
