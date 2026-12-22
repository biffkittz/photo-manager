import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { computed, type MaybeRefOrGetter, toValue } from 'vue'
import { api } from '@/api/endpoints'
import { ApiError } from '@/api/http'
import type { FaultScenario, OpsReviewDetail, OpsReviewSummary } from '@/api/types'

/**
 * Server state of the Operations page (docs/adr/0016-operations-agent.md). A running review is followed by polling every
 * two seconds (its stages, tool calls and findings appear as the workers record them); otherwise the page refreshes
 * slowly. Polling needs no second channel (socket) through the strict CSP or across web replicas.
 */
export const opsKeys = {
  all: ['ops'] as const,
  overview: ['ops', 'overview'] as const,
  reviews: ['ops', 'reviews'] as const,
  review: (id: string) => ['ops', 'review', id] as const,
  evidence: (id: string, ordinal: number) => ['ops', 'evidence', id, ordinal] as const,
  drills: ['ops', 'drills'] as const,
}

const FAST = 2000

/** Maximum number of 2-second 404 polls while waiting for a newly started review (~60 s). */
export const MAX_START_WAIT_ATTEMPTS = 30

/** Whether a review still has work in progress: its analysis, or Claude's second opinion. */
export function isBusy(review: OpsReviewSummary | null | undefined): boolean {
  return !!review && (review.status === 'Running' || review.secondOpinion === 'Running')
}

export function useOpsOverviewQuery() {
  return useQuery({
    queryKey: opsKeys.overview,
    queryFn: ({ signal }) => api.opsOverview(signal),
    refetchInterval: (query) => (isBusy(query.state.data?.latest) ? FAST : 30_000),
  })
}

export function useOpsReviewsQuery() {
  return useQuery({
    queryKey: opsKeys.reviews,
    queryFn: ({ signal }) => api.opsReviews(signal),
    refetchInterval: (query) => (query.state.data?.some(isBusy) ? 5000 : false),
  })
}

/**
 * One review, polled while it runs. A review just started from this page may not be recorded yet (the worker records it
 * when it picks the workflow up): while `waitForCreation` is true, 404 is retried quietly up to 30 times (~60 s).
 */
export function useOpsReviewQuery(
  id: MaybeRefOrGetter<string | null>,
  waitForCreation: MaybeRefOrGetter<boolean> = false,
) {
  return useQuery({
    queryKey: computed(() => opsKeys.review(toValue(id) ?? '')),
    queryFn: ({ signal }) => api.opsReview(toValue(id)!, signal),
    enabled: computed(() => !!toValue(id)),
    retry: (failures, error) => !(error instanceof ApiError && error.isClientError) && failures < 3,
    refetchInterval: (query) => {
      const data: OpsReviewDetail | undefined = query.state.data
      if (!data) {
        return toValue(waitForCreation) &&
          query.state.error instanceof ApiError &&
          query.state.error.status === 404 &&
          query.state.errorUpdateCount < MAX_START_WAIT_ATTEMPTS
          ? FAST
          : false
      }
      return isBusy(data.review) ? FAST : false
    },
  })
}

export function useOpsEvidenceQuery(
  id: MaybeRefOrGetter<string | null>,
  ordinal: MaybeRefOrGetter<number | null>,
) {
  return useQuery({
    queryKey: computed(() => opsKeys.evidence(toValue(id) ?? '', toValue(ordinal) ?? 0)),
    queryFn: ({ signal }) => api.opsEvidence(toValue(id)!, toValue(ordinal)!, signal),
    enabled: computed(() => !!toValue(id) && toValue(ordinal) !== null),
    staleTime: Infinity,
  })
}

export function useOpsDrillsQuery() {
  return useQuery({
    queryKey: opsKeys.drills,
    queryFn: ({ signal }) => api.opsDrills(signal),
    refetchInterval: (query) => (query.state.data?.active ? 15_000 : 60_000),
  })
}

export function useStartOpsReview() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: () => api.startOpsReview(),
    onSettled: () => void client.invalidateQueries({ queryKey: opsKeys.all }),
  })
}

export function useStartSecondOpinion() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (id: string) => api.startSecondOpinion(id),
    onSettled: () => void client.invalidateQueries({ queryKey: opsKeys.all }),
  })
}

export function useStartDrill() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: ({ scenario, minutes }: { scenario: FaultScenario; minutes: number }) =>
      api.startDrill(scenario, minutes),
    onSettled: () => void client.invalidateQueries({ queryKey: opsKeys.all }),
  })
}

export function useStopDrill() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (id: string) => api.stopDrill(id),
    onSettled: () => void client.invalidateQueries({ queryKey: opsKeys.all }),
  })
}
