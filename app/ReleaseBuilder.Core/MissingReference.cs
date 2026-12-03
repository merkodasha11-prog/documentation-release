namespace ReleaseBuilder.Core;

public sealed record MissingReference(string Path, string ReferencedBy = "")
{
    public string Name => Path.Replace('\\', '/').Split('/').Last();
}
