import { expect, test } from './fixtures'
import { describeAgainInViewer, mockDescribeAgain, mockLibrary, photo } from './library'

// What the photo viewer learns about a photo (here: Gemini described it again, which also renames it) shows on its
// tile behind the viewer straight away, without reloading the list.

const photos = [
  photo('p1', 'sunset over the lake', '2019-07-04T18:00:00Z'),
  photo('p2', 'dog running in the snow', '2019-07-01T09:00:00Z'),
  photo('p3', 'kids building a sandcastle', '2019-07-09T11:00:00Z'),
]
const described = { description: 'dog asleep on the sofa', fileName: 'dog_asleep_on_the_sofa.jpg' }

test('the gallery and On this day show what the viewer learns about a photo', async ({ page }) => {
  await mockLibrary(page, photos)
  await page.route(/\/api\/photos\/on-this-day\?/, (route) =>
    route.fulfill({ json: [{ year: 2019, yearsAgo: 7, photos: [photos[2]] }] }),
  )
  // Described again, and (say its preview had to be made again) with new renditions.
  await mockDescribeAgain(page, photos[2], { ...described, renditionVersion: 2 })
  await page.goto('/gallery')
  const grid = page.getByRole('list', { name: 'Photos' })
  const memory = page.getByRole('region', { name: 'On this day' }).locator('img')
  await expect(memory).toHaveAttribute('src', /\/api\/photos\/p3\/thumbnail\?v=1$/)

  await grid.getByRole('button', { name: 'Open kids building a sandcastle', exact: true }).click()
  await describeAgainInViewer(page, 'dog asleep on the sofa')

  await expect(
    grid.getByRole('button', { name: 'Open dog asleep on the sofa', exact: true }),
  ).toBeVisible()
  await expect(memory).toHaveAttribute('src', /\/api\/photos\/p3\/thumbnail\?v=2$/)
})

test('an album shows what the viewer learns about a photo', async ({ page }) => {
  await mockLibrary(page, photos, [
    { id: 'a1', name: 'Winter', coverPhotoId: null, photoIds: ['p1', 'p2'] },
  ])
  await mockDescribeAgain(page, photos[1], described)
  await page.goto('/albums/a1')
  const grid = page.getByRole('list', { name: 'Photos in this album' })

  await grid.getByRole('button', { name: 'Open dog running in the snow', exact: true }).click()
  await describeAgainInViewer(page, 'dog asleep on the sofa')

  await expect(
    grid.getByRole('button', { name: 'Open dog asleep on the sofa', exact: true }),
  ).toBeVisible()
  await expect(grid.getByRole('listitem')).toHaveCount(2)
})
