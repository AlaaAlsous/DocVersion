using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using DocVersion.Core.Helpers;
using DocVersion.Core.Models;
using Microsoft.AspNetCore.SignalR.Client;

namespace DocVersion.Client;

internal class FolderSync
{
    private const int BATCH_SIZE = 200;
    private const int MAX_PARALLEL_DELETES = 8;
    private const int MAX_SINGLE_FILE_EVENTS = 10;
    private const int WATCHER_BUFFER_BYTES = 64 * 1024;

    private static readonly TimeSpan loopInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan compareInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan quietTime = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan maxWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan storageFullPause = TimeSpan.FromMinutes(5);

    private static readonly HashSet<string> ignoredFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop.ini", "Thumbs.db", "ehthumbs.db", ".DS_Store", ".folder", "__folder_placeholder"
    };

    // The server keeps its own data in folders with these names and never lists them.
    private static readonly HashSet<string> ignoredRootNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".history", ".bin", "$RECYCLE.BIN", "System Volume Information"
    };

    private readonly HttpClient _client;
    private readonly string _serverUrl;
    private readonly string _cwd;
    private readonly LoginHandler? _login;
    private readonly SyncState _state;

    private readonly object _changesLock = new();
    private readonly Dictionary<string, (DateTime First, DateTime Last)> _localChanges = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _localRenames = new();

    private readonly ConcurrentQueue<(EventsType Type, string Payload)> _serverEvents = new();
    private readonly HashSet<string> _notYetListed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _failures = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _compareNow;
    private DateTime _uploadsPausedUntil;

    public FolderSync(HttpClient client, string serverUrl, string cwd, LoginHandler? login, SyncState state)
    {
        _client = client;
        _serverUrl = serverUrl;
        _cwd = cwd;
        _login = login;
        _state = state;
    }

    public async Task RunAsync(CancellationToken token = default)
    {
        Program.MessageColor("Syncing: comparing local files with the server...", ConsoleColor.Blue);
        await CompareWithServerAsync(isRunning: false, token);
        await ProcessLocalChangesAsync(waitForQuiet: false, token);

        await using var connection = new HubConnectionBuilder()
            .WithUrl($"{_serverUrl}/api/events/signalr", options =>
            {
                if (_login != null)
                    options.AccessTokenProvider = async () => await _login.GetTokenAsync();
            })
            .WithAutomaticReconnect(new ReconnectForeverPolicy())
            .Build();

        connection.On<int, object>("Event", (type, payload) =>
            _serverEvents.Enqueue(((EventsType)type, payload?.ToString() ?? "")));

        using var watcher = CreateWatcher();
        var connectTask = ConnectAsync(connection, token);

        Program.MessageColor("Sync running... Ctrl+C to stop", ConsoleColor.Cyan);

        try
        {
            var nextCompare = DateTime.UtcNow;
            while (true)
            {
                await Task.Delay(loopInterval, token);
                try
                {
                    if (!Directory.Exists(_cwd))
                        throw new InvalidOperationException($"The folder {_cwd} is not available.");

                    await ProcessServerEventsAsync(token);
                    await ProcessLocalChangesAsync(waitForQuiet: true, token);

                    if (_compareNow || DateTime.UtcNow >= nextCompare)
                    {
                        _compareNow = false;
                        nextCompare = DateTime.UtcNow + compareInterval;
                        await CompareWithServerAsync(isRunning: true, token);
                        nextCompare = DateTime.UtcNow + compareInterval;
                    }

                    _failures.Remove("");
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    ReportFailure("", ex);
                }
            }
        }
        finally
        {
            await connectTask;
        }
    }

    private async Task ConnectAsync(HubConnection connection, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await connection.StartAsync(token);
                Program.MessageColor("Connected to server.", ConsoleColor.Green);
                return;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Program.MessageColor($"Could not start SignalR connection: {ex.Message}", ConsoleColor.Red);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(10), token).ContinueWith(_ => { }, CancellationToken.None);
        }
    }

    private FileSystemWatcher CreateWatcher()
    {
        var watcher = new FileSystemWatcher(_cwd)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = WATCHER_BUFFER_BYTES,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
        };

        watcher.Created += (_, e) => AddLocalChange(GetRelativePath(e.FullPath), restartWait: true);
        watcher.Changed += (_, e) => AddLocalChange(GetRelativePath(e.FullPath), restartWait: true);
        watcher.Deleted += (_, e) => AddLocalChange(GetRelativePath(e.FullPath), restartWait: true);
        watcher.Renamed += (_, e) => AddLocalRename(GetRelativePath(e.OldFullPath), GetRelativePath(e.FullPath));
        watcher.Error += (_, _) => _compareNow = true;
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private void AddLocalChange(string path, bool restartWait)
    {
        if (IsIgnored(path))
            return;

        var now = DateTime.UtcNow;
        lock (_changesLock)
        {
            if (!_localChanges.TryGetValue(path, out var change))
                _localChanges[path] = (now, now);
            else if (restartWait)
                _localChanges[path] = (change.First, now);
        }
    }

    private void AddLocalRename(string oldPath, string newPath)
    {
        lock (_changesLock)
        {
            var origin = _localRenames.FirstOrDefault(rename => rename.Value == oldPath).Key ?? oldPath;
            if (origin == newPath)
                _localRenames.Remove(origin);
            else
                _localRenames[origin] = newPath;

            AddLocalChange(oldPath, restartWait: true);
            AddLocalChange(newPath, restartWait: true);
        }
    }

    private async Task ProcessLocalChangesAsync(bool waitForQuiet, CancellationToken token)
    {
        var waitingRenames = await ProcessLocalRenamesAsync(waitForQuiet, token);

        List<string> changes;
        lock (_changesLock)
        {
            changes = _localChanges.Keys
                .Where(path => !waitForQuiet || IsQuiet(path))
                .Where(path => !waitingRenames.Any(renamed => IsSameOrInside(path, renamed)))
                .ToList();

            foreach (var path in changes)
                _localChanges.Remove(path);
        }

        if (changes.Count == 0)
            return;

        var waitingMoves = await ProcessLocalMovesAsync(changes, token);
        foreach (var path in changes.Where(path => IsPartOfAny(path, waitingMoves)).ToList())
        {
            changes.Remove(path);
            AddLocalChange(path, restartWait: false);
        }

        await DeleteOnServerAsync(changes.Where(IsDeletedLocally).ToList(), token);

        foreach (var path in changes.Where(IsNewLocalFolder).OrderBy(path => path.Length))
            await TryAsync(path, () => CreateFolderOnServerAsync(path, token), token);

        foreach (var path in changes.Where(path => File.Exists(GetLocalPath(path))))
            await TryAsync(path, () => SyncLocalFileAsync(path, token), token);
    }

    private async Task<List<string>> ProcessLocalRenamesAsync(bool waitForQuiet, CancellationToken token)
    {
        List<KeyValuePair<string, string>> renames;
        var waiting = new List<string>();

        lock (_changesLock)
            renames = _localRenames.ToList();

        foreach (var (oldPath, newPath) in renames)
        {
            bool isReady;
            lock (_changesLock)
                isReady = !waitForQuiet || (IsQuiet(oldPath) && IsQuiet(newPath));

            if (isReady)
            {
                await TryAsync(newPath, async () =>
                {
                    isReady = false;
                    if (IsRenamedLocally(oldPath, newPath))
                        await RenameOnServerAsync(oldPath, newPath, token);
                    isReady = true;
                }, token);
            }

            if (!isReady)
            {
                waiting.Add(oldPath);
                waiting.Add(newPath);
                continue;
            }

            lock (_changesLock)
            {
                if (_localRenames.TryGetValue(oldPath, out var current) && current == newPath)
                    _localRenames.Remove(oldPath);
            }
        }

        return waiting;
    }

    private bool IsRenamedLocally(string oldPath, string newPath)
    {
        if (IsIgnored(newPath))
            return false;

        var isSameKind = _state.Files.ContainsKey(oldPath)
            ? File.Exists(GetLocalPath(newPath))
            : _state.Folders.Contains(oldPath) && Directory.Exists(GetLocalPath(newPath));

        return isSameKind && (IsSamePath(oldPath, newPath) || (!ExistsLocally(oldPath) && !IsKnown(newPath)));
    }

    private async Task RenameOnServerAsync(string oldPath, string newPath, CancellationToken token)
    {
        using var response = await _client.PostAsJsonAsync($"{_serverUrl}/api/files/rename", new
        {
            OldName = oldPath,
            NewName = newPath,
            IsFolder = _state.Folders.Contains(oldPath)
        }, token);

        if (response.IsSuccessStatusCode)
        {
            MoveInState(oldPath, newPath);
            Program.MessageColor($"[Local] Renamed on server: {oldPath} → {newPath}", ConsoleColor.Green);
        }
        else if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)
        {
            Program.MessageColor($"[Local] The server could not rename {oldPath}. It is deleted and uploaded as {newPath} instead.", ConsoleColor.Yellow);
        }
        else
        {
            response.EnsureSuccessStatusCode();
        }
    }

    // Windows reports a move to another folder as one deleted and one created item.
    private async Task<List<string>> ProcessLocalMovesAsync(List<string> changes, CancellationToken token)
    {
        var waiting = new List<string>();
        var deleted = changes.Where(IsDeletedLocally).Select(GetTopDeletedPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (deleted.Count == 0)
            return waiting;

        List<string> created;
        lock (_changesLock)
            created = _localChanges.Keys.Concat(changes).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        created.RemoveAll(path => IsKnown(path) || !ExistsLocally(path));
        if (created.Count == 0)
            return waiting;

        foreach (var deletedPath in deleted)
        {
            foreach (var oldPath in GetKnownFiles(deletedPath).Prepend(deletedPath))
            {
                var matches = created.Where(path => IsMoved(oldPath, path)).ToList();
                if (!IsKnown(oldPath) || matches is not [var newPath])
                    continue;

                var isHandled = false;
                if (changes.Contains(newPath))
                {
                    await TryAsync(newPath, async () =>
                    {
                        await MoveOnServerAsync(oldPath, newPath, token);
                        isHandled = true;
                    }, token);
                }

                if (!isHandled)
                    waiting.AddRange([deletedPath, newPath]);

                created.Remove(newPath);
            }
        }

        return waiting;
    }

    private bool IsMoved(string oldPath, string newPath)
    {
        if (!IsSamePath(Path.GetFileName(oldPath), Path.GetFileName(newPath)))
            return false;

        var files = GetKnownFiles(oldPath);
        return files.Count > 0 && files.All(path =>
        {
            var file = new FileInfo(GetLocalPath(newPath + path[oldPath.Length..]));
            return file.Exists && file.Length == _state.Files[path].Length && file.LastWriteTimeUtc == _state.Files[path].Modified;
        });
    }

    private async Task MoveOnServerAsync(string oldPath, string newPath, CancellationToken token)
    {
        var files = GetKnownFiles(oldPath).ToDictionary(path => newPath + path[oldPath.Length..], path => _state.Files[path]);
        var changedOnServer = new HashSet<string>();

        foreach (var path in files.Keys)
        {
            var oldFile = oldPath + path[newPath.Length..];
            if (await GetServerMetadataAsync(oldFile, token) is { } metadata && !IsSameServerVersion(oldFile, metadata))
                changedOnServer.Add(path);
        }

        await RenameOnServerAsync(oldPath, newPath, token);
        if (IsKnown(oldPath))
            return;

        foreach (var (path, synced) in files)
        {
            if (changedOnServer.Contains(path))
            {
                _state.Files[path] = synced;
                _compareNow = true;
                continue;
            }

            // Another file can have the same name, size and time. The server saves no new version of identical content.
            _state.Files.Remove(path);
            await TryAsync(path, () => UploadAsync(path, token), token);
        }
    }

    private List<string> GetKnownFiles(string path) =>
        _state.Files.ContainsKey(path) ? [path] : _state.Files.Keys.Where(file => IsSameOrInside(file, path)).ToList();

    private async Task DeleteOnServerAsync(List<string> changes, CancellationToken token)
    {
        var paths = changes.Select(GetTopDeletedPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var path in paths.Skip(BATCH_SIZE))
            AddLocalChange(path, restartWait: false);

        var deleted = new ConcurrentBag<string>();
        var failed = new ConcurrentBag<(string Path, Exception Error)>();
        var options = new ParallelOptions { MaxDegreeOfParallelism = MAX_PARALLEL_DELETES, CancellationToken = token };

        await Parallel.ForEachAsync(paths.Take(BATCH_SIZE), options, async (path, cancel) =>
        {
            try
            {
                using var response = await _client.DeleteAsync(GetItemUrl(path), cancel);
                if (response.StatusCode != HttpStatusCode.NotFound)
                    response.EnsureSuccessStatusCode();
                deleted.Add(path);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                failed.Add((path, ex));
            }
        });

        foreach (var (path, error) in failed)
            ReportFailure(path, error);

        foreach (var path in deleted)
        {
            RemoveFromState(path);
            Program.MessageColor($"[Local] Deleted on server: {path}", ConsoleColor.DarkRed);

            // The server can drop a folder together with its last file, so the folder is created again.
            var folder = GetParents(path).FirstOrDefault(parent => Directory.Exists(GetLocalPath(parent)));
            if (folder != null && _state.Folders.Remove(folder))
                AddLocalChange(folder, restartWait: false);
        }
    }

    private async Task CreateFolderOnServerAsync(string path, CancellationToken token)
    {
        await Program.PutItemAsync(_client, _serverUrl, path, new ByteArrayContent([]), "folder", token);
        AddFolderToState(path);
        _compareNow = true;
        Program.MessageColor($"[Local] Created folder on server: {path}", ConsoleColor.Green);
    }

    private async Task SyncLocalFileAsync(string path, CancellationToken token)
    {
        if (IsUnchangedSinceSync(path) || DateTime.UtcNow < _uploadsPausedUntil)
            return;

        var metadata = await GetServerMetadataAsync(path, token);
        if (metadata is { IsFile: false })
            throw new InvalidOperationException("The server has a folder with the same name.");

        if (metadata is not null && !IsSameServerVersion(path, metadata))
        {
            await DownloadAsync(path, metadata, token);
            return;
        }

        try
        {
            await UploadAsync(path, token);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.InsufficientStorage)
        {
            _uploadsPausedUntil = DateTime.UtcNow + storageFullPause;
            throw;
        }
    }

    private async Task UploadAsync(string path, CancellationToken token)
    {
        var file = new FileInfo(GetLocalPath(path));
        long length;
        DateTime modified;

        await using (var stream = file.OpenRead())
        {
            file.Refresh();
            (length, modified) = (file.Length, file.LastWriteTimeUtc);
            await Program.PutItemAsync(_client, _serverUrl, path, new StreamContent(stream), "file", token);
        }

        var metadata = await GetServerMetadataAsync(path, token)
                       ?? throw new InvalidOperationException("The server did not save the file.");

        _state.Files[path] = new SyncedFile(length, modified, metadata.Changed);
        _notYetListed.Add(path);
        AddParentsToState(path);
        Program.MessageColor($"Uploaded: {path}", ConsoleColor.Green);
    }

    private async Task DownloadAsync(string path, FileMetadata metadata, CancellationToken token)
    {
        var localPath = GetLocalPath(path);
        var content = await _client.GetByteArrayAsync(GetItemUrl(path), token);
        var localContent = File.Exists(localPath) ? await File.ReadAllBytesAsync(localPath, token) : null;

        if (localContent is null || !content.AsSpan().SequenceEqual(localContent))
        {
            if (localContent is not null && !IsUnchangedSinceSync(path))
            {
                var conflictPath = GetConflictPath(localPath);
                File.Copy(localPath, conflictPath);
                Program.MessageColor($"Both copies of {path} have changed. Your copy was saved as {Path.GetFileName(conflictPath)}", ConsoleColor.Yellow);
            }

            Program.EnsureDirectoryExists(localPath, _cwd);
            await File.WriteAllBytesAsync(localPath, content, CancellationToken.None);
            Program.MessageColor($"Downloaded: {path}", ConsoleColor.Green);
        }

        var file = new FileInfo(localPath);
        _state.Files[path] = new SyncedFile(file.Length, file.LastWriteTimeUtc, metadata.Changed);
        AddParentsToState(path);
    }

    private async Task ProcessServerEventsAsync(CancellationToken token)
    {
        var events = new List<(EventsType Type, string Payload)>();
        while (_serverEvents.TryDequeue(out var item))
            events.Add(item);

        foreach (var (type, path) in events)
        {
            var isRename = type is EventsType.FileRenamed or EventsType.FolderRenamed;
            if (path.Length == 0 || (!isRename && IsIgnored(path)))
                continue;

            switch (type)
            {
                case EventsType.FileCreated or EventsType.FileUpdated when events.Count <= MAX_SINGLE_FILE_EVENTS:
                    await TryAsync(path, async () =>
                    {
                        if (await GetServerMetadataAsync(path, token) is { IsFile: true } metadata)
                            await SyncServerFileAsync(path, metadata, isRunning: true, token);
                    }, token);
                    break;

                case EventsType.FileDeleted or EventsType.FolderDeleted:
                    _notYetListed.RemoveWhere(listed => IsSameOrInside(listed, path));
                    _compareNow |= IsKnown(path);
                    break;

                case EventsType.FolderCreated:
                    _compareNow |= !_state.Folders.Contains(path);
                    break;

                case EventsType.FileRenamed or EventsType.FolderRenamed:
                    await TryAsync(path, () => RenameLocallyAsync(path, token), token);
                    _compareNow = true;
                    break;

                case EventsType.FileCreated or EventsType.FileUpdated or EventsType.BinRestored:
                    _compareNow = true;
                    break;
            }
        }
    }

    private async Task RenameLocallyAsync(string payload, CancellationToken token)
    {
        if (payload.Split('|') is not [var oldPath, var newPath] || !IsKnown(oldPath) || !ExistsLocally(oldPath) || IsIgnored(newPath))
            return;

        if (!IsSamePath(oldPath, newPath) &&
            (ExistsLocally(newPath) || await GetServerMetadataAsync(oldPath, token) is not null))
            return;

        if (await GetServerMetadataAsync(newPath, token) is null)
            return;

        var (oldLocalPath, newLocalPath) = (GetLocalPath(oldPath), GetLocalPath(newPath));
        Program.EnsureDirectoryExists(newLocalPath, _cwd);
        if (File.Exists(oldLocalPath))
            File.Move(oldLocalPath, newLocalPath);
        else
            Directory.Move(oldLocalPath, newLocalPath);

        MoveInState(oldPath, newPath);
        Program.MessageColor($"[Server] Renamed: {oldPath} → {newPath}", ConsoleColor.Yellow);
    }

    private async Task CompareWithServerAsync(bool isRunning, CancellationToken token)
    {
        var (files, accountCreated) = await Program.GetServerTreeAsync(_client, _serverUrl, token);
        if (_state.ForgetOtherAccount(accountCreated))
            Program.MessageColor("This is a new account on the server. No local files are deleted.", ConsoleColor.Yellow);

        var serverItems = Program.ToFlatList(files)
            .Where(item => !IsIgnored(item.Path))
            .ToDictionary(item => item.Path, item => item.Metadata);
        var serverPaths = serverItems.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        DeleteItemsRemovedOnServer(serverPaths);
        _notYetListed.Clear();

        foreach (var (path, metadata) in serverItems.OrderBy(item => item.Value.IsFile))
        {
            token.ThrowIfCancellationRequested();
            if (metadata.IsFile)
                await TryAsync(path, () => SyncServerFileAsync(path, metadata, isRunning, token), token);
            else
                SyncServerFolder(path, isRunning);
        }

        foreach (var localPath in Directory.EnumerateFileSystemEntries(_cwd, "*", SearchOption.AllDirectories))
        {
            var path = GetRelativePath(localPath);
            if (!serverPaths.Contains(path) && !IsUnchangedSinceSync(path))
                AddLocalChange(path, restartWait: false);
        }

        _state.Save();
    }

    private async Task SyncServerFileAsync(string path, FileMetadata metadata, bool isRunning, CancellationToken token)
    {
        var isSameServerVersion = IsSameServerVersion(path, metadata);

        if (!File.Exists(GetLocalPath(path)))
        {
            if (isRunning && isSameServerVersion)
                AddLocalChange(path, restartWait: false);
            else
                await DownloadAsync(path, metadata, token);
        }
        else if (!IsUnchangedSinceSync(path))
        {
            AddLocalChange(path, restartWait: false);
        }
        else if (!isSameServerVersion)
        {
            await DownloadAsync(path, metadata, token);
        }
    }

    private void SyncServerFolder(string path, bool isRunning)
    {
        var localPath = GetLocalPath(path);
        if (isRunning && _state.Folders.Contains(path) && !Directory.Exists(localPath))
        {
            AddLocalChange(path, restartWait: false);
            return;
        }

        try
        {
            Directory.CreateDirectory(localPath);
            _state.Folders.Add(path);
        }
        catch (Exception ex)
        {
            ReportFailure(path, ex);
        }
    }

    private void DeleteItemsRemovedOnServer(HashSet<string> serverPaths)
    {
        foreach (var path in _state.Files.Keys.Where(path => !serverPaths.Contains(path)).ToList())
        {
            if (_notYetListed.Contains(path) || IsIgnored(path) || !IsUnchangedSinceSync(path))
            {
                _state.Files.Remove(path);
                continue;
            }

            try
            {
                var localPath = GetLocalPath(path);
                File.SetAttributes(localPath, FileAttributes.Normal);
                File.Delete(localPath);
                _state.Files.Remove(path);
                AddParentsToState(path);
                Program.MessageColor($"[Server] File deleted: {path}", ConsoleColor.DarkRed);
            }
            catch (Exception ex)
            {
                ReportFailure(path, ex);
            }
        }

        foreach (var path in _state.Folders.Where(path => !serverPaths.Contains(path)).OrderByDescending(path => path.Length).ToList())
        {
            if (_state.Files.Keys.Any(file => IsSameOrInside(file, path)))
                continue;

            _state.Folders.Remove(path);
            if (IsIgnored(path))
                continue;

            var localPath = GetLocalPath(path);

            try
            {
                if (!Directory.Exists(localPath) ||
                    Directory.EnumerateFileSystemEntries(localPath).Any(entry => !ignoredFiles.Contains(Path.GetFileName(entry))))
                    continue;

                FileHelper.PrepareDirectoryForDelete(localPath);
                Directory.Delete(localPath, true);
                Program.MessageColor($"[Server] Folder deleted: {path}", ConsoleColor.DarkRed);
            }
            catch (Exception ex)
            {
                ReportFailure(path, ex);
            }
        }
    }

    private async Task<FileMetadata?> GetServerMetadataAsync(string path, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, GetItemUrl(path));
        using var response = await _client.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();
        return new FileMetadata
        {
            IsFile = response.Headers.GetValues("X-Type").First() == "file",
            Changed = response.Headers.GetValues("X-Changed-At").First(),
            Bytes = long.Parse(response.Headers.GetValues("X-Bytes").First())
        };
    }

    private bool IsSameServerVersion(string path, FileMetadata metadata)
    {
        if (!_state.Files.TryGetValue(path, out var synced))
            return false;

        // A rename gives the file a new time on the server, which is not known until the server is asked.
        if (synced.ServerChanged.Length == 0 && synced.Length == metadata.Bytes)
            _state.Files[path] = synced = synced with { ServerChanged = metadata.Changed };

        return synced.ServerChanged == metadata.Changed;
    }

    private bool IsUnchangedSinceSync(string path)
    {
        var file = new FileInfo(GetLocalPath(path));
        return file.Exists &&
               _state.Files.TryGetValue(path, out var synced) &&
               synced.Length == file.Length &&
               synced.Modified == file.LastWriteTimeUtc;
    }

    private void MoveInState(string oldPath, string newPath)
    {
        foreach (var path in _state.Files.Keys.Where(path => IsSameOrInside(path, oldPath)).ToList())
        {
            _state.Files.Remove(path, out var synced);
            var movedPath = newPath + path[oldPath.Length..];
            _state.Files[movedPath] = synced! with { ServerChanged = "" };
            _notYetListed.Add(movedPath);
        }

        foreach (var path in _state.Folders.Where(path => IsSameOrInside(path, oldPath)).ToList())
        {
            _state.Folders.Remove(path);
            _state.Folders.Add(newPath + path[oldPath.Length..]);
        }

        AddParentsToState(newPath);
    }

    private void RemoveFromState(string path)
    {
        foreach (var file in _state.Files.Keys.Where(file => IsSameOrInside(file, path)).ToList())
            _state.Files.Remove(file);

        _state.Folders.RemoveWhere(folder => IsSameOrInside(folder, path));
    }

    private void AddFolderToState(string path)
    {
        _state.Folders.Add(path);
        AddParentsToState(path);
    }

    private void AddParentsToState(string path) => _state.Folders.UnionWith(GetParents(path));

    private bool IsKnown(string path) => _state.Files.ContainsKey(path) || _state.Folders.Contains(path);

    private bool IsDeletedLocally(string path) =>
        (_state.Files.ContainsKey(path) && !File.Exists(GetLocalPath(path))) ||
        (_state.Folders.Contains(path) && !Directory.Exists(GetLocalPath(path)));

    private bool IsNewLocalFolder(string path) => !_state.Folders.Contains(path) && Directory.Exists(GetLocalPath(path));

    private string GetTopDeletedPath(string path) => GetParents(path).LastOrDefault(IsDeletedLocally) ?? path;

    private bool ExistsLocally(string path) => Path.Exists(GetLocalPath(path));

    private bool IsQuiet(string path)
    {
        if (!_localChanges.TryGetValue(path, out var change))
            return true;

        var now = DateTime.UtcNow;
        return now - change.Last >= quietTime || now - change.First >= maxWait;
    }

    private async Task TryAsync(string path, Func<Task> action, CancellationToken token)
    {
        try
        {
            await action();
            _failures.Remove(path);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            ReportFailure(path, ex);
        }
    }

    // Failed items are tried again every few seconds, so the same error is only shown once.
    private void ReportFailure(string path, Exception error)
    {
        if (_failures.TryGetValue(path, out var message) && message == error.Message)
            return;

        _failures[path] = error.Message;
        Program.MessageColor(path.Length == 0
            ? $"Sync failed, trying again: {error.Message}"
            : $"Failed to sync {path}, trying again: {error.Message}", ConsoleColor.Red);
    }

    private string GetItemUrl(string path) => $"{_serverUrl}/api/items/{Program.EncodePathForApi(path)}";

    private string GetLocalPath(string path) => Program.GetLocalPath(_cwd, path);

    private string GetRelativePath(string fullPath) => Path.GetRelativePath(_cwd, fullPath).Replace("\\", "/");

    private static IEnumerable<string> GetParents(string path)
    {
        for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
            yield return path[..slash];
    }

    private static bool IsIgnored(string path) =>
        ignoredFiles.Contains(Path.GetFileName(path)) || ignoredRootNames.Contains(path.Split('/')[0]) || Program.IsSkipped(path);

    private static bool IsSamePath(string path, string other) => path.Equals(other, StringComparison.OrdinalIgnoreCase);

    private static bool IsSameOrInside(string path, string folder) =>
        IsSamePath(path, folder) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    private static bool IsPartOfAny(string path, List<string> others) =>
        others.Any(other => IsSameOrInside(path, other) || IsSameOrInside(other, path));

    private static string GetConflictPath(string localPath)
    {
        var name = $"{Path.GetFileNameWithoutExtension(localPath)} (conflict {DateTime.Now:yyyy-MM-dd HHmmss}){Path.GetExtension(localPath)}";
        return Path.Combine(Path.GetDirectoryName(localPath)!, name);
    }

    private class ReconnectForeverPolicy : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext context) =>
            TimeSpan.FromSeconds(Math.Min(context.PreviousRetryCount * 5, 30));
    }
}
