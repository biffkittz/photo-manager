import type { Page } from '@playwright/test'
import { expect, expectAccessible, test } from './fixtures'
import {
  describeAgainInViewer,
  type FakePhoto,
  mockDescribeAgain,
  mockLibrary,
  photo,
} from './library'

const photos = Array.from({ length: 8 }, (_, i) =>
  photo(`p${i + 1}`, `photo number ${i + 1}`, `2019-07-0${i + 1}T12:00:00Z`),
)

/**
 * The server's random pick, made predictable: each request gets the next photos in turn. Records the counts asked
 * for; `hold()` keeps the answers back (a slow server) until the function it returns is called.
 */
async function mockRandom(page: Page, library: FakePhoto[]) {
  const counts: number[] = []
  let next = 0
  let gate = Promise.resolve()
  await page.route(/\/api\/photos\/random\?/, async (route) => {
    const count = Number(new URL(route.request().url()).searchParams.get('count'))
    counts.push(count)
    const pick = Array.from(
      { length: Math.min(count, library.length) },
      (_, i) => library[(next + i) % library.length],
    )
    next += count
    await gate
    return route.fulfill({ json: pick })
  })
  return {
    counts,
    hold: () => {
      let release = () => {}
      gate = new Promise((resolve) => {
        release = () => resolve()
      })
      return release
    },
  }
}

