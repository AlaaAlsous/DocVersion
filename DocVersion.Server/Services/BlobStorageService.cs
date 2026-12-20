using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;

namespace DocVersion.Server.Services
{
    public class BlobStorageService
    {
        private static readonly BlobUploadOptions UploadOptions = new()
        {
            TransferOptions = new StorageTransferOptions
            {
                InitialTransferSize = 8 * 1024 * 1024,
                MaximumTransferSize = 8 * 1024 * 1024,
                MaximumConcurrency = 2
            }
        };

        private readonly BlobContainerClient _container;

        public BlobStorageService(IConfiguration config)
        {
            string? keyVaultUrl = config["KeyVaultUrl"];
            string? connFromKeyVault = null;

            if (!string.IsNullOrEmpty(keyVaultUrl))
            {
                try
                {
                    var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
                    {
                        ExcludeManagedIdentityCredential = true
                    });
                    var client = new SecretClient(new Uri(keyVaultUrl), credential);
                    var secret = client.GetSecret("AzureBlob-ConnectionString");
                    connFromKeyVault = secret.Value.Value;
                }
                catch { }
            }

            string? connFromEnv = Environment.GetEnvironmentVariable("AzureBlob__ConnectionString");

            string? connFromConfig = config["AzureBlob:ConnectionString"];

            string? connectionString =
                FirstNonEmpty(connFromKeyVault, connFromEnv, connFromConfig)
                ?? throw new InvalidOperationException("AzureBlob ConnectionString missing.");

            string? containerName =
                Environment.GetEnvironmentVariable("AzureBlob__ContainerName")
                ?? config["AzureBlob:ContainerName"]
                ?? throw new InvalidOperationException("AzureBlob ContainerName missing.");

            _container = new BlobContainerClient(connectionString, containerName);
            _container.CreateIfNotExists();
        }
        private static string? FirstNonEmpty(params string?[] values)
        {
            foreach (var v in values)
                if (!string.IsNullOrWhiteSpace(v))
                    return v;
            return null;
        }

        private static string NormalizeBlobName(string username, string? path)
        {
            path ??= string.Empty;

            path = path.Replace("\\", "/").TrimStart('/');

            var blobName = $"{username}/{path}";

            // Uri resolves dot segments, which would reach another user's files.
            if (blobName.Split('/').Any(segment => segment is "." or ".."))
                throw FilePathException.Invalid();

            return blobName;
        }


        public async Task UploadAsync(string username, string path, System.IO.Stream content, CancellationToken ct = default)
        {
            var blobName = NormalizeBlobName(username, path);
            var blob = _container.GetBlobClient(blobName);
            await blob.UploadAsync(content, UploadOptions, ct);
        }

        public async Task<(System.IO.Stream? Stream, BlobDownloadDetails? Details)> DownloadAsync(
            string username,
            string path,
            CancellationToken ct = default)
        {
            var blobName = NormalizeBlobName(username, path);
            var blob = _container.GetBlobClient(blobName);

            var exists = await blob.ExistsAsync(ct);
            if (!exists.Value)
                return (null, null);

            var resp = await blob.DownloadAsync(ct);
            return (resp.Value.Content, resp.Value.Details);
        }

        public async Task<bool> ExistsAsync(string username, string path, CancellationToken ct = default)
        {
            var blobName = NormalizeBlobName(username, path);
            var blob = _container.GetBlobClient(blobName);
            var exists = await blob.ExistsAsync(ct);
            return exists.Value;
        }

        public async Task<bool> FolderExistsAsync(string username, string folder, CancellationToken ct = default)
        {
            var prefix = NormalizeBlobName(username, folder).TrimEnd('/') + "/";

            await foreach (var _ in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix, ct))
                return true;

