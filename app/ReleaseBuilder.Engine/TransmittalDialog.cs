using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ReleaseBuilder.Engine;

// Product integration with the two standard AutoCAD transmittal dialogs.
// Only the dedicated CAD process is inspected; no screen coordinates or focus changes.
internal sealed class TransmittalDialog : IDisposable
{
    private readonly CancellationTokenSource stop=new();
    private readonly Thread thread;
    private volatile string? failure;
    internal string? Failure => failure;
    public TransmittalDialog(Process process,string output,Action<string> log)
    {
        thread=new Thread(()=>Run(process,output,log)){IsBackground=true,Name="AutoCAD transmittal dialogs"};
        thread.SetApartmentState(ApartmentState.MTA); thread.Start();
    }
    private void Run(Process process,string output,Action<string> log)
    {
        var confirmed=new HashSet<IntPtr>();
        var described=new HashSet<IntPtr>();
        var errors=new HashSet<string>();
        var saves=new Dictionary<IntPtr,ZipSaveProgress>();
        var expected=Path.GetFullPath(output);
        while(!stop.IsCancellationRequested && !process.HasExited)
        {
            try
            {
                process.Refresh();
                if(process.MainWindowHandle!=IntPtr.Zero)
                {
                    var candidates=new List<IntPtr>();
                    EnumWindows((window,_)=>
                    {
                        GetWindowThreadProcessId(window,out var owner);
                        if(owner==process.Id && IsWindowEnabled(window)) candidates.Add(window);
                        return true;
                    },IntPtr.Zero);
                    var dialog=candidates.FirstOrDefault(window=>WindowText(window) is "Выбор ZIP-файла" or "Specify ZIP File");
                    if(dialog==IntPtr.Zero) dialog=GetLastActivePopup(process.MainWindowHandle);
                    GetWindowThreadProcessId(dialog,out var pid);
                    if(dialog==IntPtr.Zero || pid!=process.Id) {stop.Token.WaitHandle.WaitOne(300);continue;}
                    var title=WindowText(dialog);
                    if(title is "Формирование комплекта файлов" or "Create Transmittal" && !confirmed.Contains(dialog))
                    {
                        var button=GetDlgItem(dialog,1);
                        if(button!=IntPtr.Zero && IsWindowEnabled(button))
                        {
                            confirmed.Add(dialog);
                            log("Формирование всей подшивки: подтверждение сохранённого набора параметров.");
                            PostMessage(dialog,0x111,new IntPtr(1),button);
                        }
                    }
                    else if(title is "Выбор ZIP-файла" or "Specify ZIP File")
                    {
                        var filename=GetDlgItem(dialog,13006);
                        var edit=GetDlgItem(filename,1001);
                        if(edit!=IntPtr.Zero) filename=edit;
                        var save=GetDlgItem(dialog,1);
                        if(filename!=IntPtr.Zero && save!=IntPtr.Zero && IsWindowEnabled(save))
                        {
                            if(!saves.TryGetValue(dialog,out var progress)) saves.Add(dialog,progress=new());
                            var actual=new StringBuilder(2048);
                            if(SendMessageTimeout(filename,0xD,new IntPtr(actual.Capacity),actual,2,2000,out _)==IntPtr.Zero)
                                throw new InvalidOperationException("Не удалось прочитать имя архива графики.");
                            switch(progress.Next(DateTime.UtcNow,actual.ToString(),expected))
                            {
                                case ZipSaveAction.AssignName:
                                    if(SendMessageTimeout(filename,0xC,IntPtr.Zero,expected,2,2000,out _)==IntPtr.Zero)
                                        throw new InvalidOperationException("Не удалось задать имя архива графики.");
                                    PostMessage(dialog,0x111,new IntPtr(13006|(5<<16)),GetDlgItem(dialog,13006));
                                    break;
                                case ZipSaveAction.Submit:
                                    progress.Submitted(DateTime.UtcNow);
                                    log((progress.Attempts==1 ? "Сохранение ZIP всей подшивки: " : "Диалог ZIP остался открыт; повтор сохранения: ")+output);
                                    PostMessage(dialog,0x111,new IntPtr(1),save);
                                    break;
                                case ZipSaveAction.TimedOut:
                                    failure="AutoCAD оставил открытым окно «Выбор ZIP-файла» после повторных попыток сохранения. Архив не сохранён; прежняя выдача не заменена.";
                                    log(failure);
                                    return;
                            }
                        }
                    }
                    else if(dialog!=process.MainWindowHandle && described.Add(dialog))
                    {
                        log("Окно формирования комплекта: "+title);
                    }
                }
            }
            catch(InvalidOperationException ex) {if(errors.Add(ex.Message))log("Ожидание диалога: "+ex.Message);}
            catch(System.Runtime.InteropServices.COMException) { }
            stop.Token.WaitHandle.WaitOne(300);
        }
    }
    private static string WindowText(IntPtr window) {var text=new StringBuilder(512);GetWindowText(window,text,text.Capacity);return text.ToString();}
    private delegate bool EnumWindow(IntPtr window,IntPtr argument);
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr window,int id);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr window,StringBuilder text,int count);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback,IntPtr argument);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window,uint message,IntPtr wparam,IntPtr lparam);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window,uint message,IntPtr wparam,string text,uint flags,uint timeout,out UIntPtr result);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window,uint message,IntPtr wparam,StringBuilder text,uint flags,uint timeout,out UIntPtr result);
    public void Dispose() {stop.Cancel();if(thread.Join(1000))stop.Dispose();}
}

internal enum ZipSaveAction { Wait, AssignName, Submit, TimedOut }

// A queued click is only an attempt, not completion. AutoCAD can initialize/reset
// the filename after displaying the dialog; wait for a stable read-back and retry
// while that same dialog remains open. The caller verifies the actual ZIP as well.
internal sealed class ZipSaveProgress
{
    private DateTime? firstSeen, changed, lastSubmit;
    private string? lastName;
    internal int Attempts { get; private set; }
    internal ZipSaveAction Next(DateTime now,string filename,string expected)
    {
        firstSeen??=now;
        if(now-firstSeen.Value>TimeSpan.FromSeconds(60)) return ZipSaveAction.TimedOut;
        if(lastName!=filename) {lastName=filename;changed=now;}
        if(changed is null || now-changed.Value<TimeSpan.FromMilliseconds(1200)) return ZipSaveAction.Wait;
        if(lastSubmit is not null && now-lastSubmit.Value<TimeSpan.FromSeconds(3)) return ZipSaveAction.Wait;
        if(Attempts>=4) return ZipSaveAction.TimedOut;
        return string.Equals(filename,expected,StringComparison.OrdinalIgnoreCase) ? ZipSaveAction.Submit : ZipSaveAction.AssignName;
    }
    internal void Submitted(DateTime now) {lastSubmit=now;Attempts++;}
}
