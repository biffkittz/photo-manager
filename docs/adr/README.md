# Architecture decision records

Short records of decisions that shape the system, in the order they were made. Each one states the context,
the decision, and the consequences we accepted. Superseded records stay, marked as such.

| # | Decision | Status |
|---|---|---|
| [0001](0001-split-keys.md) | Split keys: only workers can decrypt the archive | Accepted |
| [0002](0002-archive-format-v2.md) | Authenticated v2 format for new files; legacy format read-only | Accepted |
| [0003](0003-private-networking.md) | Private networking for data services | Accepted |
| [0004](0004-temporal-design.md) | Temporal Cloud with encrypted payloads and per-workload task queues | Accepted |
| [0005](0005-container-port.md) | Non-root containers listening on 8080 | Accepted |
| [0006](0006-github-authentication.md) | GitHub OAuth with a numeric-id allowlist and cookie sessions | Accepted |
| [0007](0007-image-processing-library.md) | ImageSharp 4 with the Six Labors community license | Accepted |
| [0008](0008-ef-core-lts.md) | EF Core 10 (LTS) on .NET 11 | Accepted |
| [0009](0009-terraform-state.md) | Terraform state in the existing shared state account, CI limited to the production state by custom roles | Accepted |
| [0010](0010-duplicates.md) | Byte-identical photos are hidden, never deleted | Accepted |
| [0011](0011-shared-container-registry.md) | Images in the existing shared container registry | Accepted |
| [0012](0012-google-sign-in-for-invited-members.md) | Family members are invited in the app and sign in with Google; admins stay GitHub-only | Accepted |
| [0013](0013-shared-albums-and-timeline.md) | Shared family albums (nothing deleted), a year/month timeline that filters, and "On this day" | Accepted |
| [0014](0014-photos-named-after-their-description.md) | Photos are named after their AI description; the name they arrived with is kept | Accepted |
| [0015](0015-archive-health-check.md) | A nightly health check reads every original back from the archive every 90 days | Accepted |
| [0016](0016-operations-agent.md) | An AI operations agent reviews the site's health on demand, tested with fault drills | Accepted |
