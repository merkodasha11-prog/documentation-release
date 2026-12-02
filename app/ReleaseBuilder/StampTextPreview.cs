using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;

namespace ReleaseBuilder;

public sealed class StampTextPreview : Canvas
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(StampTextPreview),
        new PropertyMetadata(SignalStampText.Default, (sender, _) => ((StampTextPreview)sender).Draw()));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public static readonly DependencyProperty FrameColorProperty = DependencyProperty.Register(nameof(FrameColor), typeof(SignalStampColor), typeof(StampTextPreview),
        new PropertyMetadata(SignalStampColor.Red, (sender, _) => ((StampTextPreview)sender).Draw()));
    public static readonly DependencyProperty TextColorProperty = DependencyProperty.Register(nameof(TextColor), typeof(SignalStampColor), typeof(StampTextPreview),
        new PropertyMetadata(SignalStampColor.Red, (sender, _) => ((StampTextPreview)sender).Draw()));
    public SignalStampColor FrameColor { get => (SignalStampColor)GetValue(FrameColorProperty); set => SetValue(FrameColorProperty, value); }
    public SignalStampColor TextColor { get => (SignalStampColor)GetValue(TextColorProperty); set => SetValue(TextColorProperty, value); }
    private static Brush BrushFor(SignalStampColor color)
    { var rgb = SignalStampColors.Rgb(color); return new SolidColorBrush(Color.FromRgb(rgb.R,rgb.G,rgb.B)); }
    public StampTextPreview()
    { Width = SignalStampLayout.Width; Height = SignalStampLayout.Height; IsHitTestVisible = false; Draw(); }
    private void Draw()
    {
        Children.Clear();
        Children.Add(new Rectangle { Width = SignalStampLayout.Width, Height = SignalStampLayout.Height, Stroke = BrushFor(FrameColor), StrokeThickness = 0.6 });
        SignalStampLayout layout;
        try { layout = SignalStampLayout.Create(Text); } catch (ArgumentException) { return; }
        for (var i = 0; i < layout.Lines.Count; i++)
        {
            var line = new TextBlock { Text = layout.Lines[i], Width = SignalStampLayout.TextWidth, FontFamily = new("Times New Roman"),
                FontSize = layout.FontSize, FontWeight = FontWeights.Bold, Foreground = BrushFor(TextColor), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.NoWrap };
            line.Measure(new Size(SignalStampLayout.TextWidth, double.PositiveInfinity));
            SetLeft(line, SignalStampLayout.Padding);
            SetTop(line, layout.Top + i * layout.LineHeight + (layout.LineHeight - line.DesiredSize.Height) / 2);
            Children.Add(line);
        }
    }
}
