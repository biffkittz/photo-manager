<script setup lang="ts">
/**
 * Operations (admins): AI reviews of the site's operational health (docs/adr/0016-operations-agent.md). A review takes a
 * snapshot of fixed, read-only queries (requests, exceptions, restarts, metrics, deployments, failed workflows, jobs),
 * lets Gemini dig further with read-only tools, and reports findings that must cite the evidence; when Gemini reports a
 * warning or worse, Claude gives a second opinion. Fault drills test whether the agent finds an injected problem. The
 * page follows a running review by polling.
 */
import { computed, onScopeDispose, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ApiError } from '@/api/http'
import BaseButton from '@/components/BaseButton.vue'
import BaseSpinner from '@/components/BaseSpinner.vue'
import ErrorAlert from '@/components/ErrorAlert.vue'
import ModalDialog from '@/components/ModalDialog.vue'
import PageHeader from '@/components/PageHeader.vue'
import {
  isBusy,
  MAX_START_WAIT_ATTEMPTS,
  useOpsDrillsQuery,
  useOpsOverviewQuery,
  useOpsReviewQuery,
  useOpsReviewsQuery,
  useStartOpsReview,
  useStartSecondOpinion,
} from '@/composables/useOperations'
import { useNotificationsStore } from '@/stores/notifications'
import OpsDrillPanel from './OpsDrillPanel.vue'
import OpsEvidenceDialog from './OpsEvidenceDialog.vue'
import OpsHistory from './OpsHistory.vue'
import OpsReviewCard from './OpsReviewCard.vue'
import OpsTiles from './OpsTiles.vue'

const route = useRoute()
const router = useRouter()
const notifications = useNotificationsStore()
const overview = useOpsOverviewQuery()
const reviews = useOpsReviewsQuery()
const drills = useOpsDrillsQuery()
const startReview = useStartOpsReview()
const startSecondOpinion = useStartSecondOpinion()

const UUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const START_WAIT_MS = 60_000

// The review shown: the one in the URL (?review=), else the latest.
const selectedId = computed(() => {
  const fromUrl = route.query.review
  return typeof fromUrl === 'string' && UUID_PATTERN.test(fromUrl)
    ? fromUrl
    : (overview.data.value?.latest?.id ?? null)
})

// A review just started from this page is recorded by the worker a moment later; poll 404 only for that review
// during a 60-second grace window so stale URLs and real API errors surface immediately.
const startedReviewId = ref<string | null>(null)
const startTimedOut = ref(false)
let startTimer: ReturnType<typeof setTimeout> | null = null

function clearStartWait(): void {
  startedReviewId.value = null
  startTimedOut.value = false
  if (startTimer !== null) {
    clearTimeout(startTimer)
    startTimer = null
  }
}

onScopeDispose(clearStartWait)

const isWaitingForStart = computed(
  () => startedReviewId.value !== null && selectedId.value === startedReviewId.value,
)
const review = useOpsReviewQuery(selectedId, isWaitingForStart)

const is404 = computed(
  () => review.error.value instanceof ApiError && review.error.value.status === 404,
)
const notStarted = computed(
  () =>
    isWaitingForStart.value &&
    is404.value &&
    (startTimedOut.value || review.errorUpdateCount.value >= MAX_START_WAIT_ATTEMPTS),
)
const waitingForStart = computed(
  () => isWaitingForStart.value && !notStarted.value && (review.isPending.value || is404.value),
)
watch(
  () => review.data.value,
  (data) => {
    if (data) clearStartWait()
  },
)

// Keep the lists in step when the shown review moves on.
watch(
  () => [review.data.value?.review.status, review.data.value?.review.secondOpinion],
  () => {
    void overview.refetch()
    void reviews.refetch()
  },
)

const confirmOpen = ref(false)
const running = computed(() => isBusy(overview.data.value?.latest))
const usage = computed(() => {
  const o = overview.data.value
  return o
    ? `${o.reviewsLast24Hours} of ${o.maxReviewsPerDay} reviews used in the last 24 hours.`
    : ''
})

async function start(): Promise<void> {
  try {
    const started = await startReview.mutateAsync()
    clearStartWait()
    startedReviewId.value = started.id
    startTimer = setTimeout(() => {
      startTimedOut.value = true
    }, START_WAIT_MS)
    await router.replace({ query: { review: started.id } })
    notifications.notify('success', 'Review started.')
  } catch (e) {
    notifications.notify(
      'error',
      e instanceof ApiError ? e.message : 'The review could not be started.',
    )
  } finally {
    confirmOpen.value = false
  }
}

async function askClaude(): Promise<void> {
  if (!selectedId.value) return
  try {
    await startSecondOpinion.mutateAsync(selectedId.value)
    notifications.notify('success', 'Claude is giving a second opinion.')
  } catch (e) {
    notifications.notify(
      'error',
      e instanceof ApiError ? e.message : 'The second opinion could not be started.',
    )
  }
}

