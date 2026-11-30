import type { Page } from '@playwright/test'
import { admin, expect, expectAccessible, healthyArchive, mockSession, test } from './fixtures'
import { mockLibrary, photo } from './library'

// The archive health check reads every original back from the archive over a 90-day pass. Admins see what it found
// on the Actions page, and a banner on every other page while some originals have a problem.

const problems = {
  ...healthyArchive,
  photos: 4210,
  checkedPhotos: 1312,
  problems: 2,
  lastCheckedAt: '2026-11-29T11:12:00Z',
  problemPhotos: [
    {
      id: 'p2',
      fileName: 'dog_running_in_the_snow.jpg',
      result: 'Unreadable',
      checkedAt: '2026-11-29T11:12:00Z',
      intactAt: '2026-09-01T11:05:00Z',
      canKeep: false,
    },
    {
      id: 'p1',
      fileName: 'sunset_over_the_lake.jpg',
      result: 'Missing',
      checkedAt: '2026-11-29T11:10:00Z',
      intactAt: null,
      canKeep: false,
    },
  ],
}

async function mockActions(page: Page, health: typeof healthyArchive) {
  await page.route('**/api/jobs/archive-health', (route) => route.fulfill({ json: health }))
  await page.route('**/api/jobs/overview', (route) =>
    route.fulfill({
      json: {
        totalPhotos: 4210,
        missingRenditions: 0,
        missingDescriptions: 0,
        failedUploads: 0,
        missingFromArchive: 0,
      },
    }),
  )
  const started: unknown[] = []
  await page.route('**/api/jobs', (route) => {
    if (route.request().method() === 'POST') {
      started.push(route.request().postDataJSON())
      return route.fulfill({
        status: 202,
        json: {
          id: 'j1',
          kind: 'CheckArchive',
          status: 'Queued',
          requestedBy: 'octo',
          createdAt: '2026-11-29T12:00:00Z',
          startedAt: null,
          completedAt: null,
          processed: 0,
          succeeded: 0,
          failed: 0,
          summary: null,
        },
      })
    }
    return route.fulfill({ json: [] })
  })
  return started
}

