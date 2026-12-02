using System.Windows;
using System.Windows.Controls;

namespace ReleaseBuilder;

public partial class ThemeSwitch:UserControl
{
    private bool updating;
    public ThemeSwitch()
    {InitializeComponent();LightButton.GroupName=DarkButton.GroupName="Theme-"+Guid.NewGuid().ToString("N");UpdateChoice();}
    private void Control_Loaded(object sender,RoutedEventArgs e){ThemeManager.Changed+=UpdateChoice;UpdateChoice();}
    private void Control_Unloaded(object sender,RoutedEventArgs e){ThemeManager.Changed-=UpdateChoice;}
    private void UpdateChoice()
    {updating=true;LightButton.IsChecked=ThemeManager.Current==AppTheme.Light;DarkButton.IsChecked=ThemeManager.Current==AppTheme.Dark;updating=false;}
    private void Choose(AppTheme theme)
    {if(!updating)ToolTip=ThemeManager.Apply(theme);}
    private void Light_Checked(object sender,RoutedEventArgs e)=>Choose(AppTheme.Light);
    private void Dark_Checked(object sender,RoutedEventArgs e)=>Choose(AppTheme.Dark);
}
