# Architecture

Photo Manager is a private photo library for a family archive that already lives, encrypted, in the Wasabi
bucket `photo-bk` (written over the years by `protect.ps1`). The app lets the family browse, search, download
and upload photos, find them by year and month, and gather them into shared albums: admins sign in with allowlisted GitHub accounts, and family members, invited from the app's
People page, with Google. Every photo stays encrypted at rest; new uploads get an AI description (Gemini)
before they are encrypted into the archive.

## Components

```mermaid
flowchart LR
  user([Browser]) -- HTTPS photo.biffkittz.com --> ingress

  subgraph azure[Azure, centralus]
    subgraph vnet[VNet 10.40.0.0/16]
      subgraph cae[Container Apps environment]
        ingress[[Ingress / TLS]] --> web[ca-photo-web<br/>ASP.NET Core API + Vue SPA<br/>web key only]
        worker[ca-photo-worker<br/>Temporal workers<br/>archive password]
        job[caj-photo-migrate<br/>EF migrations + grants]
      end
      pg[(PostgreSQL flexible<br/>no public endpoint<br/>Entra auth only)]
      kvw[[Key Vault: web]]
      kvk[[Key Vault: worker]]
      blob[(Blob storage<br/>staging / renditions /<br/>downloads / key ring)]
    end
    acr[(Container Registry<br/>shared: crloginappdemo7fyguj)]
    appi[Application Insights<br/>+ Log Analytics]
  end

  web -->|managed identity| pg
  worker -->|managed identity| pg
  job -->|Entra admin| pg
  web --> kvw
  worker --> kvk
  web --> blob
  worker --> blob
  web <-->|start/query workflows<br/>encrypted payloads| temporal[(Temporal Cloud<br/>photo.joqqs)]
  worker <-->|poll task queues| temporal
  worker -->|S3 API| wasabi[(Wasabi photo-bk<br/>encrypted originals)]
  worker -->|downscaled JPEG, no EXIF| gemini[Gemini API]
  worker -->|ops reviews: redacted evidence| llm[Gemini + Claude APIs]
  worker -->|read-only: logs, metrics, health| appi
  cloudflare[Cloudflare DNS] -. CNAME + asuid TXT .-> ingress
```

