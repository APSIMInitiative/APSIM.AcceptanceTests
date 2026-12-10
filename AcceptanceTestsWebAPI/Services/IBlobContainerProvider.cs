using Azure.Storage.Blobs;

namespace AcceptanceTestsWebAPI.Services;

/// <summary>Provides access to a run's Azure Blob Storage container.</summary>
public interface IBlobContainerProvider
{
    BlobContainerClient GetContainer(string containerName);

    Task CreateContainerIfNotExistsAsync(string containerName, CancellationToken cancellationToken);

    /// <summary>Generates an HTTPS-only SAS URI granting create/write access until the given expiry.</summary>
    /// <param name="containerName">The run's storage container.</param>
    /// <param name="expiresOn">The SAS expiration time.</param>
    Uri GenerateUploadSasUri(string containerName, DateTimeOffset expiresOn);
}
