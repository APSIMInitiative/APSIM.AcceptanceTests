using System.Globalization;

namespace AcceptanceTestsWebAPI.Utilities;

/// <summary>
/// Utilities for PullRequest 
/// </summary>
public static class PullRequest
{
    /// <summary>
    /// Creates a name for an AcceptanceJobEntity
    /// </summary>
    /// <param name="prNumber"></param>
    /// <param name="datetime"></param>
    /// <returns></returns>
    public static string CreateName(int prNumber, DateTime datetime)
    {
        return $"{datetime.ToString("yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture)}-acceptance-tests-pr-{prNumber}";
    }
}