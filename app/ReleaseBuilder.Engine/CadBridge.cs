using System.Reflection;
using System.Security.Cryptography;
using System.Xml.Linq;
using ReleaseBuilder.Core;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Acad = Autodesk.AutoCAD.Interop;

namespace ReleaseBuilder.Engine;

internal sealed class CadBridge : IDisposable
{
    private static readonly Lazy<string> fingerprint = new(() =>
    {
        using var source = typeof(CadBridge).Assembly.GetManifestResourceStream("ReleaseBuilder.Cad2024.dll") ?? throw new InvalidOperationException("Не найден модуль CAD.");
        return Convert.ToHexString(SHA256.HashData(source));
    });
    internal static string ModuleFingerprint => fingerprint.Value;
    private object? application;
    private readonly Action<string> log;
    private readonly Func<bool> showRequested;
    private readonly object logGate=new();
    private bool loaded;
    private bool initialVisible;
    private readonly bool sheetSetUi;
    private Process? ownedProcess;
    private bool failed;
    internal MissingReferenceWarnings Warnings { get; } = new();
    private string? openedSheetSet;
    private TransmittalDialog? activeTransmittal;
    private readonly List<object> ownedDocuments=[];
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint processId);
    public CadBridge(Action<string> log, Func<bool> showRequested, bool visible, bool sheetSetUi = true)
    { this.log = message=>{lock(logGate)log(message);}; this.showRequested = showRequested; initialVisible = visible; this.sheetSetUi=sheetSetUi; }

    private void Open(string? drawing = null)
    {
        if (application is not null) return;
        log("Запуск отдельного AutoCAD 2024…");
        var type = Type.GetTypeFromProgID("AutoCAD.Application.24.3") ?? throw new InvalidOperationException("Для этой версии приложения нужен установленный AutoCAD 2024.");
        var previousProcesses=Process.GetProcessesByName("acad").Select(p=>p.Id).ToHashSet();
        application = OfficeExporter.ComCall(() => Activator.CreateInstance(type)!);
        var app = (Acad.IAcadApplication)application;
        var hwnd=new IntPtr(Convert.ToInt64(OfficeExporter.ComCall(()=>(object)app.HWND)));
        GetWindowThreadProcessId(hwnd,out var processId);
        if (processId==0 || previousProcesses.Contains((int)processId)) throw new InvalidOperationException("Не удалось получить отдельный процесс AutoCAD для выпуска.");
        ownedProcess=Process.GetProcessById((int)processId); log("Процесс AutoCAD: "+processId);
        OfficeExporter.ComCall(() => { app.Visible = initialVisible; return true; });
        OfficeExporter.ComCall(() =>
        {
            for(var i=0;i<app.Documents.Count;i++) ownedDocuments.Add((object)app.Documents.Item(i));
            if (drawing is not null)
            {
                log("Открытие первого DWG: " + Path.GetFileName(drawing));
                ownedDocuments.Add((object)app.Documents.Open(drawing, true));
            }
            else if (app.Documents.Count == 0) ownedDocuments.Add((object)app.Documents.Add());
            return true;
        });
    }

    public XElement Execute(string action, string output, string sheetSet, IEnumerable<string> inputs, string device, string style, string media, string jobDirectory, CancellationToken cancellation, ReleaseOptions? settings = null, bool packaged = false, string? packageRoot = null)
    {
        var inputFiles = inputs.ToArray();
        if(action=="Publish")
        {
            var prepared=Execute("PreparePublish",output,sheetSet,inputFiles,device,style,media,jobDirectory,cancellation,settings,packaged,packageRoot);
            RunStandardCommand("-PUBLISH",[(string)prepared.Element("Dsd")!],jobDirectory,cancellation);
            OfficeExporter.RequirePdf(output);
            foreach(var file in prepared.Element("SourceHashes")?.Elements("File") ?? [])
                if(ReleaseEngine.HashFile((string)file.Attribute("path")!)!=((string)file.Attribute("sha256")!).Replace("-",""))
                    throw new InvalidOperationException("Исходник изменился при публикации: "+(string?)file.Attribute("path"));
            return prepared;
        }
        if(action=="PackageStandard")
        {
            XElement? sheetSetInfo=null;
            if(!string.Equals(openedSheetSet,sheetSet,StringComparison.OrdinalIgnoreCase))
                sheetSetInfo=Execute("PreparePublish",Path.Combine(jobDirectory,"not-published.pdf"),sheetSet,inputFiles,device,style,media,jobDirectory,cancellation,settings);
            Open(inputFiles.FirstOrDefault(p=>p.EndsWith(".dwg",StringComparison.OrdinalIgnoreCase)));
            using var dialog=new TransmittalDialog(ownedProcess!,output,log);
            activeTransmittal=dialog;
            XElement archiveResult;
            try { archiveResult=Execute("PackageDialog",output,sheetSet,inputFiles,device,style,media,jobDirectory,cancellation,settings); }
            finally { activeTransmittal=null; }
            log("Ожидание завершения формирования ZIP подшивки…");
            var archiveDeadline=DateTime.UtcNow.AddMinutes(5);
            while(true)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    using var archive=System.IO.Compression.ZipFile.OpenRead(output);
                    if(archive.Entries.Count>0) break;
                }
                catch(IOException) { }
                catch(System.IO.InvalidDataException) { }
                if(ownedProcess?.HasExited==true) throw new InvalidOperationException("AutoCAD завершился до сохранения архива подшивки.");
                if(DateTime.UtcNow>archiveDeadline) throw new TimeoutException("AutoCAD не создал архив подшивки: "+output);
                Thread.Sleep(200);
            }
            archiveResult.Add(sheetSetInfo?.Element("SourceHashes"));
            return archiveResult;
        }
        Open(sheetSet != "" ? inputFiles.FirstOrDefault(p => p.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) : null);
        var app = (Acad.IAcadApplication)application!;
        var requestPath = Path.Combine(jobDirectory, "cad-" + Guid.NewGuid().ToString("N") + ".xml");
        new XDocument(new XElement("Job", new XAttribute("action", action), new XAttribute("output", output), new XAttribute("sheetSet", sheetSet),
            new XAttribute("device", device), new XAttribute("style", style), new XAttribute("media", media),
            new XAttribute("fallbackStyles", settings?.FallbackMissingPlotStyles == true), new XAttribute("optionalImages", settings?.OptionalMissingImages ?? ""),
            new XAttribute("packaged", packaged),
            new XAttribute("packageRoot", packaged ? packageRoot ?? Path.GetDirectoryName(sheetSet) ?? "" : ""),
            new XElement("Inputs", inputFiles.Select(p => new XElement("File", p))))).Save(requestPath);
        // NETLOAD otherwise opens a file picker when AutoCAD was last used with
        // FILEDIA=1, leaving the queued module path and command unconsumed.
        var command = "(progn (setq rb$commandFiledia (getvar \"FILEDIA\")) (setvar \"FILEDIA\" 0) (princ))\n";
        if (sheetSetUi && !string.IsNullOrWhiteSpace(sheetSet) && !string.Equals(openedSheetSet,sheetSet,StringComparison.OrdinalIgnoreCase))
        {
            log("Открытие подшивки в диспетчере AutoCAD: " + Path.GetFileName(sheetSet));
            var dst = sheetSet.Replace('\\', '/').Replace("\"", "\\\"");
            command += "(progn (setq rb$previousFiledia (getvar \"FILEDIA\")) (setvar \"FILEDIA\" 0) (command \"_.OPENSHEETSET\" \"" + dst + "\") (setvar \"FILEDIA\" rb$previousFiledia) (command \"_.SHEETSET\") (princ))\n";
        }
        if (!loaded)
        {
            var module = ExtractModule();
            command += "_.NETLOAD\n\"" + module.Replace('\\', '/') + "\"\n";
            log("Загрузка модуля печати. Если AutoCAD запросит разрешение, нажмите «Показать AutoCAD» и подтвердите загрузку модуля ReleaseBuilder.");
        }
        command += (action == "PreparePublish" ? "RBDOCUMENT6" : "RBJOB4")+"\n\"" + requestPath.Replace('\\', '/') + "\"\n";
        var doneFile=requestPath+".done";
        command += "(progn (setvar \"FILEDIA\" rb$commandFiledia) (setq rb$completionFile (open \""+doneFile.Replace('\\','/')+"\" \"w\")) (write-line \"done\" rb$completionFile) (close rb$completionFile) (princ))\n";
        var queued = command;
        var started=DateTime.UtcNow;
        OfficeExporter.ComCall(() => { app.ActiveDocument.PostCommand(queued); return true; });
        var resultPath = requestPath + ".result.xml";
        var deadline = DateTime.UtcNow.AddMinutes(20);
        string[] reported=[];
        while (!File.Exists(resultPath) || !File.Exists(doneFile))
        {
            cancellation.ThrowIfCancellationRequested();
            if(activeTransmittal?.Failure is { } dialogFailure)
            { failed=true; throw new InvalidOperationException(dialogFailure); }
            var traceFile=requestPath+".progress.log";
            if (File.Exists(traceFile))
            {
                try
                {
                    using var traceStream=new FileStream(traceFile,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    using var traceReader=new StreamReader(traceStream);
                    var lines=traceReader.ReadToEnd().Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries);
                    foreach (var line in lines.Skip(reported.Length)) log("AutoCAD: "+line);
                    reported=lines;
                }
                catch(IOException) { }
            }
            if (ownedProcess?.HasExited==true || HasOwnCrashDump(started))
            { failed=true; throw new InvalidOperationException("AutoCAD аварийно завершил операцию «"+action+"». Последний этап: "+reported.LastOrDefault()); }
            if (showRequested()) { try { app.Visible = true; } catch { } }
            if (DateTime.UtcNow > deadline)
            {
                try { app.Visible = true; } catch { }
                throw new TimeoutException("AutoCAD не завершил операцию. Проверьте его окно: возможен запрос загрузки модуля, отсутствующих шрифтов или ссылок. Файл задания: " + requestPath);
            }
            Thread.Sleep(200);
        }
        loaded = true;
        openedSheetSet = sheetSet;
        var result = XDocument.Load(resultPath).Root!;
        Warnings.Read(result);
        foreach (var message in result.Element("Messages")?.Elements("Message") ?? []) log(message.Value);
        if (!bool.TryParse((string?)result.Attribute("success"), out var success) || !success)
        {
            var step = (string?)result.Attribute("step");
            log("Ошибка операции AutoCAD «"+action+"»: "+(string?)result.Element("Error"));
            throw new InvalidOperationException("AutoCAD" + (step is null ? "" : " — " + step) + ": " + (string?)result.Element("Error"),
                new InvalidOperationException((string?)result.Element("Details") ?? (string?)result.Element("Error")));
        }
        return result;
    }

    private void RunStandardCommand(string name,string[] arguments,string directory,CancellationToken cancellation)
    {
        static string Lisp(string value)=>"\""+value.Replace('\\','/').Replace("\"","\\\"")+"\"";
        var marker=Path.Combine(directory,"command-"+Guid.NewGuid().ToString("N")+".done");
        var command="(progn (setq rb$logpath (getvar \"LOGFILEPATH\") rb$background (getvar \"BACKGROUNDPLOT\") rb$filedia (getvar \"FILEDIA\")) (setvar \"LOGFILEPATH\" "+Lisp(directory)+") (setvar \"BACKGROUNDPLOT\" 0) (setvar \"FILEDIA\" 0) (command \"_.LOGFILEON\") (princ))\n";
        // These prompts read a whole line, including spaces. Extra quotes are
        // treated as part of the DSD filename by -PUBLISH in AutoCAD 2024.
        command+="_."+name+"\n"+string.Join("\n",arguments)+"\n";
        command+="(progn (command \"_.LOGFILEOFF\") (setvar \"LOGFILEPATH\" rb$logpath) (setvar \"BACKGROUNDPLOT\" rb$background) (setvar \"FILEDIA\" rb$filedia) (setq rb$f (open "+Lisp(marker)+" \"w\")) (write-line \"done\" rb$f) (close rb$f) (princ))\n";
        log("Штатная команда AutoCAD: "+name);
        var app=(Acad.IAcadApplication)application!;
        var started=DateTime.UtcNow;
        OfficeExporter.ComCall(()=>{app.ActiveDocument.PostCommand(command);return true;});
        var deadline=DateTime.UtcNow.AddMinutes(20);
        while(!File.Exists(marker))
        {
            cancellation.ThrowIfCancellationRequested();
            if(ownedProcess?.HasExited==true || HasOwnCrashDump(started)) {failed=true;throw new InvalidOperationException("AutoCAD завершился при выполнении "+name);}
            if(showRequested()) {try {app.Visible=true;} catch {}}
            if(DateTime.UtcNow>deadline) throw new TimeoutException("AutoCAD не закончил "+name+". Журнал: "+directory);
            Thread.Sleep(200);
        }
        log("Штатная команда завершена: "+name);
    }

    private static string ExtractModule()
    {
        using var resource = typeof(CadBridge).Assembly.GetManifestResourceStream("ReleaseBuilder.Cad2024.dll")
            ?? throw new InvalidOperationException("В сборке отсутствует модуль AutoCAD 2024.");
        using var memory = new MemoryStream(); resource.CopyTo(memory); var bytes = memory.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16];
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReleaseBuilder", "Modules", hash);
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "ReleaseBuilder.Cad2024.dll");
        if (!File.Exists(target)) File.WriteAllBytes(target, bytes);
        return target;
    }
    public void Dispose()
    {
        if (application is null) return;
        try
        {
            if (failed) { if(ownedProcess?.HasExited==false) ownedProcess.Kill(); }
            else if(ownedProcess is not null && !ownedProcess.HasExited)
            {
                log("Завершение отдельного сеанса AutoCAD…");
                var app=(Acad.IAcadApplication)application;
                var idleDeadline=DateTime.UtcNow.AddSeconds(6);
                while(DateTime.UtcNow<idleDeadline)
                {
                    if(OfficeExporter.ComCall(()=>(bool)app.GetAcadState().IsQuiescent)) break;
                    Thread.Sleep(100);
                }
                foreach(var document in ownedDocuments.AsEnumerable().Reverse())
                {
                    try { OfficeExporter.ComCall(()=>{ ((Acad.IAcadDocument)document).Close(false); return true; }); }
                    // Publisher may already have closed/replaced its starting document.
                    catch(Exception ex) when(ex is COMException or InvalidComObjectException) { }
                    finally
                    {
                        try { OfficeExporter.Release(document); }
                        catch(InvalidComObjectException) { }
                    }
                }
                ownedDocuments.Clear();
                if(ownedProcess.HasExited) return;
                if(OfficeExporter.ComCall(()=>(int)app.Documents.Count)==0) OfficeExporter.ComCall(()=>{ app.Quit(); return true; });
                else log("В сеансе AutoCAD остались дополнительные документы; окно оставлено открытым.");
            }
        }
        catch(Exception ex) { if(ownedProcess?.HasExited!=true) { try { ((dynamic)application).Visible = true; } catch { } log("AutoCAD не закрылся автоматически: "+ex.Message); } }
        finally
        {
            try { OfficeExporter.Release(application); }
            catch(InvalidComObjectException) { }
            application = null; ownedDocuments.Clear(); ownedProcess=null; loaded=false; openedSheetSet=null;
        }
    }
    public void ResetSession()
    {
        Dispose();
        failed=false;
        log("Подготовка закончена. Для печати запускается чистый сеанс AutoCAD.");
    }
    private bool HasOwnCrashDump(DateTime started)
    {
        var path=Path.Combine(Path.GetTempPath(),"acminidump.dmp");
        if (ownedProcess is null || !File.Exists(path) || File.GetLastWriteTimeUtc(path)<started) return false;
        try
        {
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            using var reader=new BinaryReader(file);
            if(reader.ReadUInt32()!=0x504d444d) return false;
            file.Position=8; var count=reader.ReadUInt32(); var directory=reader.ReadUInt32();
            for(var i=0;i<count;i++)
            {
                file.Position=directory+i*12;
                var type=reader.ReadUInt32(); reader.ReadUInt32(); var location=reader.ReadUInt32();
                if(type!=15) continue;
                file.Position=location+4; var flags=reader.ReadUInt32(); var pid=reader.ReadUInt32();
                return (flags&1)!=0 && pid==ownedProcess.Id;
            }
        }
        catch(IOException) { }
        return false;
    }
}
