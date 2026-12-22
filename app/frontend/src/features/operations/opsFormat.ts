/**
 * How the Operations page names and colours what the operations agent reports. Everything a model wrote is shown as
 * plain text; links are shown only when they point to the Azure portal or Temporal Cloud (the API checks this too).
 */
import type {
  OpsAgreement,
  OpsReviewSummary,
  OpsSeverity,
  OpsSignalLevel,
  OpsStage,
  OpsVerdict,
} from '@/api/types'

export type Tone = 'neutral' | 'success' | 'warning' | 'danger' | 'info'

export const verdictTone: Record<OpsVerdict, Tone> = {
  Healthy: 'success',
  Degraded: 'warning',
  Unhealthy: 'danger',
}

export const severityTone: Record<OpsSeverity, Tone> = {
  Info: 'info',
  Warning: 'warning',
  Critical: 'danger',
}

export const signalTone: Record<OpsSignalLevel, Tone> = {
  Ok: 'success',
  Warning: 'warning',
  Critical: 'danger',
  Unknown: 'neutral',
}

export const agreementText: Record<OpsAgreement, string> = {
  Agree: 'Claude agrees',
  Disagree: 'Claude disagrees',
  Uncertain: 'Claude is unsure',
}

export const agreementTone: Record<OpsAgreement, Tone> = {
  Agree: 'success',
  Disagree: 'danger',
  Uncertain: 'neutral',
}

/** The steps of a review, in order, as the page shows them. */
export const stages: { stage: Exclude<OpsStage, 'Starting' | 'Done'>; label: string }[] = [
  { stage: 'CollectingTelemetry', label: 'Collecting telemetry' },
  { stage: 'Analyzing', label: 'Analyzing' },
  { stage: 'Reporting', label: 'Writing the report' },
]

/** Where a review is, in one short phrase. */
export function progressText(review: OpsReviewSummary): string {
  if (review.status === 'Failed') return 'Failed'
  if (review.status === 'Completed') {
    return review.secondOpinion === 'Running' ? 'Claude is giving a second opinion' : 'Completed'
  }
  return stages.find((s) => s.stage === review.stage)?.label ?? 'Starting'
}

/** The index of a running review's current step (-1 before the first). */
export function stageIndex(stage: OpsStage): number {
  return stages.findIndex((s) => s.stage === stage)
}

/** Whether a link may be shown: only the Azure portal and Temporal Cloud. */
export function isTrustedLink(link: string | null | undefined): link is string {
  return (
    !!link &&
    (link.startsWith('https://portal.azure.com/') || link.startsWith('https://cloud.temporal.io/'))
  )
}

/** The name of a link's destination. */
export function linkLabel(link: string): string {
  return link.startsWith('https://cloud.temporal.io/')
    ? 'Open in Temporal Cloud'
    : 'Open in the Azure portal'
}

const usd = new Intl.NumberFormat('en-US', {
  style: 'currency',
  currency: 'USD',
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
})

/** An estimated cost ("$0.42", "< $0.01"). */
export function formatCost(dollars: number): string {
  if (dollars > 0 && dollars < 0.01) return '< $0.01'
  return usd.format(dollars)
}

const integer = new Intl.NumberFormat('en-US')

/** A token count ("12,345 tokens"). */
export function formatTokens(tokens: number): string {
  return `${integer.format(tokens)} tokens`
}

/** "in 12 min" / "now" until a time. */
export function minutesUntil(iso: string, now: number): string {
  const minutes = Math.ceil((new Date(iso).getTime() - now) / 60_000)
  return minutes <= 0 ? 'now' : `in ${minutes} min`
}
