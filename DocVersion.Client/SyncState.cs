using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed record SyncedFile(long Length, DateTime Modified, string ServerChanged);

internal sealed class SyncState
{
    private string? _path;
    private string? _savedJson;
    private DateTime? _savedAt;
    private long? _accountCreated;

    public Dictionary<string, SyncedFile> Files { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Folders { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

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
            Folders = new(data.Folders ?? [], StringComparer.OrdinalIgnoreCase);
            _accountCreated = data.AccountCreated;
            _savedAt = File.GetLastWriteTimeUtc(_path);
        }
        catch (JsonException)
        {
            // Without saved state nothing is deleted, so a damaged file is safe to ignore.
        }
    }

    // The same email can belong to a new, empty account after the old one was removed. The saved state must be
    // forgotten then, or every file that the new account lacks would be deleted on this computer.
    public bool ForgetOtherAccount(long? accountCreated)
    {
        if (accountCreated is not { } created)
            return false;

        // State from an older client has no account, but it cannot have been saved before its account existed.
        var isOther = _accountCreated is { } known
            ? known != created
            : _savedAt < DateTimeOffset.FromUnixTimeSeconds(created).UtcDateTime;

        if (isOther)
        {
            Files.Clear();
            Folders.Clear();
        }

        _accountCreated = created;
        return isOther;
    }

    public void Save()
    {
        if (_path is null)
            return;

        var json = JsonSerializer.Serialize(new StateData(Files, Folders, _accountCreated));
        if (json == _savedJson)
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path + ".tmp", json);
        File.Move(_path + ".tmp", _path, overwrite: true);
        _savedJson = json;
    }

    private sealed record StateData(Dictionary<string, SyncedFile> Files, HashSet<string>? Folders, long? AccountCreated = null);
}
