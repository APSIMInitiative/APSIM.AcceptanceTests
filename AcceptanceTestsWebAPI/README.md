# AcceptanceTestsWebAPI

ASP.NET Core API for tracking acceptance-test job attempts, task completion,
and downloading SQLite database outputs from Azure Blob Storage.

## Run locally

With the .NET 10 SDK installed, run from the repository root:

```powershell
dotnet run --project AcceptanceTestsWebAPI\AcceptanceTestsWebAPI.csproj
```

Use the URL printed at startup. Swagger UI is available at `/swagger` in the
Development environment only. The API loads environment variables from `.env`
at startup as well as the usual ASP.NET Core configuration sources.

## Security

**The active endpoints are anonymous; authentication and authorization are not
enabled.** The destructive test endpoints use a hard-coded placeholder token,
not real authentication, and use GET requests. Do not expose this API to
untrusted networks without appropriate access controls.

The global rate limiter allows 300 requests per minute per client IP. Opening a
pull request creates an Azure Batch pool and may incur costs.

## Azure Batch configuration

Set `AzureBatch__PrimaryAccessKey` in the environment or `.env` file. It
overrides `AzureBatch:PrimaryAccessKey` in `appsettings.json`; do not store the
key in a committed settings file. Pool names use the UTC timestamp and pull
request number, for example `2026-10-15-04-03-22-acceptance-tests-pr-123`.
Pool creation must succeed before the initial job record is saved.

## API endpoints

| Method | Route | Purpose |
| --- | --- | --- |
| GET | `/api` | API status |
| GET | `/api/health` | Health response |
| GET | `/api/pr/open` | Create pool, initial run and storage container; query: PR, commit, author, `dateTime` |
| POST | `/api/pr/start` | Start the initial job or a new attempt |
| POST | `/api/pr/upload-sas` | Get a short-lived upload URL for the current run |
| POST | `/api/pr/jobcomplete` | Record completion of a task path |
| GET | `/api/pr/get` | Get the current job; query: `pullRequest`, `commit` |
| GET | `/api/pr/list` | List current jobs |
| GET | `/api/pr/fetch` | Get an attempt's fetch status; query: `pullRequest`, `commit`, `containerName` |
| GET | `/api/test/delete` | Delete all attempts for a PR and commit; query: `token`, `pullRequest`, `commit` |
| GET | `/api/test/deleteall` | Delete all job records; query: `token` |

Deleting records also deletes their task records; it does not delete downloaded
files or Azure containers.

Open a PR and commit before starting its first job. The open request requires a
UTC `dateTime` in `yyyy-MM-ddTHH:mm:ss` format, without fractional seconds or a
time-zone suffix. It determines the initial Azure job name and storage container;
use the same timestamp in the first start request. Each start request requires a
non-empty list of distinct paths, and each rerun must use a distinct timestamp.
The configured storage account key must be enabled for shared-key access.

```http
GET /api/pr/open?pullRequest=123&commit=a1b2c3d&author=octocat&dateTime=2026-10-15T04%3A03%3A22
```

Invalid start requests return HTTP 400 with a `status` array containing all
request-validation errors.

```http
POST /api/pr/start
Content-Type: application/json

{
  "pullRequest": "123",
  "commit": "a1b2c3d",
  "paths": ["Tests/Wheat.apsimx", "Tests/Barley.apsimx"],
  "dateTime": "2026-10-15T04:03:22"
}
```

### Direct uploads from GitHub Actions

Set `UploadSas:ApiKey` on the API using the `UploadSas__ApiKey` environment
variable, and store the same value as a GitHub Actions secret named
`UPLOAD_SAS_API_KEY`. Use a random value of at least 32 characters. This is a
separate API secret, not the Azure storage key. After starting the run, request
an upload URL:

