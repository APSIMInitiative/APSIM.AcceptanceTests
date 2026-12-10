using Azure.Storage.Blobs;
using Azure.Storage;
using Azure.Storage.Sas;
using Microsoft.Extensions.Options;

namespace AcceptanceTestsWebAPI.Services;

/// <summary>Creates container clients using the configured storage account key.</summary>
public sealed class AzureBlobContainerProvider(IOptions<DatabaseFetchOptions> options) : IBlobContainerProvider
{
    public BlobContainerClient GetContainer(string containerName)
    {
        DatabaseFetchOptions settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.StorageAccountName))
            throw new InvalidOperationException("DatabaseFetch:StorageAccountName must be configured.");
        if (string.IsNullOrWhiteSpace(settings.StorageAccountKey))
            throw new InvalidOperationException("DatabaseFetch:StorageAccountKey must be configured.");

        Uri accountUri = new($"https://{settings.StorageAccountName}.blob.core.windows.net");
        var credential = new StorageSharedKeyCredential(settings.StorageAccountName, settings.StorageAccountKey);
        return new BlobServiceClient(accountUri, credential).GetBlobContainerClient(containerName);
    }

    public async Task CreateContainerIfNotExistsAsync(string containerName, CancellationToken cancellationToken)
    {
        await GetContainer(containerName).CreateIfNotExistsAsync(cancellationToken: cancellationToken);
    }

    public Uri GenerateUploadSasUri(string containerName, DateTimeOffset expiresOn)
    {
        BlobSasBuilder sasBuilder = new()
        {
            BlobContainerName = containerName,
            Resource = "c",
            ExpiresOn = expiresOn,
            Protocol = SasProtocol.Https
        };
        sasBuilder.SetPermissions(BlobContainerSasPermissions.Create | BlobContainerSasPermissions.Write);
        return GetContainer(containerName).GenerateSasUri(sasBuilder);
    }
}
