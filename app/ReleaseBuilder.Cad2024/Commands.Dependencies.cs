using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Sm = Autodesk.AutoCAD.Interop;
using Tx = ReleaseBuilder.ETransmitInterop;

namespace ReleaseBuilder.Cad2024
{
    public sealed partial class Commands
    {
        private sealed class DependencyPolicy
        {
            public readonly bool FallbackStyles;
            public readonly string Style;
            public readonly HashSet<string> OptionalImages;
            public readonly HashSet<string> OmittedImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string,string> Styles = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> SearchPaths = new List<string>();
            public readonly List<AssetReplacement> Replacements = new List<AssetReplacement>();
            private readonly XElement messages;
            public string[] Notes => messages.Elements("Message").Select(m=>m.Value).ToArray();
            public DependencyPolicy(XElement job, XElement result)
            {
                FallbackStyles = string.Equals((string)job.Attribute("fallbackStyles"),"true",StringComparison.OrdinalIgnoreCase);
                Style = (string)job.Attribute("style") ?? "monochrome.ctb";
                OptionalImages = new HashSet<string>(((string)job.Attribute("optionalImages") ?? "").Split(new[]{';','\r','\n'},StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()),StringComparer.OrdinalIgnoreCase);
                messages = new XElement("Messages"); result.Add(messages);
                var dst = (string)job.Attribute("sheetSet");
                if (!string.IsNullOrEmpty(dst)) AddSearchPaths(Path.GetDirectoryName(dst));
                foreach (var input in job.Element("Inputs").Elements("File")) AddSearchPaths(Path.GetDirectoryName(input.Value));
            }
            public void AddSearchPaths(string paths)
            {
                if (paths == null) return;
                foreach (var path in paths.Split(';').Select(p=>p.Trim().Trim('"')).Where(Directory.Exists))
                    if (!SearchPaths.Contains(path,StringComparer.OrdinalIgnoreCase)) SearchPaths.Add(path);
            }
            public void Message(string message) { messages.Add(new XElement("Message", message)); }
        }
        private sealed class AssetReplacement
        {
            public string Original;
            public string Source;
            public Tx.ITransmittalFile Added;
            public string Packaged;
        }
        private static bool IsImage(string path) => new[]{".png",".jpg",".jpeg",".tif",".tiff",".bmp",".gif"}.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);

