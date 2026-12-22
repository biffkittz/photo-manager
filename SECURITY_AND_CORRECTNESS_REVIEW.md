# Photo Manager — Architecture, Security, and Correctness Review

- **Review date:** 2026-12-21
- **Reviewed baseline:** `HEAD` (`a987cfb`, `main`) **plus uncommitted working-tree changes** (the Operations Agent, ADR 0016, migration `AddOperations`, and associated API/Worker/Frontend/Terraform/Script updates)
- **Scope:** Full-stack architecture and source review across Backend (.NET 11 API, Core/Crypto, Data, Infrastructure, Worker/Temporal, Migrator, CLI), Frontend (Vue 3 / TypeScript SPA), Infrastructure (Terraform `bootstrap`, `environments/prod`, and all 10 modules), CI/CD (GitHub Actions), Containers, Scripts, and Repository Hygiene.
- **Excluded (by policy):** `scratch`, `sixlabors.lic`, `.env`, `terraform.tfvars`, and `tfplan` were never read or inspected.

---

## Executive Summary

Photo Manager has an unusually strong security architecture for a self-hosted application: split-key encryption isolating the archive password from the internet-facing tier, a well-designed STREAM chunked AES-256-GCM v2 format, client-side AES-256-GCM Temporal payload encryption, private VNet + Entra-only PostgreSQL/Storage/Key Vault, strict CSP + `__Host-` HttpOnly cookies + header-only CSRF, and SHA-pinned keyless OIDC GitHub Actions.

However, this review identified **26 prioritized findings** (**1 Critical, 12 High, 12 Medium, 1 grouped Low/Defense-in-Depth**) concentrated in four areas:

1. **Uncommitted Operations Agent (ADR 0016):** Contains a **deterministic crash** whenever a review or second opinion hits its token budget (F-01), an enum-string SQL bug that **downgrades `Critical` findings to `Warning`/`Info`** on the dashboard (F-06), **second-order prompt injection** from Gemini into Claude plus **quadratic ReDoS / redaction gaps** in `OpsRedactor` (F-05), workflow state-machine bugs that can wedge reviews in `Running` or clobber completed reports (F-07), a **torn 16-byte struct race** in `CanaryState` (F-12), and infinite error spinners / unbounded 404 polling in `OperationsView` (F-13). Architecturally, co-locating the agent inside `ca-photo-worker` with subscription-wide `ops_reader` puts untrusted log/LLM processing inside the archive's highest-privilege trust boundary (F-02).
2. **Infrastructure & CI/CD:** `terraform_planner` misses `not_actions` for Log Analytics `sharedKeys/read` and PR plans can read live Log Analytics shared keys from Terraform state (F-03); `deploy.yml` pushes unscanned Release images and deploys by mutable tags instead of digests (F-08); `terraform.yml` lets PRs starve or cancel queued production applies (F-09); the weekly `acr purge` regex in the shared registry is unanchored (F-10); and PostgreSQL `auto_grow_enabled = true` without ignoring `storage_mb` will break future applies after auto-growth (F-21).
3. **Backend Least Privilege & Workflow Reliability:** Table-wide `GRANT INSERT ON photos` leaves a gap in the web-tier archive-repointing defense for unindexed legacy objects (F-11); `NightlyReindexScheduler` lacks the fixed-ID launcher pattern used by `NightlyArchiveCheckWorkflow`, permitting overlapping re-indexes (F-14); and `UploadService`/`DownloadEndpoints` run cancellable audit writes *before* starting Temporal workflows, allowing client disconnects to orphan rows in `Queued`/`Pending` (F-15).
4. **Frontend Session Isolation & State Correctness:** Switching users in another tab without logging out causes CSRF auto-retry to **silently replay User A's mutations and file uploads under User B's session** while keeping prior admin data visible (F-04), alongside several state/leak/accessibility bugs (F-25).

### Automated Offline Verification Run During Review

| Check | Result | Notes |
|---|---|---|
| `dotnet build PhotoManager.slnx --no-restore` | **Pass** | 0 warnings, 0 errors (all analyzers as errors) |
| `PhotoManager.Core.Tests` | **Pass** | 176 / 176 passed |
| `PhotoManager.Worker.Tests` | **Partial (sandbox)** | 106 / 106 offline tests passed; 33 Temporal ephemeral-server tests require network download of test-server binary |
| Frontend `oxlint` + `eslint --max-warnings 0` | **Pass** | 0 warnings, 0 errors across 123 files |
| Frontend `prettier --check` + `vue-tsc --build` | **Pass** | Clean |
| Frontend `vitest run` | **Pass** | 21 files, 84 / 84 unit tests passed |
| `terraform fmt -check -recursive infra` | **Pass** | Clean |

---

## Prioritized Findings Summary

| ID | Priority | Type | Component | Summary | Primary Location |
|---|---|---|---|---|---|
| **F-01** | **P0 Critical** | Correctness | Ops Agent | Token-budget exhaustion deterministically breaks Gemini & Claude with HTTP 400 (`ModelRejected`) and breaks retry idempotency | `app/backend/src/PhotoManager.Worker/Activities/OpsActivities.cs:195-213, 317-319` |
| **F-02** | **P1 High** | Architecture / Security | Ops Agent / Infra | Ops agent (untrusted logs + LLM SDKs) co-located in archive-decrypting worker with subscription-wide `ops_reader` | `infra/bootstrap/main.tf:182-206`, `app/backend/src/PhotoManager.Worker/Program.cs` |
| **F-03** | **P1 High** | Security | Infra / IAM | `terraform_planner` misses `sharedKeys/read` `not_actions`; PR-accessible `github_plan` can read live Log Analytics keys from state | `infra/bootstrap/main.tf:358-371, 226-231` |
| **F-04** | **P1 High** | Security | Frontend Auth | Cross-user session switch replays mutations/uploads under wrong user via CSRF retry and leaks cached admin views | `app/frontend/src/stores/auth.ts:58-76`, `src/api/http.ts:82-92`, `src/api/upload.ts:26-34` |
| **F-05** | **P1 High** | Security | Ops Agent | Second-order prompt injection into Claude, unescaped `<evidence>` attributes/unredacted `call.Name`, and quadratic ReDoS + secret/filename leaks in `OpsRedactor` | `OpsPrompts.cs:124-144`, `OpsRedactor.cs:35-47, 77-98`, `OpsActivities.cs:674-706` |
| **F-06** | **P1 High** | Correctness | Ops Agent API | SQL `MAX(severity)` on string-stored `OpsSeverity` downgrades `Critical` to `Warning`/`Info` | `app/backend/src/PhotoManager.Api/Operations/OpsEndpoints.cs:307-313` |
| **F-07** | **P1 High** | Correctness | Ops Workflows | Reviews/second opinions can wedge in `Running`, overwrite completed reports to `Failed`, block stale recovery, or null summaries on retry | `OpsReviewWorkflow.cs:51-62`, `OpsSecondOpinionWorkflow.cs:36-54`, `OpsActivities.cs:309, 439-480` |
| **F-08** | **P1 High** | Security / Correctness | CI/CD (`deploy.yml`) | Release images pushed without Trivy scan and deployed by mutable `:sha-` tag instead of digest (also breaks same-commit redeploys) | `.github/workflows/deploy.yml:132-171, 178, 213-214`, `ci.yml:126-137` |
| **F-09** | **P1 High** | Reliability | CI/CD (`terraform.yml`) | Shared `terraform-prod` concurrency group lets PR plans starve or cancel queued `main` applies | `.github/workflows/terraform.yml:27-29` |
| **F-10** | **P1 High** | Security / Reliability | Infra (Shared ACR) | Unanchored `acr purge --filter` in shared registry can delete other projects' matching repos | `infra/bootstrap/main.tf:417` |
| **F-11** | **P1 High** | Security | DB / Migrator | Table-wide `GRANT INSERT ON photos` lets compromised web tier point new rows at unindexed legacy `archive_key`s | `app/backend/src/PhotoManager.Migrator/RoleProvisioner.cs:104-105` |
| **F-12** | **P1 High** | Correctness | Ops Agent API | Non-atomic torn reads/writes on 16-byte `DateTimeOffset` in singleton `CanaryState` | `app/backend/src/PhotoManager.Api/Operations/CanaryState.cs:16-43, 56` |
| **F-13** | **P1 High** | Correctness | Frontend Ops | `OperationsView` shows infinite spinner on non-404 errors and polls 404s every 2s forever | `app/frontend/src/features/operations/OperationsView.vue:41-61, 167-187`, `useOperations.ts:47-61` |
| **F-14** | **P2 Medium** | Correctness | Worker Scheduling | `NightlyReindexScheduler` launches `ReindexArchive` directly, allowing nightly and manual re-indexes to overlap | `app/backend/src/PhotoManager.Worker/Scheduling/NightlyReindexScheduler.cs:26-34` |
| **F-15** | **P2 Medium** | Correctness | API Workflows / Audit | Cancellable `AuditLog.WriteAsync` runs before Temporal start in uploads/downloads, orphaning `Queued`/`Pending` rows and dropping audit logs on disconnect | `UploadService.cs:106-130`, `DownloadEndpoints.cs:146-156`, `AuditLog.cs:34` |
| **F-16** | **P2 Medium** | Security | Ops Canary / Worker | Anonymous `/api/ops/canary` exposes drill state & amplifies slow-drill DoS; `CanaryProber` lacks URL validation and disables no redirects inside VNet | `OpsEndpoints.cs:37, 52-70`, `CanaryProber.cs:69`, `WorkerServiceCollectionExtensions.cs:127-157` |
| **F-17** | **P2 Medium** | Correctness | Ops Agent Azure | `AzureRestReader` misses transient handling for `GetTokenAsync`/body reads; `CollectSnapshotAsync` loses health tiles on last-attempt failure or partial retry | `AzureRestReader.cs:93, 111, 130`, `OpsActivities.cs:148-168` |
| **F-18** | **P2 Medium** | Correctness / Cost | Ops Agent Models | Wasted full-context LLM turn at `MaxToolRounds`; uncounted retry tokens; `OpsReportParser` drops `Critical` findings before sorting; `GeminiOpsModel` misses safety `FinishReason` | `OpsActivities.cs:209-215`, `OpsReportParser.cs:139, 240`, `GeminiOpsModel.cs:109, 124-145` |
| **F-19** | **P2 Medium** | Security / Correctness | Ops Queries & Scoring | `trace_operation` omits `AppRoleName` filter; limit-rejected reviews distort quota/blank tiles; drill scoring has false positives & post-drill scoreboard noise | `OpsQueries.cs:124-132`, `OpsActivities.cs:78-100`, `FaultScenarios.cs:20-62` |
| **F-20** | **P2 Medium** | Security / UX | Auth & Invites | Persistent 30-min `pm-invite` cookie hijacks subsequent regular Google logins; `InviteView` misses hash changes & delays stripping; Google session DB check runs before rate limiter | `AuthEndpoints.cs:40-44`, `InviteView.vue:21-39`, `Program.cs:85-87` |
| **F-21** | **P2 Medium** | Security / Reliability | Terraform | Overbroad `deploy_rbac_admin` ABAC + unprotected `TF_VARS_PROD`; Postgres `storage_mb` drift with `auto_grow`; Storage lacks `prevent_destroy`/audit logs; Postgres TLS not pinned; no Log Analytics daily cap | `infra/bootstrap/main.tf:103-114, 275-305`, `infra/modules/{postgres,storage,observability}/main.tf` |
| **F-22** | **P2 Medium** | Correctness / Security | CI/CD Scripts | `wait_for_revision` TSV parsing shifts on `null` `healthState`; `terraform-plan-fingerprint.sh` ignores `moved`/`deposed`; `terraform.yml` `apply` omits `main`-tip check | `.github/workflows/deploy.yml:199-211`, `.github/scripts/terraform-plan-fingerprint.sh`, `terraform.yml:166-215` |
| **F-23** | **P2 Medium** | Security | Scripts & Hygiene | `bootstrap-keyvault.sh` `EXIT`-only trap misses `SIGTERM` & suppresses `key show` errors; `dev-secrets.sh` leaks secrets via argv; stale world-readable `tfplan` & `0644` secret files; `out/` not in `.dockerignore` | `scripts/bootstrap-keyvault.sh:81, 243`, `scripts/dev-secrets.sh:35-55`, `.dockerignore` |
| **F-24** | **P2 Medium** | Security / Correctness | Legacy Script | `protect.ps1` has unauthenticated weak crypto, SQLi, commented-out upload failure check (data loss), broken restore/path traversal, and CLI secret params | `protect.ps1:70-76, 222-234, 310-377, 477-498` |
| **F-25** | **P2 Medium** | Correctness / A11y | Frontend | `ErrorBoundary` stuck across route changes; `uploads` store leaks 100 MB `File` blobs & Retry races; leaving `/uploads` stops polling; Gallery/Album state desyncs; `useFocusTrap`/dialog focus & `selectAll` unmount bugs | `ErrorBoundary.vue`, `stores/uploads.ts`, `useUploadQueue.ts`, `GalleryView.vue`, `AlbumView.vue`, `useFocusTrap.ts`, `useSelection.ts` |
| **F-26** | **P3 Low** | Defense-in-Depth | Full Stack | Grouped low-severity hardening items (unbounded Gemini/rendition worker quotas, regex `$` vs `\z`, `returnUrl` mismatch, minor UI/Terraform/Docker polish) | Multiple (see section below) |

