<script setup lang="ts">
/**
 * Random photos (/gallery/random): a pick of 1 to 50 photos from the whole library, drawn by the server. Refresh
 * draws a new pick; the number is remembered. The tiles work as in the gallery: they open the viewer, which steps
 * through this pick, and can be selected to add to an album or download.
 */
import { computed, defineAsyncComponent, provide, ref, useId, watch } from 'vue'
import { storeToRefs } from 'pinia'
import { useRouter } from 'vue-router'
import { useForm } from 'vee-validate'
import { z } from 'zod'
import BaseButton from '@/components/BaseButton.vue'
import BaseSpinner from '@/components/BaseSpinner.vue'
import EmptyState from '@/components/EmptyState.vue'
import ErrorAlert from '@/components/ErrorAlert.vue'
import PageHeader from '@/components/PageHeader.vue'
import SelectionBar from '@/components/SelectionBar.vue'
import { useDownload } from '@/composables/useDownload'
import { useRandomPhotosQuery } from '@/composables/usePhotos'
import { useSelection } from '@/composables/useSelection'
import { MAX_RANDOM_PHOTOS, usePreferencesStore } from '@/stores/preferences'
import { formatPhotoCount } from '@/utils/format'
import { toTypedSchema } from '@/utils/zodSchema'
import { photoNavigationKey } from './galleryNavigation'
import PhotoGrid from './PhotoGrid.vue'
import PhotoTile from './PhotoTile.vue'

// Loaded when first opened: keeps the album form out of this page's initial download.
const AddToAlbumDialog = defineAsyncComponent(
  () => import('@/features/albums/AddToAlbumDialog.vue'),
)

const router = useRouter()
const preferences = usePreferencesStore()
const { density, randomCount } = storeToRefs(preferences)

// Each Refresh starts a new round: a new query, so a new pick (even of the same size).
const round = ref(0)
const { data, error, isPending, isFetching, isPlaceholderData, refetch } = useRandomPhotosQuery(
  randomCount,
  round,
)
const photos = computed(() => data.value ?? [])
const ids = computed(() => photos.value.map((p) => p.id))
/** Fewer photos than asked for: the library is that small, so the pick is all of it. */
const wholeLibrary = computed(
  () =>
    !isPlaceholderData.value && photos.value.length > 0 && photos.value.length < randomCount.value,
)
const status = computed(() => {
  if (isFetching.value) return 'Picking photos…'
  return data.value ? `Showing ${formatPhotoCount(photos.value.length)} picked at random.` : ''
})

const countError = `Choose a number from 1 to ${MAX_RANDOM_PHOTOS}.`
const schema = toTypedSchema(
  z.object({
    count: z.coerce
      .number({ error: countError })
      .int(countError)
      .min(1, countError)
      .max(MAX_RANDOM_PHOTOS, countError),
  }),
)
const { defineField, errors, handleSubmit } = useForm({
  validationSchema: schema,
  initialValues: { count: randomCount.value },
})
const [count, countAttrs] = defineField('count', {
  validateOnBlur: false,
  validateOnModelUpdate: false,
})
const inputId = useId()
const errorId = useId()

const selection = useSelection({
  ids,
  hasNextPage: ref(false),
  fetchNextPage: () => Promise.resolve({ isError: false }),
})
const { selected } = selection
const { state: downloadState, download } = useDownload()
const addingToAlbum = ref(false)

// The selection only ever holds photos on screen, so a download or album never gets photos nobody can see. Refresh
// clears it at once, and the outgoing pick is inert while the next one loads (see the template); browsers without
// `inert` (before Safari 15.5 and Firefox 112) could still select an outgoing photo, so a new pick trims the selection.
const onSubmit = handleSubmit((values) => {
  selection.clear()
  randomCount.value = values.count
  round.value += 1
})
watch(ids, (onScreen) => {
  const kept = [...selected.value].filter((id) => onScreen.includes(id))
  if (kept.length < selected.value.size) selected.value = new Set(kept)
})