test('admins are told on every page when originals fail the archive check', async ({ page }) => {
  await mockLibrary(page, [
    photo('p1', 'sunset over the lake', '2019-07-04T18:00:00Z'),
    photo('p2', 'dog running in the snow', '2019-07-01T09:00:00Z'),
  ])
  await mockActions(page, problems)
  await page.goto('/gallery')

  const banner = page.getByRole('region', { name: 'Archive health' })
  await expect(banner).toContainText('The archive check found a problem with 2 photos.')
  await expectAccessible(page)
  await banner.getByRole('link', { name: 'See Archive health' }).click()

  // The Actions page lists them itself, so the banner goes. Keyboard and screen-reader users land on the section they
  // asked for, not on the page title above it.
  await expect(page).toHaveURL(/\/actions#archive-health$/)
  await expect(page.getByRole('heading', { name: 'Archive health', level: 2 })).toBeFocused()
  await expect(banner).toBeHidden()
  await expect(page.getByText('2 photos failed the archive check')).toBeVisible()
  const list = page.getByRole('list', { name: 'Photos that failed the archive check' })
  const items = list.getByRole('listitem')
  await expect(items).toHaveCount(2)
  await expect(items.nth(0)).toContainText('could not be decrypted')
  await expect(items.nth(0)).toContainText('last intact')
  await expect(items.nth(1)).toContainText('The file is not in the archive.')
  await expect(items.nth(1)).toContainText('not found intact by any check')
  await expectAccessible(page)

  // Each opens in the viewer, to see which photo it is.
  await list.getByRole('link', { name: 'sunset_over_the_lake.jpg' }).click()
  await expect(page).toHaveURL(/\/gallery\/photos\/p1$/)
  await expect(page.getByRole('dialog')).toBeVisible()
})

test.describe('on a phone', () => {
  test.use({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true })

  test('the banner link lands on Archive health, below the statistics stacked above it', async ({
    page,
  }) => {
    await mockLibrary(page, [photo('p1', 'sunset over the lake', '2019-07-04T18:00:00Z')])
    await mockActions(page, problems)
    await page.goto('/gallery')
    await page.getByRole('link', { name: 'See Archive health' }).click()

    const heading = page.getByRole('heading', { name: 'Archive health', level: 2 })
    await expect(heading).toBeFocused()

    // Focusing it did not scroll back up, and its margin (scroll-mt-4) is kept rather than flush against the top.
    await expect.poll(async () => (await heading.boundingBox())?.y).toBeCloseTo(16, -1)
  })
})

test('a healthy archive says since when every original was verified, and a check can be started', async ({
  page,
}) => {
  await mockSession(page, admin)
  const started = await mockActions(page, {
    ...healthyArchive,
    photos: 4210,
    checkedPhotos: 4210,
    lastCheckedAt: '2026-11-29T11:12:00Z',
    allCheckedSince: '2026-09-01T11:05:00Z',
  })
  await page.goto('/actions')

  await expect(page.getByText('All originals intact')).toBeVisible()
  await expect(page.getByText(/Every original was read back and verified since/)).toBeVisible()
  await expect(
    page.getByRole('list', { name: 'Photos that failed the archive check' }),
  ).toHaveCount(0)

  await page.getByRole('button', { name: 'Start: Check archive' }).click()
  const dialog = page.getByRole('dialog', { name: 'Check archive' })
  await expect(dialog).toContainText('photos with problems first')
  await dialog.getByRole('button', { name: 'Start job' }).click()
  await expect(page.getByText('Check archive started.')).toBeVisible()
  expect(started).toEqual([{ kind: 'CheckArchive', force: false }])
})

test('an admin keeps a legacy file they replaced on purpose', async ({ page }) => {
  await mockSession(page, admin)
  const replaced = {
    ...healthyArchive,
    photos: 4210,
    checkedPhotos: 4210,
    problems: 1,
    lastCheckedAt: '2026-11-29T11:12:00Z',
    problemPhotos: [
      {
        id: 'p3',
        fileName: 'grandma_birthday_1998.jpg',
        result: 'Changed',
        checkedAt: '2026-11-29T11:12:00Z',
        intactAt: '2026-10-02T11:05:00Z',
        canKeep: true,
      },
    ],
  }
  let kept = false
  await mockActions(page, replaced)
  await page.route('**/api/jobs/archive-health', (route) =>
    route.fulfill({
      json: kept
        ? { ...replaced, problems: 0, problemPhotos: [], allCheckedSince: '2026-09-01T11:05:00Z' }
        : replaced,
    }),
  )
  await page.route('**/api/jobs/archive-health/p3/keep', (route) => {
    kept = true
    return route.fulfill({ status: 204 })
  })
  await page.goto('/actions')

  const item = page
    .getByRole('list', { name: 'Photos that failed the archive check' })
    .getByRole('listitem')
  await expect(item).toContainText('If you replaced it yourself')
  await item.getByRole('button', { name: 'Keep the new file: grandma_birthday_1998.jpg' }).click()

  // The admin is asked to be sure: only they know whether they replaced it.
  const dialog = page.getByRole('dialog', { name: 'Keep the new file' })
  await expect(dialog).toContainText('Keep it only if you replaced it yourself')
  await expectAccessible(page)
  await dialog.getByRole('button', { name: 'Keep the new file' }).click()

  await expect(page.getByText('Kept the new file of grandma_birthday_1998.jpg.')).toBeVisible()
  await expect(page.getByText('All originals intact')).toBeVisible()
  expect(kept).toBe(true)
})

test('members never see the banner, and never ask for the archive health report', async ({
  page,
}) => {
  await mockLibrary(page, [photo('p1', 'sunset over the lake', '2019-07-04T18:00:00Z')])
  await mockSession(page, { ...admin, role: 'Member' })
  let asked = 0
  await page.route('**/api/jobs/archive-health', (route) => {
    asked += 1
    return route.fulfill({ status: 403, json: { title: 'Forbidden', status: 403 } })
  })
  await page.goto('/gallery')

  await expect(page.getByRole('list', { name: 'Photos' })).toBeVisible()
  await expect(page.getByRole('region', { name: 'Archive health' })).toHaveCount(0)
  expect(asked).toBe(0)
})
