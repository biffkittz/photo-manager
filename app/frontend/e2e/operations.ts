import type { Page } from '@playwright/test'

// Sample data of the Operations page: a review that found the canary failing during a drill, with Claude's opinion.

export const review = {
  id: '0199a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b',
  requestedBy: 'octo',
  status: 'Completed',
  stage: 'Done',
  startedAt: '2026-12-01T10:00:00Z',
  completedAt: '2026-12-01T10:02:10Z',
  verdict: 'Degraded',
  summary: 'The canary endpoint answers 503 to every request; the rest of the site looks normal.',
  findings: 1,
  highest: 'Warning',
  drill: 'CanaryErrors',
  drillDetected: true,
  secondOpinion: 'Completed',
  secondOpinionVerdict: 'Degraded',
  secondOpinionDrillDetected: true,
  costUsd: 0.41,
}

export const signals = [
  {
    key: 'server-errors',
    order: 1,
    label: 'Server errors (1 h)',
    value: '33.3% (31 of 93)',
    level: 'Critical',
    detail: 'Warning at 1%, critical at 5%.',
  },
  {
    key: 'latency',
    order: 2,
    label: 'Slowest p95 (1 h)',
    value: '180 ms',
    level: 'Ok',
    detail: null,
  },
  {
    key: 'exceptions',
    order: 3,
    label: 'Exceptions (24 h)',
    value: '0 (0 in the last hour)',
    level: 'Ok',
    detail: null,
  },
  {
    key: 'restarts',
    order: 6,
    label: 'Container restarts',
    value: '?',
    level: 'Unknown',
    detail: 'Azure answered 403 Forbidden.',
  },
  {
    key: 'failed-workflows',
    order: 11,
    label: 'Failed workflows (24 h)',
    value: '0',
    level: 'Ok',
    detail: null,
  },
]

export const detail = {
  review,
  model: 'gemini-4-neon',
  toolRounds: 1,
  inputTokens: 61234,
  outputTokens: 2890,
  geminiCostUsd: 0.23,
  droppedFindings: 0,
  secondOpinionModel: 'claude-opus-5-5',
  secondOpinionSummary: 'Agrees: the failures are confined to the canary.',
  secondOpinionRequestedBy: 'automatic',
  secondOpinionInputTokens: 30500,
  secondOpinionOutputTokens: 1800,
  secondOpinionCostUsd: 0.18,
  signals,
  findings: [
    {
      agent: 'Gemini',
      ordinal: 1,
      severity: 'Warning',
      title: 'GET /api/ops/canary answers 503 <script>alert(1)</script>',
      component: 'web',
      hypothesis:
        'Every canary request since 09:55 failed with 503 while other requests succeeded.',
      evidence: [1, 11],
      nextActions: ['Check whether a fault drill is running.'],
      agreement: 'Agree',
      agreementComment: 'E1 and E11 both show it.',
    },
  ],
  evidence: [
    {
      ordinal: 1,
      label: 'E1',
      source: 'requests',
      title: 'Requests per app',
      status: 'Ok',
      link: 'https://portal.azure.com/#blade/logs',
    },
    {
      ordinal: 2,
      label: 'E2',
      source: 'exceptions',
      title: 'Exceptions',
      status: 'Ok',
      link: null,
    },
    {
      ordinal: 11,
      label: 'E11',
      source: 'list_failed_requests',
      title: 'Failed requests (last 1 h)',
      status: 'Ok',
      link: 'https://evil.example/phish',
    },
  ],
  events: [
    { id: 1, at: '2026-12-01T10:00:01Z', kind: 'Stage', message: 'Review started by octo.' },
    {
      id: 2,
      at: '2026-12-01T10:00:20Z',
      kind: 'Model',
      message: 'Gemini asked for 1 tool call: list_failed_requests.',
    },
    { id: 3, at: '2026-12-01T10:02:10Z', kind: 'Stage', message: 'Review completed.' },
  ],
}

export const drills = {
  scenarios: [
    {
      scenario: 'CanaryErrors',
      title: 'Canary errors',
      description: 'The canary endpoint answers 503 Service Unavailable to every request.',
    },
    {
      scenario: 'CanarySlow',
      title: 'Slow canary',
      description: 'The canary endpoint takes 4 to 8 seconds to answer.',
    },
    {
      scenario: 'CanaryExceptions',
      title: 'Canary exceptions',
      description: 'The canary endpoint throws an unhandled exception (HTTP 500).',
    },
    {
      scenario: 'CanaryWorkflowFailures',
      title: 'Failing canary workflow',
      description: 'A canary workflow starts every minute and fails.',
    },
  ],
  active: null,
  recent: [],
  minMinutes: 5,
  maxMinutes: 60,
  defaultMinutes: 30,
}

export const overview = {
  enabled: true,
  latest: review,
  signals,
  signalsAt: review.startedAt,
  activeDrill: null,
  scoreboard: {
    reviews: 3,
    detectedByGemini: 2,
    secondOpinions: 2,
    detectedByClaude: 2,
    quietReviews: 5,
    quietWarnings: 1,
  },
  reviewsLast24Hours: 2,
  maxReviewsPerDay: 10,
}

/** Answers the Operations page's requests; returns what was posted. */
export async function mockOperations(
  page: Page,
  options: { overview?: object; detail?: object } = {},
) {
  const posted: { url: string; body: unknown }[] = []
  await page.route('**/api/ops/overview', (route) =>
    route.fulfill({ json: options.overview ?? overview }),
  )
  await page.route('**/api/ops/reviews', (route) => {
    if (route.request().method() === 'POST') {
      posted.push({ url: route.request().url(), body: null })
      return route.fulfill({ status: 202, json: { id: review.id } })
    }
    return route.fulfill({ json: [review] })
  })
  await page.route(/\/api\/ops\/reviews\/[0-9a-f-]+$/, (route) =>
    route.fulfill({ json: options.detail ?? detail }),
  )
  await page.route(/\/api\/ops\/reviews\/[0-9a-f-]+\/evidence\/\d+$/, (route) =>
    route.fulfill({
      json: {
        ...detail.evidence[2],
        detail:
          'AppRoleName | Name | ResultCode | Failures\nphoto-manager-web | GET /api/ops/canary | 503 | 31\n(1 rows)',
        collectedAt: '2026-12-01T10:00:30Z',
      },
    }),
  )
  await page.route('**/api/ops/drills', (route) => {
    if (route.request().method() === 'POST') {
      posted.push({ url: route.request().url(), body: route.request().postDataJSON() })
      return route.fulfill({
        status: 201,
        json: {
          id: 'd1',
          scenario: 'CanarySlow',
          title: 'Slow canary',
          startedBy: 'octo',
          startedAt: '2026-12-01T10:00:00Z',
          endsAt: '2026-12-01T10:30:00Z',
          stoppedAt: null,
          stoppedBy: null,
          active: true,
        },
      })
    }
    return route.fulfill({ json: drills })
  })
  return posted
}
