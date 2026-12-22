# CLAUDE.md: app/frontend (Vue 3 + TypeScript)

Read the root `CLAUDE.md` first.

## Commands (from `app/frontend`)

```bash
npm ci --ignore-scripts          # install scripts are disabled on purpose (supply chain)
npm run dev                      # http://localhost:5080, proxies /api, /signin-github and /signin-google to :5081
npm run lint:ci && npm run format:check && npm run type-check && npm run test:unit:ci
npm run test:e2e                 # Playwright + axe against the production build served with the production CSP
npm audit                        # must stay at 0 vulnerabilities (overrides in package.json)
```

## Structure

`src/features/<feature>` (auth incl. the invite page, gallery incl. timeline, "On this day" and random photos,
albums, uploads, jobs, operations, people, errors) holds views and
feature components; `src/components` shared UI; `src/composables` reusable logic (`useX`); `src/stores` Pinia setup stores;
`src/api` the typed fetch client and Vue Query hooks; `src/utils/zodSchema.ts` the VeeValidate/Zod adapter;
`src/styles` Tailwind 4 theme tokens. Unit tests live in `__tests__` next to the code; E2E in `e2e/`.

## Conventions (project rules)

- `<script setup lang="ts">` only; typed `defineProps<...>()`/`defineEmits<...>()`, `defineModel` for v-model;
  macros in the order props, emits, model. Strict TypeScript, no `any`.
- Server state in TanStack Vue Query (keys in one place, invalidate after mutations); client state in Pinia
  setup stores; forms with VeeValidate + Zod schemas.
- Tailwind utilities and theme tokens only (no hard-coded colors); keep WCAG 2.1 AA contrast (axe runs in E2E).
- **Security:** never `v-html` (lint error); never store tokens in localStorage/sessionStorage (the session is
  an HttpOnly cookie); every state-changing request goes through the API client, which sends the
  `X-CSRF-TOKEN` header; no inline scripts/styles in `index.html` and no `eval`-style code (CSP
  `script-src 'self'`; E2E fails on CSP violations); render model/user text with interpolation only.
- Accessibility: semantic elements, labels for every control, visible focus, keyboard support for dialogs
  and the viewer, `aria-live` for async status. Show work in progress with BaseButton's `loading` (keeps focus,
  ignores presses), never by disabling the button: a focused button that becomes disabled drops focus on the page.
- Navigation moves focus to the new page's `[data-page-title]`, or for a link to a section (`#archive-health`) to that
  section's heading when it has `tabindex="-1"`, always with `preventScroll` (the router's `scrollBehavior` places
  the page and applies the section's CSS `scroll-margin-top`, which `window.scrollTo` ignores). A route whose hash
  carries data (the invite token) sets `meta.secretHash`, so it is never looked up or handed to Vue Router.
- Phones are first-class (`e2e/mobile.spec.ts`, 390px touch screen): no page may scroll sideways (wide tables
  get a card layout below `sm`); touch screens get 44px tap targets and 16px text in inputs (iOS zooms into
  smaller text) through `pointer-coarse:` (BaseButton does it); the photo viewer is full screen unless the screen
  is `roomy:` (custom variant in `src/styles/main.css`) and swipes between photos.
- The photo viewer is one component for the gallery, random photos and albums: the page it opens over provides the
  list and routes (`photoNavigationKey`). Multi-select goes through `useSelection` + `SelectionBar` ("Select all" stops at 500).
- Dialogs may open from dialogs (`useFocusTrap` keeps a stack: only the innermost handles Tab and Escape).
- The gallery's year/month live in the URL (`?year=&month=`, `src/utils/calendar.ts`); requests that group dates
  send `utcOffsetMinutes()` so the server uses the viewer's calendar.
- Errors: user-facing notifications via the notifications store; no third-party error reporting
  (see `src/plugins/errorHandler.ts` and docs/operations.md#error-reporting).
- Session end (sign-out, 401, a session check answering "signed out", or another tab, via the
  `photo-manager-auth` BroadcastChannel): `auth.onSessionEnded` listeners (registered in `main.ts`) clear the Vue
  Query cache and the upload queue and leave pages that need a session for sign-in. A session check that gets no
  answer concludes nothing (`auth.loaded` stays false; the sign-in page shows `error=unavailable`). Requests
  made outside `apiFetch` must call `notifyUnauthorized()` on 401, and on a CSRF rejection (`isCsrfProblem`) call
  `refreshCsrfToken()` and retry once, as `apiFetch` does.
- Persisted preferences (`persist` store option) are untrusted input: list them in `pick` and add a `validate`.
- Whenever the app loads a photo's details (edits, AI descriptions, renditions), its tile is updated in place in
  every cached list (`updatePhotoTiles` in `usePhotos.ts`: gallery and album pages, "On this day", random picks), so
  the tile behind the viewer is current without reloading the list; a new kind of photo list must be added there.
  A random pick (`useRandomPhotosQuery`) changes only when the person asks: its keys live outside `photoKeys.all`,
  so refreshing the library never replaces it.
- Admin pages (Actions, Operations, People) are links in the header from `sm` up; on phones they sit behind one
  "Admin" disclosure button (`AdminMenu.vue`): six links do not fit 360px. A new admin page goes into `adminLinks`.
- The Operations page (`features/operations`, docs/adr/0016) renders everything a model wrote as plain text and shows
  only links for which `isTrustedLink` is true (Azure portal, Temporal Cloud); a running review is followed by polling
  (`useOperations.ts`), not a socket.
- Admin-only data on every page (the archive health banner, `ArchiveHealthBanner.vue`) is fetched only when
  `isAdmin` (`enabled`), never for members; E2E answers `/api/jobs/archive-health` healthy by default (`fixtures.ts`).
- `.npmrc` sets `ignore-scripts=true`: dependencies never run install scripts.