| Component | Technology | Responsibility |
|---|---|---|
| Web (`ca-photo-web`) | ASP.NET Core 11, Kestrel :8080, Vue 3 SPA in `wwwroot` | GitHub and Google sign-in, invites, gallery/search/timeline and album API, streams renditions and prepared downloads (decrypting with the **web key**), stages uploads, starts workflows |
| Worker (`ca-photo-worker`) | .NET 11, Temporal .NET SDK | All archive cryptography, Gemini calls, renditions, indexing, archive health checks, downloads, and the operations agent when enabled. No public ingress |
| Migrator (`caj-photo-migrate`) | .NET 11 console, Container Apps Job | Applies EF Core migrations and least-privilege PostgreSQL grants inside the VNet |
| PostgreSQL | Azure Database for PostgreSQL flexible server | Photo metadata, albums, jobs, downloads, audit log. No photo bytes |
| Blob storage | Azure Storage (private endpoint, Entra-only) | Web-key-encrypted staging uploads, renditions, prepared downloads; Data Protection key ring |
| Archive | Wasabi `photo-bk` (us-east-2) | Encrypted originals: legacy `protect.ps1` files and v2 files written by the app |
| Temporal Cloud | Namespace `photo.joqqs`, API-key auth | Durable orchestration of ingest, indexing, backfills, downloads |
| Gemini | Developer API, `gemini-3.8-flash` | One-line descriptions + tags for photos |
| Operations agent | Gemini `gemini-4-neon` (Google Gen AI SDK), Claude `claude-opus-5-5` (Anthropic C# SDK), on the worker's `photo-ops` queue | On-demand reviews of the site's operational health from read-only Azure, Temporal and database queries; fault drills on the canary ([ADR 0016](adr/0016-operations-agent.md)) |

## Security model in one paragraph

The internet-facing web tier can never decrypt an archive original: only the workers (which have no ingress)
hold the archive password (`docs/adr/0001-split-keys.md`). The web tier holds a separate random **web key**
that protects what it legitimately needs to read: thumbnails/previews, staged uploads and prepared downloads.
Every secret lives in Key Vault (one vault per tier) and is read by the app's managed identity at startup;
Terraform never sees secret values. PostgreSQL, Key Vault and Blob Storage are reachable only from the VNet;
there are no database passwords or storage keys. Temporal Cloud only ever stores ciphertext (payload codec).
See [security.md](security.md) for the threat model.

## Key hierarchy

| Key | Held by | Protects | Format |
|---|---|---|---|
| Archive password (`Crypto--ArchivePassword`) | Workers only | Legacy originals (PBKDF2-SHA1 per file) and v2 originals (PBKDF2-SHA256 600k → HKDF per file) | protect.ps1 / v2 |
| Web key (`Crypto--WebKey`, 256-bit random) | Web + workers | Renditions, staged uploads, prepared downloads (HKDF per file) | v2 |
| Payload key (`Temporal--PayloadKey`, 256-bit) | Web + workers | Every Temporal payload and failure message | AES-256-GCM codec |
| Data Protection key ring | Web (wrapped by Key Vault key `dataprotection`) | Session, OAuth correlation and antiforgery cookies | ASP.NET Core |

Details and file formats: [encryption.md](encryption.md).

## Data flows

### Upload (ingest)

```mermaid
sequenceDiagram
  autonumber
  participant B as Browser
  participant W as Web API
  participant S as Blob staging
  participant T as Temporal
  participant K as Worker
  participant G as Gemini
  participant A as Wasabi
  B->>W: POST /api/uploads (multipart, one file, CSRF header)
  W->>W: sniff magic bytes, cap size, SHA-256
  W->>S: stream, encrypting with web key (plaintext never on disk)
  W->>T: start PhotoIngest (workflow id photo-ingest-{id})
  T->>K: InspectStagedUpload: decrypt in memory, decode header, EXIF date, dedupe
  par
    K->>G: DescribeStagedUpload (photo-ai queue, rate-limited): downscaled JPEG, no metadata
  and
    K->>S: CreateRenditionsFromStaging: WebP thumbnail + preview, web-key encrypted
  end
  K->>A: ArchiveOriginal: re-encrypt with archive key (v2, description sealed inside), Content-MD5
  K->>W: CompleteIngest: mark Ready, delete staged copy
  B->>W: polls /api/uploads?batchId (Vue Query) until Ready
```

The description is generated **before** archive encryption because it is sealed into the encrypted file's
metadata, which makes the bucket self-describing if the database is ever lost. So ingest waits for Gemini (up to
12 minutes of retries) and, if it still fails, archives the photo without a description. Uploaders can switch
descriptions off on the Uploads page (`?describe=false`, remembered per browser): ingest then skips Gemini and
leaves the photo "not started", to be described later with the photo's *Describe with AI* button or **Generate
missing descriptions**. A description added later is stored in the database only, not sealed in the file.

Every AI description also renames the photo after itself (`dog_running_in_the_snow.jpg`): `photos.file_name` is
the name the library shows and downloads use, while `original_file_name`, the name the photo arrived with, never
changes and stays searchable. Names written by people do not rename photos, and the archive keeps the uploaded
name. See [ADR 0014](adr/0014-photos-named-after-their-description.md).

### Viewing

Gallery tiles load `GET /api/photos/{id}/thumbnail?v={version}` directly into `<img>`. The API reads the
web-key-encrypted rendition from Blob Storage and decrypts it while streaming (cached `private, immutable`).
Photos indexed from the legacy archive have no renditions at first: the API answers `202 Accepted` and starts
`EnsureRenditions` (deterministic workflow id, so concurrent viewers share one execution); the SPA polls until
the rendition is ready. A rendition that turns out to be missing, corrupted or encrypted with a retired web key
is regenerated the same way. Admins can backfill everything up front from the Actions page; that backfill also
hides byte-identical copies of the same photo ([ADR 0010](adr/0010-duplicates.md)).

### Albums, the timeline, "On this day" and random photos

Albums are rows in PostgreSQL (`albums`, `album_photos`) that only the web tier reads and writes; they hold photo
ids, never bytes, and nothing in them is ever deleted (`deleted_at`, `removed_at`). Everyone signed in shares
them. The gallery's year and month buttons come from `GET /api/photos/timeline` (photo counts per month) and
narrow `GET /api/photos` with `year`/`month`; "On this day" is `GET /api/photos/on-this-day`. All three group
dates in the viewer's calendar, from the UTC offset the browser sends. Downloading an album is an ordinary
prepared download whose photo ids the API takes from the album. See [ADR 0013](adr/0013-shared-albums-and-timeline.md).

"Random photos" (`/gallery/random`) is `GET /api/photos/random?count=` (1 to 50). The database draws the pick
(library photos ordered by `random()`), so every photo is equally likely and no photo appears twice in one pick. It
reads every library row, like a search does, which is quick at family-library sizes. Every request is a new pick
(API responses are `no-store`); the SPA keeps the pick on screen until Refresh is pressed and remembers the number.

### Downloading originals

The API cannot decrypt originals. `POST /api/downloads` (selected photos, or an album) creates a request and
starts `PrepareDownload`; a
worker streams the original(s) out of Wasabi, decrypts with the archive key and re-encrypts with the web key
(a ZIP for several photos) into the `downloads` container. The SPA polls, then downloads
`/api/downloads/{id}/content`, which the API decrypts on the fly. Prepared downloads expire after a day (blob
lifecycle rule) and are visible only to their requester.

### Re-indexing the archive

`ReindexArchive` pages through the bucket 1000 keys at a time, creating records for objects added outside the
app (for example by `protect.ps1`) and stamping `last_seen_at`. It continues-as-new every 20 pages, then marks
photos not seen since the scan began as `Missing`, refusing implausible sweeps (empty listing, or more than
20% of the library). A Temporal **Schedule** runs it nightly (09:00 UTC with 30 minutes jitter).

### Checking the archive

`CheckArchive` ([ADR 0015](adr/0015-archive-health-check.md)) reads originals back from Wasabi on the workers,
decrypts each one completely and compares its SHA-256 with the recorded content hash, so every original is verified
once every 90 days. A Temporal **Schedule** runs it nightly (11:00 UTC, two hours after the re-index): 1/90 of the
library and at least 25 photos. The schedule starts `NightlyArchiveCheck`, which starts the check as
`check-archive`, the ID manual checks use too, so a nightly and a manual check never run at once. Photos whose last
check failed come first, then photos never checked, then those checked longest ago. Each run checks 25 photos, two
at a time, then continues-as-new. Photos it could not check (an outage, through every retry) are skipped by its
later batches like every photo it has read, and six in a row stop it. Nothing is skipped because an earlier check
read it, so a restored file is re-checked at once. What an original must contain is held in `archive_checks.sha256`
once known. When the re-index clears a replaced file's hash on the photo, it hands that hash over first, and
replaced files are checked the next night. v2 files must also carry their own photo id and match the content hash
sealed into them, which the workers' loader enforces for every read. A replaced legacy file stays `Changed` until
restored, or kept by an admin (`KeepArchiveFile`, a worker workflow the API starts and waits for). Results go to
`archive_checks`, which only the workers write: the Actions page reports them, and admins see a banner while any
photo has a problem. The workers allow at most three nights' worth of reads in any 24 hours, and never more than
`Worker:MaxArchiveCheckReadsPerDay` (2,000). The read activity records every read attempt in `archive_check_reads`
(append-only for the workers, no access for the web tier) under an advisory lock, and refuses reads beyond the
limit. So neither concurrent activities nor forged workflow input can exceed it. The check never changes a photo's
status, and the plaintext is only hashed, never stored.

### Reviewing operations

`OpsReview` ([ADR 0016](adr/0016-operations-agent.md)) runs on the worker's `photo-ops` queue when an admin clicks
**Run review** on the Operations page (singleton ID `ops-review`). It works in four steps:

1. It reserves the review under the daily limit, counted from the worker-only ledger `ops_review_runs`.
2. It runs ten fixed, read-only snapshot queries in parallel: Application Insights, Container Apps logs, Resource
   Manager, Temporal and the app database. They become evidence `E1` to `E10` and the page's health tiles.
3. Gemini analyzes the snapshot. It may call read-only tools (each model call and each tool call is its own
   activity) until it is done, or 8 tool rounds or the token budget are used.
4. Gemini writes a structured report. Findings that cite no evidence of the review are dropped.

On a warning or worse, Claude gives a second opinion (`OpsSecondOpinion`), which an admin can also ask for.

Everything is redacted (emails, IPs, tokens, file names) before it is stored or sent to a model. Conversations stay
in the database (`ops_transcripts`), and only ids cross Temporal. The workers call `GET /api/ops/canary` every
minute. During a fault drill the canary misbehaves (or the `OpsCanary` workflow fails), and the review that runs
then is scored on whether it found the fault.

## Temporal design

| Best practice (docs.temporal.io/best-practices) | How it is applied |
|---|---|
| Pass references, not data (2 MB payload limit) | Workflows exchange ids/keys only; bytes stay in Blob/Wasabi |
| Client-side encryption of payloads | `AesGcmPayloadCodec` + encoded failure attributes; Temporal Cloud stores ciphertext only, and unencrypted payloads are rejected |
| Idempotent activities, deterministic ids | Archive keys derive from the photo id; DB writes are upserts/state checks; workflow ids derive from domain ids |
| Always set StartToClose; bounded retries; non-retryable errors | `ActivityProfiles`: per-activity timeouts above downstream timeouts, exponential backoff, `NonRetryableErrorTypes` for permanent failures |
| Heartbeat only long activities | Downloads (per photo), indexing pages and archive checks (every 16 MB read) |
| Continue-as-new for long-running work | Re-index (every 20 pages), backfills and archive checks (every batch of 25) |
| Separate task queues per workload | `photo-ingest`, `photo-interactive`, `photo-batch`, `photo-ai` (Gemini, server-side rate limit), `photo-ops` (the operations agent, when enabled) |
| Schedules for periodic work | Nightly re-index and archive check Schedules with jitter and overlap = skip |
| Batch fan-out, avoid a child workflow per item | Backfill processes 25 ids per run with parallelism 5; the archive check 25 with parallelism 2 |
| API keys per service, scoped to the namespace | Terraform creates namespace-scoped service accounts `photo-prod-web` / `photo-prod-worker` |
| Instrument SDK metrics | Temporal runtime metrics exported via OpenTelemetry to Application Insights |
| Graceful shutdown | The four workers (five with the operations agent) drain at once (`HostOptions.ServicesStopConcurrently`), each for `Worker:GracefulShutdownTimeout` (25 s), within the host's `Worker:ShutdownTimeout` (45 s) < Container Apps termination grace 60 s |

Worker Versioning is not used in v1: workflows are short-lived or continue-as-new frequently, and the single
worker revision is replaced on deploy. Incompatible workflow changes must use `Workflow.Patched`
(see `app/backend/CLAUDE.md`). Revisit when long-running workflows are introduced.

## Repository layout

```
app/backend        .NET solution (Core, Data, Infrastructure, Api, Worker, Migrator, Cli + tests)
app/frontend       Vue 3 + TypeScript SPA
infra              Terraform: bootstrap (app and CI identities, access to the shared state and registry), modules, environments/prod
docs               This documentation and architecture decision records (docs/adr)
scripts            dev-secrets.sh, bootstrap-keyvault.sh
.github            CI, CodeQL, Terraform and deploy workflows; Dependabot
Dockerfile         web / worker / migrator images
docker-compose.yml local dependencies (and optionally the app containers)
buildAndRunSite.sh build, package and run the site locally
```
