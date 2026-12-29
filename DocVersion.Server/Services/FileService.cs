using Microsoft.AspNetCore.StaticFiles;
using DocVersion.Core.Helpers;
using DocVersion.Core.Models;
using DocVersion.Server.Models;
using DocVersion.Server.Data;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using Microsoft.AspNetCore.SignalR;
using DocVersion.Server.Hubs;
namespace DocVersion.Server.Services;

using System.IO.Compression;

public class FileService
{
    private readonly AppDbContext _dbContext;
    private readonly FileExtensionContentTypeProvider _contentTypeProvider = new();
    private readonly IHubContext<EventsHub> _hub;
    private readonly FileStorage _blob;
    private readonly ILogger<FileService> _logger;
    private readonly SettingsService _settings;

    // Lets one version be saved at a time, so that simultaneous uploads cannot pass a storage limit together.
    private static readonly SemaphoreSlim QuotaLock = new(1, 1);

    private const int ShareLinkDays = 30;

    // FileHistories.FilePath holds 450 characters, and deleting a folder adds ".bin/<32 characters>/" to the path.
    private const int MaxPathLength = 450 - 38;

    public FileService(AppDbContext dbContext, IHubContext<EventsHub> hub, FileStorage blob, ILogger<FileService> logger, SettingsService settings)
    {
        _dbContext = dbContext;
        _hub = hub;
        _blob = blob;
        _logger = logger;
        _settings = settings;
    }

