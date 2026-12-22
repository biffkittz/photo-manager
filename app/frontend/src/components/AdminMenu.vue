<script setup lang="ts">
/**
 * The admin pages on a phone: one "Admin" button that opens a short list of links (Actions, Operations, People), since
 * six links do not fit a 360px screen. A disclosure (button + links), not an ARIA menu: Tab moves through the links.
 * It closes on Escape (focus returns to the button), on a click elsewhere, and when a page opens.
 */
import { computed, onBeforeUnmount, onMounted, ref, useId, watch } from 'vue'
import { useRoute } from 'vue-router'

const props = defineProps<{ links: { to: string; label: string }[]; linkClass: string }>()

const route = useRoute()
const open = ref(false)
const listId = useId()
const root = ref<HTMLElement | null>(null)
const button = ref<HTMLButtonElement | null>(null)

const current = computed(() =>
  props.links.some((l) => route.path === l.to || route.path.startsWith(`${l.to}/`)),
)

watch(
  () => route.fullPath,
  () => (open.value = false),
)

function onKeydown(event: KeyboardEvent): void {
  if (event.key === 'Escape' && open.value) {
    open.value = false
    button.value?.focus()
  }
}

function onPointerDown(event: PointerEvent): void {
  if (open.value && root.value && !root.value.contains(event.target as Node)) open.value = false
}

onMounted(() => document.addEventListener('pointerdown', onPointerDown))
onBeforeUnmount(() => document.removeEventListener('pointerdown', onPointerDown))
</script>

<template>
  <div ref="root" class="relative" @keydown="onKeydown">
    <button
      ref="button"
      type="button"
      :class="[linkClass, 'w-full', current ? 'bg-surface-muted text-text' : 'text-muted']"
      :aria-expanded="open"
      :aria-controls="listId"
      @click="open = !open"
    >
      Admin<span aria-hidden="true"> ▾</span>
    </button>
    <ul
      v-show="open"
      :id="listId"
      class="absolute right-0 z-40 mt-1 flex min-w-40 flex-col gap-1 rounded-md border border-border bg-surface p-1 shadow-lg"
    >
      <li v-for="link in links" :key="link.to">
        <RouterLink
          :to="link.to"
          :class="[
            linkClass,
            'text-left',
            route.path === link.to || route.path.startsWith(`${link.to}/`)
              ? 'bg-surface-muted text-text'
              : 'text-muted',
          ]"
          >{{ link.label }}</RouterLink
        >
      </li>
    </ul>
  </div>
</template>
