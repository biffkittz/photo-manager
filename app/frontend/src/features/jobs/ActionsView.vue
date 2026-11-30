<script setup lang="ts">
/**
 * Admin maintenance page: library statistics, archive health, start long-running jobs (Temporal workflows), watch
 * progress.
 */
import { ref } from 'vue'
import { ApiError } from '@/api/http'
import type { ArchiveProblem, JobKind } from '@/api/types'
import BaseButton from '@/components/BaseButton.vue'
import BaseSpinner from '@/components/BaseSpinner.vue'
import ErrorAlert from '@/components/ErrorAlert.vue'
import ModalDialog from '@/components/ModalDialog.vue'
import PageHeader from '@/components/PageHeader.vue'
import {
  useArchiveHealthQuery,
  useCancelJob,
  useJobsQuery,
  useKeepArchivedFile,
  useOverviewQuery,
  useStartJob,
} from '@/composables/useJobs'
import { useNotificationsStore } from '@/stores/notifications'
import ArchiveHealth from './ArchiveHealth.vue'
import JobList from './JobList.vue'
import LibraryStats from './LibraryStats.vue'

const notifications = useNotificationsStore()
const jobs = useJobsQuery()
const overview = useOverviewQuery()
const archiveHealth = useArchiveHealthQuery({ refetchInterval: 30_000 })
const startJob = useStartJob()
const cancelJob = useCancelJob()
const keepArchivedFile = useKeepArchivedFile()

const actions: { kind: JobKind; title: string; description: string }[] = [
  {
    kind: 'ReindexArchive',
    title: 'Re-index archive',
    description:
      'Scan the Wasabi bucket and import photos added outside the app. Also runs nightly.',
  },
  {
    kind: 'BackfillRenditions',
    title: 'Generate missing thumbnails',
    description: 'Decrypt archived photos on the workers and create thumbnails and previews.',
  },
  {
    kind: 'BackfillDescriptions',
    title: 'Generate missing descriptions',
    description:
      'Ask Gemini to describe photos that have no description yet and name their files after the descriptions (uses Gemini API quota).',
  },
  {
    kind: 'CheckArchive',
    title: 'Check archive',
    description:
      'Read the next share of originals back from Wasabi and verify them, photos with problems first. Also runs nightly; at most three shares a day.',
  },
]

const pending = ref<(typeof actions)[number] | null>(null)
const confirmOpen = ref(false)
const cancelling = ref<string | null>(null)

// Re-index only: by default a scan never marks more than a safe share of the library missing (protecting
// against a broken bucket listing). After deliberately deleting many files, an admin can override that.
const forceSweep = ref(false)

function confirm(action: (typeof actions)[number]): void {
  pending.value = action
  forceSweep.value = false
  confirmOpen.value = true
}

async function start(): Promise<void> {
  if (!pending.value) return
  try {
    await startJob.mutateAsync({
      kind: pending.value.kind,
      force: pending.value.kind === 'ReindexArchive' && forceSweep.value,
    })
    notifications.notify('success', `${pending.value.title} started.`)
  } catch (e) {
    notifications.notify(
      'error',
      e instanceof ApiError ? e.message : 'The job could not be started.',
    )
  } finally {
    confirmOpen.value = false
  }
}

// Keeping a replaced legacy original: the admin confirms it was replaced on purpose.
const keepPending = ref<ArchiveProblem | null>(null)
const keepOpen = ref(false)

function confirmKeep(problem: ArchiveProblem): void {
  keepPending.value = problem
  keepOpen.value = true
}

async function keep(): Promise<void> {
  const problem = keepPending.value
  if (!problem) return
  try {
    await keepArchivedFile.mutateAsync(problem.id)
    notifications.notify('success', `Kept the new file of ${problem.fileName}.`)
  } catch (e) {
    notifications.notify(
      'error',
      e instanceof ApiError ? e.message : 'The new file could not be kept.',
    )
  } finally {
    keepOpen.value = false
  }
}

async function cancel(id: string): Promise<void> {
  cancelling.value = id
  try {
    await cancelJob.mutateAsync(id)
    notifications.notify('info', 'Cancellation requested.')
  } catch (e) {
    notifications.notify('error', e instanceof ApiError ? e.message : 'Cancellation failed.')
  } finally {
    cancelling.value = null
  }
}
</script>

