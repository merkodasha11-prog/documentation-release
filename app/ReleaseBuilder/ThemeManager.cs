using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;

namespace ReleaseBuilder;

internal enum AppTheme { Light, Dark }

internal static class ThemeManager
{
    private sealed record Preference(string Theme);
    private static readonly string SettingsPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ReleaseBuilder","ui.json");
    private static ResourceDictionary? palette;
    internal static AppTheme Current {get;private set;}
    internal static event Action? Changed;
    internal static void Initialize()
    {
        var theme=AppTheme.Light;
        try {if(File.Exists(SettingsPath)&&Enum.TryParse<AppTheme>(JsonSerializer.Deserialize<Preference>(File.ReadAllText(SettingsPath))?.Theme,true,out var saved)&&Enum.IsDefined(saved))theme=saved;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException){}
        Apply(theme,false);
    }
    internal static string? Apply(AppTheme theme,bool save=true)
    {
        var dictionaries=Application.Current.Resources.MergedDictionaries;
        palette??=dictionaries.FirstOrDefault(d=>d.Source?.OriginalString.Contains("Themes/Light.xaml")==true||d.Source?.OriginalString.Contains("Themes/Dark.xaml")==true);
        var next=new ResourceDictionary{Source=new Uri($"pack://application:,,,/Themes/{theme}.xaml",UriKind.Absolute)};
        if(palette is not null)dictionaries.Remove(palette);
        dictionaries.Insert(0,next);palette=next;Current=theme;
        foreach(Window window in Application.Current.Windows)UpdateTitleBar(window);
        Changed?.Invoke();
        if(!save)return null;
        string? temp=null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            temp=SettingsPath+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllText(temp,JsonSerializer.Serialize(new Preference(theme.ToString())));
            File.Move(temp,SettingsPath,true);return null;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException)
        {return "Тема переключена, но сохранить выбор не удалось: "+ex.Message;}
        finally{if(temp is not null&&File.Exists(temp)){try{File.Delete(temp);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}}}
    }
    internal static void UpdateTitleBar(Window window)
    {
        var handle=new WindowInteropHelper(window).Handle;
        if(handle==IntPtr.Zero)return;
        var value=Current==AppTheme.Dark?1:0;
        DwmSetWindowAttribute(handle,20,ref value,sizeof(int));
    }
    [DllImport("dwmapi.dll")]private static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
}
