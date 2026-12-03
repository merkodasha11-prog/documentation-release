using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Autodesk.AutoCAD.DatabaseServices;

namespace ReleaseBuilder.Cad2024
{
    public sealed partial class Commands
    {
        private sealed class CopyReference
        {
            public string Path;
            public string Name;
            public int Count;
        }
        private static void BindPackagedDrawings(string package,Action<string> message,XElement result)
        {
            var jobs=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ReleaseBuilder","Jobs");
            if (!Directory.Exists(package) || !IsInsidePackage(package,jobs))
                throw new InvalidOperationException("Привязка DWG разрешена только для подготовленных копий в папке заданий приложения.");
            var complete=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visiting=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var drawing in Directory.EnumerateFiles(package,"*.dwg",SearchOption.AllDirectories).ToArray())
                BindCopyTree(drawing,package,complete,visiting,message,result);
        }
        private static void StripMissingPackagedReferences(string package,XElement result)
        {
            var jobs=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ReleaseBuilder","Jobs");
            if(!Directory.Exists(package)||!IsInsidePackage(package,jobs))
                throw new InvalidOperationException("Изменение DWG-ссылок разрешено только в подготовленных копиях задания.");
            foreach(var drawing in Directory.EnumerateFiles(package,"*.dwg",SearchOption.AllDirectories).ToArray())
                if(ReadCopyReferences(drawing).Any(r=>TryPackagedDrawing(r.Path,Path.GetDirectoryName(drawing),package)==null))
                    BindOneCopy(drawing,package,Trace,result,false);
        }
        private static List<CopyReference> ReadCopyReferences(string path)
        {
            using (var db=new Database(false,true))
            {
                db.ReadDwgFile(path,FileOpenMode.OpenForReadAndAllShare,true,null); db.CloseInput(true);
                return ReadCopyReferences(db);
            }
        }
        private static List<CopyReference> ReadCopyReferences(Database db)
        {
            var references=new List<CopyReference>();
            using (var transaction=db.TransactionManager.StartTransaction())
            {
                var table=(BlockTable)transaction.GetObject(db.BlockTableId,OpenMode.ForRead);
                foreach (ObjectId id in table)
                {
                    var record=(BlockTableRecord)transaction.GetObject(id,OpenMode.ForRead);
                    if (record.IsFromExternalReference && !record.IsDependent)
                        references.Add(new CopyReference { Path=record.PathName, Name=record.Name,Count=record.GetBlockReferenceIds(true,true).Count });
                }
            }
            return references;
        }
        private static void BindCopyTree(string path,string package,HashSet<string> complete,HashSet<string> visiting,Action<string> message,XElement result)
        {
            path=Path.GetFullPath(path);
            if (!IsInsidePackage(path,package)) throw new InvalidOperationException("Ссылка оказалась вне подготовленного пакета: " + path);
            if (complete.Contains(path)) return;
            if (visiting.Count>=32 || !visiting.Add(path))
                throw new InvalidOperationException("В DWG обнаружена циклическая или слишком глубокая цепочка ссылок: " + path);
            try
            {
                var references=ReadCopyReferences(path);
                foreach (var reference in references.Where(r=>r.Count>0))
                {
                    var target=TryPackagedDrawing(reference.Path,Path.GetDirectoryName(path),package);
                    if(target!=null) BindCopyTree(target,package,complete,visiting,message,result);
                    else MissingReference(result,ReferencePath(reference.Path,Path.GetDirectoryName(path)),path);
                }
                if (references.Count>0) BindOneCopy(path,package,message,result);
                complete.Add(path);
            }
            finally { visiting.Remove(path); }
        }
        private static void BindOneCopy(string path,string package,Action<string> message,XElement result,bool bindExisting=true)
        {
            if (!IsInsidePackage(path,package)) throw new InvalidOperationException("Нельзя изменять DWG вне папки подготовленных копий.");
            var temp=Path.Combine(Path.GetDirectoryName(path),".releasebuilder-bind-"+Guid.NewGuid().ToString("N")+".dwg");
            var originalWorking=HostApplicationServices.WorkingDatabase;
            try
            {
                using (var db=new Database(false,true))
                {
                    db.ReadDwgFile(path,FileOpenMode.OpenForReadAndAllShare,true,null); db.CloseInput(true);
                    HostApplicationServices.WorkingDatabase=db;
                    var version=db.OriginalFileVersion;
                    var bind=new ObjectIdCollection();
                    var unused=new ObjectIdCollection();
                    var names=new List<string>();
                    using (var transaction=db.TransactionManager.StartTransaction())
                    {
                        var table=(BlockTable)transaction.GetObject(db.BlockTableId,OpenMode.ForRead);
                        foreach (ObjectId id in table)
                        {
                            var record=(BlockTableRecord)transaction.GetObject(id,OpenMode.ForRead);
                            if (!record.IsFromExternalReference || record.IsDependent) continue;
                            var target=TryPackagedDrawing(record.PathName,Path.GetDirectoryName(path),package);
                            if(target==null)
                            {
                                MissingReference(result,ReferencePath(record.PathName,Path.GetDirectoryName(path)),path);
                                unused.Add(id);
                                message("В передаваемой копии пропущена отсутствующая DWG-ссылка: "+record.PathName);
                                continue;
                            }
                            if(!bindExisting) continue;
                            var instances=record.GetBlockReferenceIds(true,true);
                            if (instances.Count==0) { unused.Add(id); continue; }
                            // Keep explicitly unloaded content invisible after binding its copy.
                            if (record.IsUnloaded || record.XrefStatus==XrefStatus.Unloaded)
                            {
                                foreach (ObjectId instanceId in instances)
                                {
                                    var instance=transaction.GetObject(instanceId,OpenMode.ForWrite,false,true) as BlockReference;
                                    if (instance!=null) instance.Visible=false;
                                }
                                message("Выгруженная ссылка будет встроена с сохранением невидимости: " + record.Name);
                            }
                            record.UpgradeOpen(); record.PathName=target;
                            bind.Add(id); names.Add(record.Name);
                        }
                        transaction.Commit();
                    }
                    foreach (ObjectId id in unused) db.DetachXref(id);
                    if (unused.Count>0) message("Из копии удалены определения пропущенных или неиспользуемых DWG-ссылок: " + Path.GetFileName(path));
                    if (bind.Count>0)
                    {
                        db.ResolveXrefs(false,false);
                        db.ReloadXrefs(bind);
                        using (var transaction=db.TransactionManager.StartTransaction())
                        {
                            foreach (ObjectId id in bind)
                            {
                                var record=(BlockTableRecord)transaction.GetObject(id,OpenMode.ForRead);
                                if (record.XrefStatus!=XrefStatus.Resolved)
                                    throw new InvalidOperationException("Не удалось загрузить ссылку из подготовленного пакета: «"+record.Name+"», состояние "+record.XrefStatus);
                            }
                        }
                        db.BindXrefs(bind,false);
                        foreach (var name in names) message("Встроена DWG-ссылка «"+name+"» в копию «"+Path.GetFileName(path)+"».");
                    }
                    if(bindExisting) using (var transaction=db.TransactionManager.StartTransaction())
                    {
                        var table=(BlockTable)transaction.GetObject(db.BlockTableId,OpenMode.ForRead);
                        foreach (ObjectId id in table)
                        {
                            var record=(BlockTableRecord)transaction.GetObject(id,OpenMode.ForRead);
                            if (record.IsFromExternalReference) throw new InvalidOperationException("Не завершена привязка ссылки «"+record.Name+"» в "+Path.GetFileName(path));
                        }
                    }
                    db.SaveAs(temp,version);
                    HostApplicationServices.WorkingDatabase=originalWorking;
                }
                File.Copy(temp,path,true);
            }
            finally
            {
                HostApplicationServices.WorkingDatabase=originalWorking;
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
