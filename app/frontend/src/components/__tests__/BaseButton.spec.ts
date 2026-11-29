import { describe, expect, it, vi } from 'vitest'
import { mount } from '@vue/test-utils'
import { defineComponent, h } from 'vue'
import BaseButton from '../BaseButton.vue'

describe('BaseButton', () => {
  it('keeps its focus while loading, and ignores clicks and form submission until done', async () => {
    const onClick = vi.fn<(event: MouseEvent) => void>()
    const onSubmit = vi.fn<(event: Event) => void>((event) => event.preventDefault())
    const Form = defineComponent({
      props: { loading: Boolean },
      setup: (props) => () =>
        h('form', { onSubmit }, [
          h(BaseButton, { type: 'submit', loading: props.loading, onClick }, () => 'Save'),
        ]),
    })
    const wrapper = mount(Form, { props: { loading: false }, attachTo: document.body })
    const button = wrapper.get('button')
    button.element.focus()

    await wrapper.setProps({ loading: true })
    expect(button.attributes('disabled')).toBeUndefined()
    expect(button.attributes('aria-disabled')).toBe('true')
    expect(button.attributes('aria-busy')).toBe('true')
    expect(document.activeElement).toBe(button.element)
    button.element.click()
    expect(onClick).not.toHaveBeenCalled()
    expect(onSubmit).not.toHaveBeenCalled()

    await wrapper.setProps({ loading: false })
    expect(button.attributes('aria-disabled')).toBeUndefined()
    button.element.click()
    expect(onClick).toHaveBeenCalledOnce()
    expect(onSubmit).toHaveBeenCalledOnce()
    wrapper.unmount()
  })

  it('is natively disabled when the action is unavailable', () => {
    const onClick = vi.fn<(event: MouseEvent) => void>()
    const wrapper = mount(BaseButton, {
      props: { disabled: true, onClick },
      slots: { default: 'Go' },
    })

    expect(wrapper.get('button').attributes('disabled')).toBeDefined()
    wrapper.get('button').element.click()
    expect(onClick).not.toHaveBeenCalled()
  })
})
