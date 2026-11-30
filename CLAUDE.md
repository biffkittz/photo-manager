# CLAUDE.md: photo-manager

Private, encrypted family photo manager: Vue 3 SPA + ASP.NET Core (.NET 11) API, Temporal (Cloud namespace
`photo.joqqs`) workers, Wasabi archive bucket `photo-bk` (us-east-2), Azure Container Apps (centralus),
PostgreSQL, Key Vault, Terraform. Site: `photo.biffkittz.com`.

## Non-negotiable rules
- **Never read, copy, print, commit or send `scratch`** (gitignored; live credentials). Exclude it from any
  external review. Real-credential use (Wasabi, Gemini, Azure, Cloudflare, Temporal Cloud) needs explicit approval.
- **Consult the user before major architectural decisions.** Security is the top priority.
- **Split keys** (docs/adr/0001): only workers hold the archive password (`Crypto:ArchivePassword`). The API
  refuses to start if it is configured. The API holds the web key (renditions, staging, downloads) only.
- Archive objects: legacy `yyyy-MM-dd/<name>.encrypted` (protect.ps1: salt32|iv16|AES-256-CBC, PBKDF2-SHA1 10k)
  is read-only; new uploads use v2 (`v2/yyyy/MM/<id>.pmv2`, chunked AES-256-GCM, see `PhotoCipherV2`).
- Only identifiers cross Temporal (2 MB payload limit); all payloads are AES-GCM encrypted by `AesGcmPayloadCodec`.
- Workflow code must stay deterministic: no I/O, no `ConfigureAwait(false)`, use `Workflow.UtcNow/NewGuid`.
  Activity calls are expression trees (no `?.` or `[]` inside the lambda).

## Layout
- `app/backend` (.NET 11 SDK, `global.json`; EF Core 10 LTS + Npgsql 10 on purpose): `src/PhotoManager.{Core,Data,
  Infrastructure,Api,Worker,Migrator,Cli}`, `tests/PhotoManager.{Core,Worker,Api,Integration}Tests` (xUnit v3 on
  Microsoft.Testing.Platform). Central package versions in `Directory.Packages.props`; analyzers are errors.
- `app/frontend`: Vue 3 + TS strict + Vite 8 + Tailwind 4 + Pinia + Vue Query + VeeValidate/Zod (own adapter in
  `src/utils/zodSchema.ts`). Tests: Vitest (`src/**/__tests__`), Playwright + axe-core (`e2e/`, runs against the
  production build with the production CSP).
- `Dockerfile` (targets web/worker/migrator, chiseled non-root, port 8080), `docker-compose.yml` (local deps;
  Postgres on host port **55432**), `buildAndRunSite.sh`, `scripts/dev-secrets.sh`.

## Commands (use `export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"` if the system SDK is older)
- Backend: `cd app/backend && dotnet build PhotoManager.slnx --no-incremental` and
  `dotnet test --project tests/<Project>`. Integration: `docker compose up -d && ./scripts/dev-secrets.sh &&
  PHOTOMANAGER_INTEGRATION=1 dotnet test --project tests/PhotoManager.IntegrationTests`.
- Migrations: `dotnet ef migrations add <Name> --project src/PhotoManager.Data --startup-project src/PhotoManager.Data`.
- Frontend: `cd app/frontend && npm run lint:ci && npm run type-check && npm run test:unit:ci && npm run test:e2e`.
- Whole site locally: `./buildAndRunSite.sh` (http://localhost:5080; needs a GitHub OAuth app, see script).
- Release builds need the free Six Labors (ImageSharp 4) license: `sixlabors.lic` at the repo root (present,
  gitignored; never read or print it) or env `SixLaborsLicenseKey`; Docker: `--secret id=sixlabors_license_key,src=sixlabors.lic`.
- Never use `pkill -f <pattern>` from the agent shell (it matches its own command line); kill by PID.

## Status (2026-11-29)
v1 plus the fixes of the 2026-11-19 and 2026-11-20 reviews is deployed at photo.biffkittz.com (2026-11-20).
Committed since: family members invited from the People page who sign in with Google (docs/adr/0012; members
table with negative user ids; admins stay GitHub-only in Terraform; Google OAuth client setup in
docs/operations.md, "Inviting family members"), the phone layout fixes, and shared albums, the year/month timeline
and "On this day" (docs/adr/0013; migration `AddAlbums`), and photos named after their AI description
(docs/adr/0014; column `photos.file_name`, migration `AddPhotoFileName`), random photos, and the archive health
check (750ddcd; docs/adr/0015; tables `archive_checks` and `archive_check_reads`, migrations
`AddArchiveChecks`, `AddArchiveCheckReads` and `AddArchiveCheckExpectations`, Temporal Schedule
`nightly-archive-check` (starts `NightlyArchiveCheck`, which starts the check as `check-archive`, so nightly and manual
checks never overlap), workflow `KeepArchiveFile`; every original read back and verified every 90 days, problems on
the Actions page and in an admin banner; reads capped per day by the worker's read activity from an append-only
ledger; v2 files verified against their sealed photo id and hash; replaced legacy files reported until restored or
kept by an admin). Not committed yet: a security fix to the deployed download limit (it was counted from
`prepared_downloads`, which the web tier can forge; now from the worker-only ledger `download_reservations`, migration
`AddDownloadReservations`, which carries over the last 24 hours), and legacy archive files named as images must
decrypt to something that starts like a photo or video (a wrong password passes the legacy padding check about once
in 256 files; that made an integration test fail in CI), and the worker host stopping all four Temporal workers at
once within `Worker:ShutdownTimeout` (45 s) instead of one after another within .NET's default 30 s.
Tests: backend 297 (Core 124, Worker 71, Api 80 running as the least-privileged web database role, Integration 22),
frontend lint/format/types + 72 unit + 36 E2E (5 on a phone-sized touch screen). Terraform state uses the owner's existing account
(`rg-terraform-state`/`demonstration`/`terraform`; CI limited to `photo.terraform.tfstate` by custom roles + ABAC;
docs/adr/0009). Images go to the owner's existing registry `crloginappdemo7fyguj` (`rg-loginapp-demo`, shared with
the login app; repositories `photo-*`; the app identities and their *AcrPull* live in `infra/bootstrap`;
docs/adr/0011). Duplicates are hidden, never deleted (docs/adr/0010). Workers cap downloads at 2,000 photos a day
(docs/adr/0001).

The user chose to skip a scan of the real archive for duplicates (2026-11-19): in-app hiding during the thumbnail
backfill covers it. A weekly ACR task deletes old `photo-*` images (infra/bootstrap). Still to check on the first
deploy: the state ABAC condition and the custom state roles defined in `rg-terraform-state`, that `plan-main` and
`apply` produce the same plan fingerprint, Cloudflare TXT quoting, Temporal namespace API-key auth.

Per-area rules: `app/backend/CLAUDE.md`, `app/frontend/CLAUDE.md`, `infra/CLAUDE.md`. Docs: `docs/` (architecture,
development, deployment, operations, encryption, security, ADRs). CI/CD: `.github/workflows`.
