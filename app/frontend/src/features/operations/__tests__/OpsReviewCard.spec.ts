import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import type { OpsReviewDetail } from '@/api/types'
import OpsReviewCard from '../OpsReviewCard.vue'
import OpsTiles from '../OpsTiles.vue'

function detail(overrides: Partial<OpsReviewDetail['review']> = {}): OpsReviewDetail {
  return {
    review: {
      id: 'r1',
      requestedBy: 'octo',
      status: 'Completed',
      stage: 'Done',
      startedAt: '2026-12-01T10:00:00Z',
      completedAt: '2026-12-01T10:02:00Z',
      verdict: 'Degraded',
      summary: 'The canary is failing.',
      findings: 1,
      highest: 'Warning',
      drill: 'CanaryErrors',
      drillDetected: true,
      secondOpinion: 'Completed',
      secondOpinionVerdict: 'Degraded',
      secondOpinionDrillDetected: false,
      costUsd: 0.5,
      ...overrides,
    },
    model: 'gemini-4-neon',
    toolRounds: 2,
    inputTokens: 52000,
    outputTokens: 3100,
    geminiCostUsd: 0.2,
    droppedFindings: 1,
    secondOpinionModel: 'claude-opus-5-5',
    secondOpinionSummary: 'Mostly agree.',
    secondOpinionRequestedBy: 'automatic',
    secondOpinionInputTokens: 40000,
    secondOpinionOutputTokens: 2000,
    secondOpinionCostUsd: 0.3,
    signals: [],
    findings: [
      {
        agent: 'Gemini',
        ordinal: 1,
        severity: 'Warning',
        title: 'Canary <img src=x onerror=alert(1)> failing',
        component: 'web',
        hypothesis: 'GET /api/ops/canary answers 503.',
        evidence: [1, 11],
        nextActions: ['Check the drill.'],
        agreement: 'Disagree',
        agreementComment: 'E11 shows it recovered.',
      },
      {
        agent: 'Claude',
        ordinal: 1,
        severity: 'Info',
        title: 'Cold starts',
        component: 'worker',
        hypothesis: 'h',
        evidence: [11],
        nextActions: [],
        agreement: null,
        agreementComment: null,
      },
    ],
    evidence: [
      { ordinal: 1, label: 'E1', source: 'requests', title: 'Requests', status: 'Ok', link: null },
      { ordinal: 11, label: 'E11', source: 'search_logs', title: 'Logs', status: 'Ok', link: null },
    ],
    events: [
      { id: 1, at: '2026-12-01T10:00:01Z', kind: 'Stage', message: 'Review started by octo.' },
    ],
  }
}

describe('OpsReviewCard', () => {
  it('shows the verdict, findings, Claude’s view and the drill score', () => {
    const wrapper = mount(OpsReviewCard, {
      props: { detail: detail(), askingSecondOpinion: false },
    })
    const text = wrapper.text()

    expect(text).toContain('Degraded')
    expect(text).toContain('The canary is failing.')
    expect(text).toContain('Gemini found the drill (CanaryErrors). Claude did not.')
    expect(text).toContain('Claude disagrees')
    expect(text).toContain('E11 shows it recovered.')
    expect(text).toContain('added by Claude')
    expect(text).toContain('1 more finding was left out')
    expect(text).toContain('asked automatically')
  })

  it('renders what a model wrote as text, never as markup', () => {
    const wrapper = mount(OpsReviewCard, {
      props: { detail: detail(), askingSecondOpinion: false },
    })

    expect(wrapper.find('img').exists()).toBe(false)
    expect(wrapper.text()).toContain('Canary <img src=x onerror=alert(1)> failing')
  })

  it('opens evidence by its label', async () => {
    const wrapper = mount(OpsReviewCard, {
      props: { detail: detail(), askingSecondOpinion: false },
    })

    await wrapper.get('button[aria-label="Show evidence E11: Logs"]').trigger('click')

    expect(wrapper.emitted('evidence')).toEqual([[11]])
  })

  it('offers a second opinion only on a completed review without one', async () => {
    const askable = mount(OpsReviewCard, {
      props: {
        detail: detail({ secondOpinion: 'None', secondOpinionVerdict: null }),
        askingSecondOpinion: false,
      },
    })
    const button = askable
      .findAll('button')
      .find((b) => b.text() === 'Ask Claude for a second opinion')
    await button!.trigger('click')
    expect(askable.emitted('secondOpinion')).toHaveLength(1)

    const done = mount(OpsReviewCard, { props: { detail: detail(), askingSecondOpinion: false } })
    expect(done.text()).not.toContain('Ask Claude')
    const running = mount(OpsReviewCard, {
      props: {
        detail: detail({ status: 'Running', stage: 'Analyzing', verdict: null }),
        askingSecondOpinion: false,
      },
    })
    expect(running.text()).not.toContain('Ask Claude')
  })

  it('shows the steps of a running review', () => {
    const wrapper = mount(OpsReviewCard, {
      props: {
        detail: detail({
          status: 'Running',
          stage: 'Analyzing',
          verdict: null,
          secondOpinion: 'None',
        }),
        askingSecondOpinion: false,
      },
    })

    const current = wrapper.get('[aria-current="step"]')
    expect(current.text()).toBe('Analyzing')
    expect(wrapper.get('[aria-live="polite"]').text()).toBe('Analyzing')
  })
})

describe('OpsTiles', () => {
  it('shows each figure with its level, or says none were collected', () => {
    expect(mount(OpsTiles, { props: { signals: [], at: null } }).text()).toContain('No figures yet')

    const wrapper = mount(OpsTiles, {
      props: {
        at: '2026-12-01T10:00:00Z',
        signals: [
          {
            key: 'server-errors',
            order: 1,
            label: 'Server errors (1 h)',
            value: '4.0% (3 of 75)',
            level: 'Warning',
            detail: 'd',
          },
          {
            key: 'restarts',
            order: 6,
            label: 'Container restarts',
            value: '?',
            level: 'Unknown',
            detail: 'Azure answered 403',
          },
        ],
      },
    })
    const text = wrapper.text()
    expect(text).toContain('Server errors (1 h)')
    expect(text).toContain('4.0% (3 of 75)')
    expect(text).toContain('warning')
    expect(text).toContain('unknown')
  })
})
