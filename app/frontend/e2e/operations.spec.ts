import { admin, expect, expectAccessible, mockSession, test } from './fixtures'
import { detail, mockOperations, overview, review } from './operations'

// The Operations page: AI reviews of the site's health (docs/adr/0016-operations-agent.md).

test('admins see the health figures, the latest review with Claude’s opinion, and its evidence', async ({
  page,
}) => {
  await mockSession(page, admin)
  await mockOperations(page)
  await page.goto('/operations')

  await expect(page.getByRole('heading', { name: 'Operations', level: 1 })).toBeVisible()
  await expect(page.getByText('2 of 10 reviews used in the last 24 hours.')).toBeVisible()
  const figures = page.getByRole('list', { name: 'Health figures' })
  await expect(figures.getByRole('listitem')).toHaveCount(5)
  await expect(figures).toContainText('33.3% (31 of 93)')

  await expect(page.getByText(review.summary)).toBeVisible()
  await expect(
    page.getByText('Gemini found the drill (CanaryErrors). Claude found it too.'),
  ).toBeVisible()
  // A model's text is shown as text, never run.
  await expect(
    page.getByText('GET /api/ops/canary answers 503 <script>alert(1)</script>'),
  ).toBeVisible()
  await expect(page.getByText('Claude agrees')).toBeVisible()
  await expect(page.getByText('Gemini found 2 of 3 drills.')).toBeVisible()
  await expectAccessible(page)

  await page
    .getByRole('button', { name: 'Show evidence E11: Failed requests (last 1 h)' })
    .first()
    .click()
  const dialog = page.getByRole('dialog', { name: 'E11: Failed requests (last 1 h)' })
  await expect(dialog.getByLabel('Evidence text')).toContainText('GET /api/ops/canary | 503 | 31')
  // Its link points outside the Azure portal and Temporal Cloud, so it is not shown.
  await expect(dialog.getByRole('link')).toHaveCount(0)
  await expectAccessible(page)
  await page.keyboard.press('Escape')
  await expect(dialog).toBeHidden()
})

test('a review is started after confirming and followed live', async ({ page }) => {
  await mockSession(page, admin)
  const running = {
    ...detail,
    review: {
      ...review,
      status: 'Running',
      stage: 'Analyzing',
      verdict: null,
      summary: null,
      secondOpinion: 'None',
      secondOpinionVerdict: null,
    },
    findings: [],
  }
  const posted = await mockOperations(page, {
    overview: { ...overview, latest: null, signals: [] },
    detail: running,
  })
  await page.goto('/operations')
  await expect(page.getByText('No review has run yet.')).toBeVisible()

  await page.getByRole('button', { name: 'Run review' }).click()
  const confirm = page.getByRole('dialog', { name: 'Run a review' })
  await expect(confirm).toContainText('stripped of email addresses')
  await confirm.getByRole('button', { name: 'Run review' }).click()

  await expect(page).toHaveURL(new RegExp(`\\?review=${review.id}$`))
  expect(posted.filter((p) => p.url.endsWith('/api/ops/reviews'))).toHaveLength(1)
  const progress = page.getByRole('list', { name: 'Progress' })
  await expect(progress.getByRole('listitem').nth(1)).toHaveAttribute('aria-current', 'step')
  await expect(progress).toContainText('Analyzing')
  await expectAccessible(page)
})

test('a fault drill is started from the page', async ({ page }) => {
  await mockSession(page, admin)
  const posted = await mockOperations(page)
  await page.goto('/operations')

  await page.getByRole('radio', { name: /Slow canary/ }).check()
  await page.getByLabel('Minutes').fill('15')
  await page.getByRole('button', { name: 'Start drill' }).click()

  await expect(page.getByText('Drill started.')).toBeVisible()
  expect(posted.find((p) => p.url.endsWith('/api/ops/drills'))?.body).toEqual({
    scenario: 'CanarySlow',
    minutes: 15,
  })
  await expectAccessible(page)
})

test('the page says when the agent is not set up', async ({ page }) => {
  await mockSession(page, admin)
  await mockOperations(page, { overview: { ...overview, enabled: false, latest: null } })
  await page.goto('/operations')

  await expect(page.getByText('The operations agent is not set up')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Run review' })).toHaveCount(0)
})

test('members do not see the admin pages', async ({ page }) => {
  await mockSession(page, { ...admin, role: 'Member' })
  await page.route('**/api/photos?*', (route) =>
    route.fulfill({ json: { items: [], nextCursor: null } }),
  )
  await page.goto('/gallery')

  const nav = page.getByRole('navigation', { name: 'Main' })
  await expect(nav.getByRole('link', { name: 'Gallery' })).toBeVisible()
  await expect(nav.getByRole('link', { name: 'Operations' })).toHaveCount(0)
})
