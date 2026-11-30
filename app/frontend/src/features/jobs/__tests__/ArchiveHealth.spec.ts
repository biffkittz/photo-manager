import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import type { ArchiveHealth as Health } from '@/api/types'
import ArchiveHealth from '../ArchiveHealth.vue'

const healthy: Health = {
  photos: 0,
  checkedPhotos: 0,
  problems: 0,
  lastCheckedAt: null,
  allCheckedSince: null,
  cycleDays: 90,
  problemPhotos: [],
}

function mountWith(health: Partial<Health>) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/gallery/photos/:id', name: 'photo', component: { template: '<div />' } }],
  })
  return mount(ArchiveHealth, {
    props: { health: { ...healthy, ...health } },
    global: { plugins: [router] },
  })
}

describe('ArchiveHealth', () => {
  it('says what the check has covered while no problem is known', () => {
    expect(mountWith({}).text()).toContain('Nothing to check yet')
    expect(mountWith({ photos: 12 }).text()).toContain('Not checked yet')

    const partway = mountWith({ photos: 4210, checkedPhotos: 1312 }).text()
    expect(partway).toContain('No problems found')
    expect(partway).toContain('1,312 of 4,210 photos checked so far')
    expect(partway).toContain('each one is checked every 90 days')

    const done = mountWith({
      photos: 4210,
      checkedPhotos: 4210,
      allCheckedSince: '2026-09-01T11:05:00Z',
    }).text()
    expect(done).toContain('All originals intact')
    expect(done).toContain('Every original was read back and verified since')
  })

  it('lists each photo that failed with what went wrong, linked to the viewer', () => {
    const wrapper = mountWith({
      photos: 100,
      checkedPhotos: 100,
      problems: 51,
      problemPhotos: [
        {
          id: 'p9',
          fileName: 'beach.jpg',
          result: 'Changed',
          checkedAt: '2026-11-29T11:12:00Z',
          intactAt: '2026-09-01T11:05:00Z',
          canKeep: false,
        },
      ],
    })

    // Problems win over "all checked": nothing may look fine while something is wrong.
    expect(wrapper.text()).toContain('51 photos failed the archive check')
    expect(wrapper.text()).not.toContain('All originals intact')
    const item = wrapper.get('[aria-label="Photos that failed the archive check"] li')
    expect(item.get('a').attributes('href')).toBe('/gallery/photos/p9')
    expect(item.text()).toContain('not the file archived for this photo')
    expect(item.text()).toContain('last intact')
    expect(wrapper.text()).toContain('Showing the 1 most recently checked.')

    // A changed v2 file is another photo's: it can only be restored, never kept.
    expect(item.find('button').exists()).toBe(false)
  })

  it('offers to keep a replaced legacy file, which only the admin can know was replaced on purpose', async () => {
    const problem = {
      id: 'p3',
      fileName: 'old_scan.jpg',
      result: 'Changed' as const,
      checkedAt: '2026-11-29T11:12:00Z',
      intactAt: null,
      canKeep: true,
    }
    const wrapper = mountWith({
      photos: 1,
      checkedPhotos: 1,
      problems: 1,
      problemPhotos: [problem],
    })

    expect(wrapper.text()).toContain('If you replaced it yourself')
    await wrapper.get('button[aria-label="Keep the new file: old_scan.jpg"]').trigger('click')
    expect(wrapper.emitted('keep')).toEqual([[problem]])
  })
})
