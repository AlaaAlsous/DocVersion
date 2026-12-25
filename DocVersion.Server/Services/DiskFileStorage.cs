namespace DocVersion.Server.Services;

public class DiskFileStorage : FileStorage
{
    private const int BufferSize = 81920;

    // Hidden files must be listed too, since versions live in .history and the bin in .bin.
    private static readonly EnumerationOptions AllFilesInTree = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = 0
    };

    private readonly string _root;
    private readonly string _tempFolder;

    public DiskFileStorage(string root)
    {
        _root = Path.GetFullPath(root);
        _tempFolder = Path.Combine(_root, ".tmp");
        Directory.CreateDirectory(_tempFolder);

        foreach (var leftover in Directory.EnumerateFiles(_tempFolder))
            File.Delete(leftover);
    }

    private string ToFullPath(string blobName)
    {
        var fullPath = Path.GetFullPath(Path.Combine(_root, blobName));

        if (!fullPath.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw FilePathException.Invalid();

        return fullPath;
    }

    private string GetFilePath(string username, string path) => ToFullPath(NormalizeBlobName(username, path));

    private static StoredFileInfo ToInfo(FileInfo file) =>
        new(file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc);

    // The file is written next to the others first and then moved, so readers never see half a file.
    private async Task WriteAsync(string target, Stream content, CancellationToken ct)
    {
        var temp = Path.Combine(_tempFolder, Guid.NewGuid().ToString("N"));

        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous))
                await content.CopyToAsync(file, ct);

            for (var attempt = 1; ; attempt++)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                try
                {
                    File.Move(temp, target, overwrite: true);
                    return;
                }
                catch (DirectoryNotFoundException) when (attempt < 3)
                {
                    // A delete removed the empty folder just now.
                }
            }
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private void RemoveEmptyFolders(string? folder)
    {
        while (folder != null && folder.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            try
            {
                if (Directory.EnumerateFileSystemEntries(folder).Any())
                    return;

                Directory.Delete(folder);
            }
            catch (IOException)
            {
                return;
            }

            folder = Path.GetDirectoryName(folder);
        }
    }

    public override Task UploadAsync(string username, string path, Stream content, CancellationToken ct = default) =>
        WriteAsync(GetFilePath(username, path), content, ct);

    public override Task<(Stream? Stream, StoredFileInfo? Details)> DownloadAsync(
        string username,
        string path,
        CancellationToken ct = default)
    {
        var fullPath = GetFilePath(username, path);
        if (!File.Exists(fullPath))
            return Task.FromResult<(Stream?, StoredFileInfo?)>((null, null));

        try
        {
            var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.Asynchronous);
            return Task.FromResult<(Stream?, StoredFileInfo?)>((stream, ToInfo(new FileInfo(fullPath))));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult<(Stream?, StoredFileInfo?)>((null, null));
        }
    }

    public override Task<bool> ExistsAsync(string username, string path, CancellationToken ct = default) =>
        Task.FromResult(File.Exists(GetFilePath(username, path)));

    public override Task DeleteAsync(string username, string path, CancellationToken ct = default)
    {
        var fullPath = GetFilePath(username, path);
        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
            RemoveEmptyFolders(Path.GetDirectoryName(fullPath));
        }

        return Task.CompletedTask;
    }

    public override Task<StoredFileInfo?> GetPropertiesAsync(string username, string path, CancellationToken ct = default)
    {
        var file = new FileInfo(GetFilePath(username, path));
        return Task.FromResult(file.Exists ? ToInfo(file) : null);
    }

    public override async Task CopyAsync(string username, string sourcePath, string destPath, CancellationToken ct = default)
    {
        var (source, _) = await DownloadAsync(username, sourcePath, ct);
        if (source == null)
            throw new InvalidOperationException("Source blob does not exist.");

        await using (source)
            await WriteAsync(GetFilePath(username, destPath), source, ct);
    }

    protected override IAsyncEnumerable<StoredFileEntry> ListByPrefixAsync(string prefix, CancellationToken ct) =>
        ListByPrefix(prefix).ToAsyncEnumerable();

    private IEnumerable<StoredFileEntry> ListByPrefix(string prefix)
    {
        if (prefix.Split('/').Any(segment => segment is "." or ".."))
            throw FilePathException.Invalid();

        var folder = ToFullPath(prefix.TrimEnd('/'));
        if (!Directory.Exists(folder))
            yield break;

        foreach (var path in Directory.EnumerateFiles(folder, "*", AllFilesInTree))
        {
            var file = new FileInfo(path);
            if (!file.Exists)
                continue;

            var name = Path.GetRelativePath(_root, path).Replace(Path.DirectorySeparatorChar, '/');
            yield return new StoredFileEntry(name, file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc);
        }
    }
}