---

## Detailed Findings

### P0 — Critical

#### F-01: Token-budget exhaustion deterministically breaks Gemini and Claude reviews with HTTP 400 and breaks retry idempotency
- **Locations:**
  - `app/backend/src/PhotoManager.Worker/Activities/OpsActivities.cs:195-213` (`TakeTurnAsync`)
  - `app/backend/src/PhotoManager.Worker/Activities/OpsActivities.cs:317-319` (`WriteReportAsync`)
  - `app/backend/src/PhotoManager.Worker/Activities/ActivityErrors.cs:139` (`UserMessage`)
- **Root Cause:**
  1. In `TakeTurnAsync`, `OpsBudget.CanTakeTurn` (`line 203`) can only return `false` on `round >= 1` (at `round == 0`, both token counts are `0`). Reaching `round >= 1` means `round - 1` returned at least one tool call (`tool_use` / `functionCall`) whose outputs were executed by `RunToolAsync`. Thus `transcript.Messages` **always** ends with an assistant turn containing unanswered tool calls when the token budget is hit.
  2. `TakeTurnAsync` sets `transcript.Done = true` (`line 205`), saves, and returns `Done: true`.
  3. Next, `WriteReportAsync` computes:
     ```csharp
     var results = transcript.Done || transcript.Calls == 0
         ? []
         : await ToolResultsAsync(input.ReviewId, input.Agent, transcript.Generation, transcript.Calls - 1);
     ```
     Because `transcript.Done` is `true`, `WriteReportAsync` sends `results = []` — omitting the required `tool_result` / `functionResponse` blocks immediately after an assistant `tool_use` / `functionCall` message. Both Anthropic's Messages API and Google's Gemini API reject that conversation sequence with **HTTP 400 Bad Request**, which `ClaudeOpsModel` and `GeminiOpsModel` translate to non-retryable `OpsModelException(..., transient: false)` (`ModelRejected`).
  4. Additionally, if `TakeTurnAsync` times out or crashes *after* committing `transcript.Done = true` (`line 205`), `transcript.Calls` was not incremented. On Temporal retry, `line 195` (`if (transcript.Calls < input.Round || transcript.Done)`) throws `ActivityErrors.Permanent(ActivityErrors.InvalidState, ...)`, which `ActivityErrors.UserMessage` (`line 139`) misleadingly renders as `"The photo was not in a state that allows this operation."`
- **Impact:** Every operations review or second opinion that reaches its configured input token cap (`300,000` / `150,000`) fails permanently instead of producing a report.
- **Recommended Fix:**
  - In `WriteReportAsync`, do not suppress `ToolResultsAsync` when `transcript.Done` is true; whenever `transcript.Calls > 0`, check whether `CallsOfRoundAsync(..., transcript.Calls - 1)` has recorded tool calls and attach their results if so.
  - In `TakeTurnAsync`, when `transcript.Done && transcript.Calls == input.Round`, return `new OpsTurnResult([], Done: true)` idempotently.
  - Add an ops-specific permanent error type (or neutral message) rather than reusing the photo-specific `InvalidState` message.

---

### P1 — High

#### F-02: Architectural Trust Boundary — Operations Agent co-located in the archive-decrypting worker with subscription-wide Azure reader scope
- **Locations:**
  - `infra/bootstrap/main.tf:182-206` (`ops_reader` role & assignment)
  - `app/backend/src/PhotoManager.Worker/Program.cs` & `WorkerServiceCollectionExtensions.cs:127-167`
  - `app/backend/src/PhotoManager.Migrator/RoleProvisioner.cs:134-141`
- **Root Cause:**
  1. `ca-photo-worker` is the sole tier holding `Crypto:ArchivePassword`, Wasabi credentials, `Crypto:WebKey`, and `Temporal:PayloadKey`. Running `OpsReviewWorkflow`, `CanaryProber`, and two new LLM SDKs (`Google.GenAI` 2.2.0, `Anthropic` 13.9.0) inside that process places untrusted internet-log parsing and outbound LLM/ARM clients inside the archive's highest-privilege boundary. (Acknowledged as a PoC choice in ADR 0016, but it directly erodes ADR 0001's minimal-attack-surface guarantee for the archive worker.)
  2. `infra/bootstrap/main.tf:182-206` assigns `ops_reader` (`*/read` + `Microsoft.OperationalInsights/workspaces/analytics/query/action` + `search/action`) at **`/subscriptions/${var.subscription_id}`** directly to `id-photo-prod-worker`, even though `infra/environments/prod/main.tf:51-68` only configures resources in `rg-photo-prod`.
  3. The agent shares the worker's PostgreSQL role (`INSERT`/`UPDATE` on `photos`, `prepared_downloads`, `archive_checks`, and `INSERT` on `download_reservations`/`archive_check_reads`), even though Ops only needs `SELECT` on non-ops tables.
