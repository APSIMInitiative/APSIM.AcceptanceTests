using Octokit;

namespace AcceptanceTestsWebAPI.Utilities;

/// <summary>
/// 
/// </summary>
public class GitHub
{
    private const string REPOSITORY_NAME = "ApsimX";
    private const string REPOSITORY_ORGANISATION = "APSIMInitiative";

    public static async Task<IEnumerable<string>> GetPullRequestAuthorsAsync(int pullRequestNumber)
    {
        string? personalAccessToken = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        if (string.IsNullOrEmpty(personalAccessToken))
            throw new Exception("Ava's GitHub login token is null or invalid");

        //Log onto GitHub
        GitHubClient client = new GitHubClient(new ProductHeaderValue("Ava"))
        {
            Credentials = new Credentials(personalAccessToken)
        };

        //Get all commits in the PR to capture co-authors/other committers
        IReadOnlyList<PullRequestCommit> commits = await client.PullRequest.Commits(REPOSITORY_ORGANISATION, REPOSITORY_NAME, pullRequestNumber);
        
        List<string> authors = new List<string>();
        foreach (PullRequestCommit commit in commits)
            if (commit.Author != null)
                authors.Add(commit.Author.Login);

        //return list of authors
        return authors.Distinct();
    }
}
