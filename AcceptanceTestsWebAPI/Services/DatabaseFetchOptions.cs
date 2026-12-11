namespace AcceptanceTestsWebAPI.Services;

/// <summary>Configures Azure storage access and the persistent local database directory.</summary>
public sealed class DatabaseFetchOptions
{
    /// <summary>Azure storage account name.</summary>
    public string StorageAccountName { get; set; } = string.Empty;
    /// <summary>Azure storage account access key. Keep this value secret.</summary>
    public string StorageAccountKey { get; set; } = string.Empty;
    /// <summary>Download root; relative paths are resolved against the API content root.</summary>
    public string Directory { get; set; } = string.Empty;
}
