import { describe, expect, it } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import AdminMenu from '../AdminMenu.vue'

const links = [
  { to: '/actions', label: 'Actions' },
  { to: '/operations', label: 'Operations' },
  { to: '/people', label: 'People' },
]

async function mountAt(path: string) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: ['/', '/actions', '/operations', '/people'].map((p) => ({
      path: p,
      component: { template: '<div />' },
    })),
  })
  await router.push(path)
  const wrapper = mount(AdminMenu, {
    props: { links, linkClass: 'link' },
    global: { plugins: [router] },
    attachTo: document.body,
  })
  return { wrapper, router }
}

describe('AdminMenu', () => {
  it('opens and closes the admin links from one button', async () => {
    const { wrapper } = await mountAt('/')
    const button = wrapper.get('button')
    expect(button.attributes('aria-expanded')).toBe('false')
    expect(wrapper.get('ul').isVisible()).toBe(false)

    await button.trigger('click')

    expect(button.attributes('aria-expanded')).toBe('true')
    expect(wrapper.get('ul').attributes('id')).toBe(button.attributes('aria-controls'))
    expect(wrapper.findAll('a').map((a) => a.text())).toEqual(['Actions', 'Operations', 'People'])
    wrapper.unmount()
  })

  it('closes on Escape and gives focus back to the button', async () => {
    const { wrapper } = await mountAt('/')
    await wrapper.get('button').trigger('click')

    await wrapper.get('ul').trigger('keydown', { key: 'Escape' })

    expect(wrapper.get('button').attributes('aria-expanded')).toBe('false')
    expect(document.activeElement).toBe(wrapper.get('button').element)
    wrapper.unmount()
  })

  it('closes when a page opens, and is highlighted on an admin page', async () => {
    const { wrapper, router } = await mountAt('/')
    expect(wrapper.get('button').classes()).toContain('text-muted')
    await wrapper.get('button').trigger('click')

    await router.push('/operations')
    await flushPromises()

    expect(wrapper.get('button').attributes('aria-expanded')).toBe('false')
    expect(wrapper.get('button').classes()).toContain('bg-surface-muted')
    wrapper.unmount()
  })
})
