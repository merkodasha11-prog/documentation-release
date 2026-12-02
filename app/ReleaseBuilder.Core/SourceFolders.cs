namespace ReleaseBuilder.Core;

public sealed record SourceFolders(string Word = "", string Excel = "", string Graphics = "")
{
    public string ForGroup(string title) => title switch
    {
        "Документы Word" => Word ?? "",
        "Ведомости Excel" => Excel ?? "",
        "Редактируемая графика" => Graphics ?? "",
        _ => ""
    };
    public IEnumerable<(string Title, string Path)> Enumerate()
    {
        yield return ("Документы Word", Word ?? "");
        yield return ("Ведомости Excel", Excel ?? "");
        yield return ("Редактируемая графика", Graphics ?? "");
    }
}
