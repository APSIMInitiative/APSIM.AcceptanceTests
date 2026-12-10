namespace AcceptanceTestsWebAPI.Services;

/// <summary>Creates an Azure Batch pool.</summary>
public interface IAzurePoolCreator
{
    /// <summary>Creates the named pool using the Azure Batch account key.</summary>
    void CreatePool(string primaryAccessKey, string poolName);
}
