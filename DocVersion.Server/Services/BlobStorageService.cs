using System.Runtime.CompilerServices;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;

namespace DocVersion.Server.Services
{
    public class BlobStorageService : FileStorage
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

        public override async Task UploadAsync(string username, string path, Stream content, CancellationToken ct = default)
        {
            var blobName = NormalizeBlobName(username, path);
            var blob = _container.GetBlobClient(blobName);
            await blob.UploadAsync(content, UploadOptions, ct);
        }

        public override async Task<(Stream? Stream, StoredFileInfo? Details)> DownloadAsync(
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
            var details = resp.Value.Details;
            return (resp.Value.Content, new StoredFileInfo(details.ContentLength, details.CreatedOn, details.LastModified));
        }

        public override async Task<bool> ExistsAsync(string username, string path, CancellationToken ct = default)
        {
            var blobName = NormalizeBlobName(username, path);
            var blob = _container.GetBlobClient(blobName);
            var exists = await blob.ExistsAsync(ct);
            return exists.Value;
        }

        public override async Task DeleteAsync(string username, string path, CancellationToken ct = default)
        {
            var blobName = NormalizeBlobName(username, path);
            var blob = _container.GetBlobClient(blobName);
            await blob.DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: ct);
        }

        protected override async IAsyncEnumerable<StoredFileEntry> ListByPrefixAsync(string prefix, [EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var item in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix, ct))
                yield return new StoredFileEntry(item.Name, item.Properties.ContentLength ?? 0, item.Properties.CreatedOn, item.Properties.LastModified);
        }

        public override async Task<StoredFileInfo?> GetPropertiesAsync(string username, string path, CancellationToken ct = default)
        {
            var blobName = NormalizeBlobName(username, path);
            var blob = _container.GetBlobClient(blobName);

            try
            {
                var props = (await blob.GetPropertiesAsync(cancellationToken: ct)).Value;
                return new StoredFileInfo(props.ContentLength, props.CreatedOn, props.LastModified);
            }
            catch
            {
                return null;
            }
        }

        public override async Task CopyAsync(string username, string sourcePath, string destPath, CancellationToken ct = default)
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
