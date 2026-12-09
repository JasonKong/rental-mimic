# rental-mimic: notes for development sessions

rental-mimic is a practice back office for a made-up equipment rental company, built with React, ASP.NET Core and SQL Server. Read [docs/design.md](docs/design.md) first: it is the source of truth for the design. The open issues in the current GitHub milestone are the task list.

## Environment

- **.NET 10 SDK.** On this Mac it is installed in `~/.dotnet`; the system install in `/usr/local/share/dotnet` only has 6.0 and 7.0 and must stay as it is. Before any `dotnet` command: `export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1`.
- `global.json` pins the SDK (10.0.404, later feature bands allowed) and makes `dotnet test` use Microsoft.Testing.Platform, which xUnit v3 needs.
- **Node 24** through fnm (`fnm use` in `frontend/` or `storefront/`, or `fnm exec --using=v24.14.0 pnpm ...`), and **pnpm 12** from the `packageManager` field. The machine's default shell Node is older and cannot run the frontend toolchain. `frontend/pnpm-workspace.yaml` sets `minimumReleaseAge` to 7 days; do not remove it.
- **Docker** for SQL Server. On Apple Silicon, Docker Desktop needs Rosetta emulation turned on, because SQL Server images are amd64 only. `compose.yaml` pins the image tag; integration tests use the same tag.

## Commands

| Where | Command | What it does |
| --- | --- | --- |
| repo root | `docker compose up -d --wait` | Start SQL Server on `127.0.0.1:51433` |
| repo root | `docker compose down` | Stop it; add `-v` to delete its data |
| repo root | `docker compose --profile app up --build` | The whole app in one image on `http://localhost:8180`, migrated and seeded on start, in its own `RentalMimicDemo` database, and the storefront's image on `http://localhost:8280`; the app's traces and metrics in the Aspire dashboard on `http://localhost:18888`; the emails it sends in Mailpit on `http://localhost:8025` |
| repo root | `docker compose up -d dashboard` | The Aspire dashboard alone; an API run with `OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317` sends it traces and metrics |
| repo root | `docker compose up -d mailpit` | Mailpit alone, on `http://localhost:8025`; an API run with `Email:SmtpHost=localhost` and `Email:SmtpPort=1025` sends it its emails (M12), with links to `Email:SiteUrl` (default `http://localhost:5190`). Without `Email:SmtpHost` the API sends nothing and the emails wait in `EmailOutbox` |
| `backend/` | `dotnet build` | Build the solution; also writes `openapi/rental-mimic.json` |
| `backend/` | `dotnet test` | All backend tests; the integration tests start their own SQL Server container, so Docker must be running |
| `backend/` | `dotnet tool restore` | Install the local tools (`dotnet-ef`) from `.config/dotnet-tools.json` |
| `backend/` | `dotnet ef migrations add <Name> --project src/RentalMimic.Api --output-dir Infrastructure/Data/Migrations` | Add a migration; Development applies it on start |
| `backend/` | `dotnet run --project src/RentalMimic.Api -- seed` | Development only: add the made-up company (regions, branches, users, the catalogue and its assets, customers and price lists) to the database; running it again adds nothing |
| `backend/` | `dotnet run --project src/RentalMimic.Api -- seed-large` | Development only: build `RentalMimicLarge` from nothing (the migrations, the seed, then about 10,000 assets and 100,000 bookings) to measure queries at size; the configured database is not opened |
| `backend/` | `dotnet run --project src/RentalMimic.Api -- migrate` | Apply the pending migrations and exit, in any environment; a deployment runs it as a step of its own (M14) |
| `backend/` | `ASPNETCORE_ENVIRONMENT=Demo Seed__Password=... dotnet run --project src/RentalMimic.Api -- reset` | Demo only, and it deletes everything: migrate, empty every table, seed again; the deployed demo's nightly reset (M14) |
| `backend/` | `dotnet run --project src/RentalMimic.Api` | The API on `http://localhost:5180`; Scalar (API reference) at `/scalar` |
| `frontend/` | `pnpm install` | Install dependencies |
| `frontend/` | `pnpm dev` | Vite on `http://localhost:5173`, with `/api` proxied to the API |
| `frontend/` | `pnpm generate:api` | Regenerate `src/api/` from `openapi/rental-mimic.json`; build the backend first |
| `frontend/` | `pnpm lint`, `pnpm format:check`, `pnpm typecheck`, `pnpm test`, `pnpm build` | The frontend checks |
| `storefront/` | `pnpm install`, then `pnpm dev` | The public website (M11) on `http://localhost:5190`; its server reads the API at `API_URL` (default `http://localhost:5180`) and builds its canonical URLs on `SITE_URL` (default `http://localhost:5190`). For back office changes to show at once, give the storefront `REVALIDATE_SECRET` and the API `Storefront:RevalidateUrl` (`http://localhost:5190/hooks/revalidate`) and the same `Storefront:RevalidateSecret`, at least 32 characters; otherwise its cached reads last up to an hour |
| `storefront/` | `pnpm generate:api` | Regenerate `src/api/` (the `Public` and `Shop` endpoints only) from `openapi/rental-mimic.json`; build the backend first |
| `storefront/` | `pnpm lint`, `pnpm format:check`, `pnpm typecheck`, `pnpm test`, `pnpm build` | The storefront's checks |
| repo root | `scripts/e2e.sh` | Playwright tests against the app image and the storefront's, on a new `RentalMimicE2E` database with the clock at 2 March 2027; needs `pnpm exec playwright install chromium` once, and Node 24 (`fnm exec --using=v24.14.0 scripts/e2e.sh`) |