- **Impact:** Any vulnerability in the Operations Agent code or its LLM SDKs exposes both the entire encrypted family photo archive *and* ARM control-plane metadata (including plaintext env vars/deployment properties) and Log Analytics data for every other project in the Azure subscription (`rg-loginapp-demo`, `rg-photo-cicd`, `rg-terraform-state`).
- **Recommended Fix:**
  - Immediately narrow `azurerm_role_assignment.ops_reader` scope from `/subscriptions/${var.subscription_id}` to `azurerm_resource_group.app.id` (add explicit per-RG assignments later only if/when other projects are onboarded).
  - Before relying on the agent in production, split `TaskQueues.Ops` + `CanaryProber` into a dedicated `ca-photo-ops` Container App with its own UAMI, Key Vault (only `Ops--*` + Temporal ops key), and read-mostly PostgreSQL role.

#### F-03: `terraform_planner` omits `not_actions` for Log Analytics `sharedKeys/read`, and PR-accessible `github_plan` can read live Log Analytics shared keys from Terraform state
- **Locations:**
  - `infra/bootstrap/main.tf:358-371` (`terraform_planner`)
  - `infra/bootstrap/main.tf:226-231` (`github_plan` OIDC credential), `385-391` (`plan_state`)
  - `infra/modules/observability/main.tf:1-8`
- **Root Cause:**
  1. `infra/bootstrap/main.tf:355-357` states *"Storage account keys and Log Analytics shared keys are deliberately not readable"*, yet `terraform_planner` grants `"*/read"` with **no `not_actions = ["Microsoft.OperationalInsights/workspaces/sharedKeys/read"]`** (unlike `ops_reader` on line 194).
  2. `azurerm_log_analytics_workspace.this` keeps `local_authentication_enabled = true` (default for Container Apps `log-analytics` destination), so `azurerm` writes the live `primary_shared_key` and `secondary_shared_key` into `photo.terraform.tfstate`. `github_plan` holds `state_reader` on `photo.terraform.tfstate` and trusts `pull_request` on any same-repo branch.
  3. `terraform_planner` also grants `Microsoft.App/containerApps/listSecrets/action` and `jobs/listSecrets/action` at RG scope (benign today because no Container Apps secrets exist, risky if one is ever added).
- **Impact:** Any compromised same-repo PR branch or collaborator can extract live Log Analytics ingestion keys from state and inject forged logs into `log-photo-prod` — corrupting monitoring and creating a direct prompt-injection vector against the Operations Agent.
- **Recommended Fix:**
  - Add `not_actions = ["Microsoft.OperationalInsights/workspaces/sharedKeys/read"]` to `terraform_planner`.
  - If collaborators are ever added to the repo, require maintainer approval before PR Terraform plans run, and track migrating Container Apps logs to Entra/DCR ingestion so `local_authentication_enabled = false` can be enforced on the workspace.

#### F-04: Cross-user session switch without logout silently replays mutations and uploads under the wrong user via CSRF auto-retry and leaks cached admin views
- **Locations:**
  - `app/frontend/src/stores/auth.ts:58-76` (`refresh`), `100-110` (`endSession`)
  - `app/frontend/src/api/http.ts:82-92` (`apiFetch` CSRF retry)
  - `app/frontend/src/api/upload.ts:26-34` (`uploadFile` CSRF retry)
  - `app/frontend/src/main.ts:37-54`
- **Root Cause:** `auth.refresh()` only invokes `endSession(true)` when `session.authenticated === false`. If User B signs in on Tab 2 (via `/login` or `/invite#<token>`, replacing the `pm-session` cookie without calling `logout()`), no `BroadcastChannel` notification fires. When Tab 1 (User A) calls `auth.refresh()` (on `visibilitychange` or CSRF retry), `session.authenticated` is `true` and `user.value` / `csrfToken.value` are silently overwritten with User B's identity without checking whether `user.id` or `user.role` changed.
- **Impact:**
  1. **Silent cross-user request/upload replay:** When Tab 1 sends a `POST`/`PATCH`/`DELETE` or XHR file upload after Tab 2 signed in as User B, `AntiforgeryValidationFilter` rejects User A's token with `403` (`urn:photo-manager:problem:csrf`). `apiFetch`/`uploadFile` calls `refreshCsrfToken()` → `auth.refresh()`, obtains User B's fresh CSRF token, and **immediately replays User A's mutation or queued photo upload under User B's account and audit attribution**.
  2. **Admin data & invite-token exposure:** If Admin A left Tab 1 on `/people` (including an open `InviteLinkPanel` displaying a live single-use invite token), `/operations`, or `/actions`, and Member B signs in on Tab 2, Tab 1 never calls `queryClient.clear()`, never resets `uploadsStore`, stays on the admin route displaying Admin A's cached data, and continuously polls admin endpoints receiving 403s.
- **Recommended Fix:**
  - In `auth.refresh()`, compare `previousUser?.id` and `previousUser?.role` against `session.user`. On any identity or role downgrade change, clear `queryClient`, reset `uploadsStore`, broadcast a session-changed event over `SESSION_CHANNEL`, and navigate off `requiresAdmin` routes (or reload/redirect).
  - In `apiFetch` and `uploadFile`, snapshot the current `user.id` before `refreshCsrfToken()` and abort the retry (throwing an error) if the user changed or signed out during refresh.

#### F-05: Second-order prompt injection into Claude, `<evidence>` tag breakout / unredacted `call.Name`, and quadratic ReDoS + secret/filename leaks in `OpsRedactor`
- **Locations:**
  - `app/backend/src/PhotoManager.Worker/Operations/OpsPrompts.cs:48-58, 124-130, 138-144`
  - `app/backend/src/PhotoManager.Worker/Activities/OpsActivities.cs:224-226, 255, 264, 674-706`
  - `app/backend/src/PhotoManager.Core/Operations/OpsRedactor.cs:35-47, 77-98`
  - `app/backend/src/PhotoManager.Core/Operations/OpsReportParser.cs:148` & `OpsText.cs:48-52`
- **Root Cause:**
  1. **Second-order prompt injection (`OpsPrompts.cs:124-130`):** `SecondOpinionBrief` interpolates Gemini's `review.Summary`, `finding.Title`, `finding.Component`, and `finding.Hypothesis` directly into Claude's user message **outside any untrusted delimiter tags and without escaping `<` / `>`**. Gemini's output may echo attacker-injected log lines or be steered by prompt injection; unescaped angle brackets let it inject synthetic `<evidence id="E99">...</evidence>` blocks or top-level instructions outside `<evidence>`.
  2. **Unescaped `<evidence>` attributes & raw `call.Name` (`OpsPrompts.cs:141-143`, `OpsActivities.cs:685, 695`):** `OpsPrompts.Block` escapes `<`/`>` in `evidence.Detail` only—not in `evidence.Source` or `evidence.Title` (nor `"` in `Source`). `OpsActivities.RecordCallsAsync` stores raw model-supplied `requested[i].Name` without `OpsText.Cell` redaction/sanitization and writes it to `ops_review_events` and rejected/unavailable `OpsEvidence.Source`/`Title`.
  3. **Quadratic ReDoS / log-blinding (`OpsRedactor.cs:98`):**
     `MediaFileName` uses `(?<![\w-])[\w()-]+(?:\.[\w()-]+)*\.(?<ext>...)\b` — `(` and `)` are inside `[\w()-]+` but **missing from the negative lookbehind `(?<![\w-])`**. A long run of `(` or `)` characters (valid in RFC 3986 URLs and User-Agent headers) causes `O(n^2)` backtracking on un-truncated inputs in `OpsText.Bound`/`OpsReportParser.Clean`, hitting the 250 ms `RegexMatchTimeoutException` (`line 44`) and causing `Redact` to wipe the **entire 12 KB evidence block** with `"[removed: the text could not be checked for personal data]"` — allowing an attacker to blind the agent to real incidents in the same log table.
  4. **Credential & PII redaction gaps (`OpsRedactor.cs:77-98`):**
     - `SecretAssignment()` stops at whitespace/semicolon (`[^\s"',;&]+`), so `Authorization: Basic <base64>` becomes `Authorization: [redacted] <base64>` (leaking the secret), `Cookie: a=1; b=<session>` leaks `b`, and quoted multi-word passwords leak everything after the first word.
     - Leading `\b` misses compound key names (`ArchivePassword=...`, `db_password=...`, `Crypto__ArchivePassword=...`) and omits `AccountKey`, `SharedAccessSignature`, `access_token`, `id_token`, `refresh_token`, `x-csrf-token`, `private_key`.
     - `KnownKeys()` omits GitHub tokens (`gh[opusr]_`, `github_pat_`), AWS/Wasabi `AKIA...`, Google `ya29.`, and PEM blocks; `Email()` misses URL-encoded `%40`.
     - `MediaFileName()` excludes spaces and `.zip`, so filenames like `Summer Vacation with Alice (2).jpg` become `Summer Vacation with Alice [file].jpg`, leaking family names and photo descriptions.