provide(photoNavigationKey, {
  ids,
  loadMore: () => Promise.resolve(),
  photoRoute: (id) => ({ name: 'random-photo', params: { id } }),
  closeRoute: () => ({ name: 'random' }),
})

function open(id: string): void {
  void router.push({ name: 'random-photo', params: { id } })
}
</script>

<template>
  <!-- On phones the selection bar is pinned to the bottom of the screen; the padding keeps it off the last row. -->
  <section :class="{ 'max-sm:pb-32': selected.size > 0 }">
    <PageHeader title="Random photos">
      <template #details
        >Photos picked at random from the whole library. Press Refresh for a new pick.</template
      >
      <template #actions>
        <BaseButton :aria-pressed="density === 'compact'" @click="preferences.toggleDensity()"
          >Compact grid</BaseButton
        >
      </template>
    </PageHeader>

    <div class="mb-4 flex flex-wrap items-start gap-3">
      <form class="flex flex-col gap-1" novalidate @submit="onSubmit">
        <div class="flex flex-wrap items-center gap-2">
          <label :for="inputId" class="text-sm font-medium"
            >Number of photos
            <span class="font-normal text-muted">(1–{{ MAX_RANDOM_PHOTOS }})</span></label
          >
          <input
            :id="inputId"
            v-model="count"
            v-bind="countAttrs"
            type="number"
            inputmode="numeric"
            min="1"
            :max="MAX_RANDOM_PHOTOS"
            step="1"
            :aria-invalid="errors.count ? 'true' : 'false'"
            :aria-describedby="errors.count ? errorId : undefined"
            class="w-20 rounded-md border border-border bg-surface px-2 py-2 text-sm pointer-coarse:min-h-11 pointer-coarse:text-base"
          />
          <BaseButton variant="primary" type="submit" :loading="isFetching">Refresh</BaseButton>
        </div>
        <p v-if="errors.count" :id="errorId" role="alert" class="text-sm text-danger">
          {{ errors.count }}
        </p>
      </form>
      <SelectionBar
        v-if="selected.size > 0"
        :count="selected.size"
        :selecting-all="selection.selectingAll.value"
        @select-all="selection.selectAll()"
        @clear="selection.clear()"
      >
        <BaseButton variant="primary" @click="addingToAlbum = true">Add to album</BaseButton>
        <BaseButton :loading="downloadState === 'preparing'" @click="download([...selected])">
          Download {{ selected.size === 1 ? 'original' : 'ZIP' }}
        </BaseButton>
      </SelectionBar>
    </div>

    <p class="sr-only" aria-live="polite">{{ status }}</p>

    <div v-if="isPending" class="flex justify-center py-20">
      <BaseSpinner label="Picking photos" />
    </div>
    <ErrorAlert v-else-if="error" :message="error.message" retry-label="Retry" @retry="refetch()" />
    <EmptyState v-else-if="photos.length === 0" title="No photos yet">
      Upload photos or run a re-index from Actions to import the archive.
    </EmptyState>
    <template v-else>
      <p v-if="wholeLibrary" class="mb-3 text-sm text-muted">
        The library has only {{ formatPhotoCount(photos.length) }}, so here they all are.
      </p>
      <!-- The current pick stays on screen, dimmed, while the next one loads. It is inert meanwhile (no clicks, focus
           or screen reader access): a photo selected or opened now would be replaced a moment later. -->
      <div
        class="transition-opacity"
        :class="{ 'opacity-60': isPlaceholderData }"
        :inert="isPlaceholderData"
      >
        <PhotoGrid :items="photos" :density="density" label="Random photos">
          <template #item="{ item }">
            <PhotoTile
              :photo="item"
              :selected="selected.has(item.id)"
              @open="open"
              @toggle="selection.toggle"
            />
          </template>
        </PhotoGrid>
      </div>
    </template>

    <AddToAlbumDialog
      v-if="addingToAlbum"
      v-model:open="addingToAlbum"
      :photo-ids="[...selected]"
      @added="selection.clear()"
    />
    <RouterView />
  </section>
</template>
