import { computed, type MaybeRefOrGetter, toValue } from 'vue'
import {
  type InfiniteData,
  keepPreviousData,
  type QueryClient,
  useInfiniteQuery,
  useMutation,
  useQuery,
  useQueryClient,
} from '@tanstack/vue-query'
import { api } from '@/api/endpoints'
import type {
  GalleryPeriod,
  GallerySort,
  OnThisDayYear,
  PhotoDetails,
  PhotoPage,
  PhotoSummary,
} from '@/api/types'
import { albumKeys } from '@/composables/useAlbums'
import { localDate, utcOffsetMinutes } from '@/utils/calendar'

export const photoKeys = {
  all: ['photos'] as const,
  lists: ['photos', 'list'] as const,
  list: (q: string, sort: GallerySort, period: GalleryPeriod | null, offset: number) =>
    ['photos', 'list', q, sort, period?.year ?? null, period?.month ?? null, offset] as const,
  timeline: (q: string, offset: number) => ['photos', 'timeline', q, offset] as const,
  onThisDays: ['photos', 'on-this-day'] as const,
  onThisDay: (date: string, offset: number) => ['photos', 'on-this-day', date, offset] as const,
  detail: (id: string) => ['photos', 'detail', id] as const,
}

/**
 * Random picks are kept apart from `photoKeys.all` on purpose: refreshing the library (an upload finished, a
 * description was edited) must never swap the photos someone is looking at for a new pick. Every Refresh is a new
 * round, so a new query.
 */
export const randomPhotoKeys = {
  all: ['random-photos'] as const,
  pick: (count: number, round: number) => ['random-photos', count, round] as const,
}

/**
 * Infinite, cursor-paginated gallery listing, optionally narrowed to a year or month. Vue Query cancels stale
 * requests (via the AbortSignal) when the search changes.
 */
export function useGalleryQuery(
  search: MaybeRefOrGetter<string>,
  sort: MaybeRefOrGetter<GallerySort>,
  period: MaybeRefOrGetter<GalleryPeriod | null> = null,
) {
  const offset = utcOffsetMinutes()
  return useInfiniteQuery({
    queryKey: computed(() =>
      photoKeys.list(toValue(search), toValue(sort), toValue(period), offset),
    ),
    queryFn: ({ pageParam, signal }) =>
      api.listPhotos(
        {
          q: toValue(search),
          sort: toValue(sort),
          period: toValue(period),
          offset,
          cursor: pageParam,
        },
        signal,
      ),
    initialPageParam: null as string | null,
    getNextPageParam: (last) => last.nextCursor,
  })
}

/** Photo counts per month (newest first) for the timeline; follows the search. */
export function useTimelineQuery(search: MaybeRefOrGetter<string>) {
  const offset = utcOffsetMinutes()
  return useQuery({
    queryKey: computed(() => photoKeys.timeline(toValue(search), offset)),
    queryFn: ({ signal }) => api.timeline(toValue(search), offset, signal),
    staleTime: 5 * 60_000,
  })
}

/** Photos taken on today's date in earlier years, by year. */
export function useOnThisDayQuery() {
  const date = localDate()
  const offset = utcOffsetMinutes()
  return useQuery({
    queryKey: photoKeys.onThisDay(date, offset),
    queryFn: ({ signal }) => api.onThisDay(date, offset, signal),
    staleTime: 60 * 60_000,
  })
}

/**
 * A random pick of library photos. It changes only when asked to (a new round): never refetched in the background,
 * and dropped once nobody shows it, so each visit to the page starts with a new pick. While the next pick loads, the
 * current one stays on screen (`isPlaceholderData`).
 */
export function useRandomPhotosQuery(
  count: MaybeRefOrGetter<number>,
  round: MaybeRefOrGetter<number>,
) {
  return useQuery({
    queryKey: computed(() => randomPhotoKeys.pick(toValue(count), toValue(round))),
    queryFn: ({ signal }) => api.randomPhotos(toValue(count), signal),
    staleTime: Infinity,
    gcTime: 0,
    placeholderData: keepPreviousData,
  })
}

/**
 * Copies a photo's details into its tile in every list that holds it: gallery pages, album pages, "On this day" and
 * random picks. The lists are not reloaded for this (a long gallery would fetch every page again, and a random pick
 * would be replaced by a new one), so what the viewer learns about a photo shows on its tile behind the viewer at
 * once: an edited description, an AI description (which also renames the photo), new renditions. Lists without the
 * photo, or whose tile is already up to date, are left alone.
 */
