namespace DocVersion.Server.Services;

public record StoredFileInfo(long ContentLength, DateTimeOffset CreatedOn, DateTimeOffset LastModified);

public record StoredFileEntry(string Name, long ContentLength, DateTimeOffset? CreatedOn, DateTimeOffset? LastModified);

public abstract class FileStorage
{
    private const int MaxBlobNameLength = 1024;

    public abstract Task UploadAsync(string username, string path, Stream content, CancellationToken ct = default);

    public abstract Task<(Stream? Stream, StoredFileInfo? Details)> DownloadAsync(
        string username,
        string path,
        CancellationToken ct = default);

    public abstract Task<bool> ExistsAsync(string username, string path, CancellationToken ct = default);

    public abstract Task DeleteAsync(string username, string path, CancellationToken ct = default);

    public abstract Task<StoredFileInfo?> GetPropertiesAsync(string username, string path, CancellationToken ct = default);

    public abstract Task CopyAsync(string username, string sourcePath, string destPath, CancellationToken ct = default);

    protected abstract IAsyncEnumerable<StoredFileEntry> ListByPrefixAsync(string prefix, CancellationToken ct);

    protected static string NormalizeBlobName(string username, string? path)
    {
        path ??= string.Empty;

        path = path.Replace("\\", "/").TrimStart('/');

        var blobName = $"{username}/{path}";

        // Uri resolves dot segments, which would reach another user's files.
        if (blobName.Split('/').Any(segment => segment is "." or ".."))
            throw FilePathException.Invalid();

        if (blobName.Length > MaxBlobNameLength)
            throw FilePathException.TooLong();

        return blobName;
    }

    private static string GetFolderPrefix(string username, string? folder) =>
        string.IsNullOrWhiteSpace(folder)
            ? $"{username}/"
            : $"{username}/{folder.Replace("\\", "/").TrimEnd('/')}/";

    public async Task<bool> FolderExistsAsync(string username, string folder, CancellationToken ct = default)
    {
        var prefix = NormalizeBlobName(username, folder).TrimEnd('/') + "/";

        await foreach (var _ in ListByPrefixAsync(prefix, ct))
            return true;

        return false;
    }

    public async Task<List<(string Name, bool IsFile, long Bytes, DateTimeOffset? Created, DateTimeOffset? Modified)>>
        ListFolderAsync(string username, string? folder, CancellationToken ct = default)
    {
        var prefix = GetFolderPrefix(username, folder);

        var results = new Dictionary<string, (bool IsFile, long Bytes, DateTimeOffset? Created, DateTimeOffset? Modified)>();

        await foreach (var item in ListByPrefixAsync(prefix, ct))
        {
            var relative = item.Name.Substring(prefix.Length);

            if (string.IsNullOrWhiteSpace(relative))
                continue;

            if (string.IsNullOrWhiteSpace(folder) && (relative.StartsWith(".history/") || relative.StartsWith(".bin/")))
                continue;

            var slashIndex = relative.IndexOf('/');
            if (slashIndex == -1)
            {
                results[relative] = (true, item.ContentLength, item.CreatedOn, item.LastModified);
            }
            else
            {
                var folderName = relative[..slashIndex];

                if (string.IsNullOrWhiteSpace(folderName))
                    continue;

                if (!results.TryGetValue(folderName, out var folderEntry))
                    folderEntry = (false, 0, null, null);

                if (!folderEntry.IsFile)
                {
                    folderEntry.Bytes += item.ContentLength;
                    results[folderName] = folderEntry;
                }
            }
        }

        return results
            .Where(x => !string.IsNullOrWhiteSpace(x.Key))
            .Select(kvp => (
                kvp.Key,
                kvp.Value.IsFile,
                kvp.Value.Bytes,
                kvp.Value.Created,
                kvp.Value.Modified))
            .ToList();
    }

    public async Task<List<string>> ListAllFilesRecursiveAsync(string username, string folder, CancellationToken ct = default)
    {
        var list = new List<string>();

        await foreach (var item in ListByPrefixAsync(GetFolderPrefix(username, folder), ct))
            list.Add(item.Name);

        return list;
    }

    public async Task DeleteAllAsync(string username, CancellationToken ct = default)
    {
        var prefix = GetFolderPrefix(username, null);
        foreach (var name in await ListAllFilesRecursiveAsync(username, "", ct))
            await DeleteAsync(username, name[prefix.Length..], ct);
    }

    public async Task<List<(string Path, long Bytes, DateTimeOffset? Created, DateTimeOffset? Modified)>>
        ListAllWithPropertiesAsync(string username, string? folder = null, CancellationToken ct = default)
    {
        var userPrefix = $"{username}/";
        var list = new List<(string Path, long Bytes, DateTimeOffset? Created, DateTimeOffset? Modified)>();

        await foreach (var item in ListByPrefixAsync(GetFolderPrefix(username, folder), ct))
            list.Add((item.Name.Substring(userPrefix.Length), item.ContentLength, item.CreatedOn, item.LastModified));

        return list;
    }
}