<template>
  <section class="flex flex-col gap-8">
    <PageHeader title="Actions" />

    <div>
      <h2 class="mb-3 text-lg font-semibold">Library</h2>
      <LibraryStats v-if="overview.data.value" :overview="overview.data.value" />
      <BaseSpinner v-else-if="overview.isPending.value" label="Loading library statistics" />
    </div>

    <div>
      <h2 id="archive-health" tabindex="-1" class="mb-3 scroll-mt-4 text-lg font-semibold">
        Archive health
      </h2>
      <ArchiveHealth
        v-if="archiveHealth.data.value"
        :health="archiveHealth.data.value"
        @keep="confirmKeep"
      />
      <BaseSpinner v-else-if="archiveHealth.isPending.value" label="Loading archive health" />
      <ErrorAlert
        v-else-if="archiveHealth.error.value"
        :message="archiveHealth.error.value.message"
        retry-label="Retry"
        @retry="archiveHealth.refetch()"
      />
    </div>

    <div>
      <h2 class="mb-3 text-lg font-semibold">Maintenance</h2>
      <ul class="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
        <li
          v-for="action in actions"
          :key="action.kind"
          class="flex flex-col justify-between gap-3 rounded-md border border-border bg-surface p-4"
        >
          <div>
            <h3 class="font-medium">{{ action.title }}</h3>
            <p class="mt-1 text-sm text-muted">{{ action.description }}</p>
          </div>
          <BaseButton
            variant="primary"
            :aria-label="`Start: ${action.title}`"
            @click="confirm(action)"
            >Start</BaseButton
          >
        </li>
      </ul>
    </div>

    <div>
      <h2 class="mb-3 text-lg font-semibold">Recent jobs</h2>
      <BaseSpinner v-if="jobs.isPending.value" label="Loading jobs" />
      <ErrorAlert
        v-else-if="jobs.error.value"
        :message="jobs.error.value.message"
        retry-label="Retry"
        @retry="jobs.refetch()"
      />
      <p v-else-if="!jobs.data.value?.length" class="text-sm text-muted">No jobs have run yet.</p>
      <JobList v-else :jobs="jobs.data.value" :cancelling="cancelling" @cancel="cancel" />
    </div>

    <ModalDialog v-model:open="confirmOpen" :title="pending?.title ?? 'Start job'">
      <p class="text-sm">{{ pending?.description }}</p>
      <label v-if="pending?.kind === 'ReindexArchive'" class="mt-4 flex items-start gap-2 text-sm">
        <input v-model="forceSweep" type="checkbox" class="mt-1" />
        <span>
          Mark missing even if many
          <span class="block text-muted">
            Normally a scan refuses to mark more than about 10% of the library as missing, in case
            the bucket could not be read properly. Tick this only after deliberately deleting many
            files.
          </span>
        </span>
      </label>
      <template #footer>
        <BaseButton variant="ghost" @click="confirmOpen = false">Cancel</BaseButton>
        <BaseButton variant="primary" :loading="startJob.isPending.value" @click="start"
          >Start job</BaseButton
        >
      </template>
    </ModalDialog>

    <ModalDialog v-model:open="keepOpen" title="Keep the new file">
      <p class="text-sm">
        The archive file of <span class="font-medium break-all">{{ keepPending?.fileName }}</span>
        is not the one that was archived. Keep it only if you replaced it yourself, for example by
        re-uploading it with protect.ps1: from then on, the new file is what this photo's original
        must be.
      </p>
      <p class="mt-2 text-sm text-muted">
        If you did not replace it, cancel and restore an earlier version from the bucket instead
        (operations guide, “Archive health”). Its thumbnails are made again by the next “Generate
        missing thumbnails”.
      </p>
      <template #footer>
        <BaseButton variant="ghost" @click="keepOpen = false">Cancel</BaseButton>
        <BaseButton variant="primary" :loading="keepArchivedFile.isPending.value" @click="keep"
          >Keep the new file</BaseButton
        >
      </template>
    </ModalDialog>
  </section>
</template>
