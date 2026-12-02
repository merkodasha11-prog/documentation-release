using System.Windows;
using System.Windows.Controls;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;

namespace ReleaseBuilder;

public partial class StampTextWindow : Window
{
    public string Value { get; private set; }
    public StampTextWindow(string? text, SignalStampColor frameColor = SignalStampColor.Red, SignalStampColor textColor = SignalStampColor.Red)
    { InitializeComponent(); Preview.FrameColor = frameColor; Preview.TextColor = textColor; Value = SignalStampText.Normalize(text); StampInput.Text = Value; UpdatePreview(); }
    private bool UpdatePreview()
    {
        if (Preview is null || SaveButton is null) return false;
        Preview.Text = SignalStampText.Normalize(StampInput.Text);
        try { SignalStampLayout.Create(Preview.Text); ErrorText.Text = ""; SaveButton.IsEnabled = true; return true; }
        catch (ArgumentException ex) { ErrorText.Text = ex.Message; SaveButton.IsEnabled = false; return false; }
    }
    private void Text_Changed(object sender, TextChangedEventArgs e) => UpdatePreview();
    private void Default_Click(object sender, RoutedEventArgs e) => StampInput.Text = SignalStampText.Default;
    private void Save_Click(object sender, RoutedEventArgs e)
    { if (UpdatePreview()) { Value = SignalStampText.Normalize(StampInput.Text); DialogResult = true; } }
}