    private static readonly HashSet<string> IgnoredFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop.ini",
        ".folder",
        "thumbs.db",
        ".ds_store",
        "ehthumbs.db",
        "icon\r",
        "icon\r\n",
        "__folder_placeholder"
    };

    private static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "$recycle.bin",
        "system volume information"
    };

    private static bool ShouldIgnoreFile(string filename)
    {
        var name = Path.GetFileName(filename);
        return IgnoredFiles.Contains(name);
    }

    private static bool ShouldIgnoreFolder(string folderName)
    {
        return IgnoredFolders.Contains(folderName);
    }

    private static string NormalizePath(string path)
    {
        return path.Replace("\\", "/").TrimStart('/');
    }

    private static void EnsurePathLength(string path)
    {
        if (path.Length > MaxPathLength)
            throw FilePathException.TooLong();
    }

    private static void EnsureValidNewPath(string path)
    {
        EnsurePathLength(path);

        if (FileHelper.FindForbiddenName(path) is { } name)
            throw FilePathException.ForbiddenName(name);
    }

    private async Task<bool> IsNameTakenAsync(string username, string path, bool isFile, CancellationToken cts = default)
    {
        path = path.TrimEnd('/');

        if (path.Split('/')[0] is ".history" or ".bin")
            return true;

        if (isFile
            ? await _blob.FolderExistsAsync(username, path, cts)
            : await _blob.ExistsAsync(username, path, cts))
            return true;

        for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
        {
            if (await _blob.ExistsAsync(username, path[..slash], cts))
                return true;
        }

        return false;
    }

    private static string StripUserPrefix(string username, string storagePath)
    {
        var prefix = $"{username}/";
        return storagePath.StartsWith(prefix, StringComparison.Ordinal)
            ? storagePath.Substring(prefix.Length)
            : storagePath;
    }

    private async Task MoveBlobsAsync(string username, IReadOnlyList<(string From, string To)> moves, Func<Task> saveAsync)
    {
        var copied = new List<string>();
        try
        {
            foreach (var (from, to) in moves)
            {
                copied.Add(to);
                await _blob.CopyAsync(username, from, to);
            }

            await saveAsync();
        }
        catch
        {
            foreach (var path in copied)
            {
                try { await _blob.DeleteAsync(username, path); }
                catch { }
            }

            throw;
        }

        foreach (var (from, _) in moves)
            await _blob.DeleteAsync(username, from);
    }

    private async Task<List<ShareLink>> GetShareLinksAsync(string username, string path, bool isFile)
    {
        var links = await _dbContext.ShareLinks
            .Where(s => s.Username == username && (isFile ? s.FilePath == path : s.FilePath.StartsWith(path + "/")))
            .ToListAsync();

        return links
            .Where(s => isFile ? s.FilePath == path : s.FilePath.StartsWith(path + "/", StringComparison.Ordinal))
            .ToList();
    }

    private async Task MoveShareLinksAsync(string username, string oldPath, string newPath, bool isFile)
    {
        foreach (var link in await GetShareLinksAsync(username, oldPath, isFile))
            link.FilePath = newPath + link.FilePath.Substring(oldPath.Length);
    }

    private async Task<List<FileHistory>> GetFolderHistoryAsync(string username, string foldername, IEnumerable<string> files)
    {
        var prefix = foldername.TrimEnd('/') + "/";
        var histories = await _dbContext.FileHistories
            .Where(f => f.Username == username && f.FilePath.StartsWith(prefix))
            .ToListAsync();

        // A file that is already in the bin keeps its history at the original path, where a restore looks for it.
        var filesInFolder = files.ToHashSet(StringComparer.Ordinal);
        return histories.Where(h => filesInFolder.Contains(h.FilePath)).ToList();
    }

    private async Task MoveHistoryAsync(string username, List<FileHistory> histories, Func<string, string> getNewPath)
    {
        var movedIds = histories.Select(h => h.Id).ToHashSet();

        foreach (var group in histories.GroupBy(h => h.FilePath).ToList())
        {
            var newPath = getNewPath(group.Key);
            var existing = await _dbContext.FileHistories
                .Where(f => f.Username == username && f.FilePath == newPath)
                .Select(f => new { f.Id, f.Version })
                .ToListAsync();

            var offset = existing
                .Where(f => !movedIds.Contains(f.Id))
                .Select(f => f.Version)
                .DefaultIfEmpty(0)
                .Max();

            foreach (var history in group)
            {
                history.FilePath = newPath;
                history.Version += offset;
            }
        }
    }

    public async Task<Dictionary<string, FileMetadata>> GetAllFilesAsync(string username)
    {
        var list = await _blob.ListFolderAsync(username, null);
        var dict = new Dictionary<string, FileMetadata>();

        foreach (var item in list)
        {
            if (ShouldIgnoreFile(item.Name))
                continue;

            var ext = item.IsFile ? Path.GetExtension(item.Name) : null;
            dict[item.Name] = new FileMetadata
            {
                IsFile = item.IsFile,
                Bytes = item.Bytes,
                Extension = ext,
                Created = (item.Created ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                Changed = (item.Modified ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss")
            };
        }

        return dict;
    }

    public async Task<Dictionary<string, FileMetadata>> GetFileTreeAsync(string username)
    {
        const string dateFormat = "yyyy-MM-dd HH:mm:ss";
        var root = new Dictionary<string, FileMetadata>();

        foreach (var blob in await _blob.ListAllWithPropertiesAsync(username))
        {
            var parts = blob.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                continue;

            if (parts.Length > 1 && parts[0] is ".history" or ".bin")
                continue;

            var created = (blob.Created ?? DateTimeOffset.UtcNow).UtcDateTime.ToString(dateFormat);
            var changed = (blob.Modified ?? DateTimeOffset.UtcNow).UtcDateTime.ToString(dateFormat);
            var current = root;

            foreach (var folderName in parts.SkipLast(1))
            {
                if (!current.TryGetValue(folderName, out var folder) || folder.IsFile)
                {
                    folder = new FileMetadata
                    {
                        IsFile = false,
                        Created = created,
                        Changed = changed,
                        Content = new Dictionary<string, FileMetadata>()
                    };
                    current[folderName] = folder;
                }

                folder.Bytes += blob.Bytes;
                if (string.CompareOrdinal(created, folder.Created) < 0) folder.Created = created;
                if (string.CompareOrdinal(changed, folder.Changed) > 0) folder.Changed = changed;
                current = folder.Content!;
            }

            var name = parts[^1];
            if (ShouldIgnoreFile(name) || current.ContainsKey(name))
                continue;

            current[name] = new FileMetadata
            {
                IsFile = true,
                Bytes = blob.Bytes,
                Extension = Path.GetExtension(name),
                Created = created,
                Changed = changed
            };
        }

        return root;
    }

    public async Task<FileMetadata?> GetFileMetadataAsync(string username, string filename)
    {
        filename = NormalizePath(filename);

        if (ShouldIgnoreFile(filename))
            return null;

        var (stream, props) = await _blob.DownloadAsync(username, filename);
        if (stream != null && props != null)
        {
            await stream.DisposeAsync();
            return new FileMetadata
            {
                IsFile = true,
                Bytes = props.ContentLength,
                Extension = Path.GetExtension(filename),
                Created = props.CreatedOn.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                Changed = props.LastModified.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss")
            };
        }

        var allInFolder = await _blob.ListAllWithPropertiesAsync(username, filename);
        if (allInFolder.Count > 0)
        {
            var totalBytes = allInFolder.Sum(blob => blob.Bytes);
            var folderCreated = allInFolder.Min(blob => blob.Created) ?? DateTimeOffset.UtcNow;
            var folderChanged = allInFolder.Max(blob => blob.Modified) ?? folderCreated;

            return new FileMetadata
            {
                IsFile = false,
                Bytes = totalBytes,
                Extension = null,
                Created = folderCreated.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                Changed = folderChanged.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss")
            };
        }

        return null;
    }

    public async Task<(Stream, string)> GetFileContentAsync(string username, string filename)
    {
        filename = NormalizePath(filename);

        if (ShouldIgnoreFile(filename))
            return (null!, null!);

        var (stream, props) = await _blob.DownloadAsync(username, filename);
        if (stream == null)
            return (null!, null!);

        var contentType = GetContentType(filename);
        return (stream, contentType);
    }

    public async Task<Dictionary<string, FileMetadata>?> GetFolderContentAsync(string username, string foldername)
    {
        foldername = NormalizePath(foldername);

        if (ShouldIgnoreFolder(foldername))
            return null;

        var list = await _blob.ListFolderAsync(username, foldername);
        if (list.Count == 0) return null;

        var dict = new Dictionary<string, FileMetadata>();
        foreach (var item in list)
        {
            if (ShouldIgnoreFile(item.Name))
                continue;

            var ext = item.IsFile ? Path.GetExtension(item.Name) : null;
            dict[item.Name] = new FileMetadata
            {
                IsFile = item.IsFile,
                Bytes = item.Bytes,
                Extension = ext,
                Created = (item.Created ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                Changed = (item.Modified ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss")
            };
        }
        return dict;
    }

    public async Task<bool> CreateFileAsync(string username, string filename, Stream content, CancellationToken cts = default)
    {
        filename = NormalizePath(filename);

        if (ShouldIgnoreFile(filename))
            return false;

        EnsureValidNewPath(filename);

        if (await _blob.ExistsAsync(username, filename, cts) ||
            await IsNameTakenAsync(username, filename, isFile: true, cts))
            return false;

        await SaveVersionAsync(username, filename, async historyPath =>
        {
            await _blob.UploadAsync(username, historyPath, content, cts);
            return true;
        }, cts);
        return true;
    }

    public Task<bool> CreateFolderAsync(string username, string foldername)
    {
        foldername = NormalizePath(foldername);

        if (ShouldIgnoreFolder(foldername))
            return Task.FromResult(false);

        EnsureValidNewPath(foldername);

        var placeholder = foldername.TrimEnd('/') + "/__folder_placeholder";

        return Task.Run(async () =>
        {
            if (await _blob.ExistsAsync(username, placeholder))
                return false;

            if (await IsNameTakenAsync(username, foldername, isFile: false))
                throw FilePathException.NameTaken();

            using var ms = new MemoryStream(Array.Empty<byte>());
            await _blob.UploadAsync(username, placeholder, ms);
            return true;
        });
    }

    public async Task SaveFileAsync(string username, string filename, Stream content, CancellationToken cts = default)
    {
        filename = NormalizePath(filename);

        if (ShouldIgnoreFile(filename))
            return;

        string? oldHash = null;
        var (oldStream, _) = await _blob.DownloadAsync(username, filename, cts);

        if (oldStream != null)
        {
            await using (oldStream)
                oldHash = Convert.ToHexString(await SHA256.HashDataAsync(oldStream, cts));
        }
        else
        {
            EnsureValidNewPath(filename);

            if (await IsNameTakenAsync(username, filename, isFile: true, cts))
                throw FilePathException.NameTaken();
        }

        await SaveVersionAsync(username, filename, async historyPath =>
        {
            using var sha = SHA256.Create();
            await using var hashingStream = new CryptoStream(content, sha, CryptoStreamMode.Read, leaveOpen: true);
            await _blob.UploadAsync(username, historyPath, hashingStream, cts);
            return Convert.ToHexString(sha.Hash!) != oldHash;
        }, cts);
    }

    private async Task SaveVersionAsync(
        string username, string filename, Func<string, Task<bool>> writeAsync, CancellationToken cts = default)
    {
        var historyPath = $".history/{filename}/{Guid.NewGuid():N}.bin";
        try
        {
            if (!await writeAsync(historyPath))
            {
                await _blob.DeleteAsync(username, historyPath);
                return;
            }

            await QuotaLock.WaitAsync(cts);
            try { await AddVersionAsync(username, filename, historyPath, cts); }
            finally { QuotaLock.Release(); }
        }
        catch
        {
            try { await _blob.DeleteAsync(username, historyPath); }
            catch { }

            throw;
        }

        await _blob.CopyAsync(username, historyPath, filename);
    }

    public async Task<(long UsedBytes, long LimitBytes)> GetStorageAsync(string username, CancellationToken cts = default) =>
        (await GetUsedBytesAsync(username, cts), (await _settings.GetAsync(cts)).StorageBytesPerUser);

    private Task<long> GetUsedBytesAsync(string username, CancellationToken cts) =>
        _dbContext.FileHistories
            .Where(f => f.Username == username)
            .SumAsync(f => f.SizeBytes, cts);

    private async Task AddVersionAsync(string username, string filename, string historyPath, CancellationToken cts)
    {
        const int maxAttempts = 5;
        var props = await _blob.GetPropertiesAsync(username, historyPath, cts);

        var size = props?.ContentLength ?? 0;

        var limits = await _settings.GetAsync(cts);
        var usedBytes = await GetUsedBytesAsync(username, cts);
        if (usedBytes + size > limits.StorageBytesPerUser)
            throw FilePathException.StorageFull(limits.StorageBytesPerUser / (1024 * 1024));

        var totalBytes = await _dbContext.FileHistories.SumAsync(f => f.SizeBytes, cts);
        if (totalBytes + size > limits.StorageBytesTotal)
            throw FilePathException.AppStorageFull();

        var newVersion = new FileHistory
        {
            Username = username,
            FilePath = filename,
            StoragePath = $"{username}/{historyPath}",
            SizeBytes = size,
            CreatedAt = DateTime.UtcNow
        };
        _dbContext.FileHistories.Add(newVersion);

        for (var attempt = 1; ; attempt++)
        {
            var lastVersion = await _dbContext.FileHistories
                .Where(f => f.Username == username && f.FilePath == filename)
                .MaxAsync(f => (int?)f.Version, cts) ?? 0;
            newVersion.Version = lastVersion + 1;

            try
            {
                await _dbContext.SaveChangesAsync(cts);
                return;
            }
            catch (DbUpdateException)
            {
                // Another save of the same file may have taken this version number.
                if (attempt == maxAttempts)
                {
                    _dbContext.Entry(newVersion).State = EntityState.Detached;
                    throw;
                }
            }
        }
    }

    public async Task<List<FileHistory>> GetFileHistoryAsync(string username, string filename, CancellationToken cts = default)
    {
        filename = NormalizePath(filename);
        return await _dbContext.FileHistories
            .Where(f => f.Username == username && f.FilePath == filename)
            .OrderByDescending(f => f.Version)
            .ToListAsync(cts);
    }

    public async Task<(Stream, string)> GetFileHistoryVersionContentAsync(string username, string filename, int version, CancellationToken cts = default)
    {
        filename = NormalizePath(filename);

        var fileVersion = await _dbContext.FileHistories
            .Where(f => f.Username == username && f.FilePath == filename && f.Version == version)
            .FirstOrDefaultAsync(cts);

        if (fileVersion == null)
            return (null!, null!);

        var blobName = fileVersion.StoragePath;
        var (stream, _) = await _blob.DownloadAsync(username, StripUserPrefix(username, blobName), cts);
        if (stream == null)
            return (null!, null!);

        return (stream, GetContentType(filename));
    }

    public async Task RestoreFileHistoryAsync(string username, string filename, int version, CancellationToken cts = default)
    {
        filename = NormalizePath(filename);

        var fileVersion = await _dbContext.FileHistories
            .Where(f => f.Username == username && f.FilePath == filename && f.Version == version)
            .FirstOrDefaultAsync(cts);

        if (fileVersion == null)
            throw new InvalidOperationException("File version not found.");

        var versionPath = StripUserPrefix(username, fileVersion.StoragePath);
        await SaveVersionAsync(username, filename, async historyPath =>
        {
            await _blob.CopyAsync(username, versionPath, historyPath, cts);
            return true;
        }, cts);
    }

    public async Task<List<(string File, bool Success, string? Error)>> UploadFilesAsync(
        string username,
        IEnumerable<(string FileName, Stream Content)> files,
        CancellationToken cts = default)
    {
        var results = new List<(string File, bool Success, string? Error)>();

        foreach (var (fileName, content) in files)
        {
            try
            {
                var created = await CreateFileAsync(username, fileName, content, cts);
                results.Add((fileName, created, created ? null : "File already exists"));
            }
            catch (Exception ex)
            {
                results.Add((fileName, false, ex.Message));
            }
        }

        return results;
    }

    public async Task<bool> RenameFileAsync(string username, string oldFilename, string newFilename)
    {
        oldFilename = NormalizePath(oldFilename);
        newFilename = NormalizePath(newFilename);
        EnsureValidNewPath(newFilename);

        if (!await _blob.ExistsAsync(username, oldFilename))
            return false;

        if (await _blob.ExistsAsync(username, newFilename) ||
            await IsNameTakenAsync(username, newFilename, isFile: true))
            return false;

        var histories = await _dbContext.FileHistories
            .Where(f => f.Username == username && f.FilePath == oldFilename)
            .ToListAsync();

        await MoveBlobsAsync(username, [(oldFilename, newFilename)], async () =>
        {
            await MoveHistoryAsync(username, histories, _ => newFilename);
            await MoveShareLinksAsync(username, oldFilename, newFilename, isFile: true);
            await _dbContext.SaveChangesAsync();
        });

        return true;
    }

    public async Task<bool> RenameFolderAsync(string username, string oldFoldername, string newFoldername)
    {
        oldFoldername = NormalizePath(oldFoldername).TrimEnd('/');
        newFoldername = NormalizePath(newFoldername).TrimEnd('/');

        if (oldFoldername.Length == 0 || newFoldername.Length == 0)
            return false;

        EnsureValidNewPath(newFoldername);

        var allBlobs = await _blob.ListAllFilesRecursiveAsync(username, oldFoldername);
        if (allBlobs.Count == 0)
            return false;

        if (await _blob.FolderExistsAsync(username, newFoldername) ||
            await IsNameTakenAsync(username, newFoldername, isFile: false))
            return false;

        var moves = allBlobs
            .Select(fullName => fullName.Substring($"{username}/".Length))
            .Select(relative => (relative, newFoldername + relative.Substring(oldFoldername.Length)))
            .ToList();

        foreach (var (_, newPath) in moves.Where(move => !ShouldIgnoreFile(move.relative)))
            EnsurePathLength(newPath);

        var histories = await GetFolderHistoryAsync(username, oldFoldername, moves.Select(move => move.relative));

        await MoveBlobsAsync(username, moves, async () =>
        {
            await MoveHistoryAsync(username, histories, path => newFoldername + path.Substring(oldFoldername.Length));
            await MoveShareLinksAsync(username, oldFoldername, newFoldername, isFile: false);
            await _dbContext.SaveChangesAsync();
        });

        return true;
    }

    public async Task<Stream?> GetFolderAsZipAsync(string username, string foldername)
    {
        foldername = NormalizePath(foldername);

        var allBlobs = await _blob.ListAllFilesRecursiveAsync(username, foldername);
        if (allBlobs.Count == 0)
            return null;

        var zipStream = new FileStream(
            Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.zip"), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);

        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, true))
        {
            var prefix = $"{username}/{foldername.TrimEnd('/')}/";

            foreach (var blobName in allBlobs)
            {
                if (!blobName.StartsWith(prefix))
                    continue;

                var entryName = blobName.Substring(prefix.Length);

                if (Path.GetFileName(entryName).Equals("__folder_placeholder", StringComparison.OrdinalIgnoreCase))
                    continue;

                var (stream, _) = await _blob.DownloadAsync(
                    username,
                    blobName.Substring($"{username}/".Length));

                if (stream == null)
                    continue;

                using (stream)
                {
                    var entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
                    using var entryStream = entry.Open();
                    await stream.CopyToAsync(entryStream);
                }
            }
        }

        zipStream.Position = 0;
        return zipStream;
    }
    public async Task<List<BinItem>> GetBinItemsAsync(string username)
    {
        return await _dbContext.BinItems
            .Where(b => b.Username == username)
            .OrderByDescending(b => b.DeletedAt)
            .ToListAsync();
    }

    public async Task<bool> DeleteFileAsync(string username, string filename)
    {
        filename = NormalizePath(filename);

        if (!await _blob.ExistsAsync(username, filename))
            return false;

        var props = await _blob.GetPropertiesAsync(username, filename);
        long bytes = props?.ContentLength ?? 0;

        var binId = Guid.NewGuid().ToString("N");
        var binStoragePath = $".bin/{binId}/{filename}";

        var binItem = new BinItem
        {
            Username = username,
            OriginalPath = filename,
            StoragePath = binStoragePath,
            IsFile = true,
            SizeBytes = bytes,
            DeletedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(30)
        };

        _dbContext.BinItems.Add(binItem);
        _dbContext.ShareLinks.RemoveRange(await GetShareLinksAsync(username, filename, isFile: true));
        await MoveBlobsAsync(username, [(filename, binStoragePath)], () => _dbContext.SaveChangesAsync());

        await _hub.Clients.User(username)
            .SendAsync("Event", (int)EventsType.FileDeleted, filename);

        return true;
    }

    public async Task<bool> DeleteFolderAsync(string username, string foldername)
    {
        foldername = NormalizePath(foldername);

        var allBlobs = await _blob.ListAllWithPropertiesAsync(username, foldername);
        if (allBlobs.Count == 0)
            return false;

        var binId = Guid.NewGuid().ToString("N");
        var totalBytes = allBlobs.Sum(blob => blob.Bytes);
        var moves = allBlobs
            .Select(blob => (blob.Path, $".bin/{binId}/{blob.Path}"))
            .ToList();

        var histories = await GetFolderHistoryAsync(username, foldername, allBlobs.Select(blob => blob.Path));

        foreach (var history in histories)
        {
            history.FilePath = $".bin/{binId}/" + history.FilePath;
        }

        var binItem = new BinItem
        {
            Username = username,
            OriginalPath = foldername,
            StoragePath = $".bin/{binId}/",
            IsFile = false,
            SizeBytes = totalBytes,
            DeletedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(30)
        };

        _dbContext.BinItems.Add(binItem);
        _dbContext.ShareLinks.RemoveRange(await GetShareLinksAsync(username, foldername.TrimEnd('/'), isFile: false));
        await MoveBlobsAsync(username, moves, () => _dbContext.SaveChangesAsync());

        await _hub.Clients.User(username)
            .SendAsync("Event", (int)EventsType.FolderDeleted, foldername);

        return true;
    }

    public async Task<bool> RestoreFromBinAsync(string username, long binItemId)
    {
        var binItem = await _dbContext.BinItems
            .FirstOrDefaultAsync(b => b.Id == binItemId && b.Username == username);

        if (binItem == null)
            return false;

        var moves = new List<(string From, string To)>();
        var histories = new List<FileHistory>();
        var duplicatePlaceholders = new List<string>();
        var prefix = binItem.StoragePath.TrimEnd('/') + "/";

        if (await IsNameTakenAsync(username, binItem.OriginalPath, binItem.IsFile))
            return false;

        if (binItem.IsFile)
        {
            if (await _blob.ExistsAsync(username, binItem.OriginalPath))
                return false;

            moves.Add((binItem.StoragePath, binItem.OriginalPath));
        }
        else
        {
            var allInBin = await _blob.ListAllFilesRecursiveAsync(username, binItem.StoragePath.TrimEnd('/'));
            var folderExists = await _blob.FolderExistsAsync(username, binItem.OriginalPath);

            foreach (var fullName in allInBin)
            {
                var relative = fullName.Substring($"{username}/".Length);
                var originalRelative = relative.Substring(prefix.Length);

                if (folderExists && !ShouldIgnoreFile(originalRelative) &&
                    await IsNameTakenAsync(username, originalRelative, isFile: true))
                    return false;

                if (!await _blob.ExistsAsync(username, originalRelative))
                    moves.Add((relative, originalRelative));
                else if (ShouldIgnoreFile(originalRelative))
                    duplicatePlaceholders.Add(relative);
                else
                    return false;
            }

            histories = await _dbContext.FileHistories
                .Where(f => f.Username == username && f.FilePath.StartsWith(prefix))
                .ToListAsync();
        }

        await MoveBlobsAsync(username, moves, async () =>
        {
            await MoveHistoryAsync(username, histories, path => path.Substring(prefix.Length));
            _dbContext.BinItems.Remove(binItem);
            await _dbContext.SaveChangesAsync();
        });

        foreach (var placeholder in duplicatePlaceholders)
            await _blob.DeleteAsync(username, placeholder);

        await _hub.Clients.User(username)
            .SendAsync("Event", (int)EventsType.BinRestored, binItem.OriginalPath);

        return true;
    }

    public async Task<bool> PermanentDeleteBinItemAsync(string username, long binItemId)
    {
        var binItem = await _dbContext.BinItems
            .FirstOrDefaultAsync(b => b.Id == binItemId && b.Username == username);

        if (binItem == null)
            return false;

        await DeleteBinItemAsync(binItem);

        await _hub.Clients.User(username)
            .SendAsync("Event", (int)EventsType.BinPermanentDeleted, binItem.OriginalPath);

        return true;
    }

    public async Task EmptyBinAsync(string username)
    {
        var items = await _dbContext.BinItems
            .Where(b => b.Username == username)
            .ToListAsync();

        foreach (var binItem in items)
            await DeleteBinItemAsync(binItem);

        if (items.Count > 0)
        {
            await _hub.Clients.User(username)
                .SendAsync("Event", (int)EventsType.BinEmptied, username);
        }
    }

    public async Task CleanExpiredBinItemsAsync()
    {
        var expired = await _dbContext.BinItems
            .Where(b => b.ExpiresAt <= DateTime.UtcNow)
            .ToListAsync();

        foreach (var binItem in expired)
        {
            try
            {
                await DeleteBinItemAsync(binItem);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not delete expired bin item {BinItemId}", binItem.Id);
            }
        }
    }

    private async Task DeleteBinItemAsync(BinItem binItem)
    {
        var username = binItem.Username;
        var storagePath = binItem.StoragePath.TrimEnd('/');

        if (binItem.IsFile)
        {
            await _blob.DeleteAsync(username, storagePath);
        }
        else
        {
            foreach (var fullName in await _blob.ListAllFilesRecursiveAsync(username, storagePath))
                await _blob.DeleteAsync(username, StripUserPrefix(username, fullName));
        }

        var histories = await GetBinItemHistoryAsync(binItem);
        var ids = histories.Select(h => h.Id).ToList();
        var storagePaths = histories.Select(h => h.StoragePath).Distinct().ToList();
        var pathsStillInUse = await _dbContext.FileHistories
            .Where(f => f.Username == username && storagePaths.Contains(f.StoragePath) && !ids.Contains(f.Id))
            .Select(f => f.StoragePath)
            .ToListAsync();

        foreach (var path in storagePaths.Except(pathsStillInUse))
            await _blob.DeleteAsync(username, StripUserPrefix(username, path));

        _dbContext.FileHistories.RemoveRange(histories);
        _dbContext.BinItems.Remove(binItem);
        await _dbContext.SaveChangesAsync();
    }

    private async Task<List<FileHistory>> GetBinItemHistoryAsync(BinItem binItem)
    {
        if (!binItem.IsFile)
        {
            var prefix = binItem.StoragePath.TrimEnd('/') + "/";
            return await _dbContext.FileHistories
                .Where(f => f.Username == binItem.Username && f.FilePath.StartsWith(prefix))
                .ToListAsync();
        }

        // The history of a deleted file stays at its original path, where a newer file or bin item can share it.
        var isShared = await _blob.ExistsAsync(binItem.Username, binItem.OriginalPath) ||
                       await _dbContext.BinItems.AnyAsync(b =>
                           b.Username == binItem.Username && b.IsFile &&
                           b.OriginalPath == binItem.OriginalPath && b.Id != binItem.Id);
        if (isShared)
            return [];

        var histories = await _dbContext.FileHistories
            .Where(f => f.Username == binItem.Username && f.FilePath == binItem.OriginalPath)
            .ToListAsync();

        return histories.Where(h => h.FilePath == binItem.OriginalPath).ToList();
    }

    public async Task<ShareLink> CreateShareLinkAsync(string username, string filePath)
    {
        filePath = NormalizePath(filePath);

        var token = Guid.NewGuid().ToString("N");
        var shareLink = new ShareLink
        {
            Token = token,
            Username = username,
            FilePath = filePath,
            CreatedAt = DateTime.UtcNow
        };

        _dbContext.ShareLinks.Add(shareLink);
        await _dbContext.SaveChangesAsync();

        return shareLink;
    }

    public async Task<ShareLink?> GetShareLinkByTokenAsync(string token)
    {
        var oldestValid = DateTime.UtcNow.AddDays(-ShareLinkDays);
        return await _dbContext.ShareLinks
            .FirstOrDefaultAsync(s => s.Token == token && s.CreatedAt > oldestValid);
    }

    public async Task RemoveExpiredShareLinksAsync()
    {
        var oldestValid = DateTime.UtcNow.AddDays(-ShareLinkDays);
        await _dbContext.ShareLinks
            .Where(s => s.CreatedAt <= oldestValid)
            .ExecuteDeleteAsync();
    }

    public async Task<bool> IsSharedAsync(string username, string filePath)
    {
        var oldestValid = DateTime.UtcNow.AddDays(-ShareLinkDays);
        var links = await GetShareLinksAsync(username, NormalizePath(filePath), isFile: true);
        return links.Any(s => s.CreatedAt > oldestValid);
    }

    public async Task RemoveShareLinksAsync(string username, string filePath)
    {
        _dbContext.ShareLinks.RemoveRange(await GetShareLinksAsync(username, NormalizePath(filePath), isFile: true));
        await _dbContext.SaveChangesAsync();
    }

    public async Task<bool> FileExistsAsync(string username, string filename)
    {
        filename = NormalizePath(filename);
        return await _blob.ExistsAsync(username, filename);
    }

    public async Task<bool> FolderExistsAsync(string username, string foldername)
    {
        foldername = NormalizePath(foldername);
        var list = await _blob.ListFolderAsync(username, foldername);
        return list.Count > 0;
    }

    private string GetContentType(string filename)
    {
        var ext = Path.GetExtension(filename).ToLowerInvariant();

        if (ext == ".ts" || ext == ".tsx")
            return "text/plain";

        if (ext == ".js" || ext == ".jsx")
            return "application/javascript";

        if (_contentTypeProvider.TryGetContentType(filename, out var contentType))
            return contentType;

        string[] textExts = new[]
        {
            ".txt", ".md", ".markdown", ".csv", ".log", ".json", ".xml", ".yml", ".yaml",
            ".ini", ".conf", ".config", ".env", ".bat", ".sh", ".ps1", ".cmd",
            ".c", ".cpp", ".h", ".hpp", ".cs", ".vb", ".java", ".py", ".rb", ".php",
            ".go", ".rs", ".swift", ".kt", ".kts", ".scala", ".clj", ".cljs",
            ".groovy", ".dart", ".sql", ".scss", ".sass", ".less", ".css",
            ".tex", ".r", ".m", ".pl", ".lua", ".fs", ".fsx", ".erl", ".ex", ".exs",
            ".f90", ".f", ".f77", ".f95", ".asm", ".s", ".mak", ".cmake",
            ".dockerfile", ".gitignore", ".gitattributes", ".editorconfig",
            ".properties", ".toml"
        };

        if (textExts.Contains(ext))
            return "text/plain";

        return "application/octet-stream";
    }
}