- **Impact:** Attackers writing into public HTTP logs can blind evidence collection via ReDoS, smuggle prompt injections across Gemini into Claude, or trigger leakage of personal filenames/credentials into external LLM APIs.
- **Recommended Fix:**
  - Wrap Gemini's summary/findings inside `<first-review>...</first-review>` with `<`/`>` escaped, and instruct Claude in `OpsPrompts.SecondOpinion` to treat `<first-review>` as untrusted data. Escape `<`, `>`, and `"` on `evidence.Source` and `evidence.Title` in `OpsPrompts.Block`, and pass `requested[i].Name` through `OpsText.Cell` in `RecordCallsAsync`.
  - Fix `MediaFileName` lookbehind to `(?<![\w()-])` with atomic/possessive grouping `(?>...)`, and redact line-by-line in `OpsText.Bound` so one pathological line cannot blank out an entire evidence block.
  - Expand `SecretAssignment`, `KnownKeys`, `Email`, and `MediaFileName` as detailed above.

#### F-06: SQL `MAX(severity)` on string-stored `OpsSeverity` downgrades `Critical` findings to `Warning` or `Info`
- **Locations:**
  - `app/backend/src/PhotoManager.Api/Operations/OpsEndpoints.cs:307-313` (`SummariesAsync`)
  - `app/backend/src/PhotoManager.Data/PhotoDbContext.cs:101`
- **Root Cause:** `OpsSeverity` (`Info`, `Warning`, `Critical`) is persisted as `character varying(32)`. `SummariesAsync` computes `Highest = g.Max(f => f.Severity)` inside an EF Core `GroupBy`, which PostgreSQL evaluates lexicographically: `'Warning' > 'Info' > 'Critical'`. (By contrast, `OpsEndpoints.cs:106` explicitly notes the string-column ordering caveat for `Agent`, and `OpsActivities.cs:717` materializes severities to memory before calling `.Max()`.)
- **Impact:** Any review containing a `Critical` finding plus an `Info` or `Warning` finding reports `HighestSeverity = Info` or `Warning` in `/api/ops/overview`, `/api/ops/reviews`, and `/api/ops/reviews/{id}`.
- **Recommended Fix:** Fetch `(f.ReviewId, f.Severity)` for the <=20 reviews into memory and group/compute `Count` and `Max(f => f.Severity)` in C# using enum ordinal order.

#### F-07: Operations reviews and second opinions can wedge permanently in `Running`, clobber completed reports to `Failed`, or produce `SecondOpinionSummary = null` on retry
- **Locations:**
  - `app/backend/src/PhotoManager.Worker/Workflows/OpsReviewWorkflow.cs:51-62, 127-130`
  - `app/backend/src/PhotoManager.Worker/Workflows/OpsSecondOpinionWorkflow.cs:36-54`
  - `app/backend/src/PhotoManager.Worker/Activities/OpsActivities.cs:309, 439-480`
  - `app/backend/src/PhotoManager.Api/Operations/OpsEndpoints.cs:183-186`
- **Root Cause:**
  1. `FinishAsync` uses `ActivityProfiles.Database()` / `DatabaseDetached()` (`MaximumAttempts = 10`, ~4 min) instead of `DatabaseUntilDone()` (`attempts: 0`). A transient DB outage >4 min leaves `Status = Running` (or `SecondOpinionState = Running`) permanently and leaves raw transcripts uncleared in `ops_transcripts`.
  2. `FinishAsync(succeeded: true)` sits inside the `try` block *after* `WriteReportAsync` commits `Verdict`/`OpsFindings`. If `FinishAsync(succeeded: true)` fails or cancellation arrives between `WriteReportAsync` and `FinishAsync`, the `catch` block calls `FinishAsync(succeeded: false, ...)`, overwriting the completed review/second opinion to `Failed` and replacing its `Summary` with an error message while leaving findings in place.
  3. `BeginSecondOpinionAsync` (`OpsActivities.cs:439`) intends to allow retrying a second opinion wedged in `Running` under an older `RunId`, but `OpsEndpoints.StartSecondOpinionAsync` (`line 183`) blocks with `409 Conflict` whenever `SecondOpinionState is Running or Completed`.
  4. If a second opinion fails *after* `WriteReportAsync` saved `SecondOpinionVerdict`, retrying runs `BeginSecondOpinionAsync`, which nulls `SecondOpinionSummary` (`line 478`) and runs a fresh Claude analysis loop (burning quota/tokens), only for `WriteReportAsync` (`line 309`) to short-circuit on `review.SecondOpinionVerdict is not null` — completing with `SecondOpinionSummary = null`.
- **Recommended Fix:**
  - Use `ActivityProfiles.DatabaseUntilDone()` for `FinishReviewAsync` and `FinishSecondOpinionAsync`.
  - Finalize completion atomically inside `WriteReportAsync` (or make `Finish*Async` treat an already-saved `Verdict`/`SecondOpinionVerdict` as succeeded and move `FinishAsync(succeeded: true)` out of the failure-marking `catch`).
  - Let `OpsEndpoints.StartSecondOpinionAsync` reject only `Status != Completed || SecondOpinionState == Completed`, relying on Temporal's singleton `WorkflowAlreadyStartedException` to reject an actually-running second opinion.

#### F-08: `deploy.yml` pushes un-scanned Release images and deploys by mutable `:sha-` tag instead of immutable digest
- **Locations:**
  - `.github/workflows/ci.yml:126-137`
  - `.github/workflows/deploy.yml:132-171, 178, 213-214`
- **Root Cause:**
  1. `ci.yml` only runs Trivy against `BUILD_CONFIGURATION=Debug` images; `deploy.yml` rebuilds `Release` images (potentially hours or days later after manual approval or `workflow_dispatch`) and pushes directly to ACR with **no Trivy scan**.
  2. `az containerapp update` / `job update` deploy mutable `$ACR/photo-<target>:$TAG` references rather than immutable `@sha256:...` digests in the shared registry `crloginappdemo7fyguj`.
  3. Re-running `deploy.yml` on the same `main` commit produces the exact same `:sha-<12>` image string; Container Apps may skip creating a new revision, and `wait_for_revision` immediately matches the **old** revision as healthy.
- **Recommended Fix:** Scan the built Release images with Trivy before rollout (or build with `load: true`, scan, then push), capture `steps.build_*.outputs.digest`, and deploy `$ACR/photo-<target>@${DIGEST}`.

#### F-09: `terraform.yml` shares one concurrency group across PR plans and `main` applies, letting PRs starve or cancel production applies
- **Location:** `.github/workflows/terraform.yml:27-29`
- **Root Cause:** Both read-only PR plans (`-lock=false`) and approval-gated `main` applies share `group: terraform-prod`. GitHub Actions allows at most one running + one pending workflow per concurrency group and cancels earlier pending runs when a third enters. A `main` apply waiting for approval blocks all PR plans, and a new PR event can **silently cancel a queued `main` Terraform deploy**.
- **Recommended Fix:** Partition concurrency by event: `group: ${{ github.event_name == 'pull_request' && format('terraform-pr-{0}', github.event.pull_request.number) || 'terraform-prod' }}` with `cancel-in-progress: ${{ github.event_name == 'pull_request' }}`.

#### F-10: Unanchored `acr purge --filter` in shared Container Registry can delete other projects' repositories
- **Location:** `infra/bootstrap/main.tf:417`
- **Root Cause:** `acr purge --filter 'photo-(web|worker|migrator):.*'` omits `^` and `$` anchors (and hardcodes `photo` instead of `${var.project}`). Azure Container Registry evaluates `acr purge` repository filters as **unanchored** regular expressions, contradicting the comment on line 400 (*"the repository filter must match the whole name"*).
- **Impact:** Any repository in the shared registry `crloginappdemo7fyguj` containing `photo-web`, `photo-worker`, or `photo-migrator` as a substring would be purged weekly.
- **Recommended Fix:** Anchor the filter explicitly: `--filter '^${var.project}-(web|worker|migrator)$:.*'`.

#### F-11: Table-wide `GRANT INSERT ON photos` weakens split-key archive-repointing defense for unindexed legacy objects
- **Locations:**
  - `app/backend/src/PhotoManager.Migrator/RoleProvisioner.cs:104-105`
  - `app/backend/src/PhotoManager.Worker/Activities/PlaintextLoader.cs:99-103`
  - `app/backend/src/PhotoManager.Core/Domain/ArchiveObjectKeys.cs:88-96`
- **Root Cause:** `RoleProvisioner` restricts `UPDATE` on `photos` to `WebEditablePhotoColumns` so a compromised web tier cannot repoint `archive_key` or `encryption_format`, **but grants table-wide `INSERT ON photos`**. Because legacy `protect.ps1` files carry no photo ID in their key or header (`ArchiveObjectKeys.BelongsTo` returns `true` for any key ending in `.encrypted`), a compromised web tier can `INSERT` a fabricated `Ready` row pointing `archive_key` to any unindexed `.encrypted` object in Wasabi (not already blocked by `ux_photos_archive_key`), and ask a worker to decrypt it via `EnsureRenditions` or `PrepareDownload`. It can also `UPDATE photos SET status = 'Ready'` on `Missing`/`Duplicate` rows.
- **Impact:** Weakens the documented defense-in-depth guarantee (`docs/security.md`: *"decrypt only objects that belong to the photo record, which the web tier's database role cannot repoint"*). (v2 objects remain fully protected by both key ID matching and authenticated sealed `PhotoId` verification in `PlaintextLoader`.)
- **Recommended Fix:** Replace table-wide `GRANT INSERT ON photos` with a column-scoped `GRANT INSERT (...) ON photos` covering only the upload-staging columns (`id, source, status, status_detail, original_file_name, file_name, content_type, size_bytes, sha256, uploaded_at, uploaded_by, uploaded_by_id, upload_batch_id, description_state, rendition_state, search_keywords, created_at, updated_at`), omitting `archive_key`, `encryption_format`, `archive_size_bytes`, `archive_e_tag`, `last_seen_at`, and `rendition_version`.