function updatePhotoTiles(client: QueryClient, photo: PhotoDetails): void {
  const tile: PhotoSummary = {
    id: photo.id,
    fileName: photo.fileName,
    description: photo.description,
    uploadedAt: photo.uploadedAt,
    takenAt: photo.takenAt,
    width: photo.width,
    height: photo.height,
    renditionState: photo.renditionState,
    renditionVersion: photo.renditionVersion,
  }
  const fields = Object.keys(tile) as (keyof PhotoSummary)[]

  // Each returns the updated list, or undefined when nothing changes (the cached list is then kept as it is).
  const inList = (photos: PhotoSummary[]): PhotoSummary[] | undefined => {
    const current = photos.find((p) => p.id === tile.id)
    if (!current || fields.every((field) => current[field] === tile[field])) return undefined
    return photos.map((p) => (p === current ? tile : p))
  }
  const inGroups = <T>(
    groups: T[],
    photos: (group: T) => PhotoSummary[],
    withPhotos: (group: T, photos: PhotoSummary[]) => T,
  ): T[] | undefined => {
    let changed = false
    const updated = groups.map((group) => {
      const list = inList(photos(group))
      if (!list) return group
      changed = true
      return withPhotos(group, list)
    })
    return changed ? updated : undefined
  }
  const inPages = (data: InfiniteData<PhotoPage> | undefined) => {
    if (!data) return undefined
    const pages = inGroups(
      data.pages,
      (page) => page.items,
      (page, items) => ({ ...page, items }),
    )
    return pages && { ...data, pages }
  }

  client.setQueriesData<InfiniteData<PhotoPage>>({ queryKey: photoKeys.lists }, inPages)
  client.setQueriesData<InfiniteData<PhotoPage>>({ queryKey: albumKeys.allPhotos }, inPages)
  client.setQueriesData<OnThisDayYear[]>(
    { queryKey: photoKeys.onThisDays },
    (years) =>
      years &&
      inGroups(
        years,
        (year) => year.photos,
        (year, photos) => ({ ...year, photos }),
      ),
  )
  client.setQueriesData<PhotoSummary[]>(
    { queryKey: randomPhotoKeys.all },
    (pick) => pick && inList(pick),
  )
}

/** A photo's details. Every load (also each poll while a new AI description is pending) updates its tiles. */
export function usePhotoQuery(id: MaybeRefOrGetter<string>) {
  const client = useQueryClient()
  return useQuery({
    queryKey: computed(() => photoKeys.detail(toValue(id))),
    queryFn: async ({ signal }) => {
      const photo = await api.photo(toValue(id), signal)
      updatePhotoTiles(client, photo)
      return photo
    },
    // Poll while a regenerated description is pending.
    refetchInterval: (query) => (query.state.data?.descriptionState === 'Pending' ? 3000 : false),
  })
}

/** Edits a description with an optimistic update that is rolled back if the server rejects it. */
export function useUpdateDescription() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: ({ id, description }: { id: string; description: string }) =>
      api.updateDescription(id, description),
    onMutate: async ({ id, description }) => {
      await client.cancelQueries({ queryKey: photoKeys.detail(id) })
      const previous = client.getQueryData<PhotoDetails>(photoKeys.detail(id))
      if (previous) {
        client.setQueryData<PhotoDetails>(photoKeys.detail(id), {
          ...previous,
          description,
          descriptionSource: 'User',
        })
      }

      return { previous }
    },
    onError: (_error, { id }, context) => {
      if (context?.previous) {
        client.setQueryData(photoKeys.detail(id), context.previous)
      }
    },
    onSuccess: (photo) => updatePhotoTiles(client, photo),
    onSettled: (_data, _error, { id }) => {
      void client.invalidateQueries({ queryKey: photoKeys.detail(id) })
      void client.invalidateQueries({ queryKey: photoKeys.lists })
      void client.invalidateQueries({ queryKey: albumKeys.all })
    },
  })
}

export function useRegenerateDescription() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (id: string) => api.regenerateDescription(id),
    onSuccess: (_data, id) => void client.invalidateQueries({ queryKey: photoKeys.detail(id) }),
  })
}
