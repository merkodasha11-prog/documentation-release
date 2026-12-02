using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;

namespace ReleaseBuilder;

public partial class StampWindow : Window
{
    private sealed class Row(StampPreviewPage page):INotifyPropertyChanged
    {
        public StampPreviewPage Page {get;}=page;
        public bool Viewed {get;private set;}
        public bool Changed {get;private set;}
        public string Label=>(Changed?"● ":Viewed?"✓ ":"")+"Лист PDF "+Page.PdfPage+"\n"+Page.Name;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Visit(){Viewed=true;PropertyChanged?.Invoke(this,new(nameof(Label)));}
        public void Move(){Changed=true;PropertyChanged?.Invoke(this,new(nameof(Label)));}
    }
    private readonly StampPreview preview;
    private readonly ReleaseOptions options;
    private readonly List<Row> rows;
    private readonly Dictionary<string,StampPosition> positions;
    private string stampText;
    private CancellationTokenSource? renderCancellation;
    private int renderId;
    private double scale=1;
    private bool dragging,closed;
    private Point dragOffset;
    private Row? Current=>PagesList.SelectedItem as Row;
    private static double Mm(double value)=>value*72/25.4;

    public StampWindow(StampPreview preview,ReleaseOptions options)
    {
        InitializeComponent();this.preview=preview;this.options=options;
        stampText=SignalStampText.Normalize(options.StampText);StampContent.Text=stampText;
        StampContent.FrameColor=options.StampFrameColor;StampContent.TextColor=options.StampTextColor;
        if(preview.FixedPages is {Count:>0})
        {FixedNotice.Text="На листах PDF "+string.Join(", ",preview.FixedPages)+" штамп уже находится в исходном документе. Для его перемещения нужно исправить исходник; второй штамп не добавляется.";FixedNotice.Visibility=Visibility.Visible;}
        rows=preview.Pages.Select(p=>new Row(p)).ToList();
        positions=preview.Pages.ToDictionary(p=>p.Key,p=>p.Position);
        PagesList.ItemsSource=rows;ZoomInput.SelectedIndex=0;
        UpdateSummary();
    }
    private void Window_Loaded(object sender,RoutedEventArgs e)
    {
        try
        {
            if(rows.Count==0){Status.Text="В составе нет листов для проставления штампа.";return;}
            PagesList.SelectedIndex=0;
        }
        catch(Exception ex){Status.Text="Не удалось открыть предпросмотр: "+ex.Message;}
    }
    private async void Page_Selected(object sender,SelectionChangedEventArgs e)=>await RenderPage();
    private async Task RenderPage()
    {
        if(Current is not { } row) return;
        renderCancellation?.Cancel();
        var currentCancellation=new CancellationTokenSource();renderCancellation=currentCancellation;
        var ticket=++renderId;
        Sheet.IsEnabled=false;StampBox.Visibility=Visibility.Collapsed;PageImage.Source=null;
        UpdateSummary();
        Status.Text="Загрузка листа…";PageTitle.Text=row.Page.Name;
        try
        {
            var bitmap=await StampRenderer.Render(preview.Pdf,row.Page.PdfPage,row.Page.Width,currentCancellation.Token);
            if(closed||ticket!=renderId)return;
            if(Math.Abs((double)bitmap.PixelWidth/bitmap.PixelHeight-row.Page.Width/row.Page.Height)>0.03)
                throw new InvalidOperationException("Формат предпросмотра не совпал с форматом листа.");
            PageImage.Source=bitmap;Sheet.IsEnabled=true;StampBox.Visibility=Visibility.Visible;
            row.Visit();LayoutSheet();UpdateSummary();Status.Text="Переместите штамп, если нужно. Общее подтверждение — кнопкой «Готово» сверху.";
        }
        catch(OperationCanceledException){if(!closed&&ticket==renderId)Status.Text="Загрузка отменена или заняла слишком много времени. Выберите лист повторно.";}
        catch(Exception ex){if(!closed&&ticket==renderId)Status.Text="Ошибка предпросмотра: "+ex.Message;}
        finally{if(ReferenceEquals(renderCancellation,currentCancellation))renderCancellation=null;currentCancellation.Dispose();}
    }
    private void LayoutSheet()
    {
        if(Current is not { } row||PageImage.Source is null)return;
        scale=ZoomInput.SelectedIndex switch {1=>1,2=>1.5,3=>2,_=>Math.Max(0.05,Math.Min((Viewport.ActualWidth-24)/row.Page.Width,(Viewport.ActualHeight-24)/row.Page.Height))};
        Sheet.Width=PageImage.Width=row.Page.Width*scale;Sheet.Height=PageImage.Height=row.Page.Height*scale;
        StampBox.Width=SignalStampLayout.Width*scale;StampBox.Height=SignalStampLayout.Height*scale;
        PositionBox();
    }
    private void PositionBox()
    {
        if(Current is not { } row)return;
        var position=positions[row.Page.Key];
        Canvas.SetLeft(StampBox,position.CenterX*Sheet.Width-StampBox.Width/2);
        Canvas.SetTop(StampBox,position.CenterY*Sheet.Height-StampBox.Height/2);
    }
    private void MoveCenter(Point point)
    {
        if(Current is not { } row)return;
        var x=Math.Clamp(point.X,StampBox.Width/2,Sheet.Width-StampBox.Width/2);
        var y=Math.Clamp(point.Y,StampBox.Height/2,Sheet.Height-StampBox.Height/2);
        positions[row.Page.Key]=new(x/Sheet.Width,y/Sheet.Height);PositionBox();
        row.Move();UpdateSummary();
    }
    private void Sheet_Down(object sender,MouseButtonEventArgs e)
    {
        if(Current is not { } row)return;
        var point=e.GetPosition(Sheet);
        var onStamp=StampBox.IsMouseOver;
        dragOffset=onStamp?new(point.X-positions[row.Page.Key].CenterX*Sheet.Width,point.Y-positions[row.Page.Key].CenterY*Sheet.Height):new();
        dragging=true;Sheet.CaptureMouse();MoveCenter(new(point.X-dragOffset.X,point.Y-dragOffset.Y));e.Handled=true;
    }
    private void Sheet_Move(object sender,MouseEventArgs e)
    {if(dragging&&e.LeftButton==MouseButtonState.Pressed){var p=e.GetPosition(Sheet);MoveCenter(new(p.X-dragOffset.X,p.Y-dragOffset.Y));}}
    private void Sheet_Up(object sender,MouseButtonEventArgs e){dragging=false;Sheet.ReleaseMouseCapture();}
    private void Next_Click(object sender,RoutedEventArgs e)
    {if(PagesList.SelectedIndex>=0&&PagesList.SelectedIndex<rows.Count-1)PagesList.SelectedIndex++;}
    private void Previous_Click(object sender,RoutedEventArgs e)
    {if(PagesList.SelectedIndex>0)PagesList.SelectedIndex--;}
    private void UpdateSummary()
    {
        ReviewCount.Text=$"Просмотрено: {rows.Count(r=>r.Viewed)} из {rows.Count} · Изменено: {rows.Count(r=>r.Changed)}";
        PreviousButton.IsEnabled=PagesList.SelectedIndex>0;
        NextButton.IsEnabled=PagesList.SelectedIndex>=0&&PagesList.SelectedIndex<rows.Count-1;
    }
    private void Done_Click(object sender,RoutedEventArgs e)
    {options.StampPositions=new(positions);options.StampText=stampText;DialogResult=true;}
    private void StampText_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new StampTextWindow(stampText,options.StampFrameColor,options.StampTextColor){Owner=this};
        if(dialog.ShowDialog()!=true)return;
        stampText=dialog.Value;StampContent.Text=stampText;
    }
    private void Zoom_Changed(object sender,SelectionChangedEventArgs e){if(IsLoaded)LayoutSheet();}
    private void Viewport_Changed(object sender,SizeChangedEventArgs e){if(IsLoaded)LayoutSheet();}
    private void Window_Closed(object? sender,EventArgs e){closed=true;++renderId;renderCancellation?.Cancel();}
}
