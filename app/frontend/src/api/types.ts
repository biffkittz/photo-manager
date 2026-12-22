/**
 * DTOs mirroring the API contracts in app/backend/src/PhotoManager.Api/Contracts.
 * Enums are serialized as strings by the API.
 */

export type ProcessingState = 'NotStarted' | 'Pending' | 'Ready' | 'Failed' | 'Unsupported'
export type PhotoStatus = 'Queued' | 'Processing' | 'Ready' | 'Failed' | 'Duplicate' | 'Missing'
export type DescriptionSource = 'Gemini' | 'User'
export type DownloadStatus = 'Pending' | 'Ready' | 'Failed'
export type JobKind =
  'ReindexArchive' | 'BackfillRenditions' | 'BackfillDescriptions' | 'CheckArchive'
export type JobStatus = 'Queued' | 'Running' | 'Completed' | 'Failed' | 'Cancelled'
export type Role = 'Admin' | 'Member'
export type GallerySort = 'uploaded' | 'taken'

export type SignInProvider = 'github' | 'google'

export interface UserInfo {
  /** GitHub id (positive) or invited member id (negative). */
  id: number
  /** GitHub login, or an invited member's name. */
  login: string
  name: string | null
  avatarUrl: string | null
  role: Role
  provider: SignInProvider
}

export interface SessionResponse {
  authenticated: boolean
  user: UserInfo | null
  /** Also issued before sign-in (opening an invite link is a POST). */
  csrfToken: string | null
  /** Whether the sign-in page offers Google (family members invited from the People page). */
  googleSignIn: boolean
}

export type MemberStatus = 'Invited' | 'Expired' | 'Active' | 'Removed'

/** Someone invited from the People page (signs in with Google). */
export interface Member {
  id: number
  name: string
  status: MemberStatus
  googleEmail: string | null
  inviteEmail: string | null
  invitedBy: string
  inviteExpiresAt: string | null
  joinedAt: string | null
  lastSignInAt: string | null
  removedAt: string | null
}

/** A GitHub account allowed by configuration (Terraform), shown read-only. */
export interface ConfiguredAccount {
  login: string
  role: Role
}

export interface PeopleResponse {
  members: Member[]
  gitHubAccounts: ConfiguredAccount[]
  googleSignIn: boolean
}

/** A new invite link; the token is returned only once. */
export interface InviteCreated {
  member: Member
  token: string
  expiresAt: string
}

export interface InvitePreview {
  name: string
  invitedBy: string
  expiresAt: string
  forSpecificAccount: boolean
}

export interface PhotoSummary {
  id: string
  fileName: string
  description: string | null
  uploadedAt: string
  takenAt: string | null
  width: number | null
  height: number | null
  renditionState: ProcessingState
  renditionVersion: number
}

export interface PhotoPage {
  items: PhotoSummary[]
  nextCursor: string | null
}

/** A year, or one month of it, that the gallery is narrowed to (the viewer's calendar). */
export interface GalleryPeriod {
  year: number
  /** 1 to 12; absent for the whole year. */
  month?: number
}

/** How many photos were taken (else uploaded) in one month of the viewer's calendar. */
export interface TimelineMonth {
  year: number
  month: number
  count: number
}

/** Photos taken on today's date in one earlier year. */
export interface OnThisDayYear {
  year: number
  yearsAgo: number
  photos: PhotoSummary[]
}

/** An album (shared by the whole family). */
export interface AlbumSummary {
  id: string
  name: string
  photoCount: number
  /** Capture (else upload) date of its oldest and newest photo; null when empty. */
  firstDate: string | null
  lastDate: string | null
  /** The chosen cover while it is in the album, else the first photo; null when empty. */
  cover: PhotoSummary | null
}

