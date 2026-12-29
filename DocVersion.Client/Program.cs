using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DocVersion.Client;
using DocVersion.Core.Helpers;
using DocVersion.Core.Models;
using System.Net.Http.Headers;

class Program
{
    private static readonly SyncState syncState = new();

    private static readonly ConcurrentDictionary<string, bool> skippedPaths = new();

    private static readonly JsonSerializerOptions fileTreeJsonOptions = new(JsonSerializerDefaults.Web) { MaxDepth = 1024 };

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        if (args.Length < 2)
        {
            MessageColor("Usage: DocVersion.Client [pull|push|sync] <serverUrl> [email] [password]", ConsoleColor.Red);
            return 1;
        }

        var command = args[0].ToLowerInvariant();
        var serverUrl = NormalizeServerUrl(args[1]);
        var username = args.Length > 2 ? args[2] : null;
        var password = args.Length > 3 ? args[3] : null;
        var cwd = Directory.GetCurrentDirectory();

        MessageColor("Working directory: " + cwd, ConsoleColor.Cyan);

        try
        {
            LoginHandler? login = null;

            if (username != null || password != null)
            {
                if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
                {
                    MessageColor("Both username and password must be provided.", ConsoleColor.Red);
                    return 1;
                }

                login = new LoginHandler(serverUrl, username, password);
            }

            using var client = login != null ? new HttpClient(login) : new HttpClient();
            client.Timeout = TimeSpan.FromMinutes(10);

            if (login != null)
                await login.GetTokenAsync();

            syncState.Load(serverUrl, username, cwd);

            switch (command)
            {
                case "pull":
                    await Pull(client, serverUrl, cwd);
                    break;

                case "push":
                    await Push(client, serverUrl, cwd);
                    break;

                case "sync":
                    await Sync(client, serverUrl, cwd, login);
                    break;

                default:
                    MessageColor("Unknown command: " + command, ConsoleColor.Red);
                    return 1;
            }
        }
        catch (Exception ex)
        {
            MessageColor("Error: " + ex.Message, ConsoleColor.Red);
            return 1;
        }

