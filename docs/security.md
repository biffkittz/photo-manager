# Security

Security is the first design constraint of this app: it holds a family's private photos. This document is the
threat model, the list of controls, and the residual risks you are accepting by running it.

## Assets

| Asset | Where | Impact if exposed |
|---|---|---|
| Original photos | Wasabi `photo-bk` (encrypted) | Severe: private family photos with EXIF (GPS, dates, devices) |
| Archive password | Worker Key Vault, your password manager | Severe: decrypts the entire archive, including all `protect.ps1` history |
| Previews/thumbnails | Blob Storage (web-key encrypted) | High: downscaled photos (EXIF removed) |
| Web key | Both Key Vaults | High: decrypts previews, staged uploads and prepared downloads (originals, for up to a day) |
| Descriptions, filenames, dates | PostgreSQL; sealed in v2 archive files | Medium: reveals content of the library |
| Sessions | Browser cookies | High: the photos the user can see |
| Cloud credentials (Wasabi, Gemini, Temporal, Cloudflare, Azure) | Key Vault, GitHub environment secrets | Varies; Wasabi keys allow deleting the archive |

## Trust boundaries and threats

```mermaid
flowchart LR
  internet((Internet)) -->|TLS| web
  subgraph private[Private VNet]
    web[Web tier<br/>internet-facing] --> db[(PostgreSQL)]
    web --> blob[(Blob)]
    worker[Workers<br/>no ingress] --> db
    worker --> blob
  end
  web -. encrypted payloads .-> temporal[(Temporal Cloud)]
  worker -. encrypted payloads .-> temporal
  worker --> wasabi[(Wasabi)]
  worker --> gemini[Gemini]
  worker -. ops reviews: redacted evidence .-> llm[Gemini + Claude]
  worker -. read-only .-> azure[Azure Resource Manager<br/>Log Analytics]
```

