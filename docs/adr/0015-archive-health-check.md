# 0015. A nightly health check reads every original back from the archive every 90 days

- Status: Accepted (2026-11-29; pace, alerting and how replaced legacy files are handled chosen by the project owner)

## Context

The Wasabi archive is the family's only copy of the originals. The nightly re-index notices objects that vanish
or are replaced, because it compares the bucket listing with the database. It cannot notice an object that is
still listed but no longer decrypts (damaged or truncated, or encrypted with a password the workers do not have),
or whose content is no longer the photo that was archived. Those problems would only surface during a restore,
when they are hardest to fix. Bucket versioning keeps earlier versions of every object, so a problem found early
can usually be undone.

Reading the whole archive costs time and egress. As we understand Wasabi's free-egress terms, monthly downloads
are expected to stay below the amount stored, and family downloads count too.

## Decision

- A **CheckArchive** workflow (task queue `photo-batch`) reads originals back from the archive, decrypts each one
  completely and compares its SHA-256 with the recorded content hash. v2 files also authenticate every chunk. The
  plaintext is only hashed, in bounded memory, and nothing but the result is written.
- **Pace: a full pass every 90 days** (`ArchiveChecks.Cycle`), chosen by the owner over 30 days (about a full
  archive's worth of reads a month) and 180 days. A Temporal Schedule (`nightly-archive-check`, 11:00 UTC, two
  hours after the re-index, 30 minutes of jitter, overlap = skip) checks a night's share: 1/90 of the library and
  at least 25 photos.
- **One check at a time.** A schedule appends the scheduled time to the ID of each workflow it starts, so a check it
  started directly could run alongside one started from the Actions page, both reading the same photos first. The
  schedule therefore starts a small `NightlyArchiveCheck` workflow, which starts the check under the fixed ID
  `check-archive` that manual checks use too. Temporal runs one execution per ID, so a night with a manual check
  still running is skipped (that check reads the night's share), and a manual start while the nightly check runs is
  refused ("already running"). Results are written with an atomic upsert, so writers that still meet (the re-index
  handing over a hash, a check started some other way) never collide on a row.
- **Order:** photos whose last check found a problem, and photos whose archive file was replaced since it was last
  read (a re-index recorded a new ETag), come first, so a fix or a replacement shows up the next day. Then photos
  never checked, then those checked longest ago. A check carries the photos it has read or tried to and skips them in
  its later batches, so it never reads one twice; it never skips a photo because an earlier check read it, however
  recently. Restoring a file and starting **Check archive** therefore re-checks it at once, with no clock involved
  (workers and Temporal keep separate clocks).
- **Daily limit:** at most three shares of reads in any 24 hours: the nightly run plus two started with
  **Check archive** on the Actions page. Every read counts: retries, and reads of a photo already checked that
  day (problem photos come first in every run). The workers record each read in `archive_check_reads` before
  making it. That ledger is append-only for them, and the web tier can neither read nor write it. The read
  activity itself refuses a read beyond the limit, under an advisory lock so concurrent reads cannot overshoot.
  The plan at the start of a check only sizes it: a compromised web tier can start checks in Temporal with
  whatever input it likes. Because the web tier can also add photo rows, which would make the library look larger,
  the limit never exceeds a fixed ceiling from the workers' configuration (`Worker:MaxArchiveCheckReadsPerDay`,
  2,000 a day, as many as the download limit allows). Together these mean even a compromised web tier cannot make
  the workers read the archive faster.
- **Results** live in a new table `archive_checks`, one row per photo: `Intact`, `Missing`, `Unreadable` or
  `Changed`, when it was checked, when it was last intact, the content the latest check found, and the content the
  original must have. The web tier may only read it.
