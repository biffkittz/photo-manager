<script setup lang="ts">
/**
 * Archive health (Actions page): what the archive health check has found. Every night the workers read a share of
 * the originals back from Wasabi, decrypt them and compare them with what was archived, so each original is checked
 * once per pass (`cycleDays`). Photos whose latest check failed are listed with what went wrong; they are checked
 * again every night and leave the list once they pass. A replaced legacy file can be kept instead (`keep`), when an
 * admin replaced it on purpose.
 */
import { computed } from 'vue'
import type { ArchiveHealth, ArchiveProblem } from '@/api/types'
import BaseButton from '@/components/BaseButton.vue'
import { formatDate, formatDateTime, formatPhotoCount } from '@/utils/format'

const props = defineProps<{ health: ArchiveHealth }>()
const emit = defineEmits<{ keep: [problem: ArchiveProblem] }>()

const explanations: Record<ArchiveProblem['result'], string> = {
  Missing: 'The file is not in the archive.',
  Unreadable:
    'The file could not be decrypted: it is damaged, or it was encrypted with a different password.',
  Changed: 'The file decrypts, but it is not the file archived for this photo.',
}

function explain(problem: ArchiveProblem): string {
  return problem.canKeep
    ? 'The file decrypts, but it is no longer the photo that was archived. If you replaced it yourself (with protect.ps1, for example), keep the new file; otherwise restore an earlier version.'
    : explanations[problem.result]
}

const status = computed<{ tone: 'danger' | 'success' | 'neutral'; title: string; detail: string }>(
  () => {
    const h = props.health
    if (h.problems > 0) {
      return {
        tone: 'danger',
        title: `${formatPhotoCount(h.problems)} failed the archive check`,
        detail:
          'Their originals in the archive are missing, damaged or changed, so downloading one fails or gives a different file. Thumbnails and previews still work.',
      }
    }
    if (h.photos === 0) {
      return {
        tone: 'neutral',
        title: 'Nothing to check yet',
        detail: 'No photos are archived yet.',
      }
    }
    if (h.checkedPhotos === 0) {
      return {
        tone: 'neutral',
        title: 'Not checked yet',
        detail: 'The first check runs tonight, or start one below.',
      }
    }
    if (h.allCheckedSince) {
      return {
        tone: 'success',
        title: 'All originals intact',
        detail: `Every original was read back and verified since ${formatDate(h.allCheckedSince)}.`,
      }
    }
    return {
      tone: 'success',
      title: 'No problems found',
      detail: `${h.checkedPhotos.toLocaleString()} of ${formatPhotoCount(h.photos)} checked so far; the rest follow a share each night.`,
    }
  },
)

const tones = {
  danger: 'border-danger/40 bg-danger/10',
  success: 'border-success/40 bg-success/10',
  neutral: 'border-border bg-surface',
} as const
</script>

<template>
  <div class="flex flex-col gap-3">
    <div class="rounded-md border p-4" :class="tones[status.tone]">
      <p class="font-medium">{{ status.title }}</p>
      <p class="mt-1 text-sm">{{ status.detail }}</p>
      <p class="mt-2 text-sm text-muted">
        Every night a share of the originals is read back from the archive, decrypted and compared
        with what was archived, so each one is checked every {{ health.cycleDays }} days.
        <template v-if="health.lastCheckedAt"
          >Last check: {{ formatDateTime(health.lastCheckedAt) }}.</template
        >
      </p>
    </div>

    <template v-if="health.problemPhotos.length > 0">
      <ul class="flex flex-col gap-2" aria-label="Photos that failed the archive check">
        <li
          v-for="problem in health.problemPhotos"
          :key="problem.id"
          class="flex flex-col gap-1 rounded-md border border-border bg-surface p-3 text-sm"
        >
          <RouterLink
            :to="{ name: 'photo', params: { id: problem.id } }"
            class="font-medium break-all underline"
            >{{ problem.fileName }}</RouterLink
          >
          <p>{{ explain(problem) }}</p>
          <p class="text-muted">
            Checked {{ formatDateTime(problem.checkedAt) }} ·
            {{
              problem.intactAt
                ? `last intact ${formatDate(problem.intactAt)}`
                : 'not found intact by any check'
            }}
          </p>
          <div v-if="problem.canKeep">
            <BaseButton
              :aria-label="`Keep the new file: ${problem.fileName}`"
              @click="emit('keep', problem)"
              >Keep the new file</BaseButton
            >
          </div>
        </li>
      </ul>
      <p v-if="health.problems > health.problemPhotos.length" class="text-sm text-muted">
        Showing the {{ health.problemPhotos.length }} most recently checked.
      </p>
      <p class="text-sm text-muted">
        The archive bucket keeps earlier versions of every file, so an intact earlier version can
        usually be restored; the operations guide (“Archive health”) explains how. Problem photos
        are checked again every night and leave this list once they pass.
      </p>
    </template>
  </div>
</template>
