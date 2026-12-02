using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.PlottingServices;
using Autodesk.AutoCAD.Publishing;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Sm = Autodesk.AutoCAD.Interop;
using Tx = ReleaseBuilder.ETransmitInterop;

[assembly: CommandClass(typeof(ReleaseBuilder.Cad2024.Commands))]
namespace ReleaseBuilder.Cad2024
{
    public sealed partial class Commands
    {
        private static string progressFile;
        private static void Trace(string message)
        {
            // Diagnostics must never interrupt plotting or escape the error handler.
            if(progressFile==null) return;
            try
            {
                using(var stream=new FileStream(progressFile,FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete))
                using(var writer=new StreamWriter(stream,Encoding.UTF8))
                    writer.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff")+" "+message);
            }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
        }
        // Publisher requires document command context (the Autodesk SDK sample uses
        // a modal command); packaging and multi-document plotting use session context.
        [CommandMethod("RBDOCUMENT6",CommandFlags.Modal)]
        public static void RunPublishJob() => RunJob();
        [CommandMethod("RBJOB4", CommandFlags.Session)]
        public static void RunJob()
        {
            var editor = AcApp.DocumentManager.MdiActiveDocument.Editor;
            var input = editor.GetString(new PromptStringOptions("\nФайл задания: ") { AllowSpaces = true });
            if (input.Status != PromptStatus.OK) return;
            var request = input.StringResult.Trim().Trim('"');
            var resultFile = request + ".result.xml";
            progressFile=request+".progress.log";
            var result = new XElement("Result", new XAttribute("success", false));
            var oldVariables = new Dictionary<string, object>();
            try
            {
                var job = XDocument.Load(request).Root;
                foreach (var variable in new[] { "FILEDIA", "CMDDIA", "BACKGROUNDPLOT" }) oldVariables[variable] = AcApp.GetSystemVariable(variable);
                AcApp.SetSystemVariable("FILEDIA", 0);
                AcApp.SetSystemVariable("CMDDIA", 0);
                AcApp.SetSystemVariable("BACKGROUNDPLOT", 0);
                var action = (string)job.Attribute("action");
                Trace("Начало операции: "+action);
                if (action == "Package") Package(job, result);
                else if (action == "PreparePublish") Publish(job, result);
                else if (action == "PackageDialog")
                {
                    AcApp.SetSystemVariable("FILEDIA",1); AcApp.SetSystemVariable("CMDDIA",1);
                    PackageDialog(job,result);
                }
                else if (action == "VerifyPackage")
                {
                    var folder=(string)job.Attribute("output");
                    foreach(var drawing in Directory.EnumerateFiles(folder,"*.dwg",SearchOption.AllDirectories)) CheckBoundCopy(drawing);
                }
                else if (action == "PlotFiles") PlotFiles(job, result);
                else if (action == "BindCopies")
                {
                    var notes=new XElement("Messages"); result.Add(notes);
                    var prepared=(string)job.Attribute("output");
                    BindPackagedDrawings(prepared,message=>notes.Add(new XElement("Message",message)));
                    foreach (var drawing in Directory.EnumerateFiles(prepared,"*.dwg",SearchOption.AllDirectories)) CheckBoundCopy(drawing);
                }
                else throw new InvalidOperationException("Неизвестная операция AutoCAD: " + action);
                result.SetAttributeValue("success", true);
                Trace("Операция завершена");
            }
            catch (System.Exception ex)
            {
                result.Add(new XElement("Error", ex.Message));
                Trace("ОШИБКА: "+ex);
                result.Add(new XElement("Details", ex.ToString()));
                editor.WriteMessage("\nВыпуск комплектов: " + ex.Message);
            }
            finally
            {
                foreach (var variable in oldVariables) { try { AcApp.SetSystemVariable(variable.Key, variable.Value); } catch { } }
                var temp = resultFile + ".tmp";
                new XDocument(result).Save(temp);
                if (File.Exists(resultFile)) File.Delete(resultFile);
                File.Move(temp, resultFile);
            }
        }

