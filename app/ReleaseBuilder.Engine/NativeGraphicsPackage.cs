using System.IO.Compression;
using System.Security.Cryptography;

namespace ReleaseBuilder.Engine;

// Copy the native eTransmit ZIP entries directly into the delivery ZIP. No DWG
// reopening, path rewriting, extraction, generated README or style substitutions.
internal sealed class NativeGraphicsPackage
{
    private sealed record Item(string Name,long Length,string Hash,bool Directory);
    private readonly string archivePath,archiveHash;
    private readonly Item[] items;
    internal string Folder {get;}
    internal int FileCount=>items.Count(i=>!i.Directory);
    internal IReadOnlyList<string> MissingFiles {get;}
    private string Prefix=>"РЕД/"+Folder+"/";
    private NativeGraphicsPackage(string path,string hash,string folder,Item[] contents,string[] missing)
    {archivePath=path;archiveHash=hash;Folder=folder;items=contents;MissingFiles=missing;}
    internal static NativeGraphicsPackage Open(string path,string folder,CancellationToken cancellation)
    {
        if(folder=="" || folder is "." or ".." || folder.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
            throw new InvalidOperationException("Некорректное имя папки графики.");
        var hash=ReleaseEngine.HashFile(path);
        using var zip=ZipFile.OpenRead(path);
        var contents=new List<Item>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reports=new List<string>();
        foreach(var entry in zip.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            var name=entry.FullName.Replace('\\','/');
            var isDirectory=name.EndsWith('/');
            var components=name.TrimEnd('/').Split('/');
            if(name.StartsWith('/') || components.Any(p=>p is "" or "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                || ((entry.ExternalAttributes>>16)&0xF000)==0xA000 || !names.Add(name.TrimEnd('/')))
                throw new InvalidOperationException("Некорректный или неоднозначный путь в штатном ZIP: "+entry.FullName);
            string fingerprint="";
            if(!isDirectory)
            {
                using(var stream=entry.Open()) fingerprint=Convert.ToHexString(SHA256.HashData(stream));
                if(name.EndsWith(".txt",StringComparison.OrdinalIgnoreCase))
                {using var reader=new StreamReader(entry.Open());reports.Add(reader.ReadToEnd());}
            }
            contents.Add(new(name,entry.Length,fingerprint,isDirectory));
        }
        if(!contents.Any(i=>i.Name.EndsWith(".dst",StringComparison.OrdinalIgnoreCase)) || !contents.Any(i=>i.Name.EndsWith(".dwg",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Штатный архив графики не содержит подшивку и её DWG.");
        var files=contents.Where(i=>!i.Directory).Select(i=>i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var item in contents)
        {
            var parts=item.Name.TrimEnd('/').Split('/');
            for(var n=1;n<parts.Length;n++)
                if(files.Contains(string.Join('/',parts.Take(n)))) throw new InvalidOperationException("Файл используется как папка в штатном ZIP: "+item.Name);
        }
        if(ReleaseEngine.HashFile(path)!=hash) throw new IOException("Штатный ZIP изменился во время чтения.");
        var present=contents.Where(i=>!i.Directory).Select(i=>Path.GetFileName(i.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing=reports.SelectMany(t=>TransmittalReport.MissingFiles(t,present)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(path,hash,folder,contents.ToArray(),missing);
    }
    internal void CopyTo(ZipArchive destination,CancellationToken cancellation,IEnumerable<string>? occupiedNames=null)
    {
        if(ReleaseEngine.HashFile(archivePath)!=archiveHash) throw new IOException("Штатный ZIP изменился перед сборкой.");
        using var source=ZipFile.OpenRead(archivePath);
        var existing=(occupiedNames ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in source.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            var name=Prefix+entry.FullName.Replace('\\','/');
            if(!existing.Add(name)) throw new InvalidOperationException("Совпало имя файла в архиве передачи: "+name);
            var output=destination.CreateEntry(name,CompressionLevel.Optimal);
            output.LastWriteTime=entry.LastWriteTime;output.ExternalAttributes=entry.ExternalAttributes;
            if(!name.EndsWith('/'))
            {
                using var input=entry.Open();using var target=output.Open();
                var buffer=new byte[81920];int read;
                while((read=input.Read(buffer))>0){cancellation.ThrowIfCancellationRequested();target.Write(buffer,0,read);}
            }
        }
        if(ReleaseEngine.HashFile(archivePath)!=archiveHash) throw new IOException("Штатный ZIP изменился при переносе в комплект.");
    }
    internal void Verify(ZipArchive delivery,CancellationToken cancellation)
    {
        var entries=delivery.Entries.Where(e=>e.FullName.StartsWith(Prefix,StringComparison.Ordinal)).ToArray();
        if(entries.Length!=items.Length) throw new IOException("Состав графики в выдаче отличается от штатного ZIP.");
        foreach(var item in items)
        {
            cancellation.ThrowIfCancellationRequested();
            var entry=entries.SingleOrDefault(e=>e.FullName==Prefix+item.Name);
            if(entry is null || entry.Length!=item.Length) throw new IOException("Изменилось имя или размер файла графики: "+item.Name);
            if(item.Directory) continue;
            using var stream=entry.Open();
            if(Convert.ToHexString(SHA256.HashData(stream))!=item.Hash) throw new IOException("Изменилось содержимое графики: "+item.Name);
        }
    }
}
