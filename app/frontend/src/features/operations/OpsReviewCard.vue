<script setup lang="ts">
/**
 * One operations review as it happens: its stage, then Gemini's verdict and findings, Claude's second opinion (which
 * agrees or disagrees with each finding and may add its own), what it cost, and the timeline of what the workers did.
 * Everything a model wrote is plain text; evidence opens in a dialog.
 */
import { computed } from 'vue'
import type { OpsReviewDetail } from '@/api/types'
import BaseButton from '@/components/BaseButton.vue'
import StatusBadge from '@/components/StatusBadge.vue'
import { formatDateTime } from '@/utils/format'
import OpsFindingItem from './OpsFindingItem.vue'
import {
  formatCost,
  formatTokens,
  progressText,
  stageIndex,
  stages,
  verdictTone,
} from './opsFormat'

const props = defineProps<{ detail: OpsReviewDetail; askingSecondOpinion: boolean }>()
const emit = defineEmits<{ evidence: [ordinal: number]; secondOpinion: [] }>()

const review = computed(() => props.detail.review)
const running = computed(() => review.value.status === 'Running')
const current = computed(() => stageIndex(review.value.stage))
const gemini = computed(() => props.detail.findings.filter((f) => f.agent === 'Gemini'))
const claude = computed(() => props.detail.findings.filter((f) => f.agent === 'Claude'))
const canAskClaude = computed(
  () =>
    review.value.status === 'Completed' &&
    (review.value.secondOpinion === 'None' || review.value.secondOpinion === 'Failed'),
)
const drillOutcome = computed(() => {
  const r = review.value
  if (!r.drill || r.drillDetected === null) return null
  const claudeText =
    r.secondOpinionDrillDetected === null
      ? ''
      : r.secondOpinionDrillDetected
        ? ' Claude found it too.'
        : ' Claude did not.'
  return `${r.drillDetected ? 'Gemini found the drill' : 'Gemini missed the drill'} (${r.drill}).${claudeText}`
})
</script>

