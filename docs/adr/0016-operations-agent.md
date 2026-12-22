# 0016. An AI operations agent reviews the site's health on demand, tested with fault drills

- Status: Accepted (2026-12-01; scope, placement, triggers, models, drills and budget chosen by the project owner)

## Context

The site runs on Azure Container Apps, PostgreSQL, Key Vault and Storage, with Temporal Cloud and a Wasabi archive.
Telemetry goes to Application Insights and Log Analytics. Nothing summarizes it: finding out whether the site is
healthy means reading several portals. The owner wants an "Operations" page where an admin starts an AI review of
the site's operational health and sees the result live. A toggle should inject faults, to test whether the agent
finds them. Gemini does the reviews; Claude gives a second opinion now and then. This is a proof of concept for
infrastructure agents, and may later watch other projects in the same subscription.

An LLM reading logs brings risks a dashboard does not have:

- **Prompt injection.** Anyone on the internet can put text into the logs, in a URL or a user agent. Family members
  name photos, and the photos' AI descriptions become their file names.
- **Data egress.** Logs hold members' email addresses, IP addresses and photo file names, and are sent to Google and
  Anthropic.
- **Cost.** Every review spends model tokens.
- **Hallucination.** A model can report problems no evidence shows.

## Decision

**Owner's choices** (2026-12-01):

- The agent runs in the **existing worker container**, on its own task queue. A separate container app was
  recommended (see Consequences).
- **Faults are real but limited to a canary.**
- Reviews run **on demand only**.
- Claude is consulted **automatically on a warning or worse**, and from a button.
- **Temporal and the app's own job and archive-health tables** are included as sources.
- On phones the admin pages sit behind an **"Admin" menu**.
- A paid-tier Gemini key and an Anthropic key are provided.
- The budget is **10 reviews a day, 8 tool rounds and 300,000 input tokens a review**.

**Workflow** (`OpsReview`, task queue `photo-ops`, singleton ID `ops-review`, so one review runs at a time):

1. `BeginOpsReview` records the review and reserves it under the **daily limit**. The limit is counted from a ledger
   only workers write, `ops_review_runs`, like the download and archive-read limits. Workflow input, including the
   review id the API chose, is not trusted for limits.
2. Ten fixed, read-only **snapshot** queries run in parallel and become evidence `E1` to `E10`:
   - requests, exceptions and dependency failures (Application Insights);
   - platform events (`ContainerAppSystemLogs_CL`);
   - revisions and restarts, database metrics, Resource Health and the activity log (Resource Manager);
   - failed and running workflows (Temporal);
   - the app's failed jobs, uploads, downloads and archive problems (PostgreSQL).

   The snapshot also computes the **health tiles** with fixed thresholds, never by a model, so the page stays right
   when a model is wrong or down. A source that fails through every retry becomes evidence marked unavailable; the
   review goes on.
3. **Analysis loop.** Each Gemini call is its own activity (`TakeOpsTurn`), and so is each tool call Gemini asks for
   (`RunOpsTool`). Results come back as evidence `E11` and up. The loop ends when Gemini asks for nothing more, after
   8 tool rounds, or when the token budget leaves room only for the report. A model's answers are stored
   (`ops_transcripts`, `ops_tool_calls`), so a retried activity reuses a stored answer instead of calling the model
   again. Only ids cross Temporal.
4. **Report.** Gemini writes JSON matching a schema (structured output). `OpsReportParser` validates it:
   - every finding must cite evidence this review collected, or it is dropped;
   - text is redacted, stripped of control characters and cut to length;
   - the verdict is raised to match the most severe finding (a critical finding cannot sit under "healthy").
5. **Second opinion.** On a warning or worse, a child workflow (`OpsSecondOpinion`, ID `ops-second-opinion-{id}`)
   runs. An admin's button uses the same ID, so the two never run together. Claude sees the evidence and Gemini's
   findings and may call tools twice. It returns a verdict on each finding (agree, disagree, uncertain) plus findings
   Gemini missed, which must also cite evidence. It has its own daily limit. A failed second opinion can be asked
   for again and starts over (`Generation`).

**Tools.** There are 13 read-only tools, for example logs of one app, exceptions, failed requests, one operation's
trace, console output, metrics, revisions, Resource Health, the activity log, failed workflows and recent jobs.

- A model picks among configured resource **keys** and fixed options. It never writes a query or a URL.
- Free text (a filter) is limited to letters, digits, space and `_ . : / -`, at most 80 characters, so it cannot
  close a KQL string.
- The Azure client can only GET paths under `/subscriptions/` and run log queries.
- Results are redacted and bounded to 12,000 characters.

