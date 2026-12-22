import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { api } from '@/api/endpoints'
import { ApiError } from '@/api/http'
import type { OpsDrills, OpsOverview } from '@/api/types'
import OperationsView from '../OperationsView.vue'

const emptyOverview: OpsOverview = {
  enabled: true,
  latest: null,
  signals: [],
  signalsAt: null,
  activeDrill: null,
  scoreboard: {
    reviews: 0,
    detectedByGemini: 0,
    secondOpinions: 0,
    detectedByClaude: 0,
    quietReviews: 0,
    quietWarnings: 0,
  },
  reviewsLast24Hours: 0,
  maxReviewsPerDay: 10,
}

const emptyDrills: OpsDrills = {
  scenarios: [],
  active: null,
  recent: [],
  minMinutes: 5,
  maxMinutes: 60,
  defaultMinutes: 15,
}

async function mountView(path: string) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/operations', component: OperationsView }],
  })
  await router.push(path)
  await router.isReady()

  const queryClient = new QueryClient({
    defaultOptions: {
      queries: {
        retry: false,
      },
    },
  })

  const wrapper = mount(OperationsView, {
    global: {
      plugins: [createPinia(), router, [VueQueryPlugin, { queryClient }]],
      stubs: { teleport: true },
    },
  })
  await flushPromises()
  return { wrapper, queryClient, router }
}

describe('OperationsView', () => {
  beforeEach(() => {
    vi.spyOn(api, 'opsOverview').mockResolvedValue(emptyOverview)
    vi.spyOn(api, 'opsReviews').mockResolvedValue([])
    vi.spyOn(api, 'opsDrills').mockResolvedValue(emptyDrills)
  })

  afterEach(() => {
    vi.restoreAllMocks()
    vi.useRealTimers()
  })

  it('ignores a malformed review query parameter', async () => {
    const opsReview = vi.spyOn(api, 'opsReview')
    const { wrapper } = await mountView('/operations?review=------------------------------------')

    expect(opsReview).not.toHaveBeenCalled()
    expect(wrapper.text()).toContain('No review has run yet.')
    wrapper.unmount()
  })

  it('shows an error alert when a bookmarked review returns 404 instead of polling forever', async () => {
    const missingId = '0199a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b'
    const opsReview = vi
      .spyOn(api, 'opsReview')
      .mockRejectedValue(new ApiError(404, 'That item could not be found.'))

    const { wrapper } = await mountView(`/operations?review=${missingId}`)

    expect(opsReview).toHaveBeenCalledTimes(1)
    expect(wrapper.get('[role="alert"]').text()).toContain('Review not found.')
    expect(wrapper.text()).not.toContain('Waiting for the review to start')
    wrapper.unmount()
  })

  it('shows an error alert on server errors instead of a perpetual spinner', async () => {
    vi.useFakeTimers()
    const reviewId = '0199a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b'
    vi.spyOn(api, 'opsReview').mockRejectedValue(
      new ApiError(500, 'The server had a problem. Please try again.'),
    )

    const { wrapper } = await mountView(`/operations?review=${reviewId}`)
    await vi.advanceTimersByTimeAsync(15_000)
    await flushPromises()

    const alert = wrapper.get('[role="alert"]')
    expect(alert.text()).toContain('The server had a problem. Please try again.')
    expect(alert.text()).toContain('Retry')
    expect(wrapper.text()).not.toContain('Waiting for the review to start')
    wrapper.unmount()
  })

  it('shows an error alert on non-404 client errors with a retry button', async () => {
    const reviewId = '0199a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b'
    vi.spyOn(api, 'opsReview').mockRejectedValue(
      new ApiError(403, 'You do not have permission to do that.'),
    )

    const { wrapper } = await mountView(`/operations?review=${reviewId}`)

    const alert = wrapper.get('[role="alert"]')
    expect(alert.text()).toContain('You do not have permission to do that.')
    expect(alert.text()).toContain('Retry')
    wrapper.unmount()
  })

  it('shows the waiting spinner for a newly started review and times out after a minute', async () => {
    vi.useFakeTimers()
    const newId = '0199a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5c'
    vi.spyOn(api, 'startOpsReview').mockResolvedValue({ id: newId })
    vi.spyOn(api, 'opsReview').mockRejectedValue(new ApiError(404, 'That item could not be found.'))

    const { wrapper } = await mountView('/operations')
    await wrapper
      .findAll('button')
      .find((b) => b.text() === 'Run review')!
      .trigger('click')
    await flushPromises()
    const confirmButtons = wrapper.findAll('button').filter((b) => b.text() === 'Run review')
    await confirmButtons[confirmButtons.length - 1]!.trigger('click')
    await flushPromises()

    expect(wrapper.text()).toContain('Waiting for the review to start')

    await vi.advanceTimersByTimeAsync(61_000)
    await flushPromises()

    expect(wrapper.text()).toContain('The review has not started after a minute.')
    wrapper.unmount()
  })
})