- **What an original must contain** is decided by the check's own record, not by the photo's. Before a photo's first
  check that is the photo's recorded content hash (written at upload, or by the thumbnail backfill for legacy files).
  From the first check on, `archive_checks.sha256` is the authority. The photo's hash is not, because the re-index
  clears it when it finds a file replaced, and the thumbnail backfill then records the new file's. When the re-index
  clears a hash the check does not hold yet, it first hands that hash to the check as an expectation (a row with no
  result). A legacy file whose content was never recorded is held to what its first intact read finds.
- **v2 files are verified against what is sealed into them.** Every v2 archive file carries its photo id and content
  hash, encrypted and authenticated under the archive password. A file must carry its own photo's id, and its content
  must match the sealed hash, whatever the database says. Someone who can write to the bucket but does not know the
  password cannot pass off another photo's valid file as this one. The workers' loader enforces the photo id for
  every read (thumbnails, descriptions, downloads), so such a file is refused everywhere, not only reported.
- **A replaced legacy file is reported until an admin decides**, chosen by the owner over accepting replacements
  silently. Legacy files carry no binding, so a deliberate `protect.ps1` re-upload of different content and an
  overwrite by an attacker look the same. Such a file shows as `Changed` until its earlier version is restored, or
  an admin clicks **Keep the new file** on the Actions page. A worker workflow (`KeepArchiveFile`) then records the
  content the latest check found as what the photo must be, and resets the photo's hash and thumbnails for the
  thumbnail backfill. The web tier cannot write check results, so it only starts that workflow and waits for it. A
  `protect.ps1` re-upload of the same photo produces the same content, so it passes without a click. v2 files can
  never be kept: a changed one is always the wrong file.
- **Outages are not results.** A read that fails through every retry records nothing, and the photo stays due for
  the next check; the rest of this check skips it, so it does not head every later batch again. Six such photos in
  a row stop the check, recorded as failed: the archive is then most likely unavailable, and every retry counts
  toward the daily limit. A photo that leaves the library while a check runs (found missing, hidden as a copy) is
  skipped without being read or counted.
- **The check never changes a photo.** It does not hide or mark anything missing: the re-index, with its safety
  limit, stays the only thing that marks photos missing.
- **Alerting**, also chosen by the owner: an **Archive health** section on the Actions page lists every photo
  with a problem. Admins also see a banner on every other page until those photos pass again. There is no email
  or Azure Monitor alert, so no new infrastructure.

## Consequences

- Silent damage is found within 90 days, and a fixed photo clears from the list after its next nightly check.
- Reads amount to about a third of the archive each month, plus at most two extra shares a day when started by
  hand. A small library is read every night (25 photos at least), which costs little.
- An archive outage uses up reads (every retry counts), so the night after an outage may check less or nothing.
- The read ledger only grows: a row per read, about a third of the library a month (a few MB a year for tens of
  thousands of photos). Neither tier may delete rows; the migrator could prune old ones if that ever matters.
- A library past about 60,000 photos needs a higher `Worker:MaxArchiveCheckReadsPerDay` for three shares a day,
  and one past 180,000 for the nightly share itself.
- Legacy files are unauthenticated (AES-CBC): damage or a replacement that existed before a photo's content was
  first recorded (its first decode, or its first check) cannot be told apart from the photo. Everything after it
  can. A file encrypted with another password usually fails its padding check, but random bytes pass it about once
  in 256 files (an integration test hit that in CI). So a legacy file named as an image must also decrypt to
  something that starts like a photo or video (any common format, so a photo in an unexpected format is not called
  damaged), or it is `Unreadable`; files with other names are taken as they decrypt.
- Re-uploading a legacy file with different content (`protect.ps1`) needs one click per file on the Actions page.
  A compromised web tier could start that workflow and accept a tampered file, but only together with write access
  to the bucket, and the decision is logged by the worker and in the audit trail.
- A swapped v2 file makes downloads and thumbnails of that photo fail rather than show another photo, until the
  earlier version is restored.
- One more Temporal Schedule and workflow type to keep replay-compatible (`Workflow.Patched` for changes).