export interface PhotoDetails extends PhotoSummary {
  /** The name the photo arrived with; `fileName` follows its AI description once it has one. */
  originalFileName: string
  descriptionSource: DescriptionSource | null
  descriptionState: ProcessingState
  tags: string[]
  contentType: string
  sizeBytes: number | null
  uploadedBy: string | null
  status: PhotoStatus
  statusDetail: string | null
  encryptionFormat: 'LegacyV1' | 'V2' | null
  source: 'Archive' | 'Upload'
}

export interface UploadAccepted {
  photoId: string
  status: PhotoStatus
}

export interface UploadItemStatus {
  photoId: string
  fileName: string
  status: PhotoStatus
  statusDetail: string | null
  description: string | null
  descriptionState: ProcessingState
  renditionState: ProcessingState
  renditionVersion: number
  uploadedAt: string
}

export interface DownloadResponse {
  id: string
  status: DownloadStatus
  fileName: string
  sizeBytes: number | null
  error: string | null
  expiresAt: string
  /** Photos included in the download. */
  photoCount: number
  /** Requested photos left out because they were no longer available. */
  skippedCount: number
}

export interface JobResponse {
  id: string
  kind: JobKind
  status: JobStatus
  requestedBy: string
  createdAt: string
  startedAt: string | null
  completedAt: string | null
  processed: number
  succeeded: number
  failed: number
  summary: string | null
}

export interface LibraryOverview {
  totalPhotos: number
  missingRenditions: number
  missingDescriptions: number
  failedUploads: number
  missingFromArchive: number
}

/** What the archive health check found when it last read a photo's original back from the archive. */
export type ArchiveCheckResult = 'Intact' | 'Missing' | 'Unreadable' | 'Changed'

/** A library photo whose latest archive health check found a problem with its original. */
export interface ArchiveProblem {
  id: string
  fileName: string
  result: Exclude<ArchiveCheckResult, 'Intact'>
  checkedAt: string
  /** When it was last found intact, if ever. */
  intactAt: string | null
  /**
   * A legacy (protect.ps1) original found changed: if an admin replaced it on purpose, the new file can be kept. v2
   * files are sealed to their photo, so a changed one is always the wrong file and can only be restored.
   */
  canKeep: boolean
}

/** The archive health report on the Actions page (admins only). */
export interface ArchiveHealth {
  /** Library photos, each with an original in the archive. */
  photos: number
  /** Library photos whose original has been read back and checked at least once. */
  checkedPhotos: number
  /** Library photos whose latest check found a problem. */
  problems: number
  lastCheckedAt: string | null
  /** Every original was read back at or after this time; null while some were never checked. */
  allCheckedSince: string | null
  /** Days a full pass over the library takes. */
  cycleDays: number
  /** Most recently checked first, at most 50. */
  problemPhotos: ArchiveProblem[]
}

// --- Operations agent (docs/adr/0016-operations-agent.md) ---

export type OpsReviewStatus = 'Running' | 'Completed' | 'Failed'
export type OpsStage = 'Starting' | 'CollectingTelemetry' | 'Analyzing' | 'Reporting' | 'Done'
export type OpsVerdict = 'Healthy' | 'Degraded' | 'Unhealthy'
export type OpsSeverity = 'Info' | 'Warning' | 'Critical'
export type OpsAgent = 'Gemini' | 'Claude'
export type OpsSecondOpinionState = 'None' | 'Running' | 'Completed' | 'Failed'
export type OpsAgreement = 'Agree' | 'Disagree' | 'Uncertain'
export type OpsEventKind = 'Stage' | 'Tool' | 'Model' | 'Note' | 'Problem'
export type OpsEvidenceStatus = 'Ok' | 'Unavailable' | 'Rejected'
export type OpsSignalLevel = 'Ok' | 'Warning' | 'Critical' | 'Unknown'
export type FaultScenario =
  'CanaryErrors' | 'CanarySlow' | 'CanaryExceptions' | 'CanaryWorkflowFailures'

