# OnCall Scheduler — web UI

SvelteKit 3 + TypeScript, built as a static single-page app and served by the API (`src/OnCall.Api`).

## Develop

Run the API and the UI side by side:

```sh
# terminal 1, from the repository root (Development: sign in as admin/admin)
dotnet run --project src/OnCall.Api --launch-profile http

# terminal 2
cd web
npm install
npm run dev
```

Open http://localhost:5173. Vite forwards `/api` to the API on http://localhost:5293 (set `ONCALL_API_URL` to change
it), so the browser sees one origin and the sign-in cookie works as in production.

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
- `src/routes/`: one folder per screen. Each `+page.ts` loads data after the layout has checked the session.

Imports from `src/lib` use `#lib/...` with the file extension (`#lib/dates.ts`).
