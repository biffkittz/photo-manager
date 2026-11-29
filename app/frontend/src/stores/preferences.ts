import { ref } from 'vue'
import { defineStore } from 'pinia'
import type { GallerySort } from '@/api/types'

export type GridDensity = 'comfortable' | 'compact'

/** The most photos "Random photos" picks at once (the API's limit too). */
export const MAX_RANDOM_PHOTOS = 50

const allowed: Record<string, readonly unknown[]> = {
  density: ['comfortable', 'compact'] satisfies GridDensity[],
  sort: ['uploaded', 'taken'] satisfies GallerySort[],
  describeUploads: [true, false],
}

function isRandomPhotoCount(value: unknown): boolean {
  return (
    typeof value === 'number' && Number.isInteger(value) && value >= 1 && value <= MAX_RANDOM_PHOTOS
  )
}

/** Non-sensitive UI preferences, persisted to localStorage by the persist plugin. */
export const usePreferencesStore = defineStore(
  'preferences',
  () => {
    const density = ref<GridDensity>('comfortable')
    const sort = ref<GallerySort>('uploaded')
    /** Describe uploaded photos with AI (Gemini). Off: uploads finish without waiting; describe them later. */
    const describeUploads = ref(true)
    /** How many photos "Random photos" picks. */
    const randomCount = ref(20)

    function toggleDensity(): void {
      density.value = density.value === 'comfortable' ? 'compact' : 'comfortable'
    }

    return { density, sort, describeUploads, randomCount, toggleDensity }
  },
  {
    persist: {
      key: 'photo-manager.preferences',
      pick: ['density', 'sort', 'describeUploads', 'randomCount'],
      validate: (key, value) =>
        key === 'randomCount'
          ? isRandomPhotoCount(value)
          : (allowed[key]?.includes(value) ?? false),
    },
  },
)
