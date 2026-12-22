# UI options for the template: React first, then Blazor, then Angular

Written 2026-12-22 against `main` at 97c626b, CLI 0.13.0. Nothing is built yet.

## Goal and scope
- New catalog group `ui`, at most one of `react`, `blazor`, `angular`. No UI stays the default.
- The UI follows the chosen options: login/logout with auth, live notifications with `signalr`, an `Idempotency-Key` with `idempotency`, Tasks/Users pages with samples.
- **This plan delivers React end to end.** Blazor and Angular repeat step 4 onwards, each as its own phase.
- **Out of the first version:** UI pages from `add feature`. A new feature only reaches the UI as typed API calls. Record this as an exception to rule 6 in `ROADMAP.md`.

## Read first
- `CONTRIBUTING.md` ("How options work", "Adding an option", "CI") and the design rules in `ROADMAP.md`.
- `catalog.json`, `.template.config/template.json`, `aspire/CleanSlices.AppHost/AppHost.cs`.
- `src/CleanSlices.Api/Configuration/{Authentication,Realtime,Idempotency}`, `docs/authentication.md`, `docs/realtime.md`.
- `cli/CleanSlices.Matrix/{MatrixPlanner,JobRunner,Combinations}.cs`, `cli/CleanSlices.Cli.Tests/Catalog/ConsistencyTests.cs`.

## Found while planning (checked, not assumed)
- **CI is almost full:** the full tier has 254 jobs and GitHub allows 256. One more option goes over, even with no pairs.
- **OpenAPI has no response types:** the endpoints return `Task<IResult>` and none calls `.Produces<T>()`, so a generated client would have untyped responses.
- **Template conditionals** (tested in a throwaway template): `//#if` works in `.ts`, `.js` and `.json`; `.tsx` needs `{/*#if (x) */}` … `{/*#endif */}`; `.razor` needs `@*#if (x)*@`; `.html` needs `<!--#if (x)-->`. `//#if` is left as text in `.tsx`, `.razor` and `.html`.
- **`-p:TemplateOptions` can't check UI variants:** the TypeScript compiler doesn't read `#if`. Only generated solutions prove them.
- **Versions:** `openapi-typescript` 7.13 needs TypeScript 5.x, but npm's latest is 7.1, so pin 5.9.3. Use `Aspire.Hosting.JavaScript` 13.6.5 (it has `AddViteApp`), matching the other Aspire packages, not 17.x.
- The Keycloak client only allows redirects to the API's own ports (5221, 7155).
- SignalR's only messages come from the samples: `TaskChanged`, after a client calls `WatchTask(taskId)`.

## Design decisions
- **Location:** `ui/react/` in this repo, renamed to `src/CleanSlices.Web/` in generated solutions. All three UIs use that output folder.
- **Stack:** Vite, React, TypeScript, React Router, TanStack Query, `openapi-typescript` + `openapi-fetch`, Vitest. Plain CSS, no component library.
- **Same origin in development:** the browser calls `/api/*` and `/hubs/*` on Vite (fixed port 5173). Vite strips `/api` and proxies to the API's HTTPS endpoint, with WebSockets on. No CORS, as already decided.
- **Auth is two implementations behind one `AuthProvider`** (`login`, `logout`, `getToken`, `user`):
  - `auth/oidc/` for Keycloak and Entra: `oidc-client-ts`, code flow with PKCE. The AppHost passes authority, client ID and scope as `VITE_*` variables.
  - `auth/identity/` for Identity: login and register pages on `/account/*`, plus token refresh. The API has no logout endpoint, so logout discards the tokens.
  - Tokens go in `sessionStorage`; the docs explain the XSS trade-off and mention a BFF as the alternative.
- **No auth selected:** no login UI at all, rather than a disabled one.
- **Notifications:** one connection provider and a toast list. The token comes from `accessTokenFactory`. Groups are lost on reconnect, so call `WatchTask` again.
- **Idempotency:** one key per form submission, reused if that submission is retried.
- **Errors:** one ProblemDetails handler for forms and toasts; responses have the same shape with every option.
- **Whole files over inline blocks:** options meet only in `main.tsx`, the layout and the API client.
- **`package.json`:** four variants (with/without OIDC × with/without SignalR), chosen by renames in `template.json`. Exact versions, no shipped lockfile; users commit the one their first install creates.

## Steps (one commit each; the user reviews and commits)
1. **Make room in CI.** Split the matrix across two GitHub jobs (`list --shard 1/2`), both required by "CI passed". Pair UI options only with the auth options, `signalr` and `idempotency`. Add planner tests and a test that no shard exceeds 256.
2. **Type the OpenAPI responses.** Add `.Produces<T>()` and problem responses to every Tasks/Users endpoint and to the `cs-feature` template, plus a test that fails when an endpoint lacks them. Useful without a UI too.
3. **Spike: getting the OpenAPI document into `npm run build`.** The schema varies by option, so it can't be shipped. Try build-time generation (`Microsoft.Extensions.ApiDescription.Server`); it starts the app, so check Entra (throws without IDs) and missing connection strings. Fallback: an API test writes the document. Record the choice.
4. **React shell.** Catalog concept, group and unit; `template.json` symbols, excludes and renames; AppHost resource; layout, home page, API client, error handling. Exclude `node_modules` and `dist` from the template.
5. **Sample pages.** Tasks (list, create, status, assign, delete) and Users (list, create, edit, delete), with paging. Excluded without samples.
6. **Keycloak login.** Add `http://localhost:5173/*` to the realm's redirects, and post-logout redirects. Protect routes and handle expired tokens.
7. **Entra login.** Same code, different settings. Document registering the SPA redirect URL. It needs a real tenant to test by hand.
8. **Identity login.** Login, register, refresh, logout.
9. **Notifications and idempotency.** Toasts for watched tasks; keys on the create forms.
10. **CI for the UI.** `JobRunner` runs `npm install`, type check, tests and build when a UI is selected; `ci.yml` sets up Node 24. Add listed combinations: `react+keycloak+signalr` and `react+identity+signalr` (push tier).
11. **Docs and release.** `docs/ui.md`, README options line, `docs/CLI.md`, a roadmap page, rule 6 exception, CORS note in `docs/realtime.md`, CLI 0.14.0.

## Done when
- `dotnet test --solution CleanSlices.Dev.slnx` passes, and so do the matrix jobs `react`, `react-samples`, `react-later`, each auth pair, `react+signalr`, `react+idempotency` and the two listed combinations.
- No template markers remain: search the generated UI for `#if` and `#endif`.
- By hand, from the AppHost: log in, complete a watched task in a second tab, see the toast, log out. Do this with Keycloak and with Identity.
- `add react` works on an existing solution, and `add keycloak` or `add signalr` on one that already has React.

## Later phases
- **Blazor:** standalone WebAssembly, so it uses the same tokens and API as the others. `.razor` variants also need generated solutions to check them. Needs its own typed client and proxy decision.
- **Angular:** last, and only if there's demand.
- **Then:** UI pages from `add feature`, once the React structure has settled.

## Working rules for the session
- Keep comments in template code minimal; explanations go in `docs/`.
- Don't add abstractions to the default solution just for testing. With no UI selected, only step 2 may change the output.
- Never write the CLI's name in files the template processes: it gets renamed.
- The CLI renders committed code only, so commit before running matrix jobs. Docker must be running.

## Please confirm
- `src/CleanSlices.Web/` as the output folder, and plain CSS rather than a component library.
- Production hosting is documentation only in the first version (same origin behind a reverse proxy).