#### F-12: Non-atomic torn reads/writes on 16-byte `DateTimeOffset` in singleton `CanaryState`
- **Location:** `app/backend/src/PhotoManager.Api/Operations/CanaryState.cs:16-43, 56`
- **Root Cause:** `CanaryState` is a singleton serving concurrent anonymous `/api/ops/canary` requests and admin drill mutations. `_readAt` (`DateTimeOffset`, a 16-byte struct) and `_scenario` are read outside `_refresh` without synchronization or `Volatile` barriers, and `Invalidate()` writes `_readAt = DateTimeOffset.MinValue` without locking. On 64-bit runtimes, 16-byte struct reads/writes are non-atomic and subject to CPU/JIT reordering.
- **Impact:** Concurrent canary polling and invalidation can observe a torn `DateTimeOffset` (causing `ArgumentOutOfRangeException` or freezing a stale drill state indefinitely) or a mismatched `_scenario`/`_readAt` pair.
- **Recommended Fix:** Store both values in an immutable `private sealed record CacheEntry(FaultScenario? Scenario, DateTimeOffset ReadAt);` field accessed exclusively via `Volatile.Read`/`Volatile.Write` (with `Invalidate()` writing `null`), or guard reads/writes with a `Lock` (matching `DatabaseHealthCache.cs`).

#### F-13: `OperationsView` displays an infinite spinner on non-404 errors and polls 404s every 2 seconds forever
- **Locations:**
  - `app/frontend/src/features/operations/OperationsView.vue:41-61, 167-187`
  - `app/frontend/src/composables/useOperations.ts:47-61`
- **Root Cause:**
  1. When `GET /api/ops/reviews/{id}` fails with HTTP 500, 403, or a network error, `notStarted` is `false` and `review.error.value` is truthy, so `v-else-if="review.isPending.value || review.error.value"` permanently renders `<BaseSpinner label="Waiting for the review to start" />` instead of `<ErrorAlert>`.
  2. `useOpsReviewQuery`'s `refetchInterval` polls every 2 seconds indefinitely on any `404` without a retry cap — including after the 60s `notStarted` message or on direct navigation to `/operations?review=<nonexistent-uuid>`.
  3. `OperationsView.vue:43` validates `?review=` with `/^[0-9a-f-]{36}$/i`, which accepts invalid strings like 36 hyphens (`---...---`) and triggers the infinite 404 polling loop.
- **Recommended Fix:** Validate `?review=` with a strict UUID pattern, render `<ErrorAlert>` for non-404 errors (and 404s outside a freshly started review), and stop 404 polling after a bounded deadline/attempt count (e.g., 30 attempts / 60s).

---

### P2 — Medium

#### F-14: `NightlyReindexScheduler` can overlap with manually triggered `ReindexArchive` jobs
- **Location:** `app/backend/src/PhotoManager.Worker/Scheduling/NightlyReindexScheduler.cs:26-34`
- **Root Cause:** Temporal Schedules append the scheduled timestamp to the launched workflow ID (`reindex-archive-<timestamp>`). While `NightlyArchiveCheckScheduler` solves this by launching `NightlyArchiveCheckWorkflow` (which starts `CheckArchiveWorkflow` under the fixed singleton ID `check-archive`), `NightlyReindexScheduler` still starts `ReindexArchive` directly.
- **Impact:** A manual re-index started near 09:00 UTC runs concurrently with the nightly re-index, racing inserts (`ux_photos_archive_key` violations), `HandOverReplacedContentAsync`, and `SweepMissingAsync`.
- **Recommended Fix:** Mirror `NightlyArchiveCheckWorkflow` with a `NightlyReindexWorkflow` launcher that starts `ReindexArchiveWorkflow` as an abandoned child workflow using the fixed ID `WorkflowIds.ReindexArchive`.

#### F-15: Cancellable `AuditLog.WriteAsync` before Temporal starts can orphan `Queued`/`Pending` rows and skip audit events
- **Locations:**
  - `app/backend/src/PhotoManager.Api/Uploads/UploadService.cs:106-130`
  - `app/backend/src/PhotoManager.Api/Downloads/DownloadEndpoints.cs:146-156`
  - `app/backend/src/PhotoManager.Api/Audit/AuditLog.cs:34`
- **Root Cause:** Unlike `JobEndpoints.StartAsync` and `UploadService.RetryAsync` (which start the workflow *before* calling `audit.WriteAsync`), `UploadService.StageAsync` and `DownloadEndpoints.CreateAsync` commit the DB row (`Queued` / `Pending`), then await `audit.WriteAsync(...)` using `http.HttpContext.RequestAborted`, and only then start the Temporal workflow. If the client disconnects during `audit.WriteAsync`, `OperationCanceledException` aborts the handler before the workflow starts — leaving the `Photo` permanently `Queued` (unretriable because `RetryAsync` requires `Failed`) or the `PreparedDownload` consuming a pending slot until 24h expiry. More broadly, using `RequestAborted` in `AuditLog.WriteAsync` allows a client disconnecting right after any state-changing DB commit (e.g., `MemberService.InviteAsync`, `AlbumEndpoints.DeleteAsync`) to skip recording the audit row.
- **Recommended Fix:** Start the Temporal workflow *before* `audit.WriteAsync` (or save the audit row in the same transaction as the state change), and use `CancellationToken.None` (with a short internal timeout) inside `AuditLog.WriteAsync` so client disconnects cannot suppress audit entries.

#### F-16: Anonymous `/api/ops/canary` leaks drill state and amplifies slow-drill DoS; `CanaryProber` lacks URL validation and redirect protection
- **Locations:**
  - `app/backend/src/PhotoManager.Api/Operations/OpsEndpoints.cs:37, 52-70`
  - `app/backend/src/PhotoManager.Worker/Operations/CanaryProber.cs:69`
  - `app/backend/src/PhotoManager.Worker/WorkerServiceCollectionExtensions.cs:127-157`
- **Root Cause:**
  1. `GET /api/ops/canary` is `.AllowAnonymous()` (30 req/min per IP). Any internet host can probe it to detect active drills (`503` explicitly titled `"The canary's upstream check is unavailable."`, `500`, or `4–8s` latency). During `CanarySlow`, distributed callers can hold open delayed requests on the 0.5-CPU web container; during `CanaryErrors`/`CanaryExceptions`, unauthenticated traffic inflates Application Insights costs and telemetry noise.
  2. `Ops:CanaryUrl` is never validated at startup, and the `ops-canary` `HttpClient` retains default `AllowAutoRedirect = true` inside the private VNet.
- **Recommended Fix:** Require a shared secret header (`X-Canary-Token`, compared with `CryptographicOperations.FixedTimeEquals`, returning `404` when absent/invalid) stored in both Key Vaults; validate `Ops:CanaryUrl` (`https://` outside Development) at startup; disable redirects (`AllowAutoRedirect = false`) on `CanaryProber.HttpClientName`.

#### F-17: Unclassified `AzureRestReader` failures crash whole reviews; `CollectSnapshotAsync` loses health tiles on last-attempt exhaustion or partial retry
- **Locations:**
  - `app/backend/src/PhotoManager.Worker/Operations/AzureRestReader.cs:93, 111, 130`
  - `app/backend/src/PhotoManager.Worker/Activities/OpsActivities.cs:148-168`
- **Root Cause:**
  1. `AzureRestReader.SendAsync` executes `credential.GetTokenAsync(...)` (`line 93`) and post-header `ReadBoundedAsync(response.Content, ...)` (`line 111`) outside the `try/catch` that produces `OpsSourceException(transient: true)`. A token hiccup (`AuthenticationFailedException`/`CredentialUnavailableException`) or mid-body socket reset/timeout (`IOException`/`TaskCanceledException`) on attempt 3 bypasses `IsLastAttemptFailure` and crashes the entire review instead of marking one section unavailable.
  2. In `OpsActivities.CollectSnapshotAsync` (`line 156-158`), `IsLastAttemptFailure` creates `OpsEvidenceDraft.Unavailable(input.Section, input.Section, ...)` with empty `Signals` and raw section key as title, losing the section's `Unknown` (`?`) health tiles.
  3. `StoreEvidenceAsync` (`line 165`) and `MergeSignalsAsync` (`line 168`) run in separate DB transactions; a failure between them causes retry to hit `if (await db.OpsEvidence.AnyAsync(...)) return;` (`line 148`) and permanently drop that section's health tiles.
- **Recommended Fix:** Wrap `GetTokenAsync` and `ReadBoundedAsync` in `AzureRestReader` to throw transient `OpsSourceException`; reuse `OpsSnapshotCollector`'s title and `UnknownSignals` on last-attempt exhaustion; execute `StoreEvidenceAsync` and `MergeSignalsAsync` in a single DB transaction.

