<script setup lang="ts">
/**
 * Tells admins on every page that the archive health check found originals with a problem, until they pass again
 * (the Actions page lists them, so the banner is not shown there). Members never see it, and never ask for it.
 */
import { computed } from 'vue'
import { storeToRefs } from 'pinia'
import { useRoute } from 'vue-router'
import { useArchiveHealthQuery } from '@/composables/useJobs'
import { useAuthStore } from '@/stores/auth'
import { formatPhotoCount } from '@/utils/format'

const { isAdmin } = storeToRefs(useAuthStore())
const route = useRoute()
const health = useArchiveHealthQuery({ enabled: isAdmin })
const problems = computed(() => (isAdmin.value ? (health.data.value?.problems ?? 0) : 0))
</script>

<template>
  <div
    v-if="problems > 0 && route.name !== 'actions'"
    class="border-b border-danger/40 bg-danger/10"
    role="region"
    aria-label="Archive health"
  >
    <p class="mx-auto max-w-7xl px-4 py-2 text-sm">
      The archive check found a problem with {{ formatPhotoCount(problems) }}.
      <RouterLink
        :to="{ name: 'actions', hash: '#archive-health' }"
        class="font-medium underline pointer-coarse:inline-block pointer-coarse:py-2"
        >See Archive health</RouterLink
      >
    </p>
  </div>
</template>