        private static T Create<T>(string progId)
        {
            var type = Type.GetTypeFromProgID(progId);
            if (type == null) throw new InvalidOperationException("AutoCAD: не зарегистрирован компонент " + progId);
            return (T)Activator.CreateInstance(type);
        }

        private static void Package(XElement job, XElement result)
        {
            var dst = (string)job.Attribute("sheetSet");
            var output = (string)job.Attribute("output");
            if (dst != "" && Path.GetExtension(dst).ToLowerInvariant() != ".dst") throw new InvalidOperationException("Для eTransmit выберите исходную подшивку .dst, а не список публикации .dsd.");
            Directory.CreateDirectory(output);
            Sm.IAcSmSheetSetMgr manager = null;
            Sm.AcSmDatabase database = null;
            Tx.ITransmittalOperation operation = null;
            Tx.ITransmittalInfo info = null;
            Tx.ITransmittalFilesGraph graph = null;
            var policy = new DependencyPolicy(job, result);
            try
            {
                result.SetAttributeValue("step", "Подключение eTransmit");
                operation = Create<Tx.ITransmittalOperation>("Transmittal.TransmittalOperation.19");
                info = operation.getTransmittalInfoInterface();
                result.SetAttributeValue("step", "Настройка eTransmit");
                info.destinationRoot = output;
                info.saveVersion = Tx.SaveDwgFormat.eNoConversion; info.preserveSubdirs = 0; info.organizedFolder = 1;
                info.defaultOverwriteValue = Tx.OverwriteResponseType.eOverwriteYesToAll;
                info.includeXrefDwg = 1; info.includeUnloadedReferences = 1;
                info.includeUnloadedXrefDwg = 1; info.includeNestedOverlayXrefDwg = 1;
                info.BindType = Tx.BindType.eBind;
                info.depathXrefs = 0;
                info.includeImageFile = 1; info.includePDFUnderlay = 1; info.includeDGNUnderlay = 1; info.includeDWFUnderlay = 1;
                info.includeDataLinkFile = 1; info.includeFontFile = 1; info.includePlotFile = 1;
                info.resetPlotter = 0; info.purgeDatabase = 0; info.createBackupFiles = 0;
                info.xrefRelativePath = 1; info.imageRelativePath = 1; info.PDFUnderlayRelativePath = 1;
                info.DGNUnderlayRelativePath = 1; info.DWFUnderlayRelativePath = 1; info.dataLinkRelativePath = 1;
                var preferences = (Sm.IAcadApplication)Autodesk.AutoCAD.ApplicationServices.Application.AcadApplication;
                var files = preferences.Preferences.Files;
                try
                {
                    info.plotConfigFilePath = files.PrinterConfigPath;
                    info.plotStyleTablePath = files.PrinterStyleSheetPath;
                    policy.AddSearchPaths(files.PrinterStyleSheetPath);
                    policy.AddSearchPaths(files.PrinterConfigPath);
                    policy.AddSearchPaths(files.SupportPath);
                }
                finally { Release(files); }
                if (dst != "")
                {
                    result.SetAttributeValue("step", "Открытие подшивки");
                    manager = Create<Sm.IAcSmSheetSetMgr>("AcSmComponents.AcSmSheetSetMgr.24");
                    database = manager.OpenDatabase(dst, false);
                    operation.archiveSheetSet(database.GetSheetSet(), 1);
                }
                else
                {
                    foreach (var input in job.Element("Inputs").Elements("File"))
                    {
                        Tx.TransmittalFile added;
                        var status = operation.addDrawingFile(input.Value, out added);
                        if (added == null || status == Tx.AddFileReturnVal.eFileNotAdded || status == Tx.AddFileReturnVal.eFileNotAddedBadArg)
                            throw new InvalidOperationException("eTransmit не добавил чертёж: " + input.Value + " (" + status + ")");
                        Release(added);
                    }
                }
                result.SetAttributeValue("step", "Чтение зависимостей подшивки");
                graph = operation.getTransmittalGraphInterface();
                var dependencies = new XElement("Dependencies");
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var missing = new List<string>();
                WalkDependency(graph.getRoot(), dependencies, seen, missing, operation, policy);
                if (missing.Count > 0) throw new InvalidOperationException("Не найдены зависимости подшивки:\n" + string.Join("\n", missing));
                var hashes = dependencies.Elements("File").Select(f=>f.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(f=>f,FileHash,StringComparer.OrdinalIgnoreCase);
                result.SetAttributeValue("step", "Формирование пакета eTransmit");
                operation.createTransmittalPackage();
                if (!Directory.EnumerateFiles(output, "*.dwg", SearchOption.AllDirectories).Any()) throw new InvalidOperationException("eTransmit не сформировал чертежи.");
                if (dst != "" && !Directory.EnumerateFiles(output, "*.dst", SearchOption.AllDirectories).Any()) throw new InvalidOperationException("eTransmit не включил файл подшивки .dst в пакет.");
                foreach (var item in hashes)
                    if (!File.Exists(item.Key) || FileHash(item.Key) != item.Value) throw new InvalidOperationException("Исходник изменился при упаковке eTransmit: " + item.Key);
                RepairPackagedDrawings(output, policy);
                result.SetAttributeValue("step", "Привязка DWG-ссылок в передаваемых копиях");
                BindPackagedDrawings(output,policy.Message);
                result.SetAttributeValue("step", "Проверка передаваемых чертежей");
                foreach (var drawing in Directory.EnumerateFiles(output, "*.dwg", SearchOption.AllDirectories)) CheckBoundCopy(drawing);
                if (dst != "")
                {
                    var packagedSets = Directory.EnumerateFiles(output, "*.dst", SearchOption.AllDirectories).Where(p => string.Equals(Path.GetFileName(p), Path.GetFileName(dst), StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (packagedSets.Length != 1) throw new InvalidOperationException("Не удалось однозначно найти передаваемую подшивку .dst.");
                    if (database!=null) { manager.Close(database); Release(database); database=null; }
                    NormalizePackagedSheetSet(packagedSets[0], output);
                    result.Add(new XElement("SheetSet", packagedSets[0]));
                }
                if (policy.Notes.Length>0) File.WriteAllLines(Path.Combine(output,"Readme_подготовка.txt"),policy.Notes,Encoding.UTF8);
                result.Add(dependencies);
                result.Add(new XElement("Report", Convert.ToString(operation.getTransmittalReport(), CultureInfo.InvariantCulture)));
            }
            finally
            {
                if (database != null) { try { manager.Close(database); } catch { } }
                Release(database); Release(graph); Release(info); Release(operation); Release(manager);
            }
        }

        private static string FileHash(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream));
        }
        private static void CheckBoundCopy(string path)
        {
            using (var db = new Database(false, true))
            {
                db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
                using (var transaction = db.TransactionManager.StartTransaction())
                {
                    var blocks = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                    foreach (ObjectId id in blocks)
                    {
                        var record = (BlockTableRecord)transaction.GetObject(id, OpenMode.ForRead);
                        if (record.IsFromExternalReference) throw new InvalidOperationException("В передаваемой копии после привязки осталась DWG-ссылка «" + record.Name + "»: " + path);
                    }
                }
            }
        }

        private static void WalkDependency(Tx.ITransmittalFile file, XElement target, HashSet<string> seen, List<string> missing, Tx.ITransmittalOperation operation, DependencyPolicy policy)
        {
            if (file == null) return;
            string path = Convert.ToString(file.sourcePath, CultureInfo.InvariantCulture) ?? "";
            if (!seen.Add(path)) return;
            if (path != "")
            {
                bool included = Convert.ToInt32(file.includeInTransmittal, CultureInfo.InvariantCulture) != 0;
                if (included)
                {
                    var resolved = ResolveDependency(path, file, policy);
                    if (resolved != null)
                    {
                        target.Add(new XElement("File", resolved));
                        if (file.fileExists == 0 && !string.Equals(path, resolved, StringComparison.OrdinalIgnoreCase))
                            AddReplacement(operation, file, resolved, policy);
                    }
                    else if (Path.GetExtension(path).Equals(".ctb", StringComparison.OrdinalIgnoreCase) && policy.FallbackStyles)
                    {
                        var fallback = ResolveDependency(policy.Style, null, policy);
                        if (fallback == null) throw new InvalidOperationException("Не найдена выбранная таблица стилей для замены: " + policy.Style);
                        AddReplacement(operation, file, fallback, policy);
                        policy.Styles[Path.GetFileName(path)] = Path.GetFileName(fallback);
                        target.Add(new XElement("File", fallback));
                        policy.Message("Стиль «" + Path.GetFileName(path) + "» заменяется на «" + Path.GetFileName(fallback) + "» в передаваемых копиях.");
                    }
                    else if (IsImage(path) && (policy.OptionalImages.Contains(Path.GetFileName(path)) || IsUnusedImage(file, path)))
                    {
                        file.includeInTransmittal = 0;
                        policy.OmittedImages.Add(Path.GetFileName(path));
                        policy.Message("Отсутствующее изображение исключено из передаваемых копий: " + path);
                    }
                    else missing.Add(path);
                }
            }
            int count = Convert.ToInt32(file.numberOfDependents, CultureInfo.InvariantCulture);
            for (int i = 0; i < count; i++) WalkDependency(file.getDependent(i), target, seen, missing, operation, policy);
        }

        private static void Publish(XElement job, XElement result)
        {
            Trace("Публикация: чтение подшивки");
            var sheetSet = (string)job.Attribute("sheetSet");
            var output = (string)job.Attribute("output");
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            var work = Path.GetDirectoryName(output);
            var dsdFile = Path.Combine(work, "publication.dsd");
            using (var data = new DsdData())
            {
                if (Path.GetExtension(sheetSet).Equals(".dsd", StringComparison.OrdinalIgnoreCase)) data.ReadDsd(sheetSet);
                else
                {
                    var manager = Create<Sm.IAcSmSheetSetMgr>("AcSmComponents.AcSmSheetSetMgr.24"); Sm.AcSmDatabase database = null;
                    var openedHere=false;
                    try
                    {
                        database = manager.FindOpenDatabase(sheetSet);
                        if(database==null) { database = manager.OpenDatabase(sheetSet, false); openedHere=true; }
                        var entries = new DsdEntryCollection();
                        ReadSheets(database.GetSheetSet().GetSheetEnumerator(), entries, Path.GetDirectoryName(sheetSet), (string)job.Attribute("packageRoot"));
                        Trace("Листов для публикации: "+entries.Count);
                        if (entries.Count == 0) throw new InvalidOperationException("В подшивке нет листов для публикации.");
                        var sourceHashes=new XElement("SourceHashes");
                        var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        sourceHashes.Add(new XElement("File",new XAttribute("path",sheetSet),new XAttribute("sha256",FileHash(sheetSet))));
                        foreach(DsdEntry entry in entries) CollectPublishSources(entry.DwgName,sourceHashes,visited);
                        result.Add(sourceHashes);
                        data.SetDsdEntryCollection(entries);
                    }
                    finally { if (openedHere && database != null) { try { manager.Close(database); } catch { } } Release(database); Release(manager); }
                }
                data.DestinationName = output;
                data.ProjectPath = Path.GetDirectoryName(sheetSet);
                data.SheetSetName = Path.GetFileNameWithoutExtension(sheetSet);
                data.SheetType = SheetType.MultiPdf;
                data.NoOfCopies = 1;
                data.LogFilePath = Path.Combine(work, "autocad-publish.log");
                data.WriteDsd(dsdFile);
                Trace("Создан DSD: "+dsdFile);
            }
            // Autodesk documents this DSD flag for unattended publication.
            var text = File.ReadAllText(dsdFile, Encoding.Default).Replace("PromptForDwfName=TRUE", "PromptForDwfName=FALSE").Replace("PromptForDWFName=TRUE", "PromptForDWFName=FALSE");
            File.WriteAllText(dsdFile, text, Encoding.Default);
            result.Add(new XElement("Dsd",dsdFile));
            result.Add(new XElement("Pdf", new XAttribute("path", output)));
        }

        private static void CollectPublishSources(string path,XElement hashes,HashSet<string> visited)
        {
            path=Path.GetFullPath(path);
            if(!visited.Add(path)) return;
            hashes.Add(new XElement("File",new XAttribute("path",path),new XAttribute("sha256",FileHash(path))));
            foreach(var reference in ReadCopyReferences(path))
            {
                var target=Path.IsPathRooted(reference.Path)?reference.Path:Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path),reference.Path));
                if(File.Exists(target)) CollectPublishSources(target,hashes,visited);
                else if(reference.Count>0) throw new FileNotFoundException("Не найдена DWG-ссылка печатаемого чертежа",target);
            }
        }

        // AutoCAD 2024's sheet-set context-menu entry (void transmitSheetSet(IAcSmSheetSet*)).
        [DllImport("aceTransmitui.arx",EntryPoint="?transmitSheetSet@@YAXPEAUIAcSmSheetSet@@@Z",CallingConvention=CallingConvention.Cdecl)]
        private static extern void TransmitSheetSet(IntPtr sheetSet);
        private static void PackageDialog(XElement job,XElement result)
        {
            SystemObjects.DynamicLinker.LoadModule("aceTransmitui.arx",false,false);
            var manager=Create<Sm.IAcSmSheetSetMgr>("AcSmComponents.AcSmSheetSetMgr.24");
            var original=(string)job.Attribute("sheetSet");
            var copyFolder=Path.Combine(Path.GetDirectoryName((string)job.Attribute("output")),"transmittal-sheetset");
            Directory.CreateDirectory(copyFolder);
            var copy=Path.Combine(copyFolder,Path.GetFileName(original));
            var sourceHash=FileHash(original);
            File.Copy(original,copy,false);
            var opened=manager.FindOpenDatabase(original);
            if(opened!=null) {manager.Close(opened);Release(opened);}
            var db=manager.OpenDatabase(copy,false);
            if(!string.Equals(Path.GetFullPath(db.GetFileName()),Path.GetFullPath(copy),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Не удалось отделить временную подшивку для формирования архива.");
            db.LockDb(db);
            try
            {
                MakeArchiveReferencesAbsolute(db.GetSheetSet().GetSheetEnumerator(),Path.GetDirectoryName(original));
                var alternate=db.GetSheetSet().GetAltPageSetups();
                if(alternate!=null) {MakeArchiveReferenceAbsolute(alternate,Path.GetDirectoryName(original));Release(alternate);}
                db.UnlockDb(db,true);
            }
            catch {db.UnlockDb(db,false);throw;}
            var sheets=db.GetSheetSet();
            var pointer=Marshal.GetComInterfaceForObject(sheets,typeof(Sm.IAcSmSheetSet));
            try
            {
                Trace("Открытие штатного диалога формирования всей подшивки");
                TransmitSheetSet(pointer);
                if(FileHash(original)!=sourceHash) throw new InvalidOperationException("Исходная подшивка изменилась при формировании архива.");
                var output=(string)job.Attribute("output");
                result.Add(new XElement("Archive",new XAttribute("path",output)));
            }
            finally {Marshal.Release(pointer);Release(sheets);try{manager.Close(db);}catch{} Release(db);Release(manager);}
        }

        private static void MakeArchiveReferenceAbsolute(Sm.IAcSmFileReference reference,string originalFolder)
        {
            var path=reference.GetFileName();
            if(!string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path)) reference.SetFileName(Path.GetFullPath(Path.Combine(originalFolder,path)));
        }
        private static void MakeArchiveReferencesAbsolute(Sm.IAcSmEnumComponent iterator,string originalFolder)
        {
            Sm.IAcSmComponent item;
            while((item=iterator.Next())!=null)
            {
                if(item.GetTypeName()=="AcSmSubset") MakeArchiveReferencesAbsolute(((Sm.IAcSmSubset)item).GetSheetEnumerator(),originalFolder);
                else if(item.GetTypeName()=="AcSmSheet") MakeArchiveReferenceAbsolute(((Sm.IAcSmSheet)item).GetLayout(),originalFolder);
            }
        }

        private static void ReadSheets(Sm.IAcSmEnumComponent iterator, DsdEntryCollection entries, string basePath, string packageRoot = null)
        {
            Sm.IAcSmComponent item;
            while ((item = iterator.Next()) != null)
            {
                string type = item.GetTypeName();
                if (type == "AcSmSubset") ReadSheets(((Sm.IAcSmSubset)item).GetSheetEnumerator(), entries, basePath, packageRoot);
                else if (type == "AcSmSheet")
                {
                    var sheet = (Sm.IAcSmSheet)item;
                    if (sheet.GetDoNotPlot()) continue;
                    var layout = sheet.GetLayout();
                    string file;
                    if (!string.IsNullOrEmpty(packageRoot)) file=PackagedDrawing(layout.GetFileName(),basePath,packageRoot);
                    else
                    {
                        file = layout.ResolveFileName();
                        if (string.IsNullOrWhiteSpace(file)) file = layout.GetFileName();
                        if (!Path.IsPathRooted(file)) file = Path.GetFullPath(Path.Combine(basePath, file));
                    }
                    if (!File.Exists(file)) throw new FileNotFoundException("Чертёж из подшивки не найден", file);
                    entries.Add(new DsdEntry { DwgName = file, Layout = layout.GetName(), Title = sheet.GetName(), Nps = "", NpsSourceDwg = "" });
                }
            }
        }

        private static void PlotFiles(XElement job, XElement result)
        {
            var directory = (string)job.Attribute("output"); Directory.CreateDirectory(directory);
            var pdfs = new XElement("Pdfs");
            foreach (var fileElement in job.Element("Inputs").Elements("File"))
            {
                string file = fileElement.Value;
                Document document = AcApp.DocumentManager.Open(file, true);
                try
                {
                    AcApp.DocumentManager.MdiActiveDocument = document;
                    using (document.LockDocument())
                    {
                        var db = document.Database;
                        List<string> layouts;
                        using (var transaction = db.TransactionManager.StartTransaction())
                        {
                            var dictionary = (DBDictionary)transaction.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                            layouts = dictionary.Cast<DBDictionaryEntry>().Select(entry => (Layout)transaction.GetObject(entry.Value, OpenMode.ForRead))
                                .Where(layout => !layout.ModelType && HasDrawableLayout(layout, transaction)).OrderBy(layout => layout.TabOrder).Select(layout => layout.LayoutName).ToList();
                            if (layouts.Count == 0) layouts.Add("Model");
                            MakeTrueColorsMonochrome(db, transaction);
                            transaction.Commit();
                        }
                        for (var index = 0; index < layouts.Count; index++)
                        {
                            var suffix = layouts.Count == 1 ? "" : "_" + (index + 1).ToString("00");
                            var output = Path.Combine(directory, Path.GetFileNameWithoutExtension(file) + suffix + ".pdf");
                            PlotLayout(document, layouts[index], output, job);
                            pdfs.Add(new XElement("Pdf", new XAttribute("path", output), new XAttribute("source", file), new XAttribute("layout", layouts[index])));
                        }
                    }
                }
                finally { document.CloseAndDiscard(); }
            }
            result.Add(pdfs);
        }

        private static bool HasDrawableLayout(Layout layout, Transaction transaction)
        {
            var record = (BlockTableRecord)transaction.GetObject(layout.BlockTableRecordId, OpenMode.ForRead);
            foreach (ObjectId id in record)
            {
                var entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                var viewport = entity as Viewport;
                if (entity != null && (viewport == null || viewport.Number > 1)) return true;
            }
            return false;
        }

        private static void MakeTrueColorsMonochrome(Database db, Transaction transaction)
        {
            // Changes are in this temporary AutoCAD session only; every source is discarded.
            var layers = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            foreach (ObjectId id in layers)
            {
                var layer = (LayerTableRecord)transaction.GetObject(id, OpenMode.ForRead);
                if (layer.IsLocked || layer.Color.IsByColor)
                {
                    layer.UpgradeOpen(); layer.IsLocked = false;
                    if (layer.Color.IsByColor) layer.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 7);
                }
            }
            var blocks = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
            foreach (ObjectId blockId in blocks)
            {
                var block = (BlockTableRecord)transaction.GetObject(blockId, OpenMode.ForRead);
                if (block.IsFromExternalReference) continue;
                foreach (ObjectId id in block)
                {
                    var entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null || !entity.Color.IsByColor) continue;
                    entity.UpgradeOpen(); entity.ColorIndex = 7;
                }
            }
        }

        private static Extents2d Frame(Database db, Transaction transaction)
        {
            var table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
            var model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            Extents2d? chosen = null; double area = 0;
            foreach (ObjectId id in model)
            {
                var polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                if (polyline == null || !polyline.Closed || polyline.NumberOfVertices < 4 || polyline.NumberOfVertices > 5) continue;
                var bounds = polyline.GeometricExtents;
                double width = bounds.MaxPoint.X - bounds.MinPoint.X, height = bounds.MaxPoint.Y - bounds.MinPoint.Y;
                if (width < 180 || height < 180 || width > 6000 || height > 6000 || width * height <= area) continue;
                bool rectangle = true;
                for (var i = 0; i < polyline.NumberOfVertices; i++)
                {
                    var point = polyline.GetPoint2dAt(i);
                    if (Math.Min(Math.Abs(point.X - bounds.MinPoint.X), Math.Abs(point.X - bounds.MaxPoint.X)) > 0.2 || Math.Min(Math.Abs(point.Y - bounds.MinPoint.Y), Math.Abs(point.Y - bounds.MaxPoint.Y)) > 0.2) rectangle = false;
                }
                if (!rectangle) continue;
                chosen = new Extents2d(bounds.MinPoint.X, bounds.MinPoint.Y, bounds.MaxPoint.X, bounds.MaxPoint.Y); area = width * height;
            }
            if (chosen.HasValue) return chosen.Value;
            throw new InvalidOperationException("Не удалось однозначно найти прямоугольную рамку листа в модели. Добавьте внешнюю рамку в экспорт или используйте готовый PDF графики.");
        }

        private static void PlotLayout(Document doc, string name, string output, XElement job)
        {
            var db = doc.Database;
            LayoutManager.Current.CurrentLayout = name;
            using (var transaction = db.TransactionManager.StartTransaction())
            {
                var layoutId = LayoutManager.Current.GetLayoutId(name);
                var layout = (Layout)transaction.GetObject(layoutId, OpenMode.ForRead);
                using (var settings = new PlotSettings(layout.ModelType))
                {
                    settings.CopyFrom(layout);
                    var validator = PlotSettingsValidator.Current;
                    validator.SetPlotConfigurationName(settings, (string)job.Attribute("device") ?? "DWG To PDF.pc3", null);
                    validator.RefreshLists(settings);
                    validator.SetPlotPaperUnits(settings, PlotPaperUnit.Millimeters);
                    var style = (string)job.Attribute("style") ?? "monochrome.ctb";
                    if (db.PlotStyleMode) validator.SetCurrentStyleSheet(settings, style);
                    else throw new InvalidOperationException("Чертёж использует STB. Для автоматической монохромной печати подготовьте CTB-версию или готовый PDF.");
                    settings.PlotPlotStyles = true; settings.PrintLineweights = true;
                    if (layout.ModelType)
                    {
                        var frame = Frame(db, transaction);
                        var width = frame.MaxPoint.X - frame.MinPoint.X; var height = frame.MaxPoint.Y - frame.MinPoint.Y;
                        var media = (string)job.Attribute("media");
                        bool rotate = false;
                        if (string.IsNullOrWhiteSpace(media))
                        {
                            double best = double.MaxValue; string bestName = null;
                            foreach (string candidate in validator.GetCanonicalMediaNameList(settings))
                            {
                                try
                                {
                                    validator.SetCanonicalMediaName(settings, candidate);
                                    var size = settings.PlotPaperSize;
                                    var plain = Math.Abs(size.X - width) + Math.Abs(size.Y - height);
                                    var turned = Math.Abs(size.Y - width) + Math.Abs(size.X - height);
                                    var score = Math.Min(plain, turned);
                                    if (candidate.IndexOf("bleed", StringComparison.OrdinalIgnoreCase) < 0) score += 0.1;
                                    if (score < best) { best = score; bestName = candidate; rotate = turned < plain; }
                                }
                                catch (Autodesk.AutoCAD.Runtime.Exception) { }
                            }
                            if (bestName == null || best > 4) throw new InvalidOperationException("В PDF-плоттере нет формата " + width.ToString("0.##", CultureInfo.InvariantCulture) + " × " + height.ToString("0.##", CultureInfo.InvariantCulture) + " мм. Добавьте этот формат в PC3 или используйте готовый PDF графики.");
                            media = bestName;
                        }
                        validator.SetCanonicalMediaName(settings, media);
                        var paper = settings.PlotPaperSize;
                        if (!string.IsNullOrWhiteSpace((string)job.Attribute("media"))) rotate = Math.Abs(paper.Y - width) + Math.Abs(paper.X - height) < Math.Abs(paper.X - width) + Math.Abs(paper.Y - height);
                        validator.SetPlotRotation(settings, rotate ? PlotRotation.Degrees090 : PlotRotation.Degrees000);
                        validator.SetPlotType(settings, Autodesk.AutoCAD.DatabaseServices.PlotType.Window);
                        validator.SetPlotWindowArea(settings, frame);
                        validator.SetUseStandardScale(settings, false);
                        validator.SetCustomPrintScale(settings, new CustomScale(1, 1));
                        validator.SetPlotCentered(settings, true);
                    }
                    var info = new PlotInfo { Layout = layoutId, OverrideSettings = settings };
                    using (var infoValidator = new PlotInfoValidator())
                    {
                        infoValidator.MediaMatchingPolicy = MatchingPolicy.MatchEnabled; infoValidator.Validate(info);
                    }
                    if (PlotFactory.ProcessPlotState != ProcessPlotState.NotPlotting) throw new InvalidOperationException("AutoCAD уже выполняет другую печать.");
                    using (var engine = PlotFactory.CreatePublishEngine())
                    using (var page = new PlotPageInfo())
                    {
                        engine.BeginPlot(null, null); engine.BeginDocument(info, doc.Name, null, 1, true, output);
                        engine.BeginPage(page, info, true, null); engine.BeginGenerateGraphics(null); engine.EndGenerateGraphics(null);
                        engine.EndPage(null); engine.EndDocument(null); engine.EndPlot(null);
                    }
                }
            }
            if (!File.Exists(output)) throw new InvalidOperationException("Не создан PDF листа " + name);
        }
        private static void Release(object value) { if (value != null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }
    }
}