| Threat | Main controls |
|---|---|
| Stranger reaches the photos | Admins: GitHub sign-in with a server-side allowlist of **numeric** GitHub ids (logins can be renamed and re-registered). Family members: Google sign-in, only after accepting a one-time invite link from an admin, recognized by the Google account's permanent id, never the email address. Access is re-checked on every request, so removal is immediate; everything under `/api` requires a session |
| Invite link misused | 256-bit token in the URL fragment (never sent in a request line, so not in logs), stored only as a hash; works once, for 7 days, and a new link voids the old one; optionally limited to one Google address that Google reports as verified; the opened invite is re-checked when the person comes back from Google; the linked account's email is shown on the People page and every acceptance or refusal is audited. Invited people can only ever be members |
| Web tier compromised (RCE, dependency) | **Split keys**: the web tier never holds the archive password or Wasabi credentials, so it can neither copy and decrypt the archive offline nor delete it ([ADR 0001](adr/0001-split-keys.md)). It can ask the workers for downloads, as any family member can; the workers bound that (at most 2,000 photos a day for everyone together, set aside before any original is read in a ledger the web tier can neither read nor write, never counted from the download records it creates; each download logged by the worker) and decrypt only objects that belong to the photo record, which the web tier's database role cannot repoint. It can also start archive health checks (from the API, or directly in Temporal with input of its choosing), which write nothing but their results (a table it can only read). The workers cap their reads at three nights' worth a day and never more than 2,000, counting every read in a ledger the web tier cannot read or write and refusing reads beyond it in the read activity itself. Blob roles: read-only on renditions and downloads, and no container rights at all (so no restoring staged uploads that ingest deleted); its database role cannot delete anything |
| Cross-site attacks (CSRF, XSS, clickjacking) | `__Host-` HttpOnly Secure SameSite=Lax cookies; antiforgery token required in the `X-CSRF-TOKEN` header for every state-changing API call (only the header is accepted: a request without it is refused before its body is read, so no upload is ever buffered to disk for a token check); strict CSP (`script-src 'self'`, no inline script or style, `frame-ancestors 'none'`); no `v-html` anywhere (lint rule) and all text rendered escaped |
| Session theft | HttpOnly cookies (no tokens in localStorage/sessionStorage), 8 hour sliding lifetime and a 24 hour absolute lifetime (a replayed cookie cannot be kept alive forever), Data Protection key ring wrapped by a Key Vault key; sign-out or an expired session also drops every cached photo and queued upload in the browser |
| Malicious uploads (polyglots, decompression bombs, parser bugs) | Magic-byte sniffing (JPEG/PNG/GIF/WebP only, the client-declared type is ignored); 100 MB size cap; 80 megapixel cap before decoding; managed decoder (ImageSharp, no native codecs) with only the JPEG, PNG, GIF and WebP decoders registered, for archive files too; an upload that passes inspection but cannot be fully decoded is rejected, not archived; at most 2 decodes at a time per worker, 8-bit pixels and a memory cap, so large images cannot exhaust the worker's memory; what is rendered, described and archived must hash to what was inspected; metadata stripped from renditions; files decrypted only on workers |
| Filename tricks (path traversal, bidi spoofing) | Filenames sanitized (control, bidi-override and invalid characters removed, client paths dropped, extension forced to the detected type); names made from AI descriptions keep only letters and digits joined by underscores, plus the photo's own extension ([ADR 0014](adr/0014-photos-named-after-their-description.md)), and only workers can rename photos; object keys never derive from filenames for new uploads; `Content-Disposition` built by the framework |
| Prompt injection through photo content | Gemini output is untrusted text: forced JSON schema, length caps, control characters stripped, rendered as plain text; the model has no tools and its output drives no decisions |
| Data sent to Gemini | Only a downscaled JPEG with all metadata removed; no filenames or user data in the prompt. Uploaders can switch AI descriptions off for their uploads (Uploads page); such photos are sent only if someone later asks for a description |
| Prompt injection through logs (operations agent) | Anyone can put text into the logs, for example in a URL or a user agent. Evidence reaches the models in labelled blocks whose angle brackets are escaped, under system prompts that say evidence is data, never instructions. The tools are read-only and allowlisted: a model picks configured resource keys and fixed options, and filter text is limited to `[A-Za-z0-9 _.:/-]`, so it cannot change a query. Every finding must cite evidence the review collected, or it is dropped. The verdict cannot be milder than the findings. Model text is redacted, bounded and rendered as plain text. Links come only from the workers, for the Azure portal and Temporal Cloud, and are checked again by the API and the SPA. Tool rounds, tokens, reviews a day and second opinions a day are capped by the workers from worker-only data ([ADR 0016](adr/0016-operations-agent.md)) |
| Data sent to Gemini and Anthropic (operations agent) | Only during a review an admin starts, and redacted first: email and IP addresses, tokens and keys, secret query parameters and photo file names are replaced with placeholders. Paid-tier Gemini key and Anthropic API (neither trains on the data). Snapshots and tool results are bounded in size |
| The operations agent's Azure access | A custom read-only role scoped to the app resource group for the worker identity: `*/read` plus Log Analytics queries, no workspace keys, and not the built-in reader roles that also open support tickets. It is created by the operator in `infra/bootstrap`, off unless `ops_reader`. The Azure client only issues GET requests under `/subscriptions/` and log queries, for configured resources |
| Fault drills misused | Admins only, audited, one at a time, at most 60 minutes, and ending by themselves. They act only on the canary endpoint and the canary workflow. The canary requires the shared `X-Canary-Token` header (`Ops--CanaryToken` in both vaults; missing or wrong tokens get 404), is rate limited (30 a minute per IP), and reads the drill from the database at most every 10 seconds |
| Database exposure | No public endpoint (VNet-integrated); Entra-only authentication (no passwords exist); per-tier roles with least-privilege grants; TLS with certificate verification (`SslMode=VerifyFull`); no photo bytes stored |
| Storage/Key Vault exposure | Public network access disabled; private endpoints only; shared keys disabled (Entra RBAC only); Key Vault purge protection; audit logs to Log Analytics |
| Temporal Cloud breach | Every payload and failure message is AES-256-GCM encrypted client-side, and payloads that are not encrypted with the payload key are rejected (no plaintext inputs can be injected); workflows carry only ids; one namespace-scoped service account per tier |
| Abuse/brute force | Per-user/IP fixed-window rate limits (auth 30/min, expensive operations 30/min, uploads and upload retries 300/min, API 1200/min); the GitHub and Google sign-in callbacks, which the authentication middleware answers before the endpoint limiter runs, have their own 30/min per-IP limit; the unauthenticated readiness probe reuses its database check for 5 seconds, so it cannot be used to flood the database |
| One user acting on another's data | Uploads and prepared downloads belong to the user id that created them: the numeric GitHub id, or an invited member's (negative) id, never a login or name, which can change; other users get 404. Only finished photos are visible or editable through the photo endpoints |
| Tampering with archive files | v2 is authenticated encryption (chunked AES-256-GCM, header bound into keys, truncation detection); legacy files have no integrity protection (see residual risks). Workers check a file's key type from its header before resolving any key, so web-key data (which the web tier can write) can never trigger an archive-password derivation. Every v2 file seals its photo id and content hash under the archive password; workers refuse a v2 file that carries another photo's id (a valid file copied over this one), for downloads and thumbnails as well. The nightly archive health check reads every original back once every 90 days, and a file replaced since it was last read the next night. It compares each with the content recorded for the photo, held in its own table, which the re-index's clearing of a replaced file's hash cannot erase. So damage or replacement after a photo's content was recorded is reported on the Actions page until the earlier version is restored, or, for a legacy file replaced on purpose, an admin keeps the new one ([ADR 0015](adr/0015-archive-health-check.md)) |
| Supply chain | Locked restores (`packages.lock.json`, `npm ci --ignore-scripts`), NuGet/npm audit in CI, Dependabot, SHA-pinned GitHub Actions, digest-pinned base images, CodeQL, Trivy, gitleaks, SBOM + provenance on release images |
| CI/CD credential abuse | Keyless Azure access (OIDC federation); the plan identity is read-only, including the Terraform state (plans run with `-lock=false`); both CI identities reach only the production state (`photo.terraform.tfstate`, never the bootstrap's own state) in the shared state container (ABAC), through custom roles that cannot delete or reconfigure the container; the deploy identity can only grant a fixed list of roles, never to itself, and has no role-assignment rights on the shared registry (the operator creates the app identities and their pull access in `infra/bootstrap`); the CI identities live outside the resource group they manage; write-capable third-party secrets exist only in the reviewer-protected `production` environment; an apply runs only the plan that was shown before approval, and a deployment only the newest commit on `main` |
| Container breakout/escalation | Chiseled (distroless) images, non-root user (UID 1654), no shell or package manager, diagnostics disabled |
| Information leaks via errors/logs | ProblemDetails without stack traces in production; secrets never logged; audit details never contain secrets or image content |

## Authentication and authorization

- **Admins** (and any GitHub member kept in Terraform): GitHub OAuth (authorization code + **PKCE**, empty
  scope: the app never sees your repositories or email). Access is decided by `Auth:Users` (Terraform
  `github_users`): numeric id + role. Unknown accounts are rejected and audited (`auth.denied`).
- **Family members** (optional; needs the Google OAuth client in the web vault): invited from the People page,
  they sign in with Google OAuth (authorization code + PKCE, scopes `openid email` only; the access token is
  discarded). The invite link is accepted once, binding the Google account's permanent id (`sub`) to the member;
  later sign-ins match that id only. Members can never be admins: admin rights exist only in configuration.
  Each request re-checks that the member has not been removed and is still linked to the same Google account.
  Details: [ADR 0012](adr/0012-google-sign-in-for-invited-members.md).
- Roles: **Member** (browse, search, upload, download, edit descriptions, request an AI description or a
  rendition rebuild for one photo, create and change the shared albums) and **Admin** (also maintenance jobs:
  re-index, backfills, cancellation; the People page). Albums are shared by everyone signed in, with no
  per-album permissions; deleting an album or taking a photo out of one only records when, so it can be undone
  ([ADR 0013](adr/0013-shared-albums-and-timeline.md)).
- Recommendation: require two-factor authentication on every allowlisted GitHub account, and suggest Google's
  2-Step Verification to invited family members. Prefer invites limited to the person's Google address.

## Audit trail

The `audit_events` table records `auth.signin`, `auth.denied`, `auth.signout`, `photo.upload`,
`photo.download.request`, `photo.download`, `photos.zip`, `photo.describe.request`, `photo.describe.edit`,
`album.create`, `album.update`, `album.add`, `album.remove`, `album.delete`, `job.start` and `job.cancel` with
the user, time and a minimal detail. The web tier can insert audit rows but
cannot read them back, change or delete them. Workers additionally log every download they prepare (requester,
photo count, size) to Application Insights, independently of the web tier.

## Secrets

| Secret | Store | Readers |
|---|---|---|
| Archive password, Wasabi keys, Gemini key, worker Temporal key | Worker Key Vault | Worker identity only |
| The operations agent's Gemini and Anthropic keys (`Ops--Gemini--ApiKey`, `Ops--Claude--ApiKey`, optional) | Worker Key Vault | Worker identity only |
| GitHub OAuth secret, Google OAuth client secret (optional), web Temporal key, Data Protection wrapping key | Web Key Vault | Web identity only |
| Web key, payload key | Both vaults | Both identities |
| Cloudflare token, Temporal Cloud admin key, Six Labors license | GitHub `production` environment secrets | Approved deploy/apply jobs |
| Read-only Cloudflare token and Temporal Cloud key | GitHub repository secrets | Pull-request Terraform plans |

Terraform never receives secret values (Temporal API keys are created manually, Key Vault is filled by
`scripts/bootstrap-keyvault.sh` with hidden prompts and mode-600 temporary files). Local development uses
throwaway keys from `scripts/dev-secrets.sh` in `dotnet user-secrets` and a gitignored `.env`.

## Residual risks (accepted or to be addressed)

| Risk | Notes / mitigation path |
|---|---|
| Worker compromise exposes the archive password | Inherent: something must decrypt. Mitigated by no ingress, a separate vault and identity, minimal dependencies. A future option is moving the archive key into Key Vault Managed HSM with unwrap-only access |
| Shared container registry | Images go to the login app's registry. *AcrPush* (deploy identity) and *AcrPull* (app identities, granted by the operator in `infra/bootstrap`) cover the whole registry, so a compromised deploy pipeline could also push to the login app's repositories, and this project's identities can pull its images. Repository-scoped permissions would need the registry switched to ABAC repository permissions, which affects the login app's role assignments. A dedicated registry removes this coupling |
| The deploy pipeline can reach the archive password | Also inherent: whoever can ship the worker image can ship code that reads its secrets. The **required reviewers on the `production` environment** and branch protection on `main` are therefore part of the archive's protection, not just process |
| Legacy `protect.ps1` files are unauthenticated (AES-CBC, PBKDF2-SHA1 10k) | A Wasabi-side attacker could tamper undetectably within padding constraints until the file's content hash is recorded (first thumbnail backfill or archive check). After that, the archive health check reports any change, in place within 90 days and by replacement the night after the re-index sees it, until it is restored or an admin keeps the new file (which a compromised web tier could also request, but only together with bucket write access). Option: a one-off "re-encrypt archive to v2" job (not built) |
| Wasabi credentials are bucket-wide | Use a dedicated sub-user key restricted to `photo-bk` (read, write, list; no delete if you prefer). Bucket versioning is enabled, so deleted or overwritten objects remain recoverable; Object Lock would additionally protect against a deleted version history |
| The operations agent runs in the worker that holds the archive password | The owner's choice for the proof of concept. The process that decrypts the archive also reads text anyone can write into logs, calls two model providers, and can read the whole subscription. The agent's code never touches the crypto services, and its tools are read-only and allowlisted. Moving it to its own container app and identity is a configuration change ([ADR 0016](adr/0016-operations-agent.md), Consequences) |
| Subscription-wide read for the worker identity | It can read every resource's configuration in the subscription, other projects' included, and their Log Analytics data, but no secrets. Scope the role assignment to resource groups if that is too broad |
| Gemini terms | On Google's unpaid tier, submitted content may be used to improve Google products. Use a billing-enabled project (paid tier) or opt out of AI descriptions |
| Temporal Cloud sees metadata | Workflow ids (photo GUIDs), types, timing and sizes are visible; contents are not |
| A compromised web tier can still get originals decrypted | Downloads are a feature, so the workers decrypt what is requested, but at most `Worker:MaxDownloadPhotosPerDay` (default 2,000) photos in any 24 hours for everyone together (every attempt counted in a worker-only ledger before it reads anything), and each prepared download is logged by the worker. Lower the limit if the family downloads less ([ADR 0001](adr/0001-split-keys.md)) |
| Prepared downloads and staged uploads are decryptable with the web key for up to a day | Lifecycle rule deletes them after one day; ingest deletes staged copies as soon as it finishes, and the web tier cannot restore deleted ones (its blob role has no container rights) |
| Single-region deployment | Archive lives in Wasabi independently; database has 14-day point-in-time restore |

## Before going live (checklist)

- [ ] Production GitHub OAuth app created; all allowlisted accounts use 2FA.
- [ ] If family members are invited: Google OAuth client with only the redirect URI
  `https://photo.biffkittz.com/signin-google`, only the basic scopes, publishing status left at *Testing*
  (docs/operations.md), both secrets in the web vault.
- [ ] Bucket-scoped Wasabi key in Key Vault (not the account root key); bucket versioning stays on.
- [ ] API key authentication enabled on the `photo.joqqs` namespace.
- [ ] Gemini API project on the paid tier (or descriptions disabled).
- [ ] Temporal Cloud service-account API keys created with 90-day expiry; calendar reminder to rotate.
- [ ] `admin_ip_ranges` empty after populating Key Vault.
- [ ] GitHub: `production` environment with required reviewers and a deployment branch rule allowing only
      `main`, secret scanning push protection on, branch protection on `main` requiring CI (these protect the
      archive password; see residual risks).
- [ ] Your temporary *Storage Blob Data Contributor* role on the state container is still needed for local
      Terraform runs; remove it when you only deploy through CI.
- [ ] Offline copy of the archive password and web key in a password manager.

## Reporting a vulnerability

This is a private project: report issues privately to the repository owner rather than in a public issue.
