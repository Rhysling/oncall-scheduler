# OnCall Scheduler — web UI

SvelteKit 3 + TypeScript, built as a static single-page app and served by the API (`src/OnCall.Api`).

## Develop

```sh
cd web
npm install
npm run dev
```

`npm run dev` starts Vite and, if nothing answers on http://localhost:5293, the API too (`dotnet run --project
src/OnCall.Api --launch-profile http`, Development: sign in as admin/admin on an empty database). The API's log
lines start with `[api]`; the script also says when the API is up, since its first build takes a while. Stopping
Vite (Ctrl+C) stops an API it started. An API that was already running (from Visual Studio, say) is used as it is
and left running. `npm run dev:web` starts Vite alone.

Open http://localhost:5173. Vite forwards `/api` to the API on http://localhost:5293 (set `ONCALL_API_URL` to change
it), so the browser sees one origin and the sign-in cookie works as in production.

### On a phone

Pages switch to phone layouts at 640px wide and to a menu at 900px (see decision 20 in `docs/architecture.md`). A
desktop browser's device toolbar (F12, then the phone icon; pick iPhone 12 Pro, or 428 × 745) shows them. To try
a real phone on the same Wi-Fi, open the "Network" address `npm run dev` prints
(http://<this computer's IP>:5173). Vite still forwards `/api` to the API on this computer, and the sign-in cookie
works over plain HTTP because it is Secure only on HTTPS requests. Windows may ask to let Node through the firewall.

## API types

`src/lib/api/schema.d.ts` is generated from the API's OpenAPI document and committed, together with `openapi.json`.
After changing an endpoint, with the API running:

```sh
npm run api:fetch   # downloads openapi.json, then regenerates schema.d.ts
```

`npm run api:types` regenerates from the committed `openapi.json` without the API.

## Check, test, build

```sh
npm run check   # svelte-check (TypeScript)
npm test        # Vitest unit tests
npm run lint    # Prettier
npm run build   # static site in build/
```

The API serves whatever is in its `wwwroot`, with `index.html` as the fallback for client-side routes. The Dockerfile
build copies `build/` there.

## Layout

- `src/lib/api/client.ts`: the typed API client (`api`), `call()` to unwrap a response or throw `ApiError`, and the
  session-expiry hook.
- `src/lib/dates.ts`: ISO date helpers (UTC, Friday–Sunday weekends).
- `src/lib/rules.ts`: plain-language names for the scoring rules.
- `src/lib/viewport.ts`: `phone`, true on phone-sized screens, for pages with a separate phone layout.
- `src/routes/`: one folder per screen. Each `+page.ts` loads data after the layout has checked the session.

Imports from `src/lib` use `#lib/...` with the file extension (`#lib/dates.ts`).
