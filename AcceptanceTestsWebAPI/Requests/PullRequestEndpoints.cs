using System.Security.Cryptography;
using System.Text;
using AcceptanceTestsWebAPI.Data;
using AcceptanceTestsWebAPI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shared.Enums;

namespace AcceptanceTestsWebAPI.Requests;

/// <summary>Handles pull request lifecycle, job completion and database-fetch status requests.</summary>
public class PullRequestEndpoints
{
    private static readonly TimeSpan UploadSasLifetime = TimeSpan.FromMinutes(60);

    /// <summary>Identifies a job's task paths and the UTC timestamp used to create its name.</summary>
    public sealed record VerifyRequest(int PullRequest, string Author, string Actor);
    public sealed record VerifyResponse(string Status, string Token);
    public sealed record AuthResponse(string Status, string Token, DateTimeOffset ExpiresOn);

    public static IResult Auth(
        [FromHeader(Name = "X-Admin-Bootstrap-Key")] string? bootstrapKey,
        [FromServices] IConfiguration configuration,
        [FromServices] BearerTokenService bearerTokenService)
    {
        if (!IsValidAdminAuthKey(configuration, bootstrapKey))
            return Results.Unauthorized();

        BearerTokenService.IssueResult token = bearerTokenService.IssueReusableToken(BearerTokenService.Purposes.AdminAccess);
        return Results.Ok(new AuthResponse("ok", token.Token, token.ExpiresOn));
    }

    private static bool IsReusableTokenValidForAnyPurpose(
        BearerTokenService bearerTokenService,
        string? authorizationHeader,
        params string[] purposes)
    {
        return purposes.Any(purpose =>
            bearerTokenService.ValidateReusableToken(authorizationHeader, purpose) ==
                BearerTokenService.ReusableTokenValidationResult.Valid);
    }

    /// <summary>Creates a pull request record for the specified commit.</summary>
    /// <param name="db">Database context used to create the record.</param>
    /// <param name="pullRequest">Pull request number, such as <c>123</c>.</param>
    /// <param name="commit">Commit hash identifying the revision, such as <c>a1b2c3d</c>.</param>
    /// <param name="author">Author's name, such as <c>octocat</c>.</param>
    /// <param name="configuration">Application configuration containing the Azure Batch access key.</param>
    /// <param name="poolCreator">Creates the Azure Batch pool.</param>
    public async static Task<IResult> Verify(
        [FromBody]VerifyRequest request,
        [FromServices] BearerTokenService bearerTokenService,
        CancellationToken cancellationToken)
    {
        List<string> whitelist = ["par456", "ric394"]; //for testing

        //check if actor is allowed
        if (!whitelist.Contains(request.Actor))
            return Results.Forbid();

        //check if PR author is allowed
        if (!whitelist.Contains(request.Author))
            return Results.Forbid();

        //if both are allowed, login into github and get details of all authors on PR
        IEnumerable<string> allAuthors = await Utilities.GitHub.GetPullRequestAuthorsAsync(request.PullRequest);
        foreach(string author in allAuthors)
            if (!whitelist.Contains(author))
                return Results.Forbid();

        BearerTokenService.IssueResult openToken = await bearerTokenService.IssueAsync(BearerTokenService.Purposes.Open, cancellationToken);

        //if everyone is on the whitelist, happy times
        return Results.Ok(new VerifyResponse("ok", openToken.Token));
    }

    public sealed record OpenRequest(int PullRequest, string Commit, string Author);
    public sealed record OpenResponse(string Status, string Token, Guid Id, Uri UploadSas);

