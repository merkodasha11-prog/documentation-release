using System.Text.RegularExpressions;

namespace ReleaseBuilder.Engine;

internal static class TransmittalReport
{
    internal static string[] MissingFiles(string text,ISet<string> presentNames)
    {
        var missing=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inMissing=false;
        foreach(var raw in text.Replace("\r","").Split('\n'))
        {
            var line=raw.Trim();
            if(Regex.IsMatch(line,@"^(?:Не обнаружены следующие файлы|Не найдены следующие файлы|Missing files|The following files could not be found):$",RegexOptions.IgnoreCase))
            {inMissing=true;continue;}
            if(!inMissing || line=="") continue;
            // eTransmit can append password-protected drawings and other sections
            // before Notes. Their headings and files are not missing references.
            if(line.EndsWith(':')) {inMissing=false;continue;}
            if(!presentNames.Contains(Path.GetFileName(line.Replace('/','\\')))) missing.Add(line);
        }
        return missing.OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