CI runs the backend build and tests and every frontend and storefront check, builds and starts the app image, runs the Playwright tests, and fails if `openapi/rental-mimic.json`, `frontend/src/api/` or `storefront/src/api/` is not current. Run the same before pushing; after an API change, commit all three.

## Layout and rules

- Backend modules live in `backend/src/RentalMimic.Api/Modules/<Module>/`. Follow the dependency arrows and module rules in the Architecture section of the design.
- Pure logic (`BookingOverlap`, `PriceCalculator`, `OrderStateMachine`) takes no `DbContext`, no `HttpContext` and no clock. Time comes from `TimeProvider`; tests use `FakeTimeProvider`, never real waits.
- Money is `decimal`, never `float` or `double`, and is never calculated in the frontend.
- `frontend/src/api/`, `storefront/src/api/` and `openapi/rental-mimic.json` are generated. Regenerate them; do not edit them by hand.
- Every endpoint checks authorization against the resource's branch, and has tests for its authorization failures.

## Language

- Talk to the user in **Chinese**.
- Everything written to the repo or GitHub is **English**: code, comments, commit messages, PR titles and descriptions, issues, docs.
- `docs/design.zh-CN.md` is the Chinese translation of `docs/design.md`. Change the English file first, then the translation, in the same PR. Keep the same headings, tables and code blocks in both.

## Workflow

1. Each milestone is a GitHub milestone with one issue per task.
2. One issue, one branch, one PR. Branch names look like `m1/03-branch-api`.
3. The PR description has a summary and a verification section and ends with `Closes #<issue>`.
4. Squash-merge once CI is green.
5. A change to the design updates `docs/design.md` and its translation in the same PR.
6. A milestone ends with a delivery report, `docs/reports/M<n>.md` and `docs/reports/M<n>.zh-CN.md`, as the Roadmap section of the design describes. Then the GitHub milestone is closed.
7. Dependabot opens pull requests on Monday mornings, New Zealand time (`.github/dependabot.yml`; the design's M7 section says what it covers). They need no issue. Squash-merge them once CI is green, after reading the release notes of a major update. Do not push to a Dependabot branch: comment `@dependabot rebase` or `@dependabot recreate` on the pull request instead, or close it with a comment saying why.

## Data and sources

- All data is made up: company, branches, products, customers, prices, users.
- Do not copy code, documents, names, business rules or data from other projects or from any employer or client into this repository.

## Git

- Commits use the repo-local git identity (a GitHub noreply address). Do not change it, and never commit with a work email.
- Stage files by name. Do not rewrite pushed history.