```http
POST /api/pr/upload-sas
X-Upload-Sas-Key: <UPLOAD_SAS_API_KEY>
Content-Type: application/json

{
  "pullRequest": "123",
  "commit": "a1b2c3d",
  "containerName": "2026-10-15-04-03-22-acceptance-tests-pr-123-storage"
}
```

The response contains `uploadUri` and `expiresOn`. The URI is a bearer
credential scoped to create and write blobs in that run's container; it expires
30 minutes after issuance. Upload files directly to blob paths beneath that
container, then report task completion. Keep the SAS URI out of logs. Request
a new URI if the current run is still active and it expires before upload.

For example, after receiving the response, a GitHub Actions Bash step can
upload a small file directly with `curl`:

```bash
upload_uri="$(jq -r '.uploadUri' sas-response.json)"
echo "::add-mask::$upload_uri"
sas_base="${upload_uri%%\?*}"
sas_query="${upload_uri#*\?}"
echo "::add-mask::$sas_query"
curl --fail --silent --show-error --request PUT \
  --header "x-ms-blob-type: BlockBlob" \
  --upload-file ./report.pdf \
  "${sas_base}/documents/report.pdf?${sas_query}"
```

Once a task's outputs have been uploaded, report its completion:

```http
POST /api/pr/jobcomplete
Content-Type: application/json

{
  "pullRequest": "123",
  "commit": "a1b2c3d",
  "path": "Tests/Wheat.apsimx",
  "time": 12.5,
  "data": ["passed"],
  "containerName": "2026-10-15-04-03-22-acceptance-tests-pr-11661-storage"
}
```

`data` must contain at least one non-empty item; neither `data` nor `time` is
persisted. Duplicate completion notifications are idempotent while the
attempt remains current. Notifications for a superseded attempt are rejected.

For the state transitions, retries and polling example, see
[Database fetch workflow](../Docs/DATABASE_FETCH_WORKFLOW.md).

## Database downloads

Database downloads are temporarily disabled. Completed runs remain queued
until the fetch worker is re-enabled.

Set `DatabaseFetch:StorageAccountName` and `DatabaseFetch:StorageAccountKey`
using environment variables `DatabaseFetch__StorageAccountName` and
`DatabaseFetch__StorageAccountKey`. Keep the account key secret; do not commit
it to configuration files. Set `DatabaseFetch:Directory` to a directory on
persistent storage with `DatabaseFetch__Directory`. The configured default
download directory is `FetchedDatabases`, relative to the API content root.
Mount it on persistent storage when running in a container.

The storage account key grants the API access to create containers and list
and read blobs. Once all tasks complete, the worker downloads `.db` blobs from
the `databases/` prefix to `<download directory>/<job ID>/<path under databases/>`.
An empty listing succeeds with zero files. Failed downloads are retried; fetch
status and errors are available from `/api/pr/fetch`.

## SQLite and migrations

`ConnectionStrings:AcceptanceTestsDb` configures the SQLite connection; the
default file is `APSIMAcceptanceTestsSystemWebAPI.db`. Migrations are applied
at startup except in the `Testing` environment.

**The current migration is a fresh baseline, not an upgrade from the previous
schema.** Back up any existing database and use a new empty database or reset it
before starting this version. Resetting removes the previous data.

For databases already using this baseline, the container-name migration requires
existing non-null container names to end in `-storage` and have a non-empty
job name before that suffix. Otherwise it stops without changing those names;
back up the database and resolve incompatible records before migrating.

After future EF Core model changes, create a migration from the API project
directory. The Windows script `update-ef-migration.bat` prompts for a name,
adds the migration **and updates the configured database**; review the target
database before running it.

## Docker

Build from the repository root and map a host port to container port 80:

```powershell
docker build -f AcceptanceTestsWebAPI\Dockerfile -t apsim-acceptance-api .
docker run -p 8080:80 apsim-acceptance-api
```

Provide Azure configuration and persistent storage for the SQLite database and
download directory when deploying.
