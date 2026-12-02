using System.Text.RegularExpressions;
using System.Text.Json;

namespace ReleaseBuilder.Engine;

public sealed record CommitResult(string Log, string? CleanupWarning);

internal sealed class JobStorage(string storage)
{
    private static readonly Regex JobName = new(@"^\d{8}-\d{6}-[0-9a-f]{8}$",RegexOptions.IgnoreCase);
    private string Jobs => Path.Combine(storage,"Jobs");
    private string Logs => Path.Combine(storage,"Logs");

    internal CommitResult Complete(PreparedRelease release,bool keepJob)
    {
        if(keepJob) return new(release.Log,null);
        var log=release.Log;
        try
        {
            var job=Path.GetDirectoryName(Path.GetFullPath(release.Log))!;
            RequireChild(job,Jobs);
            if(!JobName.IsMatch(Path.GetFileName(job))) throw new IOException("Неизвестная временная папка: "+job);
            File.WriteAllText(Path.Combine(job,".completed"),"ReleaseBuilder: outputs saved and verified");
            var warnings=new List<string>();
            var protectedPaths=release.Updates.Select(p=>p.Target).Append(release.TransferDirectory).ToList();
            var requestFile=Path.Combine(job,"request.json");
            if(File.Exists(requestFile))
            {
                var request=JsonSerializer.Deserialize<ReleaseRequest>(File.ReadAllText(requestFile))!;
                protectedPaths.Add(request.Workspace.Root);
                protectedPaths.AddRange(request.Workspace.Groups.SelectMany(p=>p.Files));
                protectedPaths.AddRange(request.Options.Blocks.Select(p=>p.Source).Where(p=>p!=""));
                protectedPaths.AddRange(new[]{request.Options.ExpertWorkbook,request.Options.EstimatorWorkbook,request.Options.SummaryWorkbook,request.Options.SheetSet,request.Options.ReadyGraphicsPdf}.Where(p=>p!=""));
            }
            foreach(var folder in Directory.EnumerateDirectories(Jobs).ToArray())
            {
                if(!JobName.IsMatch(Path.GetFileName(folder)) || !IsCompleted(folder)) continue;
                if(File.Exists(Path.Combine(Logs,Path.GetFileName(folder),".protected"))) continue;
                if(protectedPaths.Any(p=>Path.GetFullPath(p).StartsWith(Path.GetFullPath(folder)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||string.Equals(Path.GetFullPath(p),Path.GetFullPath(folder),StringComparison.OrdinalIgnoreCase)))
                {
                    var protectedLog=Path.Combine(Logs,Path.GetFileName(folder));Directory.CreateDirectory(protectedLog);RequireSafeTree(protectedLog,Logs);
                    File.WriteAllText(Path.Combine(protectedLog,".protected"),"Referenced as a source or delivery location; do not automatically delete.");
                    warnings.Add(Path.GetFileName(folder)+": используется как источник или папка результата.");continue;
                }
                try
                {
                    RequireSafeTree(folder,Jobs);
                    var savedLog=ArchiveLog(folder);
                    if(string.Equals(folder,job,StringComparison.OrdinalIgnoreCase)) log=savedLog;
                    Directory.Delete(folder,true);
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
                { warnings.Add(Path.GetFileName(folder)+": "+ex.Message); }
            }
            // Small diagnostic records are bounded as well; drawing/PDF caches live elsewhere.
            if(Directory.Exists(Logs))
                foreach(var old in Directory.EnumerateDirectories(Logs).Where(p=>JobName.IsMatch(Path.GetFileName(p))).OrderByDescending(Path.GetFileName).Skip(20).Where(p=>!Directory.Exists(Path.Combine(Jobs,Path.GetFileName(p)))).ToArray())
                {
                    try {RequireSafeTree(old,Logs);Directory.Delete(old,true);}
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {warnings.Add(ex.Message);}
                }
            return new(log,warnings.Count==0?null:"Выпуск сохранён; часть временных папок пока оставлена. Очистка повторится после следующего успешного выпуска. "+string.Join("; ",warnings));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {return new(log,"Выпуск сохранён; временные файлы пока не удалены: "+ex.Message);}
    }

    private bool IsCompleted(string folder)
    {
        if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0) return false;
        if(File.Exists(Path.Combine(folder,".completed"))) return true;
        if(File.Exists(Path.Combine(Logs,Path.GetFileName(folder),".completed"))) return true;
        var log=Path.Combine(folder,"release.log");
        // Migrate successful releases made by versions before automatic cleanup.
        try {return File.Exists(log) && File.ReadLines(log).LastOrDefault(p=>!string.IsNullOrWhiteSpace(p))?.StartsWith("Выдача сохранена: ",StringComparison.Ordinal)==true;}
        catch(IOException) {return false;}
    }
    private string ArchiveLog(string job)
    {
        var target=Path.Combine(Logs,Path.GetFileName(job));
        Directory.CreateDirectory(target);
        RequireSafeTree(target,Logs);
        foreach(var file in Directory.EnumerateFiles(job))
        {
            var name=Path.GetFileName(file);
            if(name is "release.log" or "request.json" or "prepared.json" || name.StartsWith("original-hashes",StringComparison.OrdinalIgnoreCase)&&name.EndsWith(".json",StringComparison.OrdinalIgnoreCase))
                File.Copy(file,Path.Combine(target,name),true);
        }
        // Recursive deletion can stop on a locked file after removing the in-job
        // marker/log. Keep the completion receipt outside that tree for retries.
        File.WriteAllText(Path.Combine(target,".completed"),"ReleaseBuilder: outputs saved and verified");
        return Path.Combine(target,"release.log");
    }
    internal static void RequireChild(string folder,string root)
    {
        var full=Path.GetFullPath(folder);
        var expected=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if(!string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(full)),expected,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Очистка разрешена только внутри служебной папки: "+root);
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0) throw new IOException("Служебная папка является файловой ссылкой.");
    }
    private static void RequireSafeTree(string folder,string root)
    {
        RequireChild(folder,root);
        var pending=new Stack<string>();pending.Push(folder);
        while(pending.Count>0)
        {
            var current=pending.Pop();
            if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0) throw new IOException("Временная папка содержит файловую ссылку: "+current);
            foreach(var file in Directory.EnumerateFiles(current))
                if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0) throw new IOException("Временная папка содержит файловую ссылку: "+file);
            foreach(var child in Directory.EnumerateDirectories(current)) pending.Push(child);
        }
    }
}