<template>
  <article class="flex flex-col gap-4 rounded-md border border-border bg-surface p-4">
    <header class="flex flex-wrap items-center justify-between gap-2">
      <div class="flex flex-wrap items-center gap-2">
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
        <span class="text-sm text-muted">
          Started {{ formatDateTime(review.startedAt) }} by {{ review.requestedBy }}
        </span>
      </div>
      <BaseButton v-if="canAskClaude" :loading="askingSecondOpinion" @click="emit('secondOpinion')"
        >Ask Claude for a second opinion</BaseButton
      >
    </header>

    <!-- Live progress: the steps, and a polite announcement of the current one. -->
    <ol v-if="running" class="flex flex-wrap gap-2 text-sm" aria-label="Progress">
      <li
        v-for="(step, index) in stages"
        :key="step.stage"
        class="rounded-full border px-3 py-1"
        :class="
          index < current
            ? 'border-success/40 text-success'
            : index === current
              ? 'border-brand bg-brand/10 font-medium'
              : 'border-border text-muted'
        "
        :aria-current="index === current ? 'step' : undefined"
      >
        {{ step.label }}
      </li>
    </ol>
    <p class="sr-only" aria-live="polite">{{ progressText(review) }}</p>

    <p v-if="review.summary" class="break-words whitespace-pre-line">{{ review.summary }}</p>
    <p v-if="drillOutcome" class="text-sm">{{ drillOutcome }}</p>

    <section v-if="gemini.length > 0" aria-label="Gemini's findings">
      <h3 class="mb-2 font-semibold">Findings</h3>
      <ul class="flex flex-col gap-3">
        <OpsFindingItem
          v-for="finding in gemini"
          :key="`g${finding.ordinal}`"
          :finding="finding"
          :evidence="detail.evidence"
          @evidence="emit('evidence', $event)"
        />
      </ul>
    </section>
    <p v-else-if="review.status === 'Completed'" class="text-sm text-muted">
      Gemini reported no findings.
    </p>
    <p v-if="detail.droppedFindings > 0" class="text-sm text-muted">
      {{ detail.droppedFindings }} more
      {{ detail.droppedFindings === 1 ? 'finding was' : 'findings were' }}
      left out: they cited no evidence this review collected.
    </p>

    <section
      v-if="review.secondOpinion !== 'None'"
      class="flex flex-col gap-2 border-t border-border pt-3"
      aria-label="Second opinion"
    >
      <h3 class="flex flex-wrap items-center gap-2 font-semibold">
        Second opinion
        <StatusBadge
          v-if="review.secondOpinionVerdict"
          :tone="verdictTone[review.secondOpinionVerdict]"
          :text="review.secondOpinionVerdict"
        />
        <StatusBadge v-else-if="review.secondOpinion === 'Running'" tone="info" text="Running" />
        <StatusBadge v-else-if="review.secondOpinion === 'Failed'" tone="danger" text="Failed" />
      </h3>
      <p class="text-sm text-muted">
        {{ detail.secondOpinionModel }}, asked
        {{
          detail.secondOpinionRequestedBy === 'automatic'
            ? 'automatically (Gemini reported a warning or worse)'
            : `by ${detail.secondOpinionRequestedBy}`
        }}.
      </p>
      <p v-if="detail.secondOpinionSummary" class="break-words whitespace-pre-line">
        {{ detail.secondOpinionSummary }}
      </p>
      <ul v-if="claude.length > 0" class="flex flex-col gap-3">
        <OpsFindingItem
          v-for="finding in claude"
          :key="`c${finding.ordinal}`"
          :finding="finding"
          :evidence="detail.evidence"
          @evidence="emit('evidence', $event)"
        />
      </ul>
    </section>

    <details class="text-sm">
      <summary class="cursor-pointer text-muted pointer-coarse:py-2">
        Timeline, evidence and cost
      </summary>
      <div class="mt-3 flex flex-col gap-3">
        <p class="text-muted">
          {{ detail.model }}: {{ detail.toolRounds }} tool
          {{ detail.toolRounds === 1 ? 'round' : 'rounds' }},
          {{ formatTokens(detail.inputTokens) }} in, {{ formatTokens(detail.outputTokens) }} out,
          about {{ formatCost(detail.geminiCostUsd) }}.
          <template v-if="detail.secondOpinionModel">
            {{ detail.secondOpinionModel }}: {{ formatTokens(detail.secondOpinionInputTokens) }} in,
            {{ formatTokens(detail.secondOpinionOutputTokens) }} out, about
            {{ formatCost(detail.secondOpinionCostUsd) }}.
          </template>
        </p>
        <ol class="flex flex-col gap-1" aria-label="Timeline">
          <li v-for="event in detail.events" :key="event.id" class="flex gap-2">
            <time class="shrink-0 text-muted tabular-nums" :datetime="event.at">{{
              new Date(event.at).toLocaleTimeString()
            }}</time>
            <span
              class="min-w-0 break-words"
              :class="{ 'text-danger': event.kind === 'Problem' }"
              >{{ event.message }}</span
            >
          </li>
        </ol>
        <ul v-if="detail.evidence.length > 0" class="flex flex-wrap gap-2" aria-label="Evidence">
          <li v-for="item in detail.evidence" :key="item.ordinal">
            <button
              type="button"
              class="rounded border px-2 py-1 text-xs hover:bg-surface-muted pointer-coarse:min-h-11"
              :class="item.status === 'Ok' ? 'border-border' : 'border-warning/60 text-warning'"
              :aria-label="`Show evidence ${item.label}: ${item.title}`"
              @click="emit('evidence', item.ordinal)"
            >
              {{ item.label }} · {{ item.source }}
            </button>
          </li>
        </ul>
      </div>
    </details>
  </article>
</template>