/** A health tile, computed by the workers with fixed thresholds (never by a model). */
export interface OpsSignal {
  key: string
  order: number
  label: string
  value: string
  level: OpsSignalLevel
  detail: string | null
}

/** An operations review in a list. */
export interface OpsReviewSummary {
  id: string
  requestedBy: string
  status: OpsReviewStatus
  stage: OpsStage
  startedAt: string
  completedAt: string | null
  verdict: OpsVerdict | null
  /** Gemini's summary, or why the review failed. */
  summary: string | null
  findings: number
  highest: OpsSeverity | null
  /** The fault drill running when the review started (the agent was not told). */
  drill: FaultScenario | null
  drillDetected: boolean | null
  secondOpinion: OpsSecondOpinionState
  secondOpinionVerdict: OpsVerdict | null
  secondOpinionDrillDetected: boolean | null
  costUsd: number
}

/** A finding, validated and redacted by the workers; shown as plain text. */
export interface OpsFinding {
  agent: OpsAgent
  ordinal: number
  severity: OpsSeverity
  title: string
  component: string
  hypothesis: string
  /** Ordinals of the evidence it cites. */
  evidence: number[]
  nextActions: string[]
  /** Claude's view of one of Gemini's findings. */
  agreement: OpsAgreement | null
  agreementComment: string | null
}

export interface OpsEvidence {
  ordinal: number
  /** E1, E2, ... as the models cite it. */
  label: string
  source: string
  title: string
  status: OpsEvidenceStatus
  /** The Azure portal or Temporal Cloud only (built by the workers, checked by the API). */
  link: string | null
}

export interface OpsEvidenceDetail extends OpsEvidence {
  /** The redacted result, as the models saw it. */
  detail: string
  collectedAt: string
}

export interface OpsEvent {
  id: number
  at: string
  kind: OpsEventKind
  message: string
}

export interface OpsReviewDetail {
  review: OpsReviewSummary
  model: string
  toolRounds: number
  inputTokens: number
  outputTokens: number
  geminiCostUsd: number
  droppedFindings: number
  secondOpinionModel: string | null
  secondOpinionSummary: string | null
  secondOpinionRequestedBy: string | null
  secondOpinionInputTokens: number
  secondOpinionOutputTokens: number
  secondOpinionCostUsd: number
  signals: OpsSignal[]
  findings: OpsFinding[]
  evidence: OpsEvidence[]
  events: OpsEvent[]
}

export interface OpsDrill {
  id: string
  scenario: FaultScenario
  title: string
  startedBy: string
  startedAt: string
  endsAt: string
  stoppedAt: string | null
  stoppedBy: string | null
  active: boolean
}

export interface OpsScenario {
  scenario: FaultScenario
  title: string
  description: string
}

export interface OpsDrills {
  scenarios: OpsScenario[]
  active: OpsDrill | null
  recent: OpsDrill[]
  minMinutes: number
  maxMinutes: number
  defaultMinutes: number
}

/** How well the agent finds injected faults. */
export interface OpsScoreboard {
  reviews: number
  detectedByGemini: number
  secondOpinions: number
  detectedByClaude: number
  /** Reviews with no drill running, and how many of them reported a warning or worse. */
  quietReviews: number
  quietWarnings: number
}

export interface OpsOverview {
  /** Whether the operations agent is set up (docs/operations.md). */
  enabled: boolean
  latest: OpsReviewSummary | null
  signals: OpsSignal[]
  signalsAt: string | null
  activeDrill: OpsDrill | null
  scoreboard: OpsScoreboard
  reviewsLast24Hours: number
  maxReviewsPerDay: number
}

/** RFC 9457 problem details returned by the API for errors. */
export interface ProblemDetails {
  /** Machine-readable kind of problem (for example the CSRF rejection, see `CSRF_PROBLEM_TYPE`). */
  type?: string
  title?: string
  status?: number
  detail?: string
  errors?: Record<string, string[]>
}
