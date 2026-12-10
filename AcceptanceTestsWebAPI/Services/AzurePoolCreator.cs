namespace AcceptanceTestsWebAPI.Services;

/// <summary>Creates pools using the Azure Batch integration.</summary>
public sealed class AzurePoolCreator : IAzurePoolCreator
{
    public void CreatePool(string primaryAccessKey, string poolName)
    {
        Utilities.Azure.CreatePool(primaryAccessKey, poolName);
    }
}
