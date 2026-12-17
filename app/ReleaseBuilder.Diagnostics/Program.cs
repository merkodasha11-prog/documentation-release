using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using ReleaseBuilder.Core;
using ReleaseBuilder.Engine;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if(args is ["--check-numbering", var numberingDirectory]) { NumberingChecks.Run(Path.GetFullPath(numberingDirectory)); return 0; }
            if(args is ["--check-source-folders"]) { SourceFolderChecks.Run(); return 0; }
            if(args is ["--check-missing-references"]) { MissingReferenceChecks.Run(); return 0; }
            if(args is ["--check-renamed-documents"]) { RenamedDocumentChecks.Run(); return 0; }
            if(args is ["--check-source-reconciliation"]) { SourceReconciliationChecks.Run(); return 0; }
            if(args is ["--check-dst-content",var dstJob,var dstReport]) {SheetSetContentChecks.Run(dstJob,dstReport);return 0;}
            if(args is ["--check-native-archive"]) { NativeArchiveChecks.Run(); return 0; }
            if(args is ["--check-native-archive",var nativeZip,var nativeOutput]) {NativeArchiveChecks.Run(nativeZip,nativeOutput);return 0;}
            if(args is ["--repair-native-archive",var nativeSource,var oldDelivery,var graphFolder,var repairedOutput])
            {NativeArchiveChecks.Repair(nativeSource,oldDelivery,graphFolder,repairedOutput);return 0;}
            if(args is ["--inspect-renamed-project",var renamedRoot,var renamedProfiles]) {RenamedDocumentChecks.InspectSavedProject(renamedRoot,renamedProfiles);return 0;}
            if(args is ["--check-stamp-text", var stampDirectory]) { StampTextChecks.Run(Path.GetFullPath(stampDirectory)); return 0; }
            if(args.Length==3&&args[0]=="--commit-prepared")
            {
                var release=JsonSerializer.Deserialize<PreparedRelease>(File.ReadAllText(args[1]))!;
                var result=new ReleaseEngine().CommitAsync(release).GetAwaiter().GetResult();
                File.WriteAllText(args[2],JsonSerializer.Serialize(result));Console.WriteLine(result);return 0;
            }
            if(args.Length==3&&args[0]=="--create-stamp-preview")
            {
                var request=JsonSerializer.Deserialize<ReleaseRequest>(File.ReadAllText(Path.Combine(args[1],"request.json")))!;
                var parts=request.Options.Blocks.Where(p=>p.Included).Select(p=>new PdfPart(p,Path.Combine(args[1],"parts",PlanService.OutputName(p,request.Options)))).ToArray();
                Directory.CreateDirectory(args[2]);var pdf=Path.Combine(args[2],"preview.pdf");
                PdfService.Assemble(parts,pdf,request.Options,false,request.AddVersion,request.Version,request.VersionDate,Console.WriteLine,CancellationToken.None,request.Workspace.Stage);
                var preview=PdfService.PreviewStamps(parts,pdf,request.Options);
                File.WriteAllText(Path.Combine(args[2],"preview.json"),JsonSerializer.Serialize(preview,new JsonSerializerOptions{WriteIndented=true}));
                Console.WriteLine("Stamp pages="+preview.Pages.Count);return 0;
            }
            if(args is ["--check-cleanup"])
            {
                var root=Path.Combine(Path.GetTempPath(),"ReleaseBuilder-cleanup-"+Guid.NewGuid());
                var storage=Path.Combine(root,"storage");var jobs=Path.Combine(storage,"Jobs");Directory.CreateDirectory(jobs);
                var targets=Path.Combine(root,"targets");Directory.CreateDirectory(targets);
                PreparedRelease Make(string id,string contents,bool missing=false)
                {
                    var job=Path.Combine(jobs,"20261201-120000-"+id);Directory.CreateDirectory(job);
                    var source=Path.Combine(job,"output.pdf");File.WriteAllText(source,contents);
                    var target=Path.Combine(targets,id+".pdf");File.WriteAllText(target,"old");
                    var log=Path.Combine(job,"release.log");File.WriteAllText(log,"Prepared\n");
                    var updates=new List<FileUpdate>{new(source,target,ReleaseEngine.HashFile(target),true)};
                    if(missing)updates.Add(new(Path.Combine(job,"missing.zip"),Path.Combine(targets,id+".zip"),null,true));
                    return new(source,source,targets,log,1,updates);
                }
                // Exercise the actual transaction, retaining its files until the isolated cleanup service runs.
                var good=Make("00000001","new");new ReleaseEngine().CommitAsync(good,true).GetAwaiter().GetResult();
                var cache=Path.Combine(storage,"Projects");Directory.CreateDirectory(cache);File.WriteAllText(Path.Combine(cache,"graphics.pdf"),"cache");
                var cleanup=new JobStorage(storage);var result=cleanup.Complete(good,false);
                if(result.CleanupWarning is not null||Directory.Exists(Path.GetDirectoryName(good.Log))||!File.Exists(result.Log)||File.ReadAllText(good.Updates[0].Target)!="new"||!File.Exists(Path.Combine(cache,"graphics.pdf")))throw new Exception("Успешная сборка очищена неправильно.");
                var failed=Make("00000002","changed",true);
                try{new ReleaseEngine().CommitAsync(failed,true).GetAwaiter().GetResult();throw new Exception("Ожидался сбой копирования");}
                catch(FileNotFoundException){}
                if(File.ReadAllText(failed.Updates[0].Target)!="old"||!File.Exists(failed.Log))throw new Exception("Сбой копирования не сохранил исходное состояние.");
                var declined=Make("00000003","pending");
                var locked=Make("00000004","locked");new ReleaseEngine().CommitAsync(locked,true).GetAwaiter().GetResult();
                using(var handle=new FileStream(locked.Pdf,FileMode.Open,FileAccess.Read,FileShare.None))
                    if(cleanup.Complete(locked,false).CleanupWarning is null)throw new Exception("Занятый файл не отмечен для повторной очистки.");
                var next=Make("00000005","next");new ReleaseEngine().CommitAsync(next,true).GetAwaiter().GetResult();cleanup.Complete(next,false);
                if(Directory.Exists(Path.GetDirectoryName(locked.Log))||!File.Exists(failed.Log)||!File.Exists(declined.Pdf))throw new Exception("Повторная очистка затронула незавершённые сборки.");
                try{JobStorage.RequireChild(targets,jobs);throw new Exception("Внешняя папка принята для удаления.");}catch(IOException){}
                Console.WriteLine("PASS: successful job removed after verified save; log/cache retained; failed copy rolls back; pending jobs preserved; locked cleanup retried; external paths rejected. Fixtures="+root);return 0;
            }
            if(args is ["--check-zip-retry"])
            {
                var start=DateTime.UtcNow; const string expected="expected.zip";
                var progress=new ZipSaveProgress();
                void Expect(int ms,string name,ZipSaveAction action)
                {if(progress.Next(start.AddMilliseconds(ms),name,expected)!=action) throw new Exception($"ZIP state mismatch at {ms}ms");}
                Expect(0,"Standard.zip",ZipSaveAction.Wait);
                Expect(1300,"Standard.zip",ZipSaveAction.AssignName);
                Expect(1400,expected,ZipSaveAction.Wait);
                // The dialog resets a value which initially passed read-back.
                Expect(1700,"Standard.zip",ZipSaveAction.Wait);
                Expect(3000,"Standard.zip",ZipSaveAction.AssignName);
                Expect(3100,expected,ZipSaveAction.Wait);
                Expect(4400,expected,ZipSaveAction.Submit); progress.Submitted(start.AddMilliseconds(4400));
                Expect(5000,expected,ZipSaveAction.Wait);
                // A lost Save notification must not suppress subsequent attempts.
                Expect(7500,expected,ZipSaveAction.Submit); progress.Submitted(start.AddMilliseconds(7500));
                Expect(10600,expected,ZipSaveAction.Submit); progress.Submitted(start.AddMilliseconds(10600));
                Expect(13700,expected,ZipSaveAction.Submit); progress.Submitted(start.AddMilliseconds(13700));
                Expect(16800,expected,ZipSaveAction.TimedOut);
                Console.WriteLine("PASS: delayed initialization, filename reset, failed Save retry, bounded failure.");
                return 0;
            }
            if(args.Length>=2 && args[0]=="--inspect-number-cells")
            {
                using var pdf=UglyToad.PdfPig.PdfDocument.Open(args[1]);
                foreach(var page in pdf.GetPages()) Console.WriteLine($"Page {page.Number}: {page.Width} x {page.Height}, rotation={page.Rotation}, cell={PdfService.FindNumberCell(page)}");
                return 0;
            }
            if(args.Length>=2 && args[0]=="--check-rebuild")
            {
                var request=JsonSerializer.Deserialize<ReleaseRequest>(File.ReadAllText(args[1]))!;
                var inspection=WorkspaceInspector.Inspect(request.Workspace.Root,request.Workspace.Stage,request.Options.SourceFolders);
                ReleaseOptions Clone()=>JsonSerializer.Deserialize<ReleaseOptions>(JsonSerializer.Serialize(request.Options))!;
                var recovered=Clone(); recovered.SheetSet="";
                recovered.ReadyGraphicsPdf=Path.Combine(inspection.PdfFolder!,Guid.NewGuid()+".pdf");
                recovered.AcceptReadyGraphics=recovered.ReadyGraphicsAlreadyFormatted=true;
                var order=JsonSerializer.Serialize(recovered.Blocks);
                PlanService.ReconcileSources(inspection,recovered);
                var errors=PlanService.Validate(inspection,recovered,false,"");
                if(errors.Count>0 || !File.Exists(recovered.SheetSet) || recovered.ReadyGraphicsPdf!="" || recovered.AcceptReadyGraphics || recovered.ReadyGraphicsAlreadyFormatted || order!=JsonSerializer.Serialize(recovered.Blocks))
                    throw new Exception("Повторная сборка после удаления PDF: "+string.Join("; ",errors));
                var folder=Path.Combine(Path.GetTempPath(),"ReleaseBuilder-rebuild-"+Guid.NewGuid());
                Directory.CreateDirectory(folder);
                try
                {
                    var second=Path.Combine(folder,"second.dst"); File.Copy(recovered.SheetSet,second);
                    var multiple=inspection with { Groups=inspection.Groups.Append(new SourceGroup("Подшивки",folder,new[]{second})).ToArray() };
                    var ambiguous=Clone(); ambiguous.SheetSet="";
                    PlanService.ReconcileSources(multiple,ambiguous);
                    if(ambiguous.SheetSet!="" || !PlanService.Validate(multiple,ambiguous,false,"").Any(e=>e.Contains("несколько подшивок"))) throw new Exception("При нескольких DST сделан произвольный выбор.");
                    ambiguous.SheetSet=second; PlanService.ReconcileSources(multiple,ambiguous);
                    if(ambiguous.SheetSet!=second) throw new Exception("Явный выбор DST потерян.");
                }
                finally {File.Delete(Path.Combine(folder,"second.dst"));Directory.Delete(folder);}
                Console.WriteLine("PASS: единственная DST восстановлена; удалённый PDF не блокирует сборку; порядок сохранён; несколько DST требуют выбора; явный выбор сохранён.");
                return 0;
            }
            if(args.Length>=3 && args[0]=="--repack-job")
            {
                ReleaseEngine.CreateEditableArchive(Path.Combine(args[1],"package","РЕД"),args[2],CancellationToken.None);
                return 0;
            }
            if(args.Length>=3 && args[0]=="--check-package-policy")
            {
                var request=JsonSerializer.Deserialize<ReleaseRequest>(File.ReadAllText(args[2]))!;
                var missing=ReleaseEngine.ValidateTransmittalAssets(args[1],request.Options);
                Console.WriteLine("Отсутствующие зависимости зарегистрированы без остановки выпуска:\n"+string.Join("\n",missing));
                return 0;
            }
            if(args.Length>=2 && args[0]=="--cad-flow")
            {
                var request=JsonSerializer.Deserialize<ReleaseRequest>(File.ReadAllText(args[1]))!;
                var inspection=WorkspaceInspector.Inspect(request.Workspace.Root,request.Workspace.Stage,request.Options.SourceFolders);
                var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ReleaseBuilder","Jobs","cad-flow-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(root);
                void Log(string message) { Console.WriteLine($"{DateTime.Now:HH:mm:ss} {message}"); File.AppendAllText(Path.Combine(root,"diagnostic.log"),message+Environment.NewLine); }
                var sources=PlanService.CadFiles(inspection,request.Options);
                using var cad=new CadBridge(Log,()=>false,args.Contains("--show-cad"));
                var pdf=Path.Combine(root,"graphics.pdf");
                var archive=Path.Combine(root,"graphics.zip");
                cad.Execute(args.Contains("--archive-only")?"PreparePublish":"Publish",pdf,request.Options.SheetSet,sources,request.Options.PdfDevice,request.Options.PlotStyle,"",root,CancellationToken.None,request.Options);
                Log("PDF: "+pdf);
                cad.Execute("PackageStandard",archive,request.Options.SheetSet,sources,request.Options.PdfDevice,request.Options.PlotStyle,"",root,CancellationToken.None,request.Options);
                Log("ZIP: "+archive);
                return 0;
            }
            if(args.Length>=3 && args[0]=="--assemble-job")
            {
                var root=Path.GetFullPath(args[1]);
                var request=JsonSerializer.Deserialize<ReleaseRequest>(File.ReadAllText(Path.Combine(root,"request.json")))!;
                var positionsIndex=Array.IndexOf(args,"--positions");
                if(positionsIndex>=0) request.Options.StampPositions=JsonSerializer.Deserialize<Dictionary<string,StampPosition>>(File.ReadAllText(args[positionsIndex+1]))!;
                var parts=request.Options.Blocks.Where(p=>p.Included).Select(p=>new PdfPart(p,Path.Combine(root,"parts",PlanService.OutputName(p,request.Options)))).ToArray();
                var count=PdfService.Assemble(parts,args[2],request.Options,request.SignalStamp || args.Contains("--signal"),request.AddVersion,request.Version,request.VersionDate,Console.WriteLine,CancellationToken.None,request.Workspace.Stage);
                Console.WriteLine("Pages="+count+" PDF="+args[2]);
                return 0;
            }
            if (args.Length>=2 && args[0]=="--cad-job")
            {
                var source=XDocument.Load(args[1]).Root!;
                var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ReleaseBuilder","Jobs","cad-diagnostic-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(root);
                var output=Path.Combine(root,"graphics.pdf");
                void Log(string message) { Console.WriteLine($"{DateTime.Now:HH:mm:ss} {message}"); File.AppendAllText(Path.Combine(root,"diagnostic.log"),message+Environment.NewLine); }
                Log("Диагностика: "+root);
                using var cad=new CadBridge(Log,()=>false,false,!args.Contains("--no-sheetset-ui"));
                var options=new ReleaseOptions { FallbackMissingPlotStyles=(bool?)source.Attribute("fallbackStyles")??false,OptionalMissingImages=(string?)source.Attribute("optionalImages")??"" };
                var result=cad.Execute((string)source.Attribute("action")!,output,(string?)source.Attribute("sheetSet")??"",source.Element("Inputs")?.Elements("File").Select(p=>p.Value)??[],
                    (string?)source.Attribute("device")??"DWG To PDF.pc3",(string?)source.Attribute("style")??"monochrome.ctb",(string?)source.Attribute("media")??"",root,CancellationToken.None,options,
                    (bool?)source.Attribute("packaged")??false,(string?)source.Attribute("packageRoot"));
                result.Save(Path.Combine(root,"result.xml")); Log("Успех: "+output);
                return 0;
            }
            if (args.Length>=2 && args[0]=="--release")
            {
                var request=JsonSerializer.Deserialize<ReleaseRequest>(File.ReadAllText(args[1]))!;
                var sourceRoot=args.Skip(2).FirstOrDefault(p=>!p.StartsWith("--"))??request.Workspace.Root;
                request=request with { Workspace=WorkspaceInspector.Inspect(sourceRoot,request.Workspace.Stage,request.Options.SourceFolders) };
                var progress=new InlineProgress();
                var engine=new ReleaseEngine();
                var release=engine.PrepareAsync(request,progress,CancellationToken.None).GetAwaiter().GetResult();
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(release.Log)!,"prepared.json"),JsonSerializer.Serialize(release,new JsonSerializerOptions{WriteIndented=true}));
                Console.WriteLine("PDF="+release.Pdf+Environment.NewLine+"ZIP="+release.Zip+Environment.NewLine+"LOG="+release.Log);
                if (args.Contains("--commit"))
                {
                    var committed=engine.CommitAsync(release,args.Contains("--keep-job")).GetAwaiter().GetResult();
                    Console.WriteLine("Saved="+release.TransferDirectory+Environment.NewLine+"Log="+committed.Log+Environment.NewLine+committed.CleanupWarning);
                }
                return 0;
            }
            Console.Error.WriteLine("--cad-job job.xml [--no-sheetset-ui] | --release request.json [root] [--commit]");
            return 2;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private sealed class InlineProgress:IProgress<ReleaseProgress>
    { public void Report(ReleaseProgress value) { if(value.Percent<0) Console.WriteLine($"{DateTime.Now:HH:mm:ss} {value.Message}"); } }
}