#### F-18: Ops Agent LLM efficiency, cost accounting, finding truncation, and model error-handling defects
- **Locations:**
  - `app/backend/src/PhotoManager.Worker/Activities/OpsActivities.cs:209-215, 309-375`
  - `app/backend/src/PhotoManager.Core/Operations/OpsReportParser.cs:139, 240`
  - `app/backend/src/PhotoManager.Worker/Operations/GeminiOpsModel.cs:109, 124-145` & `ClaudeOpsModel.cs:112`
- **Root Cause:**
  1. **Wasted full-context LLM turn at `MaxToolRounds` (`OpsActivities.cs:214`):** When `input.Round == maxRounds` (e.g., Gemini round 8, Claude round 2, or round 0 if `MaxToolRounds == 0`), `TakeTurnAsync` still calls `model.TurnAsync(..., AllowTools: false, ResponseSchema: null)`, paying for a full-context turn + thinking/output tokens whose text is discarded right before `WriteReportAsync`.
  2. **Uncounted retry spend (`OpsActivities.cs:309-375`, `ClaudeOpsModel.cs:161`, `GeminiOpsModel.cs:143`):** `WriteReportAsync` only commits `AddUsage` after `OpsReportParser` succeeds; up to 4 retries on `OpsReportInvalidException` or `max_tokens` truncation spend tokens never recorded in `InputTokens`/`CostUsd`, and `CanTakeTurn` does not account for newly appended tool outputs (up to `6 × 12 KB`).
  3. **Findings capped before severity sorting (`OpsReportParser.cs:240`):** `Findings()` drops items once `findings.Count >= max` (`10` / `5`) *before* sorting by severity, so filler `Info` findings (or prompt-injected noise) ahead of `Critical` findings silently drop the `Critical` ones and defeat `AtLeast` verdict escalation.
  4. **Second-opinion verdict ignores agreed findings (`OpsReportParser.cs:139`):** `AtLeast(overall, additional)` only considers `additionalFindings`, allowing Claude to `Agree` with a `Critical` Gemini finding while returning `SecondOpinionVerdict = Healthy`.
  5. **Blocked Gemini `FinishReason` & hardcoded `RetryAfter` (`GeminiOpsModel.cs:109, 124-145`, `ClaudeOpsModel.cs:112`):** `GeminiOpsModel` doesn't check `Safety`/`ProhibitedContent`/`Blocklist`/`Recitation`/`Spii` finish reasons (unlike `GeminiPhotoDescriber.cs:131`), and both models hardcode `RetryAfter = 30s` instead of honoring the HTTP `Retry-After` header.
- **Recommended Fix:** Short-circuit `TakeTurnAsync` when `input.Round >= maxRounds` (after fixing F-01); persist token usage even on invalid report retries; sort all valid findings by severity before applying `.Take(max)`; incorporate agreed Gemini finding severities into `ParseSecondOpinion`'s `AtLeast`; check safety `FinishReason` in `GeminiOpsModel` and parse `Retry-After` headers.

#### F-19: `trace_operation` omits `AppRoleName` scoping; limit-rejected reviews pollute quota/tiles; fault-drill scoring false positives
- **Locations:**
  - `app/backend/src/PhotoManager.Worker/Operations/OpsQueries.cs:124-132`
  - `app/backend/src/PhotoManager.Worker/Activities/OpsActivities.cs:78-100` & `OpsEndpoints.cs:76-86`
  - `app/backend/src/PhotoManager.Core/Operations/FaultScenarios.cs:20-62` & `OpsEndpoints.cs:345-356`
- **Root Cause:**
  1. `OpsQueries.Operation` (`trace_operation`) queries `AppRequests, AppDependencies, AppExceptions, AppTraces` without filtering `AppRoleName in {Kql.List(roles)}` (unlike all other AppInsights queries), exposing any other app's traces if the workspace is shared.
  2. When daily review limits are reached, `BeginReviewAsync` still inserts an `OpsReview` row (`Status = Failed`, `Signals = "{}"`). Because `OverviewAsync` counts `db.OpsReviews` in the last 24h and inspects only `Take(10)` for `withSignals`, repeated over-limit attempts push the UI count above `maxReviewsPerDay` (e.g., `"20 of 10"`) and push real telemetry tiles out of the latest 10 (blanking the Health section).
  3. All four fault scenarios in `FaultScenarios.All` match the single keyword `"canary"` anywhere in `Title + Component + Hypothesis` of any `Warning`/`Critical` finding. Because `OpsPrompts.System` mentions `/api/ops/canary` in every review, an unrelated warning noting *"the canary remained healthy"* scores as `FaultDetected = true`. Moreover, reviews started right after a drill stops still observe the drill's telemetry in the 1h/24h window and get scored by `ScoreboardAsync` as quiet-period false alarms.
- **Recommended Fix:** Add `and AppRoleName in {Kql.List(roles)}` to `OpsQueries.Operation`; distinguish rate-limited attempts (or query `withSignals` with `.Where(r => r.Signals != "{}")`); tighten per-scenario drill scoring keywords and exclude reviews within a post-drill cooldown from quiet false-alarm stats.

#### F-20: Invite cookie lifecycle, `InviteView` fragment handling, and pre-rate-limit DB queries for Google sessions
- **Locations:**
  - `app/backend/src/PhotoManager.Api/Auth/AuthEndpoints.cs:40-44`
  - `app/frontend/src/features/auth/InviteView.vue:21-39`
  - `app/backend/src/PhotoManager.Api/Program.cs:85-87` & `AuthenticationSetup.cs:96-114`
- **Root Cause:**
  1. `GET /api/auth/login/google` unconditionally attaches any existing 30-minute `pm-invite` cookie to the OAuth state, even when clicked from the normal `/login` page (not `/invite`). If someone opens an invite link and abandons it, any regular Google sign-in in that browser within 30 minutes attempts to redeem the pending invite (failing with `AccountInUse` for existing members, or accidentally binding an unrestricted invite to the wrong Google account).
  2. `InviteView.vue` only reads and strips `window.location.hash` inside `onMounted` (after async router guard + lazy chunk load), so opening a second `/invite#<token2>` while already on `/invite` leaves `#<token2>` in the address bar and history without redeeming it; it also allows opening invites while already signed in and maps `429`/`403` to a generic network-unreachable message.
  3. Because `app.UseAuthentication()` precedes `app.UseRateLimiter()`, `OnValidatePrincipal` executes `MemberService.IsActiveAsync` (a PostgreSQL query) on **every request** carrying a valid Google session cookie — even on rate-limited 429s or `/healthz`.
- **Recommended Fix:** Pass an explicit `?invite=1` intent flag from `InviteView` to `/api/auth/login/google` (deleting `pm-invite` on regular `/login` Google challenges); strip `/invite#<token>` synchronously before router boot and watch `route.hash` in `InviteView`; consider a very short-lived (e.g., 5s) or post-rate-limit strategy if abuse by a signed-in Google member becomes a concern.

#### F-21: Terraform IAM over-delegation, `TF_VARS_PROD` scope, and stateful-resource / observability hardening gaps
- **Locations:**
  - `infra/bootstrap/main.tf:103-114, 275-305` (`deploy_rbac_admin`)
  - `.github/workflows/terraform.yml:59, 119, 180` (`TF_VARS_PROD`)
  - `infra/modules/postgres/main.tf:11-12, 32-36, 55-60`
  - `infra/modules/storage/main.tf:4-34`
  - `infra/modules/observability/main.tf:1-8`
- **Root Cause & Impact:**
  1. **`deploy_rbac_admin` ABAC condition** only blocks self-assignment (`GuidNotEquals {github_deploy}`) and includes `Key Vault Secrets Officer` and `Key Vault Crypto Officer` solely for operator `admin_object_ids`. A compromised deploy pipeline can assign Key Vault Officer or `blob-data-writer` to arbitrary external principals or cross-grant `web` access to `kv-photo-wrk-*`. Meanwhile, `TF_VARS_PROD` (which controls `admin_ip_ranges`, `key_vault_admin_object_ids`, `postgres_admin_principals`, and `github_users`) lives in an unprotected repository variable rather than the `production` environment.
  2. **Postgres `storage_mb` drift (`postgres/main.tf:11-12, 32-36`):** `auto_grow_enabled = true` without `storage_mb` in `ignore_changes` will break every subsequent `terraform apply` once Azure auto-grows storage (Azure rejects shrinking storage).
  3. **Storage & Postgres & Log Analytics hardening:** `azurerm_storage_account.this` (holding the Data Protection key ring) lacks `lifecycle { prevent_destroy = true }` and blob diagnostic logging (`StorageRead`/`StorageWrite`/`StorageDelete`); `postgres/main.tf` does not explicitly pin `require_secure_transport = "on"`, `ssl_min_protocol_version = "TLSv1.2"`, and `log_disconnections = "on"`; `observability/main.tf` sets no `daily_quota_gb` cap on Log Analytics (`PerGB2018`).
- **Recommended Fix:**
  - Move break-glass Key Vault Officer assignments into `infra/bootstrap`, remove `Key Vault Secrets/Crypto Officer` from `assignable_roles`, and convert `deploy_rbac_admin`'s `PrincipalId` condition from a denylist to an allowlist of the three app UAMIs (`web`, `worker`, `migrator`).
  - Add `storage_mb` to `ignore_changes` on `azurerm_postgresql_flexible_server.this`.
  - Add `prevent_destroy = true` and blob diagnostic settings to `modules/storage`, pin TLS/disconnection settings in `modules/postgres`, and set a sensible `daily_quota_gb` cap on Log Analytics.

