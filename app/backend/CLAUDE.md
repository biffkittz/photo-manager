# CLAUDE.md: app/backend (.NET 11)

Read the root `CLAUDE.md` first (non-negotiable rules: `scratch`, split keys, real-credential approval).

## Commands (from `app/backend`)

```bash
export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"   # if the system SDK is older than 11
dotnet build PhotoManager.slnx --no-incremental                 # analyzers are errors; --no-incremental avoids stale passes
dotnet test --project tests/PhotoManager.Core.Tests             # also Worker.Tests, Api.Tests (Docker), IntegrationTests
dotnet tool restore && dotnet ef migrations add <Name> --project src/PhotoManager.Data --startup-project src/PhotoManager.Data
dotnet restore PhotoManager.slnx --force-evaluate               # after changing Directory.Packages.props (updates lock files)
```

Integration tests need `docker compose up -d`, `./scripts/dev-secrets.sh` and `PHOTOMANAGER_INTEGRATION=1`.
Release builds need the Six Labors license (`sixlabors.lic` at the repo root or in this folder, gitignored;
never read or print it).

## Projects

| Project | Role | Notes |
|---|---|---|
| `PhotoManager.Core` | Crypto (legacy + v2), domain helpers, workflow contracts | No I/O dependencies; fully unit-tested |
| `PhotoManager.Data` | EF Core 10 model, migrations | Enums stored as strings; snake_case; `xmin` concurrency |
| `PhotoManager.Infrastructure` | Azure/Wasabi/Gemini/Temporal clients, options, imaging, telemetry | Library: `ConfigureAwait(false)` everywhere |
| `PhotoManager.Api` | Web tier: auth, endpoints, SPA hosting | Must never receive `Crypto:ArchivePassword` |
| `PhotoManager.Worker` | Temporal workers (4 task queues, plus `photo-ops` for the operations agent), activities, workflows, nightly schedules, the agent's model and Azure clients (`Operations/`) | Holds the archive password; the only project with the Gemini (Google.GenAI) and Anthropic SDKs |
| `PhotoManager.Migrator` | Applies migrations and database grants (Container Apps Job) | Update `RoleProvisioner` for new tables, and its web-editable photo columns when the web tier must update a new one (the API tests run as that role) |
| `PhotoManager.Cli` | `photo-crypt` offline tool | Secrets from env vars or hidden prompt, never args |

## Code conventions

- File-scoped namespaces, one public type per file, explicit access modifiers, XML docs on every public API,
  `sealed` by default, nullable enabled, `TreatWarningsAsErrors` with `latest-recommended` analyzers.
- Central package versions in `Directory.Packages.props`; lock files committed; CI restores in locked mode.
- Settings are options classes bound from configuration; required values are validated at startup
  (`Validate(...)` + `ValidateOnStart()`), so misconfiguration fails fast instead of at first use.
- Logging: structured messages, never secrets, keys, tokens, image bytes or full descriptions.
- Tests: xUnit v3 on Microsoft.Testing.Platform (`dotnet test --project ...`), NSubstitute, Testcontainers.

## Temporal rules

- Workflow code is deterministic: no I/O, no `DateTime.UtcNow`/`Guid.NewGuid` (use `Workflow.UtcNow`/
  `Workflow.NewGuid`), no `ConfigureAwait(false)`, no `Task.Run`, no static mutable state.
- Activity calls are expression trees: build inputs outside the lambda (no `?.`, `[]`, or pattern matching inside).
- Only ids/keys cross Temporal (2 MB limit); bytes go through Blob Storage or Wasabi.
- Every activity: an `ActivityProfiles` entry (StartToClose above downstream timeouts, bounded retries),
  idempotent behaviour, and permanent failures translated via `ActivityErrors.Permanent(...)` (non-retryable).
- Changing a workflow's command sequence breaks running executions: use `Workflow.Patched("id")` or make sure
  no executions are open. Keep continue-as-new boundaries for long loops.
- Workflow ids come from `WorkflowIds` (deterministic, domain-derived); task queues from `TaskQueues`. A Temporal
  Schedule appends the scheduled time to the ID of each workflow it starts, so a singleton that both a schedule and
  the API start must be started by the schedule through a launcher that uses the fixed ID (as
  `NightlyArchiveCheckWorkflow` does); overlap = skip only keeps scheduled runs apart.

## Data rules

- At most one `Ready` photo per content hash (`ux_photos_sha256_ready`, see `DbErrors`): code that sets a photo
  Ready must handle that unique violation by marking the photo `Duplicate`. The archive is never pruned
  (docs/adr/0010).
- Ownership (uploads, prepared downloads) and audit actors use the user id (`User.UserId()`), never the name: the
  numeric GitHub id (positive) or the `family_members` id of a Google-invited member (negative), so `!= 0`, never
  `> 0`, means "signed in". Photo endpoints only expose `Ready` photos.
- Albums are shared by everyone signed in (docs/adr/0013): deleting one sets `albums.deleted_at`, removing a photo
  sets `album_photos.removed_at` (re-adding clears it), and only `Ready` photos are listed, counted or downloaded
  (`AlbumEndpoints.Summaries`). Workers never read albums: an album download stores its photo ids and ZIP name.
- Dates grouped for people (timeline, "On this day") use the viewer's UTC offset (`PhotoQueries.TryUtcOffset`),
  like the dates the SPA prints.
