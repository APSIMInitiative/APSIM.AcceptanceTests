using System.ComponentModel;
using System.Globalization;
using AcceptanceTestsWebAPI.Requests;

namespace AcceptanceTestsWebAPI.Utilities;

/// <summary>
/// Utilities for AcceptanceJobEntity 
/// </summary>
public static class PullRequestUtility
{
    /// <summary>
    /// Creates a name for an AcceptanceJobEntity
    /// </summary>
    /// <param name="prNumber"></param>
    /// <param name="datetime"></param>
    /// <returns></returns>
    public static string CreateName(string prNumber, DateTime datetime)
    {
        return $"{datetime.ToString("yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture)}-acceptance-tests-pr-{prNumber}";
    }

    /// <summary>
    /// Creates a ContainerName from an AcceptanceJobEntitys' Name.
    /// </summary>
    /// <param name="acceptanceJobEntityName"></param>
    /// <returns></returns>
    public static string CreateAzureStorageContainerName(string acceptanceJobEntityName )
    {
        string containerName = $"{acceptanceJobEntityName}-storage";
        // Azure has a hard limit of 63 characters. Make sure it doesn't exceed this limit.
        if (containerName.Length > 63)
            throw new Exception("The Azure storage container name contains more than 63 characters.");
        return $"{acceptanceJobEntityName}-storage";
    }
}