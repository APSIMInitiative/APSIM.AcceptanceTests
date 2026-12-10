# Database fetch workflow

This document describes how the API retrieves acceptance-test output databases
from Azure Blob Storage. It is separate from the API's own SQLite database:
SQLite stores pull request attempts, task and fetch state; the downloaded `.db`
files are retained as files on disk.

Database downloads are temporarily disabled: the worker registration is
commented out, so completed runs remain queued until it is re-enabled.
The sequence below describes the workflow when the worker is enabled.

## Entity hierarchy

```text
Pull request + commit
  |-- Run 1 / job (AcceptanceJobEntity)
  |     |-- Task: Wheat path (AcceptanceTaskEntity)
  |     `-- Task: Barley path (AcceptanceTaskEntity)
  `-- Run 2 / job (AcceptanceJobEntity)
        |-- Task: Wheat path (AcceptanceTaskEntity)
        `-- Task: Barley path (AcceptanceTaskEntity)
```

Each run is a separate job attempt for the same pull request and commit. Each
task is identified by its path, called a job path by the API. Each attempt has
its own job ID and fetch state, and a container once started. Attempts are
grouped by pull request and commit. The pull request get and list endpoints
show only the current attempt; the fetch endpoint can inspect earlier attempts
by container name.

## End-to-end sequence

1. **Register the pull request.** `GET /api/pr/open` creates the Azure pool,
   initial run record and its storage container for the pull request number,
   commit, author and UTC timestamp. The API requires this record before a run
   can start, and the same timestamp must be supplied to the initial start request.
2. **Start a run.** `POST /api/pr/start` supplies the pull request, commit,
   timestamp and a non-empty list of distinct job paths. The timestamp
   determines the Azure job name, and its container name adds `-storage`.
   `PullRequestEndpoints.Start` validates the request, starts the existing
   created job on the first run, or creates a new current job for a rerun.
   It records a task for each path and sets the job to `Running`. The job's
   fetch state starts in `WaitingForJobs`. The job name (without `-storage`)
   is stored in `AcceptanceJobEntity.Name`, and its container name is derived
   from that value. A job name cannot be reused for a run of the same pull
   request and commit; a running job cannot be started again.
3. **Get an upload URL.** The workflow calls `POST /api/pr/upload-sas` with
   the run identity and the `X-Upload-Sas-Key` API secret. The API only issues
   a URL for the current running attempt. The SAS grants HTTPS create/write
   access to that run's container for 30 minutes; treat the URL as a bearer
   credential and keep it out of logs.
4. **Upload and report each task.** The external runner uploads its output
   directly to Azure using the SAS URL, then calls `POST /api/pr/jobcomplete`
   with the same pull request, commit and container name, plus the task path
   and result data. Each distinct task increments the completed count once.
   Repeating a completed task's notification is safe while that run is still
   current; unknown paths and notifications for a superseded run are rejected.
   A task may produce no database, but must report completion only after all
   of its uploads finish. The endpoint requires at least one non-empty `data`
   item, but does not persist `data` or `time`.
5. **Queue the fetch.** Every 15 seconds, `DatabaseManager` checks running
   jobs. When all tasks have reported completion, it closes the API's job
   record and changes the fetch state to `Pending` in one atomic SQLite
   update. This does not close the GitHub pull request. If the manager finds
   a job still incomplete more than 30 minutes after its start, it marks the
   job `Timeout` and its fetch state `TimedOut` instead of queuing a fetch.
5. **Claim and download.** `DatabaseFetchWorker` looks for due pending runs
   and abandoned, expired leases. It claims one run, sets it to `Fetching`,
   and calls `DatabaseBlobFetcher` with the run ID and container name. The
   fetcher lists blobs under `databases/` in that container and downloads
   `.db` files, including those in nested directories.
6. **Record the outcome.** On success, the worker changes the run to
   `Completed` and stores the number of files downloaded. An empty listing is
   successful and produces a count of zero. On failure it logs the exception,
   records a generic error, and schedules a retry. Call
   `GET /api/pr/fetch?pullRequest=123&commit=a1b2c3d&containerName=...` to
   inspect the run ID, status, attempts, downloaded count and latest error.

The fetcher lists the container rather than using task paths to construct
blob names. Outputs must not be modified after a task reports completion.
Examples of the request bodies and deployment settings are in the
[API README](../AcceptanceTestsWebAPI/README.md).

## Responsibilities

| Class or component | Role |
| --- | --- |
| [`Program`](../AcceptanceTestsWebAPI/Program.cs) | Maps the pull request lifecycle and fetch-status HTTP endpoints. |
| [`PullRequestEndpoints`](../AcceptanceTestsWebAPI/Requests/PullRequestEndpoints.cs) | Validates requests, starts jobs, creates tasks, records idempotent task completion, and exposes fetch status. The task update and count increment are transactional. |
| [`AcceptanceJobEntity`](../AcceptanceTestsWebAPI/Data/AcceptanceJobEntity.cs) | Stores one attempt's PR metadata, Azure job name, execution status, counts and durable fetch state. The storage container is derived from the job name. |
| [`AcceptanceTaskEntity`](../AcceptanceTestsWebAPI/Data/AcceptanceTaskEntity.cs) and [`DatabaseFetchStatus`](../AcceptanceTestsWebAPI/Data/DatabaseFetchStatus.cs) | Track each task path's completion and the attempt's fetch state. |
| [`AcceptanceTestsDbContext`](../AcceptanceTestsWebAPI/Data/AcceptanceTestsDbContext.cs) | Persists attempts and tasks in SQLite; enforces one current attempt, unique containers per PR and commit, and unique task paths per attempt. |
| [`DatabaseManager`](../AcceptanceTestsWebAPI/Data/DatabaseManager.cs) | Polls running pull requests, closes completed runs and queues downloads, or marks incomplete runs as timed out. |
| [`DatabaseFetchWorker`](../AcceptanceTestsWebAPI/Services/DatabaseFetchWorker.cs) | Polls the durable queue, claims and renews leases, calls the fetcher, and records success or schedules retries. |
| [`IDatabaseBlobFetcher`](../AcceptanceTestsWebAPI/Services/IDatabaseBlobFetcher.cs) and [`DatabaseBlobFetcher`](../AcceptanceTestsWebAPI/Services/DatabaseBlobFetcher.cs) | Define and implement downloading the database files for one run. |
| [`IBlobContainerProvider`](../AcceptanceTestsWebAPI/Services/IBlobContainerProvider.cs) and [`AzureBlobContainerProvider`](../AcceptanceTestsWebAPI/Services/AzureBlobContainerProvider.cs) | Obtain a container client for the configured Azure account using its account key. |
| [`DatabaseFetchOptions`](../AcceptanceTestsWebAPI/Services/DatabaseFetchOptions.cs) | Holds the storage account URI and local download directory. |
| [`Builder`](../AcceptanceTestsWebAPI/Configuration/Builder.cs) and [`Application`](../AcceptanceTestsWebAPI/Configuration/Application.cs) | Register the services and SQLite context, and apply EF Core migrations at startup except in the `Testing` environment. |

## State, leases and retries

```text
WaitingForJobs --all tasks complete--> Pending --claimed--> Fetching --success--> Completed
       |                                ^                    |
       |                                +------failure-------+
       +--run timeout--> TimedOut
