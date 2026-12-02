using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ReleaseBuilder;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if(e.Args is ["--render-stamp-page",var pdf,var page,var width,var png])
        {
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            _=StampRenderer.RenderAndExit(pdf,int.Parse(page),int.Parse(width),png);return;
        }
        ThemeManager.Initialize();
        if (e.Args is ["--check-release-options", var checkDirectory])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { BackgroundUiChecks.Run(checkDirectory); Shutdown(0); }
            catch (Exception ex) { Directory.CreateDirectory(checkDirectory); File.WriteAllText(Path.Combine(checkDirectory, "error.txt"), ex.ToString()); Shutdown(1); }
            return;
        }
        if(e.Args is ["--preview-stamp-text",var stampTextFile,var stampPreviewFile,var stampTheme])
        {
            ThemeManager.Apply(Enum.Parse<AppTheme>(stampTheme),false);
            Capture(new StampTextWindow(File.ReadAllText(stampTextFile)),stampPreviewFile);return;
        }
        if(e.Args is ["--source-folders-demo",var folderRoot,var profileFile])
        {
            var demo=new MainWindow(true,new ReleaseBuilder.Core.ProfileStore(profileFile));
            demo.InspectForPreview(folderRoot);MainWindow=demo;demo.Show();return;
        }
        if(e.Args is ["--preview-source-folders",var folderPreviewRoot,var folderPreviewOutput,var folderPreviewTheme])
        {
            ThemeManager.Apply(Enum.Parse<AppTheme>(folderPreviewTheme),false);
            var sourceInspection=ReleaseBuilder.Core.WorkspaceInspector.Inspect(folderPreviewRoot);
            Capture(new SourceFoldersWindow(sourceInspection,new()),folderPreviewOutput);return;
        }
        if(e.Args is ["--preview-plan",var planRoot,var planOutput,var planTheme])
        {
            ThemeManager.Apply(Enum.Parse<AppTheme>(planTheme),false);
            var inspection=ReleaseBuilder.Core.WorkspaceInspector.Inspect(planRoot);
            Capture(new PlanWindow(inspection,ReleaseBuilder.Engine.PlanService.Create(inspection)),planOutput);return;
        }
        if(e.Args.Length is 3 or 4 && e.Args[0]=="--preview-calendar")
        {
            ThemeManager.Apply(Enum.Parse<AppTheme>(e.Args[2]),false);
            var mode=e.Args.Length==4?Enum.Parse<System.Windows.Controls.CalendarMode>(e.Args[3]):System.Windows.Controls.CalendarMode.Month;
            Capture(new Window{Width=340,Height=360,Content=new System.Windows.Controls.Calendar{SelectedDate=DateTime.Today,DisplayMode=mode}},e.Args[1]);return;
        }
        if(e.Args is ["--edit-stamps",var json,var positions])
        {
            var preview=System.Text.Json.JsonSerializer.Deserialize<ReleaseBuilder.Engine.StampPreview>(File.ReadAllText(json))!;
            var options=new ReleaseBuilder.Core.ReleaseOptions();
            var editor=new StampWindow(preview,options);
            if(editor.ShowDialog()==true)File.WriteAllText(positions,System.Text.Json.JsonSerializer.Serialize(options.StampPositions,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
            Shutdown();return;
        }
        if (e.Args.Length is 3 or 4 && e.Args[0]=="--preview")
        {
            var root=e.Args[1];var output=e.Args[2];
            if(e.Args.Length==4&&Enum.TryParse<AppTheme>(e.Args[3],true,out var theme))ThemeManager.Apply(theme,false);
            var preview = new MainWindow(false);
            preview.InspectForPreview(root);
            // Lay out real WPF controls without displaying a window to the user.
            preview.ShowActivated = false; preview.ShowInTaskbar = false; preview.Opacity = 0;
            preview.Show();
            Dispatcher.BeginInvoke(() =>
            {
                preview.UpdateLayout();
                var content = (FrameworkElement)preview.Content;
                var width = (int)Math.Ceiling(content.ActualWidth + content.Margin.Left + content.Margin.Right);
                var height = (int)Math.Ceiling(content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
                var visual = new DrawingVisual();
                using (var drawing = visual.RenderOpen())
                {
                    drawing.DrawRectangle(preview.Background, null, new Rect(0, 0, width, height));
                    drawing.DrawRectangle(new VisualBrush(content), null, new Rect(content.Margin.Left, content.Margin.Top, content.ActualWidth, content.ActualHeight));
                }
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
                using (var stream = File.Create(output)) png.Save(stream);
                preview.Close();
                Shutdown();
            }, DispatcherPriority.ApplicationIdle);
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
    }
    private void Window_Loaded(object? sender,RoutedEventArgs e)
    {if(sender is Window window)ThemeManager.UpdateTitleBar(window);}
    private void Capture(Window window,string output)
    {
        window.ShowActivated=false;window.ShowInTaskbar=false;window.Opacity=0;window.Show();
        Dispatcher.BeginInvoke(()=>
        {
            window.UpdateLayout();var content=(FrameworkElement)window.Content;
            var width=(int)Math.Ceiling(content.ActualWidth+content.Margin.Left+content.Margin.Right);
            var height=(int)Math.Ceiling(content.ActualHeight+content.Margin.Top+content.Margin.Bottom);
            var visual=new DrawingVisual();
            using(var drawing=visual.RenderOpen())
            {
                drawing.DrawRectangle(window.Background,null,new Rect(0,0,width,height));
                drawing.DrawRectangle(new VisualBrush(content),null,new Rect(content.Margin.Left,content.Margin.Top,content.ActualWidth,content.ActualHeight));
            }
            var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            using(var stream=File.Create(output))png.Save(stream);
            window.Close();Shutdown();
        },DispatcherPriority.ApplicationIdle);
    }
}