            return false;
        }

        public async Task DeleteAsync(string username, string path, CancellationToken ct = default)
        {
            var blobName = NormalizeBlobName(username, path);
            var blob = _container.GetBlobClient(blobName);
            await blob.DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: ct);
        }

        public async Task<List<(string Name, bool IsFile, long Bytes, DateTimeOffset? Created, DateTimeOffset? Modified)>>
            ListFolderAsync(string username, string? folder, CancellationToken ct = default)
        {
            var prefix = string.IsNullOrWhiteSpace(folder)
                ? $"{username}/"
                : $"{username}/{folder.Replace("\\", "/").TrimEnd('/')}/";

            var results = new Dictionary<string, (bool IsFile, long Bytes, DateTimeOffset? Created, DateTimeOffset? Modified)>();

            await foreach (var item in _container.GetBlobsAsync(
                               BlobTraits.None,
                               BlobStates.None,
                               prefix,
                               ct))
            {
                var relative = item.Name.Substring(prefix.Length);

                if (string.IsNullOrWhiteSpace(relative))
                    continue;

                if (relative.StartsWith(".history", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (relative.StartsWith(".bin", StringComparison.OrdinalIgnoreCase))
                    continue;

                var slashIndex = relative.IndexOf('/');
                if (slashIndex == -1)
                {
                    results[relative] = (
                        true,
                        item.Properties.ContentLength ?? 0,
                        item.Properties.CreatedOn,
                        item.Properties.LastModified
                    );
                }
                else
                {
                    var folderName = relative[..slashIndex];

                    if (folderName.Equals(".history", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (folderName.Equals(".bin", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (string.IsNullOrWhiteSpace(folderName))
                        continue;

                    if (!results.TryGetValue(folderName, out var folderEntry))
                        folderEntry = (false, 0, null, null);

                    if (!folderEntry.IsFile)
                    {
                        folderEntry.Bytes += item.Properties.ContentLength ?? 0;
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
            var prefix = string.IsNullOrWhiteSpace(folder)
                ? $"{username}/"
                : $"{username}/{folder.Replace("\\", "/").TrimEnd('/')}/";

            var list = new List<string>();

            await foreach (var item in _container.GetBlobsAsync(
                               BlobTraits.None,
                               BlobStates.None,
                               prefix,
                               ct))
            {
                list.Add(item.Name);
            }

            return list;
        }

        public async Task<List<(string Path, long Bytes, DateTimeOffset? Created, DateTimeOffset? Modified)>>
            ListAllWithPropertiesAsync(string username, string? folder = null, CancellationToken ct = default)
        {
            var userPrefix = $"{username}/";
            var prefix = string.IsNullOrWhiteSpace(folder)
                ? userPrefix
                : $"{userPrefix}{folder.Replace("\\", "/").TrimEnd('/')}/";
            var list = new List<(string Path, long Bytes, DateTimeOffset? Created, DateTimeOffset? Modified)>();

            await foreach (var item in _container.GetBlobsAsync(
                               BlobTraits.None,
                               BlobStates.None,
                               prefix,
                               ct))
            {
                list.Add((
                    item.Name.Substring(userPrefix.Length),
                    item.Properties.ContentLength ?? 0,
                    item.Properties.CreatedOn,
                    item.Properties.LastModified));
            }

            return list;
        }

        public async Task<BlobProperties?> GetPropertiesAsync(string username, string path, CancellationToken ct = default)
        {
            var blobName = NormalizeBlobName(username, path);
            var blob = _container.GetBlobClient(blobName);

            try
            {
                var props = await blob.GetPropertiesAsync(cancellationToken: ct);
                return props.Value;
            }
            catch
            {
                return null;
            }
        }

        public async Task CopyAsync(string username, string sourcePath, string destPath, CancellationToken ct = default)
        {
            var sourceName = NormalizeBlobName(username, sourcePath);
            var destName = NormalizeBlobName(username, destPath);

            var source = _container.GetBlobClient(sourceName);
            var dest = _container.GetBlobClient(destName);

            var exists = await source.ExistsAsync(ct);
            if (!exists.Value)
                throw new InvalidOperationException("Source blob does not exist.");

            await dest.StartCopyFromUriAsync(source.Uri, cancellationToken: ct);

            while (true)
            {
                var props = await dest.GetPropertiesAsync(cancellationToken: ct);
                if (props.Value.CopyStatus == CopyStatus.Success)
                    return;

                if (props.Value.CopyStatus != CopyStatus.Pending)
                    throw new InvalidOperationException(
                        $"Copy to '{destPath}' did not complete: {props.Value.CopyStatus} {props.Value.CopyStatusDescription}");

                await Task.Delay(200, ct);
            }
        }
    }
}
