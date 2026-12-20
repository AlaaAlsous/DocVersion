using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed record SyncedFile(long Length, DateTime Modified, string ServerChanged);

internal sealed class SyncState
{
    private string? _path;
    private string? _savedJson;

    public Dictionary<string, SyncedFile> Files { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> EmptyFolders { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public void Load(string serverUrl, string? email, string cwd)
    {
        var key = $"{serverUrl}\n{email}\n{cwd}".ToLowerInvariant();
        var fileName = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json";
        _path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocVersion", "sync", fileName);

        if (!File.Exists(_path))
            return;

        try
        {
            var data = JsonSerializer.Deserialize<StateData>(File.ReadAllText(_path));
            if (data is null)
                return;

            Files = new(data.Files, StringComparer.OrdinalIgnoreCase);
            EmptyFolders = new(data.EmptyFolders, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            // Without saved state nothing is deleted, so a damaged file is safe to ignore.
        }
    }

    public void Save()
    {
        if (_path is null)
            return;

        var json = JsonSerializer.Serialize(new StateData(Files, EmptyFolders));
        if (json == _savedJson)
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path + ".tmp", json);
        File.Move(_path + ".tmp", _path, overwrite: true);
        _savedJson = json;
    }

    private sealed record StateData(Dictionary<string, SyncedFile> Files, HashSet<string> EmptyFolders);
}
