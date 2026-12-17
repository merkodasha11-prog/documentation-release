using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;

namespace ReleaseBuilder;

public partial class PlanWindow : Window
{
    private WorkspaceInspection inspection;
    private readonly ObservableCollection<ReleaseBlock> blocks;
    public ReleaseOptions Options { get; }

    public PlanWindow(WorkspaceInspection inspection, ReleaseOptions options)
    {
        InitializeComponent();
        this.inspection = inspection;
        Options = JsonSerializer.Deserialize<ReleaseOptions>(JsonSerializer.Serialize(options))!;
        PlanService.ReconcileSources(inspection, Options);
        DataContext = Options;
        NumberVrInput.IsChecked = Options.NumberVrPages ?? inspection.Stage == Stage.Rd;
        NumberSvrInput.IsChecked = Options.NumberSvrPages ?? inspection.Stage == Stage.Rd;
        blocks = new(Options.Blocks); BlocksGrid.ItemsSource = blocks;
        FormatInput.ItemsSource = new[] { "DXF", "DWG" }; FormatInput.SelectedItem = Options.PreferredCadFormat;
    }
    private void NumberVr_Click(object sender, RoutedEventArgs e) => Options.NumberVrPages = NumberVrInput.IsChecked == true;
    private void NumberSvr_Click(object sender, RoutedEventArgs e) => Options.NumberSvrPages = NumberSvrInput.IsChecked == true;
    private void Pick_Click(object sender, RoutedEventArgs e)
    {
        var name = (string)((Button)sender).Tag;
        var text = (TextBox)FindName(name);
        var filter = name switch { "SheetSetPath" => "Подшивка AutoCAD (*.dst)|*.dst", "GraphicsPath" => "PDF (*.pdf)|*.pdf", _ => "Готовые книги Excel (*.xlsx;*.xlsm;*.xls)|*.xlsx;*.xlsm;*.xls" };
        var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true, InitialDirectory = File.Exists(text.Text) ? Path.GetDirectoryName(text.Text) : inspection.EditableFolder };
        if (dialog.ShowDialog(this) != true) return;
        text.Text = dialog.FileName; text.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (name == "SummaryPath" && !blocks.Any(b => b.Kind == BlockKind.Svr)) blocks.Add(new() { Kind = BlockKind.Svr, Name = "Сопоставительная ведомость" });
        if (name is "GraphicsPath" or "SheetSetPath" && !blocks.Any(b => b.Kind == BlockKind.Graphics)) blocks.Add(new() { Kind = BlockKind.Graphics, Name = "Графическая часть" });
    }
    private void Up_Click(object sender, RoutedEventArgs e) => Move(-1);
    private void Down_Click(object sender, RoutedEventArgs e) => Move(1);
    private void Move(int direction)
    {
        BlocksGrid.CommitEdit(); var index = BlocksGrid.SelectedIndex;
        if (index < 0 || index + direction < 0 || index + direction >= blocks.Count) return;
        blocks.Move(index, index + direction); BlocksGrid.SelectedIndex = index + direction;
    }
    private void Remove_Click(object sender, RoutedEventArgs e)
    { if (BlocksGrid.SelectedItem is ReleaseBlock block) blocks.Remove(block); }
    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Word и PDF|*.docx;*.doc;*.pdf", Multiselect = true, InitialDirectory = inspection.EditableFolder };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var path in dialog.FileNames)
            if (!blocks.Any(b => string.Equals(b.Source, path, StringComparison.OrdinalIgnoreCase)))
                blocks.Add(new() { Kind = Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? BlockKind.Pdf : BlockKind.Word, Source = path, Name = Path.GetFileNameWithoutExtension(path) });
    }
    private void Replace_Click(object sender, RoutedEventArgs e)
    {
        if (BlocksGrid.SelectedItem is not ReleaseBlock block || block.Kind is not (BlockKind.Word or BlockKind.Pdf))
        { ErrorText.Text = "Выберите строку Word или PDF, для которой нужно заменить исходник."; return; }
        var dialog = new OpenFileDialog { Filter = block.Kind == BlockKind.Word ? "Word|*.docx;*.doc" : "PDF|*.pdf", CheckFileExists = true, InitialDirectory = inspection.EditableFolder };
        if (dialog.ShowDialog(this) != true) return;
        var existing = blocks.FirstOrDefault(b => !ReferenceEquals(b, block) && string.Equals(b.Source, dialog.FileName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            // A fully renamed legacy document may already have been discovered
            // as new. Keep the selected old row's order, inclusion and stamp.
            if (File.Exists(block.Source)) { ErrorText.Text = "Этот файл уже есть в составе. Выберите другой файл."; return; }
            blocks.Remove(existing);
        }
        PlanService.ReplaceDocument(Options, block, dialog.FileName); BlocksGrid.Items.Refresh();
    }
    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        BlocksGrid.CommitEdit(DataGridEditingUnit.Cell,true);BlocksGrid.CommitEdit(DataGridEditingUnit.Row,true);
        Options.Blocks=blocks.ToList();
        inspection = PlanService.InspectSources(inspection.Root, inspection.Stage, Options);
        PlanService.ReconcileSources(inspection, Options,true);
        foreach (var item in PlanService.Create(inspection).Blocks)
            if (!Options.Blocks.Any(b => b.Kind == item.Kind && (item.Kind is not (BlockKind.Word or BlockKind.Pdf) || string.Equals(b.Source, item.Source, StringComparison.OrdinalIgnoreCase)))) Options.Blocks.Add(item);
        blocks.Clear();foreach(var item in Options.Blocks)blocks.Add(item);
        DataContext = null; DataContext = Options;
        BlocksGrid.Items.Refresh();
        ErrorText.Text = "Состав обновлён по текущим именам файлов. Проверьте порядок документов.";
    }
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        BlocksGrid.CommitEdit(DataGridEditingUnit.Cell, true); BlocksGrid.CommitEdit(DataGridEditingUnit.Row, true);
        if (Validation.GetHasError(NumberHeightInput) || !ReleaseOptions.IsValidNumberHeight(Options.NumberHeightMm)) { ErrorText.Text = "Высота цифр должна быть больше 0 и не более 50 мм."; return; }
        if (HasValidationError(this)) { ErrorText.Text = "Проверьте числовые параметры: в выделенных полях неверные значения."; return; }
        Options.Code = Options.Code.Trim(); Options.PreferredCadFormat = FormatInput.SelectedItem as string ?? "DXF"; Options.Blocks = blocks.ToList();
        Options.ManualCode = !string.Equals(Options.Code, inspection.Code, StringComparison.OrdinalIgnoreCase);
        // Incomplete configurations can be saved; release validation runs before any export.
        DialogResult = true;
    }
    private static bool HasValidationError(DependencyObject parent)
    {
        if (Validation.GetHasError(parent)) return true;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) if (HasValidationError(VisualTreeHelper.GetChild(parent, i))) return true;
        return false;
    }
}
