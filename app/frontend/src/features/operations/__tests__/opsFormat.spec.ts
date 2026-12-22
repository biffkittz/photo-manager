import { describe, expect, it } from 'vitest'
import type { OpsReviewSummary } from '@/api/types'
import { formatCost, isTrustedLink, minutesUntil, progressText } from '../opsFormat'

const review: OpsReviewSummary = {
  id: 'r1',
  requestedBy: 'octo',
  status: 'Running',
  stage: 'Analyzing',
  startedAt: '2026-12-01T10:00:00Z',
  completedAt: null,
  verdict: null,
  summary: null,
  findings: 0,
  highest: null,
  drill: null,
  drillDetected: null,
  secondOpinion: 'None',
  secondOpinionVerdict: null,
  secondOpinionDrillDetected: null,
  costUsd: 0,
}

describe('opsFormat', () => {
  it('shows links only to the Azure portal and Temporal Cloud', () => {
    expect(isTrustedLink('https://portal.azure.com/#resource/x')).toBe(true)
    expect(isTrustedLink('https://cloud.temporal.io/namespaces/n/workflows')).toBe(true)
    expect(isTrustedLink('https://portal.azure.com.evil.example/')).toBe(false)
    expect(isTrustedLink('javascript:alert(1)')).toBe(false)
    expect(isTrustedLink('http://portal.azure.com/')).toBe(false)
    expect(isTrustedLink(null)).toBe(false)
  })

  it('says where a review is', () => {
    expect(progressText(review)).toBe('Analyzing')
    expect(progressText({ ...review, stage: 'Starting' })).toBe('Starting')
    expect(progressText({ ...review, status: 'Failed' })).toBe('Failed')
    expect(progressText({ ...review, status: 'Completed', secondOpinion: 'Running' })).toBe(
      'Claude is giving a second opinion',
    )
  })

  it('formats costs and countdowns', () => {
    expect(formatCost(0.4213)).toBe('$0.42')
    expect(formatCost(0.004)).toBe('< $0.01')
    expect(formatCost(0)).toBe('$0.00')
    const now = Date.parse('2026-12-01T10:00:00Z')
    expect(minutesUntil('2026-12-01T10:11:30Z', now)).toBe('in 12 min')
    expect(minutesUntil('2026-12-01T09:59:00Z', now)).toBe('now')
  })
})