        private static string ResolveDependency(string path, Tx.ITransmittalFile file, DependencyPolicy policy)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (Path.IsPathRooted(path) && File.Exists(path)) return Path.GetFullPath(path);
            var bases = new List<string>();
            if (file != null)
            {
                for (int i=0; i<file.numberOfDependees; i++)
                {
                    var parent = file.getDependee(i);
                    var parentPath = parent.sourcePath;
                    if (Path.IsPathRooted(parentPath)) bases.Add(Path.GetDirectoryName(parentPath));
                }
            }
            bases.AddRange(policy.SearchPaths);
            foreach (var folder in bases.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var candidate = Path.Combine(folder,Path.IsPathRooted(path)?Path.GetFileName(path):path);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            try
            {
                var found = HostApplicationServices.Current.FindFile(path,HostApplicationServices.WorkingDatabase,FindFileHint.Default);
                if (File.Exists(found)) return Path.GetFullPath(found);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception) { }
            return null;
        }
        private static void AddReplacement(Tx.ITransmittalOperation operation, Tx.ITransmittalFile original, string source, DependencyPolicy policy)
        {
            Tx.TransmittalFile added;
            original.includeInTransmittal = 0;
            var status = operation.addFile(source,null,0,out added);
            if (added == null || status == Tx.AddFileReturnVal.eFileNotAdded || status == Tx.AddFileReturnVal.eFileNotAddedBadArg)
                throw new InvalidOperationException("Не удалось включить восстановленную зависимость в eTransmit: " + source);
            added.includeInTransmittal = 1;
            policy.Replacements.Add(new AssetReplacement { Original=original.sourcePath,Source=source,Added=added });
            if (Path.GetExtension(original.sourcePath).Equals(".ctb",StringComparison.OrdinalIgnoreCase))
                policy.Styles[Path.GetFileName(original.sourcePath)] = Path.GetFileName(source);
        }
        private static bool IsUnusedImage(Tx.ITransmittalFile file, string image)
        {
            bool found = false;
            for (int i=0; i<file.numberOfDependees; i++)
            {
                var path = file.getDependee(i).sourcePath;
                if (!Path.GetExtension(path).Equals(".dwg",StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return false;
                using (var db = new Database(false,true))
                {
                    db.ReadDwgFile(path,FileOpenMode.OpenForReadAndAllShare,true,null);
                    using (var transaction = db.TransactionManager.StartTransaction())
                    {
                        var imageId = RasterImageDef.GetImageDictionary(db);
                        if (imageId.IsNull) continue;
                        var images = (DBDictionary)transaction.GetObject(imageId,OpenMode.ForRead);
                        foreach (DBDictionaryEntry entry in images)
                        {
                            var definition = transaction.GetObject(entry.Value,OpenMode.ForRead) as RasterImageDef;
                            if (definition == null || !string.Equals(Path.GetFileName(definition.SourceFileName),Path.GetFileName(image),StringComparison.OrdinalIgnoreCase)) continue;
                            found = true; bool locked;
                            if (definition.GetEntityCount(out locked) > 0) return false;
                        }
                    }
                }
            }
            return found;
        }
        private static void RepairPackagedDrawings(string package, DependencyPolicy policy)
        {
            foreach (var asset in policy.Replacements)
            {
                asset.Packaged = asset.Added.fullPathForTarget;
                if (string.IsNullOrEmpty(asset.Packaged) || !IsInsidePackage(asset.Packaged,package) || !File.Exists(asset.Packaged))
                {
                    var candidates = Directory.EnumerateFiles(package,"*",SearchOption.AllDirectories)
                        .Where(p=>string.Equals(Path.GetFileName(p),Path.GetFileName(asset.Source),StringComparison.OrdinalIgnoreCase) && FileHash(p)==FileHash(asset.Source)).ToArray();
                    if (candidates.Length == 0) throw new InvalidOperationException("В пакете не найдена восстановленная зависимость: " + asset.Source);
                    asset.Packaged = candidates[0];
                }
            }
            if (policy.Styles.Count==0 && policy.OmittedImages.Count==0 && policy.Replacements.Count==0) return;
            foreach (var path in Directory.EnumerateFiles(package,"*.dwg",SearchOption.AllDirectories).ToArray())
            {
                if (!IsInsidePackage(path,package)) throw new InvalidOperationException("Путь копии DWG оказался вне папки подготовки.");
                bool changed = false;
                var temp = Path.Combine(Path.GetDirectoryName(path),".releasebuilder-"+Guid.NewGuid().ToString("N")+".dwg");
                try
                {
                    using (var db = new Database(false,true))
                    {
                        db.ReadDwgFile(path,FileOpenMode.OpenForReadAndAllShare,true,null); db.CloseInput(true);
                        var version = db.OriginalFileVersion;
                        using (var transaction = db.TransactionManager.StartTransaction())
                        {
                            var layouts = (DBDictionary)transaction.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
                            foreach (DBDictionaryEntry entry in layouts)
                            {
                                var layout = (Layout)transaction.GetObject(entry.Value,OpenMode.ForRead);
                                changed=ReplaceMissingStyle(layout,policy) || changed;
                            }
                            var pageSetups=(DBDictionary)transaction.GetObject(db.PlotSettingsDictionaryId,OpenMode.ForRead);
                            foreach (DBDictionaryEntry entry in pageSetups)
                            {
                                var settings=transaction.GetObject(entry.Value,OpenMode.ForRead) as PlotSettings;
                                if (settings!=null) changed=ReplaceMissingStyle(settings,policy) || changed;
                            }
                            var omittedDefinitions = new HashSet<ObjectId>();
                            var imageDictId = RasterImageDef.GetImageDictionary(db);
                            if (!imageDictId.IsNull)
                            {
                                var imageDict = (DBDictionary)transaction.GetObject(imageDictId,OpenMode.ForRead);
                                foreach (DBDictionaryEntry entry in imageDict)
                                {
                                    var definition = transaction.GetObject(entry.Value,OpenMode.ForRead) as RasterImageDef;
                                    if (definition==null) continue;
                                    var name=Path.GetFileName(definition.SourceFileName);
                                    var imagePath=definition.SourceFileName;
                                    var imageExists=File.Exists(Path.IsPathRooted(imagePath)?imagePath:Path.Combine(Path.GetDirectoryName(path),imagePath));
                                    if (policy.OmittedImages.Contains(name) && !imageExists) omittedDefinitions.Add(entry.Value);
                                    else
                                    {
                                        var replacement = policy.Replacements.FirstOrDefault(a=>IsImage(a.Original) && string.Equals(Path.GetFileName(a.Original),name,StringComparison.OrdinalIgnoreCase));
                                        if (replacement==null) continue;
                                        definition.UpgradeOpen(); definition.SourceFileName=RelativeFile(Path.GetDirectoryName(path),replacement.Packaged); changed=true;
                                    }
                                }
                            }
                            if (omittedDefinitions.Count>0)
                            {
                                var blocks = (BlockTable)transaction.GetObject(db.BlockTableId,OpenMode.ForRead);
                                foreach (ObjectId blockId in blocks)
                                {
                                    var block=(BlockTableRecord)transaction.GetObject(blockId,OpenMode.ForRead);
                                    foreach (ObjectId id in block)
                                    {
                                        var image=transaction.GetObject(id,OpenMode.ForRead) as RasterImage;
                                        if (image==null || !omittedDefinitions.Contains(image.ImageDefId)) continue;
                                        image=(RasterImage)transaction.GetObject(id,OpenMode.ForWrite,false,true); image.Erase(); changed=true;
                                    }
                                }
                                foreach (var id in omittedDefinitions)
                                { var definition=transaction.GetObject(id,OpenMode.ForWrite); definition.Erase(); changed=true; }
                            }
                            transaction.Commit();
                        }
                        if (changed) db.SaveAs(temp,version);
                    }
                    if (changed) { File.Copy(temp,path,true); policy.Message("Подготовлена передаваемая копия: " + Path.GetFileName(path)); }
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }
        private static bool ReplaceMissingStyle(PlotSettings settings,DependencyPolicy policy)
        {
            string replacement;
            if (!policy.Styles.TryGetValue(Path.GetFileName(settings.CurrentStyleSheet ?? ""),out replacement)) return false;
            settings.UpgradeOpen(); PlotSettingsValidator.Current.RefreshLists(settings);
            PlotSettingsValidator.Current.SetCurrentStyleSheet(settings,replacement);
            return true;
        }
        private static string RelativeFile(string folder,string file) => Uri.UnescapeDataString(new Uri(folder.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar).MakeRelativeUri(new Uri(Path.GetFullPath(file))).ToString()).Replace('/','\\');
        private static bool IsInsidePackage(string file,string root) => Path.GetFullPath(file).StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
        private static string PackagedDrawing(string raw,string sheetSetFolder,string package)
        {
            if (!Path.IsPathRooted(raw))
            {
                var relative=Path.GetFullPath(Path.Combine(sheetSetFolder,raw));
                if (IsInsidePackage(relative,package) && File.Exists(relative)) return relative;
            }
            var candidates=Directory.EnumerateFiles(package,"*.dwg",SearchOption.AllDirectories).Where(p=>string.Equals(Path.GetFileName(p),Path.GetFileName(raw),StringComparison.OrdinalIgnoreCase)).ToArray();
            if (candidates.Length!=1) throw new InvalidOperationException("Нельзя однозначно сопоставить лист подшивки с передаваемым DWG: " + raw);
            return candidates[0];
        }
        private static void NormalizePackagedSheetSet(string sheetSet,string package)
        {
            if (!IsInsidePackage(sheetSet,package)) throw new InvalidOperationException("Подшивка для изменения путей должна быть в папке подготовки.");
            var manager=Create<Sm.IAcSmSheetSetMgr>("AcSmComponents.AcSmSheetSetMgr.24"); Sm.AcSmDatabase database=null; bool locked=false;
            try
            {
                database=manager.OpenDatabase(sheetSet,false);
                if (!string.Equals(Path.GetFullPath(database.GetFileName()),Path.GetFullPath(sheetSet),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Не удалось открыть копию подшивки отдельно от исходной.");
                database.LockDb(database); locked=true;
                NormalizeSheetReferences(database.GetSheetSet().GetSheetEnumerator(),Path.GetDirectoryName(sheetSet),package);
                database.UnlockDb(database,true); locked=false;
            }
            finally
            {
                if (locked) { try { database.UnlockDb(database,false); } catch { } }
                if (database!=null) { try { manager.Close(database); } catch { } }
                Release(database); Release(manager);
            }
        }
        private static void NormalizeSheetReferences(Sm.IAcSmEnumComponent iterator,string folder,string package)
        {
            Sm.IAcSmComponent item;
            while ((item=iterator.Next())!=null)
            {
                if (item.GetTypeName()=="AcSmSubset") NormalizeSheetReferences(((Sm.IAcSmSubset)item).GetSheetEnumerator(),folder,package);
                else if (item.GetTypeName()=="AcSmSheet")
                {
                    var sheet=(Sm.IAcSmSheet)item; if (sheet.GetDoNotPlot()) continue;
                    var layout=sheet.GetLayout(); layout.SetFileName(RelativeFile(folder,PackagedDrawing(layout.GetFileName(),folder,package)));
                }
            }
        }
    }
}
