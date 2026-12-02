using System.Text.Json;

namespace ReleaseBuilder.Core;

public sealed record WorkspaceProfile(string Root, Stage? ManualStage, bool SignalStamp, bool AddVersion, string Version, string VersionDate, ReleaseOptions? Release = null);

public sealed class ProfileStore(string? storagePath = null)
{
    private readonly string path = storagePath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReleaseBuilder", "profiles.json");
    public List<WorkspaceProfile> Load()
    {
        if (!File.Exists(path)) return [];
        return JsonSerializer.Deserialize<List<WorkspaceProfile>>(File.ReadAllText(path)) ?? [];
    }
    public void Save(WorkspaceProfile profile)
    {
        var profiles = Load();
        profiles.RemoveAll(p => string.Equals(p.Root, profile.Root, StringComparison.OrdinalIgnoreCase));
        profiles.Insert(0, profile);
        var parent = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(parent);
        var temp = Path.Combine(parent, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(profiles, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
