import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { computed, type MaybeRefOrGetter, toValue } from 'vue'
import { api } from '@/api/endpoints'
import type { JobKind } from '@/api/types'

const jobKeys = {
  list: ['jobs'] as const,
  overview: ['jobs', 'overview'] as const,
  archiveHealth: ['jobs', 'archive-health'] as const,
}

export function useJobsQuery() {
  return useQuery({
    queryKey: jobKeys.list,
    queryFn: ({ signal }) => api.jobs(signal),
    // Refresh while anything is running so progress updates without a manual reload.
    refetchInterval: (query) =>
      query.state.data?.some((j) => j.status === 'Running' || j.status === 'Queued') ? 4000 : false,
  })
}

export function useOverviewQuery() {
  return useQuery({
    queryKey: jobKeys.overview,
    queryFn: ({ signal }) => api.overview(signal),
    refetchInterval: 30_000,
  })
}

/**
 * The archive health report (admins only). The Actions page refreshes it every 30 seconds, so it follows a running
 * check; the banner on other pages reads the same cached report, refreshed when stale (the nightly check changes it
 * at most a few times a day).
 */
export function useArchiveHealthQuery(
  options: { enabled?: MaybeRefOrGetter<boolean>; refetchInterval?: number | false } = {},
) {
  return useQuery({
    queryKey: jobKeys.archiveHealth,
    queryFn: ({ signal }) => api.archiveHealth(signal),
    enabled: computed(() => toValue(options.enabled ?? true)),
    staleTime: 5 * 60_000,
    refetchInterval: options.refetchInterval ?? false,
  })
}

/** Keeps a replaced legacy original as its photo's content; a worker records it, and the request waits for that. */
export function useKeepArchivedFile() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (photoId: string) => api.keepArchivedFile(photoId),
    onSettled: () => void client.invalidateQueries({ queryKey: jobKeys.archiveHealth }),
  })
}

export function useStartJob() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: ({ kind, force = false }: { kind: JobKind; force?: boolean }) =>
      api.startJob(kind, force),
    onSettled: () => void client.invalidateQueries({ queryKey: jobKeys.list }),
  })
}

export function useCancelJob() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (id: string) => api.cancelJob(id),
    onSettled: () => void client.invalidateQueries({ queryKey: jobKeys.list }),
  })
}