- Every AI description renames the photo (docs/adr/0014): store one only through `Photo.SetAiDescription`, which
  sets `file_name` (shown and downloaded) with `FileNames.FromDescription`. `original_file_name` (the name it
  arrived with, sealed in v2 files) never changes and stays searchable. Descriptions written by people never
  rename a photo, and the web tier's database role cannot change either name. A trigger fills `file_name` for
  inserts that leave it out (older releases during a rollout or rollback): keep migrations runnable by the
  previous release (docs/deployment.md).
- Admins exist only in configuration (`Auth:Users`, GitHub). Members invited from the People page sign in with
  Google, are recognized only by the Google account id bound when they accept, and are always plain members.
- Anything that records state and then starts a workflow must undo that state if Temporal is unreachable
  (`TemporalUnavailable`), or the row stays "pending" forever. `PhotoWorkflowClient` starts are deliberately not
  cancellable by the request (a closed tab must not abandon a start halfway); they time out instead.
- The archive health check (docs/adr/0015, `CheckArchiveWorkflow`, `ArchiveCheckActivities`) only reads and hashes
  originals and records results in `archive_checks` (workers write, the web tier only reads); it never changes a
  photo's status. What an original must contain is `archive_checks.sha256` once set (the re-index hands a replaced
  file's hash over before clearing `photos.sha256`; only an admin's `KeepArchiveFile` changes it), never re-derived
  from `photos.sha256`. Its pace and daily limit live in `ArchiveChecks` (Core), shared with the API's report. The limit
  counts reads, not photos: `CheckArchivedPhoto` records every attempt in `archive_check_reads` (append-only for
  workers, no web access) and refuses reads beyond it itself. Limits on what workers do for the web tier belong in
  the activity that does it, counted from worker-only data: workflow input is not trusted, because anyone who can
  start workflows (the web tier included) can forge it, and neither are rows the web tier inserts (it has table-wide
  INSERT on `photos` and `prepared_downloads`, so it can fill in "worker" columns too). The download limit is counted
  from `download_reservations` the same way.
- The web tier's database role may update only `RoleProvisioner.WebEditablePhotoColumns` on `photos`; where a photo
  is archived, its encryption, hash and owner are written by workers only. Workers decrypt an archive object only
  if `ArchiveObjectKeys.BelongsTo` the photo, and ingest activities verify staged content against the inspected
  hash. `PlaintextLoader.OpenArchivedAsync` refuses a v2 file whose sealed photo id is not the photo's
  (`ArchiveFileMismatchException`): bucket write access alone can copy one valid file over another. Job cancels
  always target a recorded run id, never a bare (reused) workflow id.

## Operations agent rules (docs/adr/0016-operations-agent.md)

- Off unless `Ops:Enabled`: with it off nothing of the agent is registered, and with it on the worker refuses to start
  without its keys and `Ops:Azure` (`OpsConfiguration`). `Ops:UseFake` (scripted models, sample telemetry) is
  Development only.
- Everything a model or a log wrote is untrusted. Pass evidence and model text through `OpsRedactor` (via `OpsText` /
  `OpsReportParser.Clean`) before storing or sending it. Findings come only from `OpsReportParser`, which drops those
  citing no evidence of the review. Links only from `OpsPortalLinks` (Azure portal, Temporal Cloud).
- Tools never take a query, URL or resource id from a model: arguments go through `OpsToolArguments` (choices,
  clamped numbers, `Kql.IsSafeText`), and queries are `OpsQueries` templates using `Kql.Quote`/`Kql.List`.
  `AzureRestReader` only GETs `/subscriptions/...` and runs log queries. A new tool is a new template plus
  argument checks and tests in `OpsToolboxTests`.
- Each model call (`TakeOpsTurn`, `WriteOpsReport`) and each tool call (`RunOpsTool`) is its own activity, and is
  idempotent. The conversation lives in `ops_transcripts` (the model's own JSON: Gemini thought signatures and Claude
  thinking blocks go back unchanged). A retry reuses a stored answer instead of calling the model again. The SDKs'
  own retries are off; `OpsModelException` says what Temporal retries.
- Limits (reviews and second opinions a day, tool rounds, token budget) are counted by the activities from
  worker-only data (`ops_review_runs`, `ops_transcripts`), never from workflow input.
- The web tier reads `ops_reviews`, `ops_evidence`, `ops_findings` and `ops_review_events`, and starts and stops
  `ops_fault_drills`. It has no access to transcripts, tool calls or the ledger (`RoleProvisioner`). Drills act on
  the canary only (`/api/ops/canary`, `OpsCanary`), never on photo paths.

## Crypto rules

- Never change the v2 byte format without bumping the version byte and updating `docs/encryption.md` and the
  tests; legacy format stays byte-compatible with `protect.ps1` (fixtures in `tests/**/TestData/Legacy`).
- Zero plaintext buffers after use (`CryptographicOperations.ZeroMemory`); stream, do not buffer whole files.
- Web-tier code may only use the web key (`PhotoKeyRing` web keys); archive decryption belongs in the worker.
- Always pass the expected key type when opening v2 data (`expectedKeyType`), so the type is checked before any
  key is resolved. The Temporal payload codec rejects payloads it did not encrypt.
