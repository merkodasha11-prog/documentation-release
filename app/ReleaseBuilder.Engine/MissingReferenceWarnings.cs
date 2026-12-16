using System.Text;
using System.Xml.Linq;
using ReleaseBuilder.Core;

namespace ReleaseBuilder.Engine;

internal sealed class MissingReferenceWarnings
{
    internal static bool IsDiagnosticMessage(string message) =>
        message.StartsWith("Пропущены отсутствующие файлы (", StringComparison.Ordinal)
        || message.StartsWith("Отсутствующая зависимость пропущена:", StringComparison.Ordinal)
        || (message.StartsWith("AutoCAD: ", StringComparison.Ordinal)
            && message.Contains("Пропущена отсутствующая ссылка:", StringComparison.Ordinal));

    private readonly Dictionary<string, MissingReference> files = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyList<MissingReference> Files => files.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    internal void Add(string path, string source = "")
    {
        if (string.IsNullOrWhiteSpace(path) || File.Exists(path)) return;
        files.TryAdd(path.Trim(), new(path.Trim(), source));
    }
    internal void Read(XElement result)
    {
        foreach (var file in result.Element("MissingReferences")?.Elements("File") ?? [])
            Add((string?)file.Attribute("path") ?? file.Value, (string?)file.Attribute("source") ?? "");
    }
    internal void DropPackageAliases(string job)
    {
        var prefix=System.IO.Path.GetFullPath(job).TrimEnd(System.IO.Path.DirectorySeparatorChar)+System.IO.Path.DirectorySeparatorChar;
        bool FromPackage(MissingReference file)=>file.ReferencedBy.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
        var originalNames=files.Values.Where(f=>!FromPackage(f)).Select(f=>f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var pair in files.Where(p=>FromPackage(p.Value)&&originalNames.Contains(p.Value.Name)).ToArray()) files.Remove(pair.Key);
    }
    internal static string Summary(IEnumerable<MissingReference> files)
    {
        var names = files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        return names.Length == 0 ? "" : "Пропущены отсутствующие файлы (" + names.Length + "):\n" + string.Join("\n", names.Select(n => "• " + n));
    }
    internal string Details()
    {
        var text = new StringBuilder(Summary(Files));
        foreach (var file in Files) text.AppendLine().AppendLine().Append(file.Path).AppendLine().Append("Ссылка из: ").Append(file.ReferencedBy);
        return text.ToString();
    }
}
