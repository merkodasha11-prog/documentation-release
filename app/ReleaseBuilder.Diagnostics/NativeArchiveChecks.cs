using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ReleaseBuilder.Engine;

internal static class NativeArchiveChecks
{
    private const string Folder="03_Редактируемый формат";
    private static string Hash(ZipArchiveEntry entry) {using var stream=entry.Open();return Convert.ToHexString(SHA256.HashData(stream));}
    private static void Copy(ZipArchiveEntry source,ZipArchive destination)
    {
        var entry=destination.CreateEntry(source.FullName,CompressionLevel.Optimal);entry.LastWriteTime=source.LastWriteTime;entry.ExternalAttributes=source.ExternalAttributes;
        using var input=source.Open();using var output=entry.Open();input.CopyTo(output);
    }
    internal static void Run(string? realArchive=null,string? outputDirectory=null)
    {
        var root=Path.GetFullPath(outputDirectory ?? Path.Combine(Path.GetTempPath(),"ReleaseBuilder-native-archive-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);var count=0;
        void Require(bool test,string message){count++;if(!test)throw new InvalidOperationException(message+" Fixtures: "+root);}
        void Zip(string path,params (string Name,string Text)[] entries)
        {
            using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
            foreach(var item in entries){var entry=zip.CreateEntry(item.Name);if(item.Name.EndsWith('/'))continue;using var writer=new StreamWriter(entry.Open());writer.Write(item.Text);}
        }
        var original=Path.Combine(root,"native.zip");
        Zip(original,("03_редактируемый формат/01_Ситуационный план.dwg","drawing1"),
            ("03_редактируемый формат/02_Конструкция.dwg","drawing2"),("03_редактируемый формат/03_Узлы.dwg","drawing3"),
            ("Проект.dst","original sheet set"),("PlotCfgs/monochrome.ctb","original style"),("Fonts/Шрифт.shx","font"),
            ("Data Link Files/Ведомость.xlsm","workbook"),("Textures/Empty/",""),
            ("Проект.txt","Не обнаружены следующие файлы:\n\tPlotCfgs/Отсутствующий.ctb\nВ комплект без обновления добавлены следующие недоступные защищенные паролем чертежи:\n\tСуществующий.dwg\nПримечания для пользователей:\n"));
        var initialHash=ReleaseEngine.HashFile(original);var native=NativeGraphicsPackage.Open(original,Folder,CancellationToken.None);
        Require(native.MissingFiles.SequenceEqual(new[]{"PlotCfgs/Отсутствующий.ctb"}),"Report heading or protected drawing treated as missing");
        var red=Path.Combine(root,"РЕД");Directory.CreateDirectory(Path.Combine(red,"02_DOC"));Directory.CreateDirectory(Path.Combine(red,"04_ВОР"));Directory.CreateDirectory(Path.Combine(red,Folder));
        File.WriteAllText(Path.Combine(red,"02_DOC","01_Титул.docx"),"word");File.WriteAllText(Path.Combine(red,"04_ВОР","ВР.xlsx"),"excel");
        var delivery=Path.Combine(root,"delivery.zip");ReleaseEngine.CreateEditableArchive(red,delivery,CancellationToken.None,native);
        using(var zip=ZipFile.OpenRead(delivery))
        {
            Require(zip.Entries.Any(e=>e.FullName=="РЕД/"+Folder+"/03_редактируемый формат/01_Ситуационный план.dwg"),"Native folder layout changed");
            Require(zip.Entries.Any(e=>e.FullName=="РЕД/"+Folder+"/Textures/Empty/"),"Empty native folder lost");
            Require(zip.Entries.Count(e=>e.FullName.EndsWith(".dwg"))==3,"Drawing missing or duplicated");
            Require(zip.Entries.All(e=>!e.Name.StartsWith("Readme_",StringComparison.OrdinalIgnoreCase)),"Builder README added to native contents");
            Require(zip.Entries.Any(e=>e.FullName=="РЕД/02_DOC/01_Титул.docx") && zip.Entries.Any(e=>e.FullName=="РЕД/04_ВОР/ВР.xlsx"),"Word/Excel missing");
            Require(zip.Entries.All(e=>e.FullName.StartsWith("РЕД/")) && zip.Entries.All(e=>!e.FullName.Contains("/PDF/")),"Wrong delivery roots");
        }
        Require(ReleaseEngine.HashFile(original)==initialHash,"Original native ZIP changed");
        var bad=Path.Combine(red,Folder,"Readme_отсутствующие_ссылки.txt");File.WriteAllText(bad,"unwanted");
        try{ReleaseEngine.CreateEditableArchive(red,Path.Combine(root,"unexpected.zip"),CancellationToken.None,native);throw new Exception("Unwanted staged file accepted");}
        catch(InvalidOperationException ex) when(ex.Message.Contains("посторонние")){Require(true,"Unexpected staged file rejected");}
        foreach(var badName in new[]{"../escape.dwg","/absolute.dwg","C:/escape.dwg","Fonts/../../escape.dwg"})
        {
            var path=Path.Combine(root,"bad-"+count+".zip");Zip(path,("P.dst","dst"),("P.dwg","dwg"),(badName,"bad"));
            try{NativeGraphicsPackage.Open(path,Folder,CancellationToken.None);throw new Exception("Unsafe entry accepted");}
            catch(InvalidOperationException ex) when(ex.Message.Contains("путь")){Require(true,"Unsafe ZIP path rejected");}
        }
        var duplicate=Path.Combine(root,"duplicate.zip");Zip(duplicate,("P.dst","dst"),("P.dwg","dwg"),("p.DWG","different"));
        try{NativeGraphicsPackage.Open(duplicate,Folder,CancellationToken.None);throw new Exception("Ambiguous duplicate accepted");}
        catch(InvalidOperationException ex) when(ex.Message.Contains("неоднозначный")){Require(true,"Duplicate ZIP path rejected");}
        using(var zip=ZipFile.Open(original,ZipArchiveMode.Update)){using var writer=new StreamWriter(zip.CreateEntry("changed.txt").Open());writer.Write("changed after review");}
        try{using var destination=ZipFile.Open(Path.Combine(root,"changed-output.zip"),ZipArchiveMode.Create);native.CopyTo(destination,CancellationToken.None);throw new Exception("Changed native ZIP accepted");}
        catch(IOException ex) when(ex.Message.Contains("изменился")){Require(true,"Changed native ZIP rejected");}
        if(realArchive is not null)
        {
            var real=NativeGraphicsPackage.Open(realArchive,Folder,CancellationToken.None);var empty=Path.Combine(root,"real-red");Directory.CreateDirectory(empty);
            var target=Path.Combine(root,"real-transfer.zip");ReleaseEngine.CreateEditableArchive(empty,target,CancellationToken.None,real);
            using var source=ZipFile.OpenRead(realArchive);using var result=ZipFile.OpenRead(target);
            Require(source.Entries.Count==result.Entries.Count,"Real ZIP entry count changed");
            foreach(var item in source.Entries)
            {
                var copied=result.GetEntry("РЕД/"+Folder+"/"+item.FullName.Replace('\\','/'));
                Require(copied is not null && copied.Length==item.Length && (item.FullName.EndsWith('/') || Hash(copied)==Hash(item)),"Real native entry changed: "+item.FullName);
            }
            File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Assertions=count,NativeSource=realArchive,NativeSha256=ReleaseEngine.HashFile(realArchive),NativeEntries=source.Entries.Count,Output=target,LayoutPreserved=true,BytesPreserved=true,GeneratedFilesAdded=false},new JsonSerializerOptions{WriteIndented=true}));
        }
        Console.WriteLine($"PASS {count} native archive checks: exact paths/bytes, folders, no generated README, Word/Excel, report boundaries, unsafe paths, duplicates and changed-ZIP guard. Fixtures: {root}");
    }
    internal static void Repair(string nativeSource,string delivery,string folder,string output)
    {
        var originalHash=ReleaseEngine.HashFile(delivery);var native=NativeGraphicsPackage.Open(nativeSource,folder,CancellationToken.None);
        var prefix="РЕД/"+folder+"/";
        using(var old=ZipFile.OpenRead(delivery))
        using(var result=ZipFile.Open(output,ZipArchiveMode.Create))
        {
            var kept=old.Entries.Where(e=>!e.FullName.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach(var entry in kept) Copy(entry,result);
            native.CopyTo(result,CancellationToken.None,kept.Select(e=>e.FullName));
        }
        using(var result=ZipFile.OpenRead(output))
        using(var old=ZipFile.OpenRead(delivery))
        {
            native.Verify(result,CancellationToken.None);
            foreach(var entry in old.Entries.Where(e=>!e.FullName.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)))
            {
                var kept=result.GetEntry(entry.FullName);
                if(kept is null || Hash(kept)!=Hash(entry)) throw new IOException("Изменился файл вне графической части: "+entry.FullName);
            }
        }
        if(ReleaseEngine.HashFile(delivery)!=originalHash)throw new IOException("Исходная выдача изменилась при подготовке исправления.");
        var report=new{Original=delivery,OriginalSha256=originalHash,NativeSource=nativeSource,NativeSha256=ReleaseEngine.HashFile(nativeSource),Repaired=output,RepairedSha256=ReleaseEngine.HashFile(output),NativeFileCount=native.FileCount,GraphLayoutAndBytesPreserved=true,OtherFilesUnchanged=true};
        File.WriteAllText(output+".verification.json",JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(report));
    }
}
