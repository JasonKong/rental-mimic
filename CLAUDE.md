# rental-mimic: notes for development sessions

rental-mimic is a practice back office for a made-up equipment rental company, built with React, ASP.NET Core and SQL Server. Read [docs/design.md](docs/design.md) first: it is the source of truth for the design. The open issues in the current GitHub milestone are the task list.

## Environment

- **.NET 10 SDK.** Check with `dotnet --list-sdks`.
- **Node 24** through fnm (`fnm use`), and **pnpm**. The machine's default shell Node is older and cannot run the frontend toolchain.
- **Docker** for SQL Server. On Apple Silicon, Docker Desktop needs Rosetta emulation turned on, because SQL Server images are amd64 only.

## Commands

Filled in during M1, when the projects exist. CI runs the same commands; run them before pushing.

## Layout and rules

- Backend modules live in `backend/src/RentalMimic.Api/Modules/<Module>/`. Follow the dependency arrows and module rules in the Architecture section of the design.
- Pure logic (`BookingOverlap`, `PriceCalculator`, `OrderStateMachine`) takes no `DbContext`, no `HttpContext` and no clock. Time comes from `TimeProvider`; tests use `FakeTimeProvider`, never real waits.
- Money is `decimal`, never `float` or `double`, and is never calculated in the frontend.
- `frontend/src/api/` and `openapi/rental-mimic.json` are generated. Regenerate them; do not edit them by hand.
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

## Data and sources

- All data is made up: company, branches, products, customers, prices, users.
- Do not copy code, documents, names, business rules or data from other projects or from any employer or client into this repository.

## Git

- Commits use the repo-local git identity (a GitHub noreply address). Do not change it, and never commit with a work email.
- Stage files by name. Do not rewrite pushed history.
