<script setup lang="ts">
/** Past reviews, newest first; choosing one shows it above. Each is one button whose details wrap on narrow screens. */
import type { OpsReviewSummary } from '@/api/types'
import StatusBadge from '@/components/StatusBadge.vue'
import { formatDateTime } from '@/utils/format'
import { formatCost, progressText, verdictTone } from './opsFormat'

defineProps<{ reviews: OpsReviewSummary[]; selected: string | null }>()
const emit = defineEmits<{ select: [id: string] }>()

function drillText(review: OpsReviewSummary): string {
  if (!review.drill) return ''
  if (review.drillDetected === null) return 'drill'
  return review.drillDetected ? 'drill found' : 'drill missed'
}
</script>

<template>
  <p v-if="reviews.length === 0" class="text-sm text-muted">No reviews yet.</p>
  <ul v-else class="flex flex-col gap-2" aria-label="Reviews">
    <li v-for="review in reviews" :key="review.id">
      <button
        type="button"
        class="flex w-full flex-wrap items-center gap-x-3 gap-y-1 rounded-md border p-3 text-left text-sm hover:bg-surface-muted"
        :class="review.id === selected ? 'border-brand' : 'border-border bg-surface'"
        :aria-current="review.id === selected ? 'true' : undefined"
        @click="emit('select', review.id)"
      >
        <StatusBadge
          v-if="review.verdict"
          :tone="verdictTone[review.verdict]"
          :text="review.verdict"
        />
        <StatusBadge
          v-else
          :tone="review.status === 'Failed' ? 'danger' : 'info'"
          :text="progressText(review)"
        />
        <span class="tabular-nums">{{ formatDateTime(review.startedAt) }}</span>
        <span class="text-muted">by {{ review.requestedBy }}</span>
        <span class="text-muted"
          >{{ review.findings }} {{ review.findings === 1 ? 'finding' : 'findings' }}</span
        >
        <span v-if="review.drill" class="text-muted">· {{ drillText(review) }}</span>
        <span v-if="review.secondOpinion === 'Completed'" class="text-muted">· second opinion</span>
        <span class="ml-auto text-muted">{{ formatCost(review.costUsd) }}</span>
      </button>
    </li>
  </ul>
</template>