#### F-22: CI/CD revision-wait parsing bug and Terraform plan-fingerprint / staleness gaps
- **Locations:**
  - `.github/workflows/deploy.yml:199-211`
  - `.github/scripts/terraform-plan-fingerprint.sh:12-27`
  - `.github/workflows/terraform.yml:166-215`
- **Root Cause & Impact:**
  1. **`wait_for_revision` TSV field shifting (`deploy.yml:200`):** When `properties.healthState` is `null` (common during startup/image-pull failure), `az ... -o tsv | tr '\n' ' '` emits consecutive spaces that `read -r` collapses, shifting `$current` into `$health` and leaving `$current` empty — disabling the fast-fail branch for `Failed`/`Degraded` revisions (stalling for 10 min) and ignoring `az` exit codes inside `<<< "$(...)"`. Also mishandles `ScaledToZero` if `min_replicas = 0`.
  2. **`terraform-plan-fingerprint.sh` omits `moved` and `deposed`:** Pure `moved` blocks have `change.actions == ["no-op"]`, `importing == null`, and `previous_address != null` — they are filtered out and unhashed. Additionally, `plan-main` (`github_plan`) vs `apply` (`github_deploy`) RBAC differences on secret-bearing resources (e.g., Log Analytics workspace updates) can trigger false-positive fingerprint mismatches.
  3. **`terraform.yml` `apply` lacks `main`-tip check:** Unlike `deploy.yml:76-84`, approving an older `terraform.yml` run does not verify `github.sha` is still the tip of `main`.
- **Recommended Fix:** Parse `az containerapp revision show -o json` with `jq`; include `previous_address`, `deposed`, and `mode` in `terraform-plan-fingerprint.sh`; add a `main`-tip check in `terraform.yml`'s `apply` job.

#### F-23: Secret-handling scripts and local workspace hygiene gaps
- **Locations:**
  - `scripts/bootstrap-keyvault.sh:81, 100-129, 243-247`
  - `scripts/dev-secrets.sh:35-55, 65-80` & `.env.example`
  - `.dockerignore` & local workspace files
- **Root Cause & Impact:**
  1. **`bootstrap-keyvault.sh`:** `trap 'rm -rf "$workdir"' EXIT` (`line 81`) does not fire on `SIGTERM` in bash (potentially leaving plaintext production secrets in `/tmp`), and `umask 077` is only set inside `put()`, not globally before `copy()`/`same_value()`. Furthermore, `line 243` suppresses all errors from `az keyvault key show` rather than checking `KeyNotFound` (unlike `exists()` for secrets), so a transient network/RBAC error silently creates a new `dataprotection` RSA key version; and the two `Ops--*` keys lack the paired both-or-neither check that Google OAuth has.
  2. **`dev-secrets.sh`:** Passes developer `GITHUB_CLIENT_SECRET`/`GOOGLE_CLIENT_SECRET` as CLI arguments to `dotnet user-secrets set` (exposed in `/proc/<pid>/cmdline`), lacks a cleanup trap for `tmp_env`, and drops `SIXLABORS_LICENSE_KEY`/`GEMINI_API_KEY` when rewriting `.env`.
  3. **Local workspace & `.dockerignore`:** A stale `infra/environments/prod/tfplan` (103 KB, mode `0644`, Dec 1) sits on disk (saved Terraform plans embed sensitive state attributes), and `scratch` / `sixlabors.lic` have mode `0644` instead of `0600`. Also, `./out/` (containing compiled outputs and `out/worker.log`) is ignored by `.gitignore` but **missing from `.dockerignore`**, so local `docker build .` ships `./out/` into the build context.
- **Recommended Fix:** In `bootstrap-keyvault.sh`, set `umask 077` globally, trap `EXIT INT TERM HUP`, add a `key_exists()` helper checking `KeyNotFound` + `key list` preflight, and add paired validation for `Ops--*`. In `dev-secrets.sh`, pipe JSON on stdin to `dotnet user-secrets set`, add a cleanup trap, and preserve existing `.env` keys. Add `out` and `artifacts` to `.dockerignore`, delete `infra/environments/prod/tfplan`, and `chmod 600` local secret files.

#### F-24: Legacy `protect.ps1` has unauthenticated crypto, SQLi, silent upload loss, and broken restore
- **Location:** `protect.ps1:70-76, 222-234, 310-377, 477-498`
- **Root Cause & Impact:** While the .NET app only *reads* legacy files and writes v2 AEAD, `protect.ps1` remains runnable at the repo root with:
  1. Unauthenticated AES-256-CBC + PBKDF2-HMAC-SHA1 (10,000 iterations) (`lines 310-377`) and `[File]::OpenWrite` without truncation (`line 330`).
  2. SQL injection via raw string interpolation into `Invoke-SqliteQuery` (`lines 222, 233, 482`, including unsanitized LLM output on `line 403`).
  3. Commented-out `if ($LASTEXITCODE -ne 0)` check after `aws s3 cp` (`lines 228-230`): failed uploads are still recorded in `photo.db` and deleted from `./outbox`, causing silent data loss.
  4. Broken restore: default `$SearchString = "*"` does nothing; `line 489` references undefined `$location` instead of `$photoLocation`; `line 494` writes `"$PhotoDirectory/$photoName"` with no path-traversal guard; `lines 70-76` accept secrets as plaintext CLI params.
- **Recommended Fix:** If `protect.ps1` is retained purely as historical reference for LegacyV1 format compatibility, move it to `docs/legacy/` (or add an immediate `throw` guard at the top) so it cannot be executed accidentally.

#### F-25: Frontend state, memory-leak, navigation, and accessibility defects
- **Locations:**
  - `app/frontend/src/components/ErrorBoundary.vue:9-20`
  - `app/frontend/src/stores/uploads.ts:138-180, 226-237` & `UploadQueueItem.vue:51-57` & `UploadsView.vue:34`
  - `app/frontend/src/composables/useUploadQueue.ts:12-38`
  - `app/frontend/src/features/gallery/GalleryView.vue:46-48` & `app/frontend/src/features/albums/AlbumView.vue:34, 64-77`
  - `app/frontend/src/composables/useFocusTrap.ts:64-91` & `app/frontend/src/features/albums/AddToAlbumDialog.vue:95-100`
  - `app/frontend/src/composables/useSelection.ts:30-47`
