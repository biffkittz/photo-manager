<script setup lang="ts">
/**
 * Accessible button with visual variants and a loading state. On touch screens it is at least 44px tall
 * (comfortable tap target).
 *
 * `disabled` is the native attribute: the action is unavailable. `loading` is not: a focused button that becomes
 * natively disabled drops its focus on the page body, which would throw a keyboard user who just pressed it back to
 * the top of the page. A loading button keeps its focus, says it is busy (aria-busy, aria-disabled) and ignores
 * clicks, Enter and Space until it is done, including a form's Enter-to-submit (which clicks the submit button).
 */
import { computed } from 'vue'
import BaseSpinner from './BaseSpinner.vue'

type Variant = 'primary' | 'secondary' | 'danger' | 'ghost'

const props = withDefaults(
  defineProps<{
    variant?: Variant
    type?: 'button' | 'submit' | 'reset'
    loading?: boolean
    disabled?: boolean
  }>(),
  { variant: 'secondary', type: 'button', loading: false, disabled: false },
)
const emit = defineEmits<{ click: [event: MouseEvent] }>()

const classes = computed(() => {
  const base =
    'inline-flex items-center justify-center gap-2 rounded-md px-3 py-2 text-sm font-medium transition-colors disabled:cursor-not-allowed disabled:opacity-60 aria-disabled:cursor-not-allowed aria-disabled:opacity-60 pointer-coarse:min-h-11'
  const variants: Record<Variant, string> = {
    primary: 'bg-brand text-on-brand hover:bg-brand-hover',
    secondary: 'border border-border bg-surface text-text hover:bg-surface-muted',
    danger: 'bg-danger text-on-danger hover:opacity-90',
    ghost: 'text-text hover:bg-surface-muted',
  }
  return `${base} ${variants[props.variant]}`
})

function onClick(event: MouseEvent): void {
  if (props.loading) {
    // Also cancels what the click would do natively: submitting the form, for a submit button.
    event.preventDefault()
    return
  }

  emit('click', event)
}
</script>

<template>
  <button
    :type="type"
    :class="classes"
    :disabled="disabled"
    :aria-disabled="loading || undefined"
    :aria-busy="loading || undefined"
    @click="onClick"
  >
    <BaseSpinner v-if="loading" size="sm" decorative />
    <slot />
  </button>
</template>
