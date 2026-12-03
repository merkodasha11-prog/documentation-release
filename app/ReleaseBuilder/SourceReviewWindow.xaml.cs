using System.Windows;
using ReleaseBuilder.Core;

namespace ReleaseBuilder;

public partial class SourceReviewWindow : Window
{
    private readonly ReleaseOptions options;
    private readonly string? detectedCode;
    internal bool ConfigureRequested { get; private set; }
    public SourceReviewWindow(WorkspaceInspection inspection, ReleaseOptions options, IReadOnlyList<string> errors)
    {
        InitializeComponent(); this.options = options; detectedCode = inspection.Code;
        Changes.ItemsSource = options.PendingSourceChanges;
        Documents.ItemsSource = options.Blocks.Where(b => b.Kind == BlockKind.Word).ToArray();
        CodeInput.Text = options.Code;
        CoverCodeButton.IsEnabled = detectedCode is not null;
        DetectedCodeText.Text = detectedCode is null ? string.Join("\n", inspection.Warnings) : "На обложке: " + detectedCode;
        ErrorsText.Text = string.Join("\n", errors);
    }
    private void CoverCode_Click(object sender, RoutedEventArgs e) => CodeInput.Text = detectedCode ?? CodeInput.Text;
    internal void AcceptEdits()
    {
        options.Code = CodeInput.Text.Trim();
        options.ManualCode = !string.Equals(options.Code, detectedCode, StringComparison.OrdinalIgnoreCase);
    }
    private void Configure_Click(object sender, RoutedEventArgs e)
    { AcceptEdits(); ConfigureRequested = true; DialogResult = true; }
    private void Confirm_Click(object sender, RoutedEventArgs e)
    { AcceptEdits(); DialogResult = true; }
}
