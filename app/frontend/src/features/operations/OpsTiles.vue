<script setup lang="ts">
/**
 * Health tiles: figures the workers computed from the latest review's snapshot with fixed thresholds (never a model's
 * opinion), so they stay right even when a model is wrong or unavailable.
 */
import type { OpsSignal } from '@/api/types'
import { formatDateTime } from '@/utils/format'
import { signalTone } from './opsFormat'

defineProps<{ signals: OpsSignal[]; at: string | null }>()

const tones = {
  success: 'border-success/40',
  warning: 'border-warning/60 bg-warning/10',
  danger: 'border-danger/50 bg-danger/10',
  neutral: 'border-border',
  info: 'border-border',
} as const

const levelText = {
  Ok: 'normal',
  Warning: 'warning',
  Critical: 'critical',
  Unknown: 'unknown',
} as const
</script>

<template>
  <div>
    <p v-if="signals.length === 0" class="text-sm text-muted">
      No figures yet: they are collected by the first review.
    </p>
    <template v-else>
      <ul class="grid grid-cols-2 gap-3 sm:grid-cols-3 xl:grid-cols-5" aria-label="Health figures">
        <li
          v-for="signal in signals"
          :key="signal.key"
          class="flex min-w-0 flex-col gap-1 rounded-md border bg-surface p-3"
          :class="tones[signalTone[signal.level]]"
          :title="signal.detail ?? undefined"
        >
          <span class="text-xs text-muted">{{ signal.label }}</span>
          <span class="text-lg font-semibold break-words">{{ signal.value }}</span>
          <span
            class="text-xs font-medium"
            :class="{
              'text-success': signal.level === 'Ok',
              'text-warning': signal.level === 'Warning',
              'text-danger': signal.level === 'Critical',
              'text-muted': signal.level === 'Unknown',
            }"
            >{{ levelText[signal.level] }}</span
          >
        </li>
      </ul>
      <p v-if="at" class="mt-2 text-xs text-muted">
        Collected {{ formatDateTime(at) }} by the latest review, with fixed thresholds.
      </p>
    </template>
  </div>
</template>
