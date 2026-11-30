import { afterEach, describe, expect, it, vi } from 'vitest'
import type { RouteLocationNormalized } from 'vue-router'

vi.mock('@/api/endpoints', () => ({ api: {}, urls: {} }))
const { router } = await import('../index')

function scroll(to: string, saved: { left: number; top: number } | null = null) {
  const behavior = router.options.scrollBehavior!
  return behavior(
    router.resolve(to) as RouteLocationNormalized,
    router.resolve('/gallery') as RouteLocationNormalized,
    saved,
  )
}

describe('scrolling on navigation', () => {
  afterEach(() => {
    document.body.innerHTML = ''
    vi.restoreAllMocks()
  })

  it('lands on a section of the page, keeping the margin its CSS asks for', () => {
    document.body.innerHTML =
      '<h2 id="archive-health" tabindex="-1" style="scroll-margin-top: 16px">Archive health</h2>'

    // Vue Router scrolls with window.scrollTo, which ignores scroll-margin: the offset has to be passed along.
    expect(scroll('/actions#archive-health')).toEqual({
      el: document.getElementById('archive-health'),
      top: 16,
    })
  })

  it('goes to the top for a hash that names nothing on the page, and back to where the user was', () => {
    expect(scroll('/actions#nothing-here')).toEqual({ top: 0 })
    expect(scroll('/actions#archive-health', { left: 0, top: 420 })).toEqual({ left: 0, top: 420 })
  })

  it("never looks up an invite's token, which is a secret and not a section", () => {
    const lookup = vi.spyOn(document, 'getElementById')
    document.body.innerHTML = '<p id="s3cr3t-invite-token">'

    expect(scroll('/invite#s3cr3t-invite-token')).toEqual({ top: 0 })
    expect(lookup).not.toHaveBeenCalled()
  })
})