function select(id: string): void {
  void router.replace({ query: { review: id } })
}

const evidenceOpen = ref(false)
const evidenceOrdinal = ref<number | null>(null)
function showEvidence(ordinal: number): void {
  evidenceOrdinal.value = ordinal
  evidenceOpen.value = true
}
</script>

<template>
  <section class="flex flex-col gap-8">
    <PageHeader title="Operations">
      <template #details>
        AI reviews of the site's health: Gemini reviews, and Claude gives a second opinion when
        something looks wrong.
      </template>
      <template #actions>
        <BaseButton
          v-if="overview.data.value?.enabled"
          variant="primary"
          :loading="startReview.isPending.value || running"
          @click="confirmOpen = true"
          >{{ running ? 'Review running' : 'Run review' }}</BaseButton
        >
      </template>
    </PageHeader>

    <BaseSpinner v-if="overview.isPending.value" label="Loading operations" />
    <ErrorAlert
      v-else-if="overview.error.value"
      :message="overview.error.value.message"
      retry-label="Retry"
      @retry="overview.refetch()"
    />
    <template v-else-if="overview.data.value">
      <div
        v-if="!overview.data.value.enabled"
        class="rounded-md border border-border bg-surface p-4 text-sm"
      >
        <p class="font-medium">The operations agent is not set up</p>
        <p class="mt-1">
          It needs its Gemini and Anthropic keys in the worker's Key Vault, read access to Azure,
          and <code>ops_enabled</code> in Terraform. See “Operations agent” in docs/operations.md.
        </p>
      </div>
      <p v-else class="-mt-4 text-sm text-muted">{{ usage }}</p>

      <div>
        <h2 class="mb-3 text-lg font-semibold">Health</h2>
        <OpsTiles :signals="overview.data.value.signals" :at="overview.data.value.signalsAt" />
      </div>

      <div>
        <h2 class="mb-3 text-lg font-semibold">Review</h2>
        <p v-if="!selectedId" class="text-sm text-muted">No review has run yet.</p>
        <OpsReviewCard
          v-else-if="review.data.value"
          :detail="review.data.value"
          :asking-second-opinion="startSecondOpinion.isPending.value"
          @evidence="showEvidence"
          @second-opinion="askClaude"
        />
        <div
          v-else-if="notStarted"
          class="rounded-md border border-warning/60 bg-warning/10 p-4 text-sm"
          role="status"
        >
          The review has not started after a minute. Check that a worker is running with the
          operations agent enabled (docs/operations.md).
        </div>
        <BaseSpinner v-else-if="waitingForStart" label="Waiting for the review to start" />
        <BaseSpinner v-else-if="review.isPending.value" label="Loading review" />
        <ErrorAlert
          v-else-if="review.error.value"
          :message="is404 ? 'Review not found.' : review.error.value.message"
          retry-label="Retry"
          @retry="review.refetch()"
        />
      </div>

      <div>
        <h2 id="drills" tabindex="-1" class="mb-3 scroll-mt-4 text-lg font-semibold">
          Fault drills
        </h2>
        <OpsDrillPanel
          v-if="drills.data.value"
          :drills="drills.data.value"
          :scoreboard="overview.data.value.scoreboard"
        />
        <BaseSpinner v-else-if="drills.isPending.value" label="Loading drills" />
        <ErrorAlert
          v-else-if="drills.error.value"
          :message="drills.error.value.message"
          retry-label="Retry"
          @retry="drills.refetch()"
        />
      </div>

      <div>
        <h2 class="mb-3 text-lg font-semibold">History</h2>
        <OpsHistory
          v-if="reviews.data.value"
          :reviews="reviews.data.value"
          :selected="selectedId"
          @select="select"
        />
        <BaseSpinner v-else-if="reviews.isPending.value" label="Loading reviews" />
        <ErrorAlert
          v-else-if="reviews.error.value"
          :message="reviews.error.value.message"
          retry-label="Retry"
          @retry="reviews.refetch()"
        />
      </div>
    </template>

    <ModalDialog v-model:open="confirmOpen" title="Run a review">
      <p class="text-sm">
        Gemini reads the last day's telemetry (requests, exceptions, restarts, metrics, deployments,
        failed workflows and jobs), may query more, and reports what needs attention. If it finds a
        warning or worse, Claude gives a second opinion.
      </p>
      <p class="mt-2 text-sm text-muted">
        Logs are stripped of email addresses, IP addresses and file names before they are sent to
        Google and Anthropic. A review usually costs well under $0.50, at most about $1.50.
      </p>
      <template #footer>
        <BaseButton variant="ghost" @click="confirmOpen = false">Cancel</BaseButton>
        <BaseButton variant="primary" :loading="startReview.isPending.value" @click="start"
          >Run review</BaseButton
        >
      </template>
    </ModalDialog>

    <OpsEvidenceDialog
      v-model:open="evidenceOpen"
      :review-id="selectedId"
      :ordinal="evidenceOrdinal"
    />
  </section>
</template>