    /// <summary>Creates a pull request record and container, returning the initial upload SAS.</summary>
    /// <param name="db">Database context used to create the record.</param>
    /// <param name="pullRequest">Pull request number, such as <c>123</c>.</param>
    /// <param name="commit">Commit hash identifying the revision, such as <c>a1b2c3d</c>.</param>
    /// <param name="author">Author's name, such as <c>octocat</c>.</param>
    /// <param name="dateTime">UTC timestamp in <c>yyyy-MM-ddTHH:mm:ss</c> format.</param>
    /// <param name="configuration">Application configuration containing the Azure Batch access key.</param>
    /// <param name="poolCreator">Creates the Azure Batch pool.</param>
    /// <param name="containers">Creates the run's Azure Blob Storage container.</param>
    /// <param name="cancellationToken">Cancels asynchronous operations.</param>
    public async static Task<IResult> Open(
        string pullRequest,
        string commit,
        string author,
        string dateTime,
        [FromHeader(Name = "Authorization")] string? authorizationHeader,
        [FromServices] AcceptanceTestsDbContext db,
        [FromServices] IConfiguration configuration,
        [FromServices] IAzurePoolCreator poolCreator,
        [FromServices] IBlobContainerProvider containers,
        [FromServices] BearerTokenService bearerTokenService,
        CancellationToken cancellationToken)
    {
        IResult? tokenError = await ValidateBearerOrOneTimeTokenAsync(bearerTokenService, authorizationHeader, BearerTokenService.Purposes.Open, cancellationToken);
        if (tokenError != null)
            return tokenError;

        if (string.IsNullOrEmpty(pullRequest) ||
            pullRequest.Any(character => character < '0' || character > '9'))
        {
            return Results.BadRequest(new { status = "Invalid pull request number for an Azure Batch pool" });
        }

        if (!DateTime.TryParseExact(
                dateTime,
                "yyyy-MM-dd'T'HH:mm:ss",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal |
                    System.Globalization.DateTimeStyles.AdjustToUniversal,
                out DateTime parsedDateTime))
        {
            return Results.BadRequest(new
            {
                status = "dateTime must be a UTC timestamp in yyyy-MM-ddTHH:mm:ss format"
            });
        }

        string poolName = Utilities.PullRequestUtility.CreateName(pullRequest, parsedDateTime);
        if (poolName.Length > 64 || $"{poolName}-storage".Length > 63)
            return Results.BadRequest(new { status = "Invalid pull request number for an Azure Batch pool" });
        string containerName = Utilities.PullRequestUtility.CreateAzureStorageContainerName(poolName);

        if (await GetCurrentPullRequestFromDBWithoutTracking(db, pullRequest, commit, cancellationToken) != null)
            return Results.BadRequest(new { status = $"Pull Request with number {pullRequest} and commit hash {commit} already exists" });

        string? primaryAccessKey = configuration["AzureBatch:PrimaryAccessKey"];
        if (string.IsNullOrWhiteSpace(primaryAccessKey))
            throw new InvalidOperationException("AzureBatch:PrimaryAccessKey is not configured.");

        poolCreator.CreatePool(primaryAccessKey, poolName);
        await containers.CreateContainerIfNotExistsAsync(containerName, cancellationToken);
        DateTimeOffset uploadSasExpiresOn = DateTimeOffset.UtcNow.Add(UploadSasLifetime);
        Uri uploadSas = containers.GenerateUploadSasUri(containerName, uploadSasExpiresOn);

        AcceptanceJobEntity pr = new()
        {
            Id = Guid.NewGuid(),
            Name = poolName,
            PullRequestNumber = pullRequest,
            Commit = commit,
            Author = author,
            OpenTime = parsedDateTime,
            StartTime = parsedDateTime,
            NumberOfTasks = 0,
            NumberOfTasksCompleted = 0,
            Status = PullRequestStatus.Created,
            EndTime = parsedDateTime
        };

        await db.PullRequests.AddAsync(pr, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        BearerTokenService.IssueResult startToken = await bearerTokenService.IssueAsync(BearerTokenService.Purposes.Start, cancellationToken);

        return Results.Ok(new OpenResponse("ok", startToken.Token, pr.Id, uploadSas));
    }

    private static bool IsValidAdminAuthKey(IConfiguration configuration, string? bootstrapKey)
    {
        string? configuredKey = configuration["BearerJwt:SigningKey"];
        if (string.IsNullOrWhiteSpace(configuredKey))
            throw new InvalidOperationException("BearerJwt:SigningKey is not configured.");
        if (configuredKey.Length < 32)
            throw new InvalidOperationException("BearerJwt:SigningKey must be at least 32 characters long.");

        return !string.IsNullOrEmpty(bootstrapKey) &&
            CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(bootstrapKey),
                Encoding.UTF8.GetBytes(configuredKey));
    }