```

`Pending` includes runs waiting for their retry time. The worker processes
at most one run per polling iteration, with a 15-second timer. Claims are
conditional updates so concurrent workers cannot both claim the same eligible
run. A claim increments the attempt count and receives a unique lease valid
for five minutes; the worker renews it every minute during the download.
Only a worker with the matching, unexpired lease can record success.

If a download fails, the worker returns the run to `Pending` with exponential
delays of 1, 2, 4, and so on, up to 64 minutes. If a worker stops or loses
its lease, a worker can reclaim the run after the lease expires. A retry
lists the container and downloads the files again. Failures are recorded in
server logs; the status endpoint returns a generic error rather than the
exception details.

## Blob selection and local files

- Configure `DatabaseFetch:StorageAccountName` and
  `DatabaseFetch:StorageAccountKey` with environment variables
  `DatabaseFetch__StorageAccountName` and `DatabaseFetch__StorageAccountKey`.
  The account key is secret; do not commit it to configuration files.
  `DatabaseFetch:Directory` (overridden by `DatabaseFetch__Directory`) is the
  download root. Relative directories resolve against the API content root.
- `AzureBlobContainerProvider` authenticates with the configured storage
  account key, which grants the API access to create containers and list/read
  blobs. Rotate the key through the storage account when needed.
- Configure `UploadSas:ApiKey` with the `UploadSas__ApiKey` environment
  variable, and store the same separate issuance key as a GitHub Actions
  secret. The API key is not the Azure storage account key.
- The fetcher lists the `databases/` prefix and selects `.db` extensions
  case-insensitively. For example, `databases/wheat/results.db` is saved as
  `<download-root>/<run-id>/wheat/results.db`.
- Files are downloaded sequentially. Unsafe path segments and local-path
  collisions are rejected. The listed blob's ETag is used as a download
  condition, so a changed blob causes a failure rather than silently fetching a
  different version.
- Each download goes to a unique temporary `.part` file before being moved
  over its destination. Temporary files are cleaned up on completion or
  failure; previously completed files may remain if a later download fails.
  Existing destination files are overwritten on retry. Files are retained
  for later processing; this workflow does not calculate statistics or
  remove files no longer present in the container.

Use persistent storage for both the SQLite database and the download directory.
Run one API instance unless both are shared with reliable locking.

## Database baseline

The migration history starts with a fresh baseline and cannot upgrade an
existing database. Stop older API instances, back up any data you need, and
configure a new, empty SQLite database before deploying this version.
