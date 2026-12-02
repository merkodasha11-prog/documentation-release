namespace ReleaseBuilder.Core;

public sealed class ReleaseDateSelection(Func<DateTime>? clock = null)
{
    private readonly Func<DateTime> today = clock ?? (() => DateTime.Today);
    private string? root;
    private bool manual;
    private DateTime? selected;
    public DateTime? Current => manual ? selected : today().Date;
    public void Activate(string project)
    {
        if (string.Equals(root, project, StringComparison.OrdinalIgnoreCase)) return;
        root = project; manual = false; selected = null;
    }
    public void Select(DateTime? value)
    { selected = value?.Date; manual = selected != today().Date; }
}