        return 0;
    }

    internal static async Task<(Dictionary<string, FileMetadata> Files, long? AccountCreated)> GetServerTreeAsync(
        HttpClient client, string serverUrl, CancellationToken token = default)
    {
        var response = await client.GetAsync($"{serverUrl}/api/files?recursive=true", token);
        if (!response.IsSuccessStatusCode)
            throw new Exception("Failed to get file list from server: " + response.StatusCode);

        var files = await response.Content.ReadFromJsonAsync<Dictionary<string, FileMetadata>>(fileTreeJsonOptions, token)
                    ?? throw new Exception("The server returned an empty file list response.");

        if (files.Values.Any(entry => !entry.IsFile && entry.Content is null))
            throw new Exception("The server does not list files in subfolders. Update DocVersion.Server first. Nothing was changed.");

        SkipForbiddenNames(files);

        long? accountCreated = response.Headers.TryGetValues("X-Account-Created", out var values) &&
                               long.TryParse(values.First(), out var created) ? created : null;
        return (files, accountCreated);
    }

    private static void SkipForbiddenNames(Dictionary<string, FileMetadata> files, string parent = "")
    {
        foreach (var (name, entry) in files.ToList())
        {
            if (IsSkipped(name, parent + name))
                files.Remove(name);
            else if (entry.Content is not null)
                SkipForbiddenNames(entry.Content, $"{parent}{name}/");
        }
    }

    private static bool IsSkipped(string name, string path)
    {
        if (FileHelper.FindForbiddenName(name) is null)
            return false;

        if (skippedPaths.TryAdd(path, true))
            MessageColor($"Skipped {path}: the name does not work on Windows. Rename it to sync it.", ConsoleColor.Yellow);

        return true;
    }

    internal static bool IsSkipped(string path) => IsSkipped(path, path);

    private static async Task Pull(HttpClient client, string serverUrl, string cwd)
    {
        MessageColor("Pulling files from server...", ConsoleColor.Blue);

        var (files, accountCreated) = await GetServerTreeAsync(client, serverUrl);
        var flatServerFiles = ToFlatList(files).ToDictionary(entry => entry.Path, entry => entry.Metadata);

        var serverFilePaths = flatServerFiles.Where(entry => entry.Value.IsFile)
            .Select(entry => entry.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var serverFolderPaths = flatServerFiles.Where(entry => !entry.Value.IsFile)
            .Select(entry => entry.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var pulledItems = new Dictionary<string, FileMetadata>(flatServerFiles);

        foreach (var file in flatServerFiles.OrderBy(entry => entry.Value.IsFile))
        {
            var filename = file.Key;
            var metadata = file.Value;
            var localPath = Path.Combine(cwd, filename.Replace("/", Path.DirectorySeparatorChar.ToString()));

            if (metadata.IsFile)
            {
                MessageColor($"Pulling file: {filename} ({metadata.Bytes} bytes)", ConsoleColor.Gray);
                var fileResponse = await client.GetAsync($"{serverUrl}/api/items/{EncodePathForApi(filename)}");
                if (!fileResponse.IsSuccessStatusCode)
                {
                    MessageColor($"Failed to pull file {filename}: " + fileResponse.StatusCode, ConsoleColor.Red);
                    pulledItems.Remove(filename);
                    continue;
                }

                var content = await fileResponse.Content.ReadAsByteArrayAsync();
                EnsureDirectoryExists(localPath, cwd);
                await File.WriteAllBytesAsync(localPath, content);
                MessageColor($"Successfully pulled file: {filename}", ConsoleColor.Green);
            }
            else
            {
                if (!Directory.Exists(localPath))
                {
                    MessageColor($"Creating folder: {filename}", ConsoleColor.DarkYellow);
                    Directory.CreateDirectory(localPath);
                }
            }
        }

        syncState.ForgetOtherAccount(accountCreated);
        RememberPulledItems(pulledItems, cwd);
        syncState.Save();

        var localFiles = Directory.GetFiles(cwd, "*", SearchOption.AllDirectories);
        foreach (var localFile in localFiles)
        {
            var relativePath = Path.GetRelativePath(cwd, localFile).Replace("\\", "/");
            if (serverFilePaths.Contains(relativePath) || IsSkipped(relativePath))
                continue;

            try
            {
                if (File.Exists(localFile))
                {
                    File.Delete(localFile);
                    MessageColor($"Deleted file: {localFile}", ConsoleColor.DarkRed);
                }
            }
            catch (UnauthorizedAccessException)
            {
                MessageColor($"Error: You do not have permission to delete {localFile}", ConsoleColor.Red);
            }
            catch (IOException ex)
            {
                MessageColor($"Error: Could not delete {localFile}. It may be in use. {ex.Message}", ConsoleColor.Red);
            }
            catch (Exception ex)
            {
                MessageColor($"Unexpected error deleting {localFile}: {ex.Message}", ConsoleColor.Red);
            }
        }

        var localDirs = Directory.GetDirectories(cwd, "*", SearchOption.AllDirectories)
            .OrderByDescending(path => path.Length);

        foreach (var localDir in localDirs)
        {
            var relativeDirPath = Path.GetRelativePath(cwd, localDir).Replace("\\", "/");
            if (serverFolderPaths.Contains(relativeDirPath) || IsSkipped(relativeDirPath))
                continue;

            try
            {
                FileHelper.PrepareDirectoryForDelete(localDir);
                Directory.Delete(localDir, true);
                MessageColor($"Deleted folder: {localDir}", ConsoleColor.DarkRed);
            }
            catch (Exception ex)
            {
                MessageColor($"Could not delete folder {localDir}: {ex.Message}", ConsoleColor.DarkRed);
            }
        }
    }

    private static async Task Push(HttpClient client, string serverUrl, string cwd)
    {
        MessageColor("Pushing files to server...", ConsoleColor.Blue);

        var (serverFiles, _) = await GetServerTreeAsync(client, serverUrl);
        var flatServerFiles = ToFlatList(serverFiles).ToDictionary(entry => entry.Path, entry => entry.Metadata);

        var localTree = FileHelper.GetFolderContent(cwd);
        var flatLocalEntries = ToFlatList(localTree).ToList();

        foreach (var localFolder in flatLocalEntries.Where(entry => !entry.Metadata.IsFile).OrderBy(entry => entry.Path))
        {
            if (flatServerFiles.TryGetValue(localFolder.Path, out var existing) && !existing.IsFile)
                continue;

            MessageColor($"Creating folder on server: {localFolder.Path}", ConsoleColor.DarkYellow);

            using var request = new HttpRequestMessage(HttpMethod.Put, $"{serverUrl}/api/items/{EncodePathForApi(localFolder.Path)}");
            request.Headers.Add("X-Type", "folder");
            var content = new ByteArrayContent(Array.Empty<byte>());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Content = content;

            var folderResponse = await client.SendAsync(request);
            if (!folderResponse.IsSuccessStatusCode)
            {
                MessageColor($"Failed to create folder {localFolder.Path} on server: {folderResponse.StatusCode}", ConsoleColor.Red);
            }
            else
            {
                MessageColor($"Successfully created folder on server: {localFolder.Path}", ConsoleColor.Green);
            }
        }

        foreach (var localFile in flatLocalEntries.Where(entry => entry.Metadata.IsFile))
        {
            MessageColor($"Pushing file: {localFile.Path}", ConsoleColor.Gray);
            var fullLocalPath = Path.Combine(cwd, localFile.Path.Replace("/", Path.DirectorySeparatorChar.ToString()));

            try
            {
                using var fileStream = File.OpenRead(fullLocalPath);
                using var request = new HttpRequestMessage(HttpMethod.Put, $"{serverUrl}/api/items/{EncodePathForApi(localFile.Path)}");
                request.Headers.Add("X-Type", "file");
                var streamContent = new StreamContent(fileStream);
                streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                request.Content = streamContent;

                var putResponse = await client.SendAsync(request);
                if (!putResponse.IsSuccessStatusCode)
                {
                    MessageColor($"Failed to push file {localFile.Path}: " + putResponse.StatusCode, ConsoleColor.Red);
                }
                else
                {
                    MessageColor($"Successfully pushed file: {localFile.Path}", ConsoleColor.Green);
                }
            }
            catch (Exception ex)
            {
                MessageColor($"Failed to push file {localFile.Path}: {ex.Message}", ConsoleColor.Red);
            }
        }

        var localPaths = flatLocalEntries.Select(entry => entry.Path).ToHashSet();

        foreach (var serverFile in flatServerFiles.Where(entry => entry.Value.IsFile))
        {
            var filename = serverFile.Key;
            if (localPaths.Contains(filename))
                continue;

            var deleteResponse = await client.DeleteAsync($"{serverUrl}/api/items/{EncodePathForApi(filename)}");
            if (!deleteResponse.IsSuccessStatusCode)
            {
                MessageColor($"Failed to delete file {filename} from server: " + deleteResponse.StatusCode, ConsoleColor.Red);
            }
            else
            {
                MessageColor($"Deleted file from server: {filename}", ConsoleColor.DarkRed);
            }
        }

        foreach (var serverFile in flatServerFiles.Where(entry => !entry.Value.IsFile)
                     .OrderByDescending(entry => entry.Key.Count(ch => ch == '/')))
        {
            var foldername = serverFile.Key;
            if (localPaths.Contains(foldername))
                continue;

            var deleteResponse = await client.DeleteAsync($"{serverUrl}/api/items/{EncodePathForApi(foldername)}");
            if (!deleteResponse.IsSuccessStatusCode)
            {
                MessageColor($"Failed to delete folder {foldername} from server: " + deleteResponse.StatusCode, ConsoleColor.Red);
            }
            else
            {
                MessageColor($"Deleted folder from server: {foldername}", ConsoleColor.DarkRed);
            }
        }
    }

    private static async Task Sync(HttpClient client, string serverUrl, string cwd, LoginHandler? login)
    {
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler stop = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += stop;

        try
        {
            await new FolderSync(client, serverUrl, cwd, login, syncState).RunAsync(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            MessageColor("Stopping sync...", ConsoleColor.Yellow);
        }
        finally
        {
            Console.CancelKeyPress -= stop;
        }
    }

    internal static IEnumerable<(string Path, FileMetadata Metadata)> ToFlatList(
        Dictionary<string, FileMetadata> source,
        string currentFolder = "")
    {
        foreach (var entry in source)
        {
            var currentPath = string.IsNullOrEmpty(currentFolder) ? entry.Key : $"{currentFolder}/{entry.Key}";
            var normalizedPath = currentPath.Replace("\\", "/");
            yield return (normalizedPath, entry.Value);

            if (entry.Value.Content is null)
                continue;

            foreach (var nested in ToFlatList(entry.Value.Content, normalizedPath))
                yield return nested;
        }
    }

    private static string NormalizeServerUrl(string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = (url.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) ||
                   url.StartsWith("127.0.0.1", StringComparison.OrdinalIgnoreCase))
                ? $"http://{url}"
                : $"https://{url}";
        }

        return url.TrimEnd('/');
    }

    internal static string EncodePathForApi(string relativePath)
    {
        return string.Join("/",
            relativePath
                .Replace("\\", "/")
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.EscapeDataString));
    }

    internal static void MessageColor(string message, ConsoleColor color)
    {
        Console.ForegroundColor = color;
        Console.WriteLine(message);
        Console.ResetColor();
    }

    internal static void EnsureDirectoryExists(string filePath, string cwd)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(dir))
            dir = cwd;

        Directory.CreateDirectory(dir);
    }

    internal static string GetLocalPath(string cwd, string relativePath) =>
        Path.Combine(cwd, relativePath.Replace("/", Path.DirectorySeparatorChar.ToString()));

    private static void RememberPulledItems(Dictionary<string, FileMetadata> serverItems, string cwd)
    {
        syncState.Files.Clear();
        syncState.Folders.Clear();

        foreach (var (path, metadata) in serverItems)
        {
            var localPath = GetLocalPath(cwd, path);
            if (!metadata.IsFile)
            {
                if (Directory.Exists(localPath))
                    syncState.Folders.Add(path);
                continue;
            }

            var file = new FileInfo(localPath);
            if (file.Exists && file.Length == metadata.Bytes)
                syncState.Files[path] = new SyncedFile(file.Length, file.LastWriteTimeUtc, metadata.Changed);
        }
    }

    internal static async Task PutItemAsync(
        HttpClient client, string serverUrl, string path, HttpContent content, string type, CancellationToken token = default)
    {
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{serverUrl}/api/items/{EncodePathForApi(path)}")
        {
            Content = content
        };
        request.Headers.Add("X-Type", type);

        using var response = await client.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.InsufficientStorage)
            throw new HttpRequestException("Your storage on the server is full. Delete files and empty the recycle bin.", null, response.StatusCode);

        response.EnsureSuccessStatusCode();
    }
}