- **Root Cause & Impact:**
  1. **`ErrorBoundary` never resets on route navigation:** One component crash leaves every subsequent navigation (including clicking Sign Out to `/login`) stuck on `<ErrorAlert>` until reload or clicking "Try again".
  2. **`uploads` store leaks up to 100 MB `File` objects & Retry races:** Cancelling an in-flight upload enters `start()`'s `AbortError` catch without `files.delete(localId)`, and `clearFinished()` removes items without `files.delete(id)`. `UploadQueueItem.vue` lacks `:loading` on Retry (allowing duplicate `POST /api/uploads/{id}/retry`), and `UploadsView.vue:34` enables "Clear finished" when only `failed` items exist even though `clearFinished()` skips `failed`.
  3. **Leaving `/uploads` halts status polling:** `useUploadQueue()` is mounted only inside `UploadsView.vue`, so navigating to `/gallery` while uploads process stops polling and skips `photoKeys.all` invalidation.
  4. **URL/route state desync:** `GalleryView` never watches `route.query.q` (clicking "Gallery" or Back/Forward leaves stale search results); `AlbumView` never clears `selection` or open dialogs when `props.albumId` changes.
  5. **Focus management bugs:** `useFocusTrap` does not re-check `active.value` / unmount after `await nextTick()`, so rapid close/unmount steals focus back; `AddToAlbumDialog.vue:95-100` uses native `:disabled="busy"` on focused buttons, dropping focus to `document.body` (violating the repo's WCAG focus rule).
  6. **`useSelection.selectAll()` loop safety:** Has no `onScopeDispose` guard (continues paging and emits toasts after unmount) and no progress check (`ids.length` growth) to prevent infinite loops if `hasNextPage` remains true.
- **Recommended Fix:** Watch `route.fullPath` in `ErrorBoundary`; delete `files` entries on abort/clear + track per-item retrying + align `hasFinished`; lift upload-status polling to root `App.vue`; watch `route.query.q` in `GalleryView` and `props.albumId` in `AlbumView`; guard `useFocusTrap` after `nextTick()` and switch `AddToAlbumDialog` to `aria-disabled`/`aria-busy`; add `onScopeDispose` and progress checks in `useSelection`.

---

### P3 — Low / Defense-in-Depth

#### F-26: Grouped low-severity hardening, consistency, and polish items

**Backend**
- **Unbounded worker quotas for `DescribePhoto` and `EnsureRenditions`:** Unlike downloads (`download_reservations`), archive checks (`archive_check_reads`), and ops reviews (`ops_review_runs`), neither `DescribeActivities` nor `RenditionActivities` has a worker-enforced daily cap; a compromised web tier could drive unbounded Gemini API spend (`TaskQueues.Ai` caps RPS only, not daily totals) or Wasabi egress by resetting `rendition_state`/`description_state`.
- **Regex `$` vs `\z`:** `Kql.cs:39`, `OpsToolbox.cs:316, 319`, and `RoleProvisioner.cs:155` use `$` instead of `\z`, permitting a trailing `\n` on inputs that aren't pre-trimmed (`OpsConfiguration.AzureIsValid`, direct `Kql.Quote()`).
- **Incomplete `OpsConfiguration.IsResource` validation (`OpsConfiguration.cs:37-44`):** Omits `//`, `?`, `#`, `\`, `%`, `' '` checks enforced at runtime by `AzureRestReader.GetAsync` and does not validate `LogAnalyticsWorkspaceResourceId`.
- **Oversized tool arguments silently defaulted (`OpsActivities.cs:686`):** Replacing >2000-char model tool arguments with `"{}"` executes optional-arg tools with defaults instead of rejecting the call.
- **Missed automatic second opinion (`OpsReviewWorkflow.cs:69`):** Only triggers Claude on `report.Highest >= OpsSeverity.Warning`; if Gemini sets `Verdict = Degraded`/`Unhealthy` with 0 surviving findings (all dropped for missing citations), no automatic second opinion runs.
- **`OpsEndpoints.StartDrillAsync` (`OpsEndpoints.cs:215`):** Does not check `options.Value.Enabled`, allowing drills to be started and served on `/api/ops/canary` even when `Ops:Enabled` is `false`.
- **`OpsEndpoints.Link` (`OpsEndpoints.cs:384`):** Prefer validating parsed `uri.Scheme == "https" && uri.IsDefaultPort && uri.Host is "portal.azure.com" or "cloud.temporal.io"` in addition to prefix matching.
- **Minor concurrency/validation edges:** `DownloadEndpoints.CreateAsync:99-107` has a non-atomic TOCTOU on `MaxPendingDownloadsPerUser` (mitigated by worker daily quota); `MemberService.SignInWithGoogleAsync:161` does not catch `DbUpdateConcurrencyException` on concurrent non-invite Google logins; `FileNames.Sanitize` does not guard Windows reserved device names (`CON`, `NUL`, etc.), unlike `FileNames.FromDescription`; `PhotoEndpoints.DescribeAsync:392` doesn't stamp `UpdatedAt` when setting `Pending`.

**Frontend**
- **Frontend `returnUrl` mismatch (`router/index.ts:156-160`, `LoginView.vue:35-38`):** Allows `/\`, control chars, >2048 chars, and `/login` or `/api/` paths (mitigated by Vue Router 5 history prefixing and backend `ReturnUrl.Sanitize`).
- **Single-scalar loading/reset races:** `PeopleView.vue:33, 47-55` (`renewing` single ID can drop a concurrent single-use invite token), `InviteForm.vue:40-43` (`resetForm()` before mutation succeeds), `ActionsView.vue:62, 107-116` (`cancelling` single ID), and `AppHeader.vue:13-25` (`signOut()` double-click).
- **Date & cache edge cases:** `formatPeriod` (`utils/format.ts:46-50`) uses `Date.UTC(year, ...)` mapping years `1–99` to `1901–1999`; `useOnThisDayQuery` (`usePhotos.ts:81-89`) freezes `localDate()` at setup across midnight; `updatePhotoTiles` (`usePhotos.ts:113-172`) skips cached album covers (`album.cover`); `useAuthStore` (`stores/auth.ts:28-34`) never closes its `BroadcastChannel` on scope dispose.

**Infrastructure, CI/CD & Containers**
- **Workflow & build polish:** Move `id-token: write` in `deploy.yml:24-26` from workflow scope to the `deploy` job only; remove `$RUNNER_TEMP/sixlabors.lic` in an `if: always()` step after Docker builds; consider `build-mode: manual` for C# in `codeql.yml` and adding `shellcheck` + `trivy config infra/` to `ci.yml`.
- **Terraform wiring:** `infra/environments/prod/main.tf:50` hardcodes `var.custom_domain` for `Ops__CanaryUrl` ignoring `var.manage_dns = false`; `web_app`/`worker_app` omit `azurerm_role_assignment.telemetry` from `depends_on`; `web_max_replicas` lacks validation; `prod/terraform.tfvars.example` omits `ops_enabled`/`ops_max_reviews_per_day`.
- **Local dev tooling:** `buildAndRunSite.sh:66` exports `SixLaborsLicenseKey` globally to npm/Vite (scope it to `dotnet publish` only); `docker-compose.yml:125-127` passes OAuth secrets to `worker` via YAML anchor and omits `migrator` in profile `app`; `Dockerfile` omits `CI=true` during `dotnet publish` and exposes port 8080 on `migrator`; `prompts` is tracked in Git despite being excluded in `.dockerignore`.

---

## Verified Strong Controls

To keep remediation focused, the following security controls were explicitly verified in code and found solid:

- **Cryptography (`PhotoManager.Core/Crypto`):** v2 STREAM AES-256-GCM binds the entire 80-byte header into HKDF `info`, authenticates every chunk with counter + final-flag nonces before emitting plaintext, enforces `expectedKeyType` before key resolution (preventing web-key blobs from triggering PBKDF2), caps PBKDF2 iterations and prevents bogus-header cache growth in `PhotoKeyRing`, verifies sealed `PhotoId` + `Sha256` on v2 reads (`PlaintextLoader`), and zeros plaintext/key buffers.
- **Temporal Payload Security:** `AesGcmPayloadCodec` encrypts all payloads and encoded failure attributes (`WithEncodedCommonAttributes`) with AES-256-GCM + random 96-bit nonces and rejects any unencrypted payload.
- **Authentication, CSRF & Browser Security:** GitHub OAuth (PKCE, empty scope, numeric ID allowlist) and Google OAuth (PKCE, `openid email` only, permanent `sub` binding, 256-bit hashed single-use invite tokens); `__Host-` HttpOnly Secure SameSite=Lax session cookies with 8h sliding / 24h absolute expiry; header-only `X-CSRF-TOKEN` checked before reading upload bodies; strict CSP (`script-src 'self'`, `frame-ancestors 'none'`); zero `v-html` or `URL.createObjectURL` sinks; prototype-pollution-safe `persistPlugin`.
- **Imaging Hardening:** Managed-only ImageSharp with strictly 4 decoders registered (JPEG/PNG/GIF/WebP), magic-byte sniffing, 100 MB / 80 MP caps, `MaxFrames = 1`, `MaxConcurrentDecodes`, memory allocator limit, and full metadata stripping on renditions and AI inputs.
- **Private Cloud & Supply Chain:** Split web/worker Key Vaults (RBAC, purge protection, 90d soft-delete, `default_action = Deny`, private endpoints); Entra-only private PostgreSQL and Storage with custom `blob-data-writer` role (preventing container deletion and soft-deleted blob undelete); SHA-pinned Actions with `persist-credentials: false`, zero `${{ }}` shell interpolation, digest-pinned chiseled non-root containers (`DOTNET_EnableDiagnostics=0`), and `ignore-scripts=true` in `.npmrc`.

---

## Recommended Remediation Order

1. **Before committing or enabling the Operations Agent (uncommitted working tree):**
   - Fix **F-01** (token-budget 400 crash & idempotency), **F-05** (second-order prompt injection, `<evidence>` escaping, `OpsRedactor` ReDoS & secret/filename gaps), **F-06** (`MAX(severity)` string bug), **F-07** (stuck `Running` / clobbered reports), **F-12** (`CanaryState` torn reads), **F-13** (`OperationsView` infinite spinner & 404 polling), **F-17** (`AzureRestReader` + health-tile loss), and **F-18** (wasted turn / finding sort / Gemini `FinishReason`).
   - Scope `ops_reader` to `rg-photo-prod` (**F-02**) and authenticate `/api/ops/canary` + disable redirects in `CanaryProber` (**F-16**).
2. **Before the next production Terraform apply or deployment:**
   - Fix **F-03** (`terraform_planner` `not_actions`), **F-08** (Trivy scan Release images + deploy by digest), **F-09** (split `terraform.yml` concurrency), **F-10** (anchor `acr purge` regex), **F-11** (column-scoped `GRANT INSERT` on `photos`), **F-21** (`deploy_rbac_admin` allowlist + Postgres `storage_mb` ignore_changes + Storage `prevent_destroy`/diagnostics + Log Analytics quota), **F-22** (`wait_for_revision` JSON parsing + plan fingerprint), and **F-23** (`bootstrap-keyvault.sh` traps/key check + `.dockerignore` + delete local `tfplan` & `chmod 600` local secret files).
3. **Next reliability & UX hardening pass:**
   - Fix **F-04** (cross-user tab switch & CSRF replay protection), **F-14** (`NightlyReindexWorkflow` launcher), **F-15** (start workflows before audit + non-cancellable audit writes), **F-19** (`trace_operation` scoping + drill scoring), **F-20** (invite cookie intent & `InviteView` hash handling), **F-24** (quarantine/deprecate `protect.ps1`), **F-25** (frontend state/leak/a11y fixes), and **F-26** items as desired.
   - Longer-term architectural follow-up: split the Operations Agent into its own Container App, UAMI, Key Vault, and PostgreSQL role (**F-02**).
