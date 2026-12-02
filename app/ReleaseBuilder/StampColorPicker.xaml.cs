using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ReleaseBuilder.Core;

namespace ReleaseBuilder;

public partial class StampColorPicker : UserControl
{
    private bool updating;
    public static readonly DependencyProperty SelectedColorProperty = DependencyProperty.Register(nameof(SelectedColor), typeof(SignalStampColor), typeof(StampColorPicker),
        new FrameworkPropertyMetadata(SignalStampColor.Red, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (sender, _) => ((StampColorPicker)sender).Changed()));
    public SignalStampColor SelectedColor { get => (SignalStampColor)GetValue(SelectedColorProperty); set => SetValue(SelectedColorProperty, value); }
    public event EventHandler? SelectedColorChanged;
    public StampColorPicker()
    {
        InitializeComponent(); var group = "StampColor-" + Guid.NewGuid().ToString("N");
        foreach (var color in Enum.GetValues<SignalStampColor>())
        {
            var rgb = SignalStampColors.Rgb(color);
            var button = new RadioButton { Style = (Style)FindResource("Choice"), GroupName = group, Tag = color, ToolTip = SignalStampColors.Label(color),
                Content = new Ellipse { Width = 15, Height = 15, Fill = new SolidColorBrush(Color.FromRgb(rgb.R, rgb.G, rgb.B)), Stroke = new SolidColorBrush(Color.FromRgb(113,131,155)), StrokeThickness = .7 } };
            System.Windows.Automation.AutomationProperties.SetName(button, SignalStampColors.Label(color));
            button.Checked += (_, _) => { if (!updating) SelectedColor = (SignalStampColor)button.Tag; };
            Choices.Children.Add(button);
        }
        UpdateChoices();
    }
    private void UpdateChoices()
    {
        if (Choices is null) return;
        updating = true;
        foreach (RadioButton button in Choices.Children) button.IsChecked = (SignalStampColor)button.Tag == SelectedColor;
        updating = false;
    }
    private void Changed() { UpdateChoices(); SelectedColorChanged?.Invoke(this, EventArgs.Empty); }
}