    /// <summary>Identifies the run to start and the job paths it will execute.</summary>
    public sealed record StartJSON(Guid id, string[] Paths);

    /// <summary>Starts an acceptance job for a pull request and records its task paths.</summary>
    /// <param name="request">Request containing the run ID returned by Open and its job paths.</param>
    /// <param name="db">Database context used to update the record.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async static Task<IResult> Start(
        [FromHeader(Name = "Authorization")] string? authorizationHeader,
        [FromBody]StartJSON request,
        [FromServices] AcceptanceTestsDbContext db,
        [FromServices] BearerTokenService bearerTokenService,
        CancellationToken cancellationToken)
    {
        IResult? tokenError = await ValidateBearerOrOneTimeTokenAsync(
            bearerTokenService,
            authorizationHeader,
            BearerTokenService.Purposes.Start,
            cancellationToken);
        if (tokenError != null)
            return tokenError;

        if (request.id == Guid.Empty)
            return Results.BadRequest(new { status = "Json fragment missing valid run id" });

        if (request.Paths == null || request.Paths.Length == 0)
            return Results.BadRequest(new { status = "Json fragment missing list of job paths" });

        if (request.Paths.Any(string.IsNullOrWhiteSpace))
            return Results.BadRequest(new { status = "Json fragment contains an invalid job path" });

        if (request.Paths.Distinct(StringComparer.Ordinal).Count() != request.Paths.Length)
            return Results.BadRequest(new { status = "Job paths must be unique within a run" });

        AcceptanceJobEntity? pr = await db.CurrentPullRequests.AsNoTracking().FirstOrDefaultAsync(
            row => row.Id == request.id,
            cancellationToken);

        if (pr == null)
            return Results.NotFound(new { status = $"Run with id {request.id} was not found" });

        if (pr.Status == PullRequestStatus.Running)
            return Results.Conflict(new { status = $"Pull Request with id {request.id} is already running" });

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            int started = await db.CurrentPullRequests
                .Where(row => row.Id == request.id && row.Status == pr.Status)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.NumberOfTasks, request.Paths.Length)
                    .SetProperty(row => row.NumberOfTasksCompleted, 0)
                    .SetProperty(row => row.StartTime, DateTime.UtcNow)
                    .SetProperty(row => row.Status, PullRequestStatus.Running), cancellationToken);
            if (started == 0)
                return Results.Conflict(new { status = $"Pull Request with id {request.id} is already running" });

            db.Tasks.AddRange(request.Paths.Select(path => new AcceptanceTaskEntity
            {
                RunId = request.id,
                Path = path
            }));
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return Results.Problem("Failed to start run due to a database update error.");
        }

        //Database is updated, start off jobs to azure
        try
        {
            Utilities.Azure.CreateJobs(request.Paths, pr.Name, pr.PullRequestNumber);
        }
        catch (DbUpdateException)
        {
            return Results.Problem("Failed to start run due to a database update error.");
        }
        
        return Results.Ok(new { status = "ok" });
    }

    /// <summary>Reports a completed task after its output has been uploaded to Azure storage.</summary>
    public sealed record JobCompleteJSON(string PullRequest, string Commit, string Path, double Time, string[] Data, string ContainerName);
    /// <summary>Records that a task completed and increments the completed-task count once.</summary>
    /// <param name="db">Database context used to update the completion count.</param>
    /// <param name="request">Request containing the run container, completed file path, elapsed time, and job data.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <example>
    /// <code>
    /// {
    ///   "pullRequest": "123",
    ///   "commit": "a1b2c3d",
    ///   "path": "Tests/Wheat.apsimx",
    ///   "time": 12.5,
    ///   "data": ["passed"],
    ///   "containerName": "2026-11-12-acceptance-tests-pr-123-storage"
    /// }
    /// </code>
    /// </example>
    public async static Task<IResult> JobComplete(AcceptanceTestsDbContext db, [FromBody]JobCompleteJSON request, CancellationToken cancellationToken)
    {
        string pullRequest = request.PullRequest;
        if (string.IsNullOrEmpty(pullRequest))
            return Results.BadRequest(new { status = "Json fragment missing pullRequest number" });

        string commit = request.Commit;
        if (string.IsNullOrEmpty(commit))
            return Results.BadRequest(new { status = "Json fragment missing commit hash" });

        string path = request.Path;
        if (string.IsNullOrWhiteSpace(path))
            return Results.BadRequest(new { status = "Json fragment missing file path that was run" });

        if (string.IsNullOrWhiteSpace(request.ContainerName))
            return Results.BadRequest(new { status = "Json fragment missing storage container name" });

        List<string> data = new List<string>();
        if (request.Data != null)
            foreach (string d in request.Data)
                if (!string.IsNullOrEmpty(d))
                    data.Add(d);
        if (data.Count == 0)
            return Results.BadRequest(new { status = "Json fragment missing list of file paths" });

        string jobName = request.ContainerName.EndsWith("-storage", StringComparison.Ordinal)
            ? request.ContainerName[..^"-storage".Length]
            : string.Empty;
        AcceptanceJobEntity? pr = string.IsNullOrEmpty(jobName)
            ? null
            : await GetPullRequestByJobNameFromDBWithoutTracking(
                db, jobName, cancellationToken);
        if (pr == null)
        {
            if (await GetCurrentPullRequestFromDBWithoutTracking(db, pullRequest, commit, cancellationToken) == null)
            {
                string status = $"Pull Request with number {pullRequest} and commit hash {commit} " +
                    "was not found in the database";
                return Results.BadRequest(new { status });
            }
            return Results.Conflict(new { status = "The container does not identify the current run" });
        }

        if (pr.PullRequestNumber != pullRequest || pr.Commit != commit ||
            pr.ContainerName != request.ContainerName)
            return Results.Conflict(new { status = "The container does not identify the current run" });

        // Mark the task and increment the count in one transaction. The predicate also
        // rechecks the current run so concurrent or late notifications cannot advance it.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        int completed = await db.Tasks.Where(job => job.RunId == pr.Id && job.Path == path && !job.Completed &&
                db.CurrentPullRequests.Any(row => row.Id == pr.Id && row.Status == PullRequestStatus.Running))
            .ExecuteUpdateAsync(setters => setters.SetProperty(job => job.Completed, true), cancellationToken);
        if (completed == 1)
        {
            await db.CurrentPullRequests.Where(row => row.Id == pr.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.NumberOfTasksCompleted, row => row.NumberOfTasksCompleted + 1), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { status = "ok" });
        }

        // A retry is successful even after the run closes, but not after a different run starts.
        bool alreadyCompleted = await db.Tasks.AsNoTracking().AnyAsync(
            job => job.RunId == pr.Id && job.Path == path && job.Completed &&
                db.CurrentPullRequests.Any(row => row.Id == pr.Id), cancellationToken);
        if (!alreadyCompleted)
            return Results.Conflict(new { status = "Job is not part of the current running pull request" });

        return Results.Ok(new { status = "ok" });
    }

    /// <summary>Gets the current job for the specified pull request and commit.</summary>
    /// <param name="db">Database context used to look up the record.</param>
    /// <param name="pullRequest">Pull request number, such as <c>11745</c>.</param>
    /// <param name="commit">Commit hash identifying the revision, such as <c>e027fb703d8a8ee8688bdf80b862a4ebb71dbddf</c>.
    /// This is a full length commit hash.
    /// </param>
    /// <example>
    /// <code>Get(db, "11745", "e027fb703d8a8ee8688bdf80b862a4ebb71dbddf")</code>
    /// </example>
    public async static Task<IResult> Get(AcceptanceTestsDbContext db, string pullRequest, string commit)
    {
        AcceptanceJobEntity? pr = await GetCurrentPullRequestFromDBWithoutTracking(db, pullRequest, commit);
        if (pr == null)
            return Results.BadRequest(new { status = $"Pull Request with number {pullRequest} and commit hash {commit} was not found in the database" });

        return Results.Ok(pr); 
    }

    /// <summary>Fetch status for a particular pull request run.</summary>
    public sealed record DatabaseFetchResponse(Guid RunId, string ContainerName, string Status, int Attempts, int DownloadedFiles, string? Error);

    /// <summary>Gets the database fetch status for a run.</summary>
    public async static Task<IResult> GetDatabaseFetch(
        AcceptanceTestsDbContext db,
        string pullRequest,
        string commit,
        string containerName,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(containerName) ||
            !containerName.EndsWith("-storage", StringComparison.Ordinal))
            return Results.NotFound(new { status = "Run not found" });
        string jobName = containerName[..^"-storage".Length];
        if (string.IsNullOrEmpty(jobName))
            return Results.NotFound(new { status = "Run not found" });
        var run = await db.PullRequests.AsNoTracking()
            .Where(row => row.Name == jobName)
            .Select(row => new
            {
                row.Id,
                row.PullRequestNumber,
                row.Commit,
                row.FetchStatus,
                row.FetchAttempts,
                row.DownloadedFiles,
                row.FetchError
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (run == null || run.PullRequestNumber != pullRequest || run.Commit != commit)
            return Results.NotFound(new { status = "Run not found" });
        return Results.Ok(new DatabaseFetchResponse(run.Id, containerName, run.FetchStatus.ToString(), run.FetchAttempts, run.DownloadedFiles, run.FetchError));
    }

    /// <summary>Lists the current job for each pull request and commit.</summary>
    /// <param name="db">Database context containing the records.</param>
    /// <example>
    /// <code>List(db)</code>
    /// </example>
    public async static Task<IResult> List(AcceptanceTestsDbContext db)
    {
        return Results.Ok(db.CurrentPullRequests);
    }

    /// <summary>Deletes all jobs for the specified pull request and commit when the token is valid.</summary>
    /// <param name="db">Database context used to remove the record.</param>
    /// <param name="pullRequest">Pull request number of the record to delete, such as <c>123</c>.</param>
    /// <param name="commit">Commit hash of the record to delete, such as <c>a1b2c3d</c>.</param>
    /// <example>
    /// <code>Delete(db, "123", "a1b2c3d")</code>
    /// </example>
    public async static Task<IResult> Delete(AcceptanceTestsDbContext db, string pullRequest, string commit)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        AcceptanceJobEntity? pr = await GetCurrentPullRequestFromDBWithoutTracking(db, pullRequest, commit);
        if (pr == null)
            return Results.BadRequest(new { status = $"Pull Request with number {pullRequest} and commit hash {commit} was not found in the database" });

        await db.PullRequests.Where(row => row.PullRequestNumber == pullRequest && row.Commit == commit).ExecuteDeleteAsync();
        await transaction.CommitAsync();
        return Results.Ok(new { status = "ok" });
    }

    /// <summary>Deletes all job attempts when the token is valid.</summary>
    /// <param name="db">Database context containing the records to remove.</param>
    /// <example>
    /// <code>DeleteAll(db)</code>
    /// </example>
    public async static Task<IResult> DeleteAll(AcceptanceTestsDbContext db)
    {
        await db.PullRequests.ExecuteDeleteAsync();
        return Results.Ok(new { status = "ok" });
    }

    /// <summary>Finds a specific job by its globally unique name.</summary>
    /// <param name="db">Database context used to query the record.</param>
    /// <param name="jobName">Name identifying the run.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <example>
    /// <code>
    /// GetPullRequestByJobNameFromDBWithoutTracking(db, "job-name", cancellationToken)
    /// </code>
    /// </example>
    private async static Task<AcceptanceJobEntity?> GetPullRequestByJobNameFromDBWithoutTracking(
        AcceptanceTestsDbContext db, string jobName, CancellationToken cancellationToken)
    {
        return await db.PullRequests.AsNoTracking().FirstOrDefaultAsync(
            row => row.Name == jobName, cancellationToken);
    }

    private static bool IsJobNameUniqueConstraintViolation(SqliteException exception)
    {
        return exception.SqliteExtendedErrorCode == 2067 &&
            exception.Message.Contains("PullRequests.Name", StringComparison.Ordinal);
    }

    /// <summary>Finds the current job by pull request number and commit hash.</summary>
    /// <param name="db">Database context used to query the record.</param>
    /// <param name="pullRequest">Pull request number to find, such as <c>123</c>.</param>
    /// <param name="commit">Commit hash identifying the revision.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    private async static Task<AcceptanceJobEntity?> GetPullRequestWithoutTracking (
        AcceptanceTestsDbContext db, 
        Guid id, 
        CancellationToken cancellationToken = default)
    {
        return await db.CurrentPullRequests.AsNoTracking().FirstAsync(row => row.Id == id, cancellationToken);
    }

    /// <summary>Finds the current job by pull request number and commit hash.</summary>
    /// <param name="db">Database context used to query the record.</param>
    /// <param name="pullRequest">Pull request number to find, such as <c>123</c>.</param>
    /// <param name="commit">Commit hash identifying the revision.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    private async static Task<AcceptanceJobEntity?> GetCurrentPullRequestFromDBWithoutTracking(
        AcceptanceTestsDbContext db, string pullRequest, string commit, CancellationToken cancellationToken = default)
    {
        return await db.CurrentPullRequests.AsNoTracking().FirstOrDefaultAsync(row =>
            row.PullRequestNumber == pullRequest &&
            row.Commit == commit, cancellationToken);
    }

    private static async Task<IResult?> ValidateBearerOrOneTimeTokenAsync(
        BearerTokenService bearerTokenService,
        string? authorizationHeader,
        string expectedPurpose,
        CancellationToken cancellationToken)
    {
        BearerTokenService.ReusableTokenValidationResult reusableResult =
            bearerTokenService.ValidateReusableToken(authorizationHeader, BearerTokenService.Purposes.EndpointAccess);
        if (reusableResult == BearerTokenService.ReusableTokenValidationResult.Valid)
            return null;

        bool isAdminToken = IsReusableTokenValidForAnyPurpose(
            bearerTokenService,
            authorizationHeader,
            BearerTokenService.Purposes.AdminAccess);
        if (isAdminToken)
            return null;

        BearerTokenService.ValidationResult result = await bearerTokenService.ConsumeIfOneTimeTokenAsync(
            authorizationHeader,
            expectedPurpose,
            cancellationToken);

        return result switch
        {
            BearerTokenService.ValidationResult.NotOneTimeToken => Results.Unauthorized(),
            BearerTokenService.ValidationResult.Consumed => null,
            BearerTokenService.ValidationResult.AlreadyUsedOrExpired => Results.Conflict(
                new { status = "One-time token has already been used or expired" }),
            BearerTokenService.ValidationResult.WrongPurpose => Results.Unauthorized(),
            _ => Results.Unauthorized()
        };
    }

}