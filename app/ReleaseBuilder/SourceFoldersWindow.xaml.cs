using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ReleaseBuilder.Core;

namespace ReleaseBuilder;

public partial class SourceFoldersWindow : Window
{
    private readonly WorkspaceInspection inspection;
    private readonly SourceFolders original;
    public SourceFolders Selection { get; private set; }
    public SourceFoldersWindow(WorkspaceInspection inspection, SourceFolders selection)
    {
        InitializeComponent(); this.inspection = inspection; original = Selection = selection;
        ShowRows();
    }
    private static string TitleFor(string role) => role switch { "Word" => "Документы Word", "Excel" => "Ведомости Excel", _ => "Редактируемая графика" };
    private void SetFolder(string role, string path)
    {
        Selection = role switch { "Word" => Selection with { Word = path }, "Excel" => Selection with { Excel = path }, _ => Selection with { Graphics = path } };
        ErrorText.Text = ""; ShowRows();
    }
    private void ShowRows()
    {
        foreach (var role in new[] { "Word", "Excel", "Graphics" })
        {
            var title = TitleFor(role); var path = Selection.ForGroup(title);
            var input = (TextBox)FindName(role + "Path"); var status = (TextBlock)FindName(role + "State");
            if (!string.IsNullOrWhiteSpace(path))
            {
                input.Text = path; status.Text = Directory.Exists(path) ? "Выбрано вручную" : "Папка не найдена — выберите другую или нажмите «Авто»";
            }
            else if (!string.IsNullOrWhiteSpace(original.ForGroup(title)))
            { input.Text = "Автоматический поиск"; status.Text = "Папка будет определена после сохранения"; }
            else
            {
                var found = inspection.Groups.Where(g => g.Title == title).ToArray();
                input.Text = found.Length == 0 ? "Папка не найдена" : string.Join("; ", found.Select(g => g.Folder));
                status.Text = found.Length == 0 ? "Выберите папку вручную" : "Определено автоматически";
            }
            input.ToolTip = input.Text;
        }
    }
    private void Pick_Click(object sender, RoutedEventArgs e)
    {
        var role = (string)((Button)sender).Tag; var title = TitleFor(role);
        var current = Selection.ForGroup(title);
        var dialog = new OpenFolderDialog { Title = "Выберите папку: " + title, Multiselect = false,
            InitialDirectory = Directory.Exists(current) ? current : inspection.Groups.FirstOrDefault(g => g.Title == title)?.Folder ?? inspection.EditableFolder };
        if (dialog.ShowDialog(this) == true) SetFolder(role, dialog.FolderName);
    }
    private void Auto_Click(object sender, RoutedEventArgs e) => SetFolder((string)((Button)sender).Tag, "");
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var missing = Selection.Enumerate().Where(p => !string.IsNullOrWhiteSpace(p.Path) && !Directory.Exists(p.Path)).ToArray();
        if (missing.Length > 0) { ErrorText.Text = "Не найдены папки: " + string.Join("; ", missing.Select(p => p.Title + " — " + p.Path)); return; }
        DialogResult = true;
    }
}