test('random photos are a new pick of the chosen size on every refresh', async ({ page }) => {
  await mockLibrary(page, photos)
  const { counts } = await mockRandom(page, photos)
  await page.goto('/gallery')

  await page.getByRole('link', { name: 'Random photos' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Random photos' })).toBeVisible()
  await expect(page.getByRole('navigation', { name: 'Breadcrumb' })).toContainText('Gallery')
  const grid = page.getByRole('list', { name: 'Random photos' })
  const tile = (n: number) =>
    grid.getByRole('button', { name: `Open photo number ${n}`, exact: true })

  // 20 by default, but this library has only 8.
  await expect(grid.getByRole('listitem')).toHaveCount(8)
  await expect(page.getByText('The library has only 8 photos, so here they all are.')).toBeVisible()
  await expectAccessible(page)

  const count = page.getByLabel('Number of photos')
  await count.fill('3')
  await page.getByRole('button', { name: 'Refresh' }).click()
  await expect(grid.getByRole('listitem')).toHaveCount(3)
  for (const n of [5, 6, 7]) await expect(tile(n)).toBeVisible()
  await expect(page.getByText(/The library has only/)).toBeHidden()

  // Same number, new photos; a selection goes with the photos it was made on.
  await page.getByLabel('Select photo number 5', { exact: true }).check()
  await expect(page.getByRole('region', { name: 'Selection' })).toContainText('1 selected')
  await page.getByRole('button', { name: 'Refresh' }).click()
  for (const n of [8, 1, 2]) await expect(tile(n)).toBeVisible()
  await expect(tile(5)).toBeHidden()
  await expect(page.getByRole('region', { name: 'Selection' })).toBeHidden()
  expect(counts).toEqual([20, 3, 3])

  // Only 1 to 50 photos, and nothing is asked of the server otherwise.
  for (const invalid of ['0', '51', '2.5', '']) {
    await count.fill(invalid)
    await page.getByRole('button', { name: 'Refresh' }).click()
    await expect(page.getByRole('alert')).toHaveText('Choose a number from 1 to 50.')
  }
  await expect(count).toHaveAttribute('aria-invalid', 'true')
  await expectAccessible(page)
  expect(counts).toEqual([20, 3, 3])
  await count.fill('2')
  await count.press('Enter')
  await expect(page.getByRole('alert')).toBeHidden()
  for (const n of [3, 4]) await expect(tile(n)).toBeVisible()

  // The viewer steps through this pick, and closing it comes back to the same photos.
  await tile(3).click()
  await expect(page).toHaveURL(/\/gallery\/random\/photos\/p3$/)
  await expect(page.getByRole('dialog', { name: 'photo number 3' })).toBeVisible()
  await page.getByRole('button', { name: 'Next' }).click()
  await expect(page.getByRole('dialog', { name: 'photo number 4' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Next' })).toBeDisabled()
  await page.keyboard.press('Escape')
  await expect(page).toHaveURL(/\/gallery\/random$/)
  for (const n of [3, 4]) await expect(tile(n)).toBeVisible()
  expect(counts).toEqual([20, 3, 3, 2])

  // The number is remembered.
  await page.reload()
  await expect(grid.getByRole('listitem')).toHaveCount(2)
  await expect(count).toHaveValue('2')
  expect(counts).toEqual([20, 3, 3, 2, 2])
})

test('photos on their way out cannot be selected or opened while the next pick loads', async ({
  page,
}) => {
  await mockLibrary(page, photos)
  const random = await mockRandom(page, photos)
  await page.goto('/gallery/random')
  const grid = page.getByRole('list', { name: 'Random photos' })
  const tile = (n: number) =>
    grid.getByRole('button', { name: `Open photo number ${n}`, exact: true })
  const selection = page.getByRole('region', { name: 'Selection' })
  const refresh = page.getByRole('button', { name: 'Refresh' })
  await page.getByLabel('Number of photos').fill('2')
  await refresh.click()
  for (const n of [5, 6]) await expect(tile(n)).toBeVisible()
  const checkbox = (await page.getByLabel('Select photo number 5', { exact: true }).boundingBox())!
  const photo6 = (await tile(6).boundingBox())!

  // A slow answer: the photos on screen stay, dimmed, but clicking them does nothing.
  let release = random.hold()
  await refresh.click()
  await expect(refresh).toBeDisabled()
  await page.mouse.click(checkbox.x + checkbox.width / 2, checkbox.y + checkbox.height / 2)
  await page.mouse.click(photo6.x + photo6.width / 2, photo6.y + photo6.height / 2)
  await expect(selection).toBeHidden()
  await expect(page).toHaveURL(/\/gallery\/random$/)
  release()
  for (const n of [7, 8]) await expect(tile(n)).toBeVisible()
  await expect(selection).toBeHidden()

  // Browsers without `inert` (before Safari 15.5 and Firefox 112): a photo selected on its way out leaves the
  // selection with it, so nothing unseen is downloaded or added to an album.
  release = random.hold()
  await refresh.click()
  await page.locator('[inert]').evaluate((element: HTMLElement) => {
    element.inert = false
  })
  await page.getByLabel('Select photo number 7', { exact: true }).check()
  await expect(selection).toContainText('1 selected')
  release()
  for (const n of [1, 2]) await expect(tile(n)).toBeVisible()
  await expect(selection).toBeHidden()
  expect(random.counts).toEqual([20, 2, 2, 2])
})

test('Refresh keeps keyboard focus, and asks for one pick at a time', async ({ page }) => {
  await mockLibrary(page, photos)
  const random = await mockRandom(page, photos)
  await page.goto('/gallery/random')
  const refresh = page.getByRole('button', { name: 'Refresh' })
  await expect(page.getByRole('list', { name: 'Random photos' })).toBeVisible()

  // Pressed from the keyboard over and over: focus stays on it while the next pick loads, and after.
  await refresh.focus()
  let release = random.hold()
  await page.keyboard.press('Enter')
  await expect(refresh).toHaveAttribute('aria-busy', 'true')
  await expect(refresh).toBeFocused()
  await page.keyboard.press('Space')
  await page.keyboard.press('Enter')
  release()
  await expect(refresh).not.toHaveAttribute('aria-busy')
  await expect(refresh).toBeFocused()
  expect(random.counts).toEqual([20, 20])

  // Enter in the number field while a pick loads does not ask for another one either.
  release = random.hold()
  await page.keyboard.press('Enter')
  await expect(refresh).toHaveAttribute('aria-busy', 'true')
  await page.getByLabel('Number of photos').press('Enter')
  release()
  await expect(refresh).not.toHaveAttribute('aria-busy')
  expect(random.counts).toEqual([20, 20, 20])
})

test('a photo described again in the viewer shows its new description in the pick', async ({
  page,
}) => {
  await mockLibrary(page, photos)
  const random = await mockRandom(page, photos)
  await mockDescribeAgain(page, photos[2], {
    description: 'dog asleep on the sofa',
    fileName: 'dog_asleep_on_the_sofa.jpg',
  })
  await page.goto('/gallery/random')
  const grid = page.getByRole('list', { name: 'Random photos' })
  const tile = (caption: string) =>
    grid.getByRole('button', { name: `Open ${caption}`, exact: true })

  await tile('photo number 3').click()
  await describeAgainInViewer(page, 'dog asleep on the sofa')

  // The same pick (not a new one), with the photo's new description.
  await expect(tile('dog asleep on the sofa')).toBeVisible()
  await expect(tile('photo number 3')).toBeHidden()
  await expect(grid.getByRole('listitem')).toHaveCount(8)
  expect(random.counts).toEqual([20])
})

test('an empty library says so instead of showing an empty grid', async ({ page }) => {
  await mockLibrary(page, [])
  await mockRandom(page, [])
  await page.goto('/gallery/random')

  await expect(page.getByText('No photos yet')).toBeVisible()
  await expectAccessible(page)
})
