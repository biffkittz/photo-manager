<script setup lang="ts">
/** One piece of evidence, as the models saw it (redacted by the workers), with a link to its source when there is one. */
import { computed } from 'vue'
import BaseSpinner from '@/components/BaseSpinner.vue'
import ErrorAlert from '@/components/ErrorAlert.vue'
import ModalDialog from '@/components/ModalDialog.vue'
import { useOpsEvidenceQuery } from '@/composables/useOperations'
import { formatDateTime } from '@/utils/format'
import { isTrustedLink, linkLabel } from './opsFormat'

const props = defineProps<{ reviewId: string | null; ordinal: number | null }>()
const open = defineModel<boolean>('open', { required: true })

const evidence = useOpsEvidenceQuery(
  () => (open.value ? props.reviewId : null),
  () => props.ordinal,
)
const title = computed(() =>
  evidence.data.value ? `${evidence.data.value.label}: ${evidence.data.value.title}` : 'Evidence',
)
</script>

<template>
  <ModalDialog v-model:open="open" :title="title">
    <BaseSpinner v-if="evidence.isPending.value" label="Loading evidence" />
    <ErrorAlert
      v-else-if="evidence.error.value"
      :message="evidence.error.value.message"
      retry-label="Retry"
      @retry="evidence.refetch()"
    />
    <div v-else-if="evidence.data.value" class="flex flex-col gap-3 text-sm">
      <p class="text-muted">
        {{ evidence.data.value.source }} · {{ evidence.data.value.status }} · collected
        {{ formatDateTime(evidence.data.value.collectedAt) }}. Personal data was replaced with
        placeholders such as [email] before any model saw it.
      </p>
      <pre
        class="max-h-[60vh] overflow-auto rounded border border-border bg-surface-muted p-3 text-xs break-words whitespace-pre-wrap"
        tabindex="0"
        aria-label="Evidence text"
        >{{ evidence.data.value.detail }}</pre>
      <a
        v-if="isTrustedLink(evidence.data.value.link)"
        :href="evidence.data.value.link"
        target="_blank"
        rel="noopener noreferrer"
        class="underline"
        >{{ linkLabel(evidence.data.value.link) }}</a
      >
    </div>
  </ModalDialog>
</template>
