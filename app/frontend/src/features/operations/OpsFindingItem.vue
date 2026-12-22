<script setup lang="ts">
/** One finding: severity, title, the model's hypothesis, the evidence it cites and what to do next (plain text). */
import type { OpsEvidence, OpsFinding } from '@/api/types'
import StatusBadge from '@/components/StatusBadge.vue'
import { agreementText, agreementTone, severityTone } from './opsFormat'

const props = defineProps<{ finding: OpsFinding; evidence: OpsEvidence[] }>()
const emit = defineEmits<{ evidence: [ordinal: number] }>()

function titleOf(ordinal: number): string {
  return props.evidence.find((e) => e.ordinal === ordinal)?.title ?? 'Evidence'
}
</script>

<template>
  <li class="flex flex-col gap-2 rounded-md border border-border bg-surface p-4 text-sm">
    <div class="flex flex-wrap items-center gap-2">
      <StatusBadge :tone="severityTone[finding.severity]" :text="finding.severity" />
      <span v-if="finding.component" class="text-xs text-muted">{{ finding.component }}</span>
      <span v-if="finding.agent === 'Claude'" class="text-xs text-muted">· added by Claude</span>
    </div>
    <h4 class="font-medium break-words">{{ finding.title }}</h4>
    <p class="break-words whitespace-pre-line">{{ finding.hypothesis }}</p>
    <div class="flex flex-wrap items-center gap-2">
      <span class="text-xs text-muted">Evidence:</span>
      <button
        v-for="ordinal in finding.evidence"
        :key="ordinal"
        type="button"
        class="rounded border border-border px-1.5 py-0.5 text-xs font-medium hover:bg-surface-muted pointer-coarse:min-h-11 pointer-coarse:px-3"
        :aria-label="`Show evidence E${ordinal}: ${titleOf(ordinal)}`"
        @click="emit('evidence', ordinal)"
      >
        E{{ ordinal }}
      </button>
    </div>
    <div v-if="finding.nextActions.length > 0">
      <p class="text-xs text-muted">Next:</p>
      <ul class="list-disc pl-5">
        <li v-for="(action, index) in finding.nextActions" :key="index" class="break-words">
          {{ action }}
        </li>
      </ul>
    </div>
    <p
      v-if="finding.agreement"
      class="flex flex-wrap items-start gap-2 border-t border-border pt-2"
    >
      <StatusBadge
        :tone="agreementTone[finding.agreement]"
        :text="agreementText[finding.agreement]"
      />
      <span class="min-w-0 break-words">{{ finding.agreementComment }}</span>
    </p>
  </li>
</template>
