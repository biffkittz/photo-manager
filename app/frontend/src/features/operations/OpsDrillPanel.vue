<script setup lang="ts">
/**
 * Fault drills: inject a fault into the canary (never a path the family uses) to test whether the agent finds it. The
 * agent is not told; each review that runs during a drill is scored afterwards. A drill ends by itself.
 */
import { computed, onBeforeUnmount, ref, useId, watch } from 'vue'
import { ApiError } from '@/api/http'
import type { FaultScenario, OpsDrills, OpsScoreboard } from '@/api/types'
import BaseButton from '@/components/BaseButton.vue'
import StatusBadge from '@/components/StatusBadge.vue'
import { useStartDrill, useStopDrill } from '@/composables/useOperations'
import { useNotificationsStore } from '@/stores/notifications'
import { formatDateTime } from '@/utils/format'
import { minutesUntil } from './opsFormat'

const props = defineProps<{ drills: OpsDrills; scoreboard: OpsScoreboard }>()

const notifications = useNotificationsStore()
const startDrill = useStartDrill()
const stopDrill = useStopDrill()
const scenario = ref<FaultScenario>(props.drills.scenarios[0]?.scenario ?? 'CanaryErrors')
const minutes = ref(props.drills.defaultMinutes)
const minutesId = useId()
const groupName = useId()

// "ends in 12 min" stays current while the page is open.
const now = ref(Date.now())
const timer = setInterval(() => (now.value = Date.now()), 30_000)
onBeforeUnmount(() => clearInterval(timer))
watch(
  () => props.drills.defaultMinutes,
  (value) => (minutes.value = value),
)

const active = computed(() => props.drills.active)

async function start(): Promise<void> {
  try {
    await startDrill.mutateAsync({ scenario: scenario.value, minutes: minutes.value })
    notifications.notify(
      'success',
      'Drill started. Telemetry takes about five minutes to arrive; run a review after that.',
    )
  } catch (e) {
    notifications.notify(
      'error',
      e instanceof ApiError ? e.message : 'The drill could not be started.',
    )
  }
}

async function stop(): Promise<void> {
  if (!active.value) return
  try {
    await stopDrill.mutateAsync(active.value.id)
    notifications.notify('info', 'Drill stopped.')
  } catch (e) {
    notifications.notify(
      'error',
      e instanceof ApiError ? e.message : 'The drill could not be stopped.',
    )
  }
}
</script>

<template>
  <div class="flex flex-col gap-4">
    <p class="text-sm text-muted">
      A drill makes the canary misbehave: the endpoint the workers call every minute, or the canary
      workflow. Nothing the family uses is touched. The agent is not told; each review that runs
      during a drill is scored on whether it found the problem.
    </p>

    <div
      v-if="active"
      class="flex flex-wrap items-center justify-between gap-3 rounded-md border border-warning/60 bg-warning/10 p-4"
      role="status"
    >
      <div>
        <p class="font-medium">Drill running: {{ active.title }}</p>
        <p class="text-sm">
          Started {{ formatDateTime(active.startedAt) }} by {{ active.startedBy }}; ends
          {{ minutesUntil(active.endsAt, now) }}.
        </p>
      </div>
      <BaseButton variant="danger" :loading="stopDrill.isPending.value" @click="stop"
        >Stop drill</BaseButton
      >
    </div>

    <form v-else class="flex flex-col gap-3" @submit.prevent="start">
      <fieldset class="flex flex-col gap-2">
        <legend class="mb-1 text-sm font-medium">Fault</legend>
        <label
          v-for="option in drills.scenarios"
          :key="option.scenario"
          class="flex items-start gap-2 rounded-md border border-border bg-surface p-3 text-sm pointer-coarse:min-h-11"
        >
          <input
            v-model="scenario"
            type="radio"
            :name="groupName"
            :value="option.scenario"
            class="mt-1"
          />
          <span>
            <span class="font-medium">{{ option.title }}</span>
            <span class="block text-muted">{{ option.description }}</span>
          </span>
        </label>
      </fieldset>
      <div class="flex flex-wrap items-end gap-3">
        <label :for="minutesId" class="flex flex-col gap-1 text-sm">
          Minutes
          <input
            :id="minutesId"
            v-model.number="minutes"
            type="number"
            :min="drills.minMinutes"
            :max="drills.maxMinutes"
            required
            class="w-24 rounded-md border border-border bg-surface px-2 py-1 pointer-coarse:text-base"
          />
        </label>
        <BaseButton type="submit" variant="primary" :loading="startDrill.isPending.value"
          >Start drill</BaseButton
        >
      </div>
    </form>

    <div class="text-sm">
      <h3 class="mb-1 font-medium">Score</h3>
      <p v-if="scoreboard.reviews === 0" class="text-muted">
        No review has run during a drill yet.
      </p>
      <ul v-else class="flex flex-col gap-1">
        <li>Gemini found {{ scoreboard.detectedByGemini }} of {{ scoreboard.reviews }} drills.</li>
        <li v-if="scoreboard.secondOpinions > 0">
          Claude found {{ scoreboard.detectedByClaude }} of {{ scoreboard.secondOpinions }} it
          reviewed.
        </li>
      </ul>
      <p v-if="scoreboard.quietReviews > 0" class="mt-1 text-muted">
        Without a drill, {{ scoreboard.quietWarnings }} of {{ scoreboard.quietReviews }} reviews
        reported a problem (real ones, or false alarms).
      </p>
    </div>

    <ul
      v-if="drills.recent.length > 0"
      class="flex flex-col gap-1 text-sm"
      aria-label="Recent drills"
    >
      <li v-for="drill in drills.recent" :key="drill.id" class="flex flex-wrap items-center gap-2">
        <StatusBadge
          :tone="drill.active ? 'warning' : 'neutral'"
          :text="drill.active ? 'Running' : 'Ended'"
        />
        <span
          >{{ drill.title }}, {{ formatDateTime(drill.startedAt) }} by {{ drill.startedBy }}</span
        >
      </li>
    </ul>
  </div>
</template>