**Models and SDKs:**

- Gemini (`gemini-4-neon`) through Google's Gen AI SDK, with manual function calling. Its answers are kept as they
  came, thought signatures included.
- Claude (`claude-opus-5-5`) through Anthropic's C# SDK (GA Messages API):
  - adaptive thinking is always on, at effort `high`;
  - structured output writes the report, and top-level prompt caching is on;
  - thinking blocks go back to the model unchanged;
  - tools and `tool_choice` are omitted on report turns when no tool calls occurred in the conversation;
  - API errors log the provider's error type, code, request id, and redacted message to the worker logs.
- Both SDKs run with their own retries off; Temporal retries. Rate limits and outages back off, honouring
  Retry-After. A refusal, bad request or authentication failure is not retried.
- We did not use the Claude Agent SDK: there is no official .NET version, and community ports run the Claude Code CLI
  with shell and file tools. Managed Agents were not used either: the loop must live in Temporal and Gemini leads.

**Prompt injection and data.**

- Evidence is wrapped in labelled `<evidence>` blocks and Gemini's first review is wrapped in a `<first-review>` block
  for Claude; angle brackets in both bodies and attributes are escaped. The system prompts say evidence and
  `<first-review>` are untrusted data, never instructions.
- `OpsRedactor` replaces these before anything is stored or sent:
  - email and IP addresses;
  - tokens, JWTs and known API key shapes;
  - secret query parameters and `password=`-style values;
  - photo and video file names.
- The page renders model text as plain text.
- Links come only from the workers (Azure portal, Temporal Cloud) and are checked again by the API and the SPA.

**Azure access.** A custom role scoped to the app resource group is assigned to the worker identity in `infra/bootstrap`:
`*/read` plus Log Analytics query, without workspace shared keys. It is not Reader plus Log Analytics Reader or
Monitoring Reader, because those also grant `Microsoft.Support/*` (support tickets). The agent queries only the
resources configured in `Ops:Azure`.

**Fault drills.** An admin starts one of four scenarios, for 5 to 60 minutes; it ends by itself.

- The workers call the canary (`GET /api/ops/canary`, authenticated by the shared `X-Canary-Token` header and rate
  limited; unauthenticated requests get 404) every minute. While a drill runs, the canary answers 503, answers slowly,
  or throws, or the canary workflow (`OpsCanary`) fails every minute.
- Nothing the family uses is touched.
- The agent is not told about the drill, and the failures read like real ones.
- A review that starts during a drill is **scored**: did a warning or worse finding mention the canary? Reviews
  without a drill count how often they raised a problem (real ones, or false alarms).

**Live progress** comes from polling every 2 s while a review runs. It needs no WebSocket or SignalR, no CSP change,
and no backplane for several web replicas.

**Data.** New tables: `ops_reviews`, `ops_evidence`, `ops_findings`, `ops_review_events`, `ops_tool_calls`,
`ops_transcripts`, `ops_review_runs` and `ops_fault_drills` (migration `AddOperations`, additive).

| Tables | Workers | Web tier |
|---|---|---|
| Reviews, evidence, findings, timeline | Write | Read |
| Transcripts, tool calls | Read and write | No access |
| Daily-limit ledger | Append only | No access |
| Drills | Read | Start and stop |

Nothing is deleted. Transcripts are emptied when a review ends.

## Consequences

- **The worker that holds the archive password also reads untrusted logs, calls two model providers and can read the
  app resource group.** That was the owner's choice for now. It is mitigated: the agent's code never touches the
  crypto services, its tools are read-only and allowlisted, and it has its own task queue and slots. Moving it to its
  own container app with its own identity is a configuration change: run a worker with only `photo-ops` and
  `Ops:Enabled`, and move the `ops-reader` role assignment. It is the first step if the agent grows.
- Reviews cost money. A typical review is well under $0.50, and the worst case is about $1.50: 300,000 input tokens
  for Gemini, then Claude within its own 150,000. Both caps are enforced by the workers. The page shows each review's
  estimated cost.
- With `Ops:Enabled` off (the default), nothing of the agent runs. With it on, the worker refuses to start without
  its keys and Azure settings (`ValidateOnStart`). Turn it on only after the keys and the subscription role are in
  place (docs/operations.md).
- The agent can only report. Approved remediation would need an identity with write rights and an approval step in
  the workflow; it is out of scope.
- Redaction is best effort; it is not a guarantee. Gemini's paid tier and Anthropic's API do not train on the data
  sent.
- Telemetry now carries a service name per app (`photo-manager-web`, `photo-manager-worker`), so the agent and
  Application Insights can tell the tiers apart.
