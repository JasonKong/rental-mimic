# rental-mimic design

Updated 2026-12-08 · Chinese version: [design.zh-CN.md](design.zh-CN.md). This English version is the source of truth.

Status: M1 (foundations and branches), M2 (catalogue), M3 (availability), M4 (customers and pricing), M5 (orders), M6 (hardening and demo), M7 (performance and upkeep), M8 (transfers and partial returns), M9 (pricing extensions) and M10 (users and real time) are built; see their delivery reports for [M1](reports/M1.md), [M2](reports/M2.md), [M3](reports/M3.md), [M4](reports/M4.md), [M5](reports/M5.md), [M6](reports/M6.md), [M7](reports/M7.md), [M8](reports/M8.md), [M9](reports/M9.md) and [M10](reports/M10.md).

## Overview

rental-mimic is a simplified back office for an equipment rental company: branches, an equipment catalogue, availability, pricing and orders, used by branch staff and managers. It is a practice project for React, ASP.NET Core and SQL Server. The scope is kept small, and the hard parts are chosen on purpose: date-range availability under concurrency, a pricing engine that has to be exactly right, an order state machine, and time zones.

The company, branches, products, customers and prices are all made up. Nothing comes from a real rental business.

**Goals**

- A system a staff member could use end to end: find equipment, quote, reserve, hand it out, take it back, close the order.
- Correct under concurrency: one unit is never booked twice, and a retried request never creates a second order.
- Business rules written as pure, heavily tested code.
- A typed contract between backend and frontend, generated from OpenAPI.
- Runs locally from a clean clone with Docker, .NET and Node.

**Non-goals**

- Accounting, and moving real money. Invoices and the settlement of an order came in with M16; before that they were non-goals.
- Delivery and transport logistics.
- A mobile app. A public website came in with M11 (the storefront); before that it was a non-goal.
- Integration with real external systems.
- Multi-tenancy and microservices. M6 builds a container image; deploying it to a cloud service was planned in M14 and is paused.

**Design principles**

- Modular monolith: one API process, one database, modules with clear boundaries.
- Pure core: overlap checks, pricing and the order state machine take all their inputs as arguments, including the current time, and do no IO.
- The database guards the invariants: concurrency rules are enforced with locks and constraints, not by hoping two requests never meet.
- Branch time is business time: dates, opening hours and chargeable days are computed in the branch's own time zone.
- Small vertical slices: every milestone ships database, API, UI and tests together.

## Glossary

| Term | Meaning |
| --- | --- |
| Region | A group of branches with one currency and one tax rate |
| Branch | A location that holds equipment and serves customers; it has a time zone, opening hours and closures |
| Category | A two-level grouping of products, for example Earthmoving > Mini excavators |
| Product | A rentable model, for example "1.7 t mini excavator". Prices attach to products |
| Asset | One physical unit of a product, with an asset tag and a serial number, located at one branch |
| Booking | A period during which an asset is taken: a hold, an order or a maintenance block |
| Hold | A short-lived booking (15 minutes) that keeps units while staff finish an order |
| Turnaround | Time after a return before the asset can go out again, for cleaning and checks |
| Price list | Rates per product for a region, or the default list, effective from a date |
| Chargeable days | The number of days a hire is billed for, after the grace and rounding rules |
| Order | A customer's rental: lines of products for a period, moving from Quote to Closed |
| Branch board | A branch's view of today's pickups, returns due, overdue returns and conflicts |
| Transfer | A move of assets from one branch to another, booked from its dispatch until they are received |
| Customer login | A customer's own sign-in to the storefront (M12): an email and a password, bound to an account customer once the email is confirmed; it reaches nothing of the back office |
| Cart | A customer login's choice of a branch, a period and products before ordering (M13); each line holds its units for 15 minutes |
| Online order | An order a customer placed on the storefront (M13), with `Source = Online`; staff handle it as any other |
| Deposit | The part of an online order's total paid online when it is placed (M14), in Stripe's test mode; the rest is paid at the branch |
| Credit note | A document that takes back all or part of what an invoice billed (M21); the invoice itself never changes |
| Debit note | A document that adds charges to an invoice that billed too little, or takes a credit note back (M22) |

## Architecture

```mermaid
flowchart LR
    UI[React SPA] -->|/api, cookie auth| HOST
    SF[Next.js storefront] -->|/api/public, /api/shop| HOST
    subgraph HOST[ASP.NET Core API]
      direction TB
      OR[Orders] --> AV[Availability]
      OR --> PR[Pricing]
      OR --> CU[Customers]
      OR --> CAT
      TR[Transfers] --> AV
      TR --> CAT
      TR --> BR
      PR --> CU
      PR --> BR[Branches]
      PR --> CAT
      AV --> CAT[Catalogue]
      AV --> BR
      CAT --> BR
      AU[Auth] --> BR
      SH[Shop] --> CAT
      SH --> BR
      SH --> CU
      SH --> OR
      SH --> AV
      SH --> PR
      SH --> PY[Payments]
      PY --> OR
    end
    HOST --> DB[(SQL Server)]
```

The Auth module holds sign-in, the users, two-factor sign-in and the audit log (M10). The live board's hub sits outside the modules: it only passes on which branches' boards changed (M10).

The storefront (M11) is a second web app, for the public: Next.js renders its pages on the server from the API's public endpoints, which the Shop module holds. The API also tells the storefront when cached pages are out of date. From M12 the Shop module also holds the customers' own sign-in and account (`/api/shop`), with a cookie of its own that no staff endpoint accepts. From M13 it holds the cart and the customer's orders as well, and places an order through the Orders module's `IOrderBooking`, as the staff endpoints do. From M14 the Payments module takes an online order's deposit through a payment gateway, Stripe's test mode or a fake, and receives the provider's webhooks; it cancels unpaid orders through `IOrderBooking` and refunds their deposits.

In development, Vite serves the SPA and proxies `/api` to the API, so the browser sees one origin. In the M6 container, the API serves the built SPA itself. Either way there is no CORS, and the auth cookie stays first-party.

**Module rules**

- Each module is a folder under `backend/src/RentalMimic.Api/Modules/<Module>/` holding its endpoints, entities, EF Core configuration, services and pure logic.
- The arrows above are the only allowed dependencies. A module calls another one through that module's public service interface (`IBranchCalendar`, `IAvailabilityService`, `IPriceCalculator`, `IAssetRepairs` and so on).
- There is one `DbContext` for the whole application, and each module configures only its own entities. A module may read another module's tables in queries; writes always go through the owning module.
- Pure logic lives in classes with no `DbContext`, no `HttpContext` and no clock: `BookingOverlap`, `PriceCalculator`, `OrderStateMachine`. Code that needs the current time gets it from `TimeProvider`.

## Tech stack

| Area | Choice | Notes |
| --- | --- | --- |
| Backend | .NET 10 (LTS), ASP.NET Core minimal APIs | Endpoints grouped per module with `MapGroup` |
| Data | EF Core 10, SQL Server 2022 Developer edition in a container | Migrations in the repo; `rowversion` for concurrency |
| Auth | ASP.NET Core Identity with cookie authentication | Roles plus branch scope, resource-based authorization |
| API contract | Built-in OpenAPI document generation; Scalar UI in development | The document is generated at build time and committed |
| Validation | FluentValidation; errors as ProblemDetails | |
| Logging | Built-in logging; OpenTelemetry traces and metrics (M6) | Sent over OTLP when an endpoint is set; the Aspire dashboard shows them locally |
| Frontend | React 19, TypeScript, Vite, pnpm, Node 24 | |
| UI kit | Ant Design | Tables, forms and date pickers suit back-office screens |
| Server state | TanStack Query | Hooks and types generated by orval from the OpenAPI document |
| Routing | React Router | The URL holds filters and paging |
| Backend tests | xUnit v3 on Microsoft.Testing.Platform, FsCheck, Testcontainers (SQL Server), Respawn, `FakeTimeProvider` | `global.json` selects the test runner |
| Frontend tests | Vitest, React Testing Library, MSW | |
| End-to-end | Playwright (M6) | |
| Storefront | Next.js 16 (App Router), TypeScript, Tailwind CSS v4 (M11) | Server-rendered public pages; its client is generated by orval too |
| Payments | Stripe's .NET library and Stripe's hosted Checkout, in test mode (M14) | A fake gateway in development, CI and the end-to-end tests |
| CI | GitHub Actions | |

## Repository layout

```
rental-mimic/
├── backend/
│   ├── RentalMimic.slnx
│   ├── src/RentalMimic.Api/
│   │   ├── Program.cs
│   │   ├── Infrastructure/        # DbContext, auth, errors, idempotency, OpenAPI
│   │   └── Modules/
│   │       ├── Branches/
│   │       ├── Catalogue/
│   │       ├── Availability/
│   │       ├── Customers/
│   │       ├── Pricing/
│   │       ├── Orders/
│   │       ├── Transfers/
│   │       ├── LiveBoard/
│   │       └── Shop/
│   └── tests/
│       ├── RentalMimic.UnitTests/         # pure logic, no database
│       └── RentalMimic.IntegrationTests/  # the API against SQL Server in a container
├── frontend/
│   └── src/
│       ├── api/                   # generated by orval, never edited by hand
│       ├── app/                   # shell, routing, auth, layout
│       └── features/<module>/     # pages and components per module
├── storefront/                    # the public website, Next.js (M11)
│   └── src/
│       ├── api/                   # generated by orval, never edited by hand
│       └── app/                   # routes: pages, metadata, the revalidate hook
├── openapi/rental-mimic.json      # generated from the API at build time
├── compose.yaml                   # SQL Server for development
├── global.json                    # pins the .NET SDK and the test runner
├── docs/
└── .github/workflows/ci.yml
```

## Conventions

### Identifiers

Tables use `int` identity keys. Things people read and type have their own unique codes: `Branch.Code` (`AKL01`), `Asset.AssetTag` (`EXC-0042`), `Order.Number` (`AKL01-000123`). Keys in URLs are protected by authorization, not by being hard to guess.

### Money

- `decimal` in C#. In SQL Server, `decimal(19,4)` for rates and `decimal(19,2)` for amounts on orders. Never `float` or `double`.
- In JSON, money is `{ "amount": "123.45", "currency": "NZD" }`, with the amount as a string so JavaScript never turns it into a float. The frontend displays money and never calculates it.
- Rounding is explicit: `MidpointRounding.AwayFromZero` to 2 decimal places, only at the steps the pricing rules name. .NET's default is banker's rounding, which is not what the rules want.

### Time

- Instants are stored as `datetimeoffset` in UTC and sent as ISO 8601 with an offset.
- Every branch has an IANA time zone (`Pacific/Auckland`, `Australia/Sydney`). Opening hours, closures, "today" and chargeable days are computed in the branch's zone.
- The UI shows times in the branch's zone, not the browser's: a manager in Auckland looking at the Sydney branch sees Sydney times, with the zone shown.
- Calendar dates (closures, quote expiry) are `DateOnly` and travel as `yyyy-MM-dd`.
- A local time that does not exist (the hour skipped when daylight saving starts) is rejected. An ambiguous one (the hour repeated when it ends) resolves to the earlier offset. Both are unit-tested.
- Code gets the time from `TimeProvider`; tests use `FakeTimeProvider`. The one exception is Identity's account lockout, which reads the system clock.

### Errors

Every error is an RFC 9457 ProblemDetails response with an extra `code`:

| Status | `code` | When |
| --- | --- | --- |
| 400 | `BAD_REQUEST` | The request could not be read: malformed JSON, a missing field, `null` where the contract has none, an unknown enum name, a query value of the wrong type, or an `Idempotency-Key` that is not 1 to 100 visible ASCII characters |
| 400 | `VALIDATION_FAILED` | Field errors in `errors`, keyed by camelCase field path |
| 400 | `TOKEN_INVALID` | A link from a storefront account email (M12) that is expired, used, wrong or for no customer login that can use it |
| 401 | `UNAUTHENTICATED` | No valid session |
| 401 | `INVALID_CREDENTIALS` | Sign-in failed: unknown email, wrong password or a locked account, all answered alike |
| 403 | `FORBIDDEN` | The user can see the resource but may not do this |
| 404 | `NOT_FOUND` | Missing, or outside the user's scope (see Authorization) |
| 405 | `METHOD_NOT_ALLOWED` | The route exists, but not for this method |
| 409 | `NOT_AVAILABLE` | Not enough free units for the requested period; `free` says how many are free, and for an order `productId` says which line |
| 409 | `INVALID_TRANSITION` | The status of the order, or of the asset, does not allow this action |
| 409 | `CONFLICT` | The change clashes with other records: a category that still has subcategories or products, a maintenance block over assets booked in its period, two changes racing over the same rows, or a request whose `Idempotency-Key` is still in use by a request that has not finished |
| 412 | `STALE_VERSION` | `If-Match` does not match the current version, or another save got there first |
| 415 | `UNSUPPORTED_MEDIA_TYPE` | A request body that is not JSON |
| 422 | `NO_PRICE` | No price list applies, the default list is in another currency than the region, or a product has no rate in the list that applies |
| 422 | `IDEMPOTENCY_KEY_REUSED` | The same `Idempotency-Key` was sent with a different request: another method, path, query or body |
| 428 | `VERSION_REQUIRED` | An update was sent without `If-Match` |
| 429 | `TOO_MANY_REQUESTS` | Too many sign-in attempts from one address; `Retry-After` says when to try again |
| 503 | `PAYMENT_UNAVAILABLE` | The payment provider could not be reached (M14); nothing changed |
| 500 | `INTERNAL_ERROR` | Anything unexpected; no exception details are returned |

The frontend has one error handler: it maps `errors` onto form fields and shows the rest as notifications. A 401 `UNAUTHENTICATED` sends the user to sign in, and back to the page they were on afterwards.

### Concurrency

Mutable records (branch, product, asset, customer, price list, order) carry a `rowversion`. The API returns it both as an `ETag` header and as a `version` field (base64), and updates and order actions must send it back in `If-Match` as a strong tag (`"<version>"`). The check is made against the loaded record, and EF Core's concurrency check catches a save that lands in between; both answer 412. Asset allocation uses database locks (see M3).

### Idempotency

Requests that create bookings or orders, or that move an order to another status, accept an optional `Idempotency-Key` header: 1 to 100 visible ASCII characters, compared exactly. This is built once in M3, as an endpoint filter (`WithIdempotency<TRequest>()`), and reused in M5.

- The filter runs after validation, so a request that fails validation does not use up its key. A request without the header runs as usual.
- A SHA-256 hash of the method, path, query and request body identifies the request. The body is hashed as the endpoint read it, so its JSON layout does not matter.
- The first request claims the key by inserting its record before it runs; the unique index on (user, key) decides between two that arrive together. Keys belong to the user who sent them.
- A repeat of the same request gets the stored status, content type and body again, with an `Idempotent-Replayed: true` header, without running. Other response headers are not stored. The same key with a different request returns 422 `IDEMPOTENCY_KEY_REUSED`; a repeat while the first is still running returns 409 `CONFLICT`.
- Answers below 500, client errors included, are kept. A 5xx or an exception deletes the record, so the request can be sent again with the same key. A key whose request has been running for more than a minute is taken to be abandoned (the server stopped mid-request) and can be claimed again.
- Records are kept for 24 hours. A background service removes expired ones every hour.

### Authorization

| Role | Scope | Can |
| --- | --- | --- |
| Admin | All branches | Everything, including regions, branches, the catalogue and price lists |
| RegionManager | The branches in their region | Opening hours and closures, asset status, maintenance blocks, holds and orders |
| Staff | Their home branch | Holds and orders; read access to branches, the catalogue, availability and prices everywhere |

- Checks are resource-based (`IAuthorizationService` with the branch the resource belongs to), made in every endpoint and covered by tests.
- An order outside the user's scope returns 404, so its existence does not leak. Branches and the catalogue are visible to every signed-in user; changing them outside one's scope returns 403.
- The auth cookie is `HttpOnly`, `Secure` and `SameSite=Strict`, and the API accepts only JSON bodies, so a form on another site cannot call it. In Development and in the demo container the cookie is not `Secure`, because they serve plain HTTP on localhost.
- The cookie is a session cookie with a 10-hour sliding expiry. Passwords are at least 10 characters with an upper-case letter, a lower-case letter and a digit. Five wrong passwords in a row lock the account for 5 minutes.
- Sign-in allows 10 attempts per client address a minute (M6); more get 429 `TOO_MANY_REQUESTS`. The lockout stops guessing one account, the limit slows guessing across many. The address is the connection's, since no proxy sits in front.
- Every response carries security headers (M6): a content security policy that allows only the app's own scripts, styles, images, fonts and API, with no framing; `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, same-origin opener and resource policies, and a permissions policy that turns off the camera, microphone, location, payment and USB. Styles may be inline, because Ant Design writes its styles into the page at run time. Scalar, in Development only, gets no content security policy.
- Every endpoint requires a signed-in user unless it opts out (sign-in, sign-out, health). That includes paths with no endpoint, so before sign-in an unknown path answers 401, not 404.
- The policies are `admin`, `manage-branch`, `manage-region` and `work-at-branch`. The scope rules behind them are one pure class, `BranchScopeRules`, and the user's role, home branch and region travel as cookie claims.

### Audit

A `SaveChanges` interceptor fills `CreatedAt`, `CreatedBy`, `UpdatedAt` and `UpdatedBy`. Orders also keep an insert-only list of events (M5). Changes to users and their access, and every sign-in, go to an insert-only audit log (M10).

### API contract

The API project writes `openapi/rental-mimic.json` on build. orval turns it into TypeScript types and TanStack Query hooks in `frontend/src/api/`. Both are committed. CI regenerates them and fails on any difference, so a backend change that breaks the frontend breaks the build.

The document lists every status an endpoint can answer with its ProblemDetails (including `code`), the `ETag` header and the `If-Match` parameter. In Development the API serves it at `/openapi/v1.json`, with Scalar at `/scalar`. The generated hooks call one hand-written function, `frontend/src/app/http.ts`, which sends the cookie and throws an `ApiError` that carries the problem.

Lists take `page` (from 1) and `pageSize` (1 to 100, default 20); values out of range are clamped, not rejected. They return `{ items, page, pageSize, total }`.

### Testing

- Unit tests cover pure logic with table-driven cases, plus property tests for pricing.
- Integration tests run the real API (`WebApplicationFactory`) against SQL Server in Testcontainers: one container per test run, migrations applied once, Respawn clearing data between tests. Every endpoint has a success test and tests for its authorization failures.
- Frontend component tests use MSW for API responses. A request with no handler, and any `console.error` (React and Ant Design report misuse and deprecated props there), fail the test.
- End-to-end tests run Playwright against the whole stack (M6): the app image on its own database, with a fixed clock.
- A test that depends on the current time sets it.

### Seed data

A deterministic seed (`dotnet run -- seed`) creates the made-up company used in development and demos. Small, hand-picked data (M1's regions, branches and users) is written out in full; bulk data from M2 on comes from Bogus with a fixed random seed. The seed adds only what is missing, matched by code or email, and leaves existing records as they are, so running it again changes nothing. Seeding runs only in the Development environment. Each milestone extends it.

## M1 Foundations and branches

**Goal**: a walking skeleton with every layer connected and tested, and branch management on top of it.

**Scope**

- The solution and projects, `compose.yaml` with SQL Server, and CI.
- Infrastructure: EF Core and migrations, ProblemDetails, OpenAPI generation, orval, the audit interceptor, `TimeProvider`.
- Sign-in with ASP.NET Core Identity (cookie), roles and home branches, seeded users.
- Regions, branches, opening hours and closures.

**Data**

| Table | Columns |
| --- | --- |
| Regions | Id, Code, Name, Currency (`NZD` or `AUD`), TaxRate |
| Branches | Id, RegionId, Code, Name, TimeZoneId, AddressLine, City, Postcode, Phone, IsActive, RowVersion |
| BranchOpeningHours | BranchId, DayOfWeek, OpensAt, ClosesAt (no row means closed that day) |
| BranchClosures | Id, BranchId, Date, Reason |
| Users, Roles, UserRoles | Identity's tables, renamed; Users adds DisplayName, HomeBranchId and RegionId. Identity's other tables (UserClaims, UserLogins, UserTokens, RoleClaims) exist but are unused |

**API**

- `POST /api/auth/login`, `POST /api/auth/logout`, `GET /api/auth/me`: thin endpoints over `SignInManager`. There is no public registration.
- `GET /api/regions` (with each region's branch count), `GET /api/regions/{id}`, `POST /api/regions`, `PUT /api/regions/{id}`.
- `GET /api/branches?regionId&q&active&page&pageSize`, `GET /api/branches/{id}`, `POST /api/branches`, `PUT /api/branches/{id}`.
- `GET /api/branches/{id}/opening-hours` and `PUT` for the whole week at once.
- `GET /api/branches/{id}/closures`, `POST`, and `DELETE /api/branches/{id}/closures/{closureId}`.
- `POST /api/regions/{id}/closures`: adds one closure to every branch in the region, for public holidays. Branches already closed that day keep their closure; the answer lists the closures added and the branches skipped.
- `GET /api/branches/{id}/calendar?from&to`: for each date, open or closed, the hours, and the reason; one day to 366 days. M3 and M5 use it through `IBranchCalendar`.

**Rules**

- Branch codes are unique and match `^[A-Z]{3}[0-9]{2}$`. Region codes are unique and are three capital letters. Neither changes after creation, because order numbers include the branch code.
- `TimeZoneId` must be an IANA name, written exactly, that `TimeZoneInfo` knows. Windows names are refused.
- A tax rate is a fraction from 0 to 0.9999 with at most four decimal places.
- Opening hours: `OpensAt < ClosesAt`, whole minutes, one range per day.
- A branch has at most one closure per date.
- A duplicate code or closure date is a field error (400 `VALIDATION_FAILED`), so the form can show it. A unique index backs each check, and a request that races past the check gets the same answer.
- From M3 on, a branch with future bookings cannot be deactivated.

**UI**

- Sign-in page; app shell with a sidebar and the current user and role.
- Branch list with search, a region filter and paging, all kept in the URL.
- Branch form: details, a time zone picker, and an opening hours grid for the week.
- Closures per branch: list, add one, or add one to a whole region.
- Pages for 403 and 404, and a global error notification.

**Seed**: four regions (North, Central and South in NZD with 15 % tax; Australia in AUD with 10 % tax), seven branches (Auckland, Hamilton, Wellington, Palmerston North, Christchurch, Dunedin, Sydney), weekday and Saturday hours, a few closures per region, and users: one admin, one region manager per region, one staff member per branch. The development password is in `appsettings.Development.json`, and the demo container's in `compose.yaml`.

**Tests**

- Each validation rule; the calendar endpoint across a closure and a weekend.
- The authorization matrix: every role against every write endpoint.
- A stale `If-Match` returns 412.
- Frontend: branch form validation and server errors mapped to fields.

**Exit criteria**

- From a clean clone: `docker compose up -d --wait`, `dotnet run -- seed`, `dotnet run`, `pnpm dev`, then sign in as each seeded role and do what the role allows, and nothing more.
- The OpenAPI document and the generated client are committed, and CI checks they are current.
- CI is green: build, unit and integration tests, and frontend lint, typecheck, test and build.

## M2 Catalogue

**Goal**: products, and the physical units behind them.

**Data**

| Table | Columns |
| --- | --- |
| Categories | Id, ParentId (null at the top level), Name, SortOrder |
| Products | Id, CategoryId, Sku, Name, Description, Specs (JSON), TurnaroundMinutes, IsActive, RowVersion |
| Assets | Id, ProductId, BranchId, AssetTag, SerialNumber, Status (`InService`, `UnderRepair`, `Retired`), AcquiredOn, RowVersion |
| AssetStatusChanges | Id, AssetId, FromStatus, ToStatus, Reason, At, By |

The indexes follow the list queries. Products are indexed by (Name, Sku) and (CategoryId, Name, Sku), so a page in the default order is read in index order instead of sorting every match. Assets are indexed by tag, by (ProductId, BranchId, Status) for stock and, from M3, availability, and by (BranchId, Status, AssetTag) for a branch's list.

**API**

- `GET /api/categories` returns the tree: top-level categories with their subcategories, by sort order and then name, each with a product count. `GET /api/categories/{id}` returns one category. Admins create categories (`POST`: a name and an optional top-level parent), rename and move them (`PUT`: a name and a position among the categories with the same parent), and delete them (`DELETE`: only a category with no subcategories and no products; otherwise 409 `CONFLICT`). A category keeps its parent.
- `GET /api/products?q&categoryId&active&sort&page&pageSize`, `GET /api/products/{id}`, `POST`, `PUT`. `q` matches part of the SKU or name; a top-level `categoryId` includes its subcategories; `sort` is `name` (the default), `-name`, `sku` or `-sku`. Each product in the list carries the number of its assets that are not retired.
- `GET /api/products/{id}/stock`: for each branch that holds the product's assets, the count per status.
- `GET /api/assets?productId&branchId&status&q&page&pageSize`, `GET /api/assets/{id}`, `POST`, `PUT`. `q` matches part of the tag or serial number, and the list is ordered by tag. Admins add assets (`POST`: tag, product, branch, serial number and acquisition date; a new asset is in service) and correct them (`PUT` with `If-Match`: the serial number and acquisition date only).
- `POST /api/assets/{id}/status` with the new status, a reason and `If-Match`: admins anywhere, region managers in their region. The change and its `AssetStatusChanges` row are saved together. `GET /api/assets/{id}/status-changes` returns the history, newest first, with who made each change. From M20 it moves a unit only to `Retired`: going under repair and coming back are done by repairs.

**Rules**

- Categories are two levels deep, and products belong to a second-level category. A category's name is unique among the categories with the same parent, ignoring case.
- `Sku` and `AssetTag` are unique. Asset tags match `^[A-Z]{3}-[0-9]{4}$`.
- A SKU is up to 20 capital letters and digits, with single hyphens between them (`EXC-17`). Unlike branch codes and asset tags, it can be changed. A product has at most 20 specifications, each a name (unique within the product, ignoring case) and a value. Turnaround is 0 to 10,080 minutes (a week), and from M7 a check constraint holds the database to it too: the branch board relies on it.
- `Retired` is final (409 `INVALID_TRANSITION`), and a status change must change the status (a field error otherwise).
- From M5, a unit checked in damaged goes to `UnderRepair` through `IAssetRepairs`, with a status change that names the order and repeats the note. A unit already under repair or retired stays as it is. From M20 the same call also opens a repair for it.
- An asset cannot have been acquired after today in its branch's time zone.
- An asset's branch is set when it is created. Assets move between branches by a transfer (M8).
- From M5 on, an asset that is out on rent cannot change status.

**UI**

- Catalogue browser: a category tree and a product table with server-side search, sorting and paging, a debounced search box, and the state in the URL.
- Product page: details, specs, and assets grouped by branch with counts per status.
- Asset list and form; a status change dialog with a reason; the status history.

**Seed**: 12 categories (four top-level ones with two subcategories each), 60 products in families of generic equipment in a few sizes, two of them inactive, and 600 assets spread over the branches by weight. About one asset in twenty-five is under repair and one in a hundred retired, each with the status change that put it there.

**Tests**: search, paging and sorting; uniqueness; status rules; authorization (a region manager changes asset status only in their region).

**Exit criteria**: the catalogue screens work with the seed data; the list queries use indexes, checked once in the execution plan and noted in the pull request; CI is green.

## M3 Availability

**Goal**: answer "how many can I have, where, and when", and never book one unit twice.

**Data**

| Table | Columns |
| --- | --- |
| Bookings | Id, GroupId, AssetId, Kind (`Hold`, `Order`, `Maintenance`, and `Transfer` from M8), StartAt, EndAt, BlockedUntil, Status (`Active`, `Released`), ExpiresAt (holds), OrderLineId (orders), Note, and the audit columns (releasing a booking, ending an order's booking at its actual return, and moving a transfer's booking to its actual dispatch or receipt, are its only updates) |
| IdempotencyRecords | Id, UserId, Key, RequestHash, StatusCode (0 while the request runs), ContentType, ResponseBody, CreatedAt |

Bookings created by one request share a `GroupId`, a time-ordered GUID. Index: `Bookings (AssetId, StartAt) INCLUDE (BlockedUntil, ExpiresAt)`, filtered on `Status = 'Active'`; queries name the status as a literal, because a parameter cannot match a filtered index. A second filtered index on `ExpiresAt` finds the active holds that have expired. Check constraints keep `EndAt > StartAt` and `BlockedUntil >= EndAt`, and `ExpiresAt` set for holds and only for holds.

**Rules**

1. Periods are half-open, `[StartAt, EndAt)`: a booking that ends at 10:00 and one that starts at 10:00 do not overlap.
2. `BlockedUntil = EndAt + the product's turnaround`. Two bookings of the same asset conflict when `a.StartAt < b.BlockedUntil AND b.StartAt < a.BlockedUntil`.
3. A booking is live when its status is `Active` and, for a hold, `ExpiresAt` is in the future. An expired hold stops counting at once; a background service marks it `Released` every minute.
4. An asset can be allocated when it is at the branch, `InService`, and has no live booking that conflicts.
5. Holds and order bookings must start and end within the branch's opening hours on open days, from the M1 calendar: the start from opening until before closing, the end from opening up to closing. The days between may be closed, so a weekend hire runs from Friday to Monday. Maintenance blocks may cover any time, and an order's booking ends at the actual return when it is checked in, whenever that is.
6. Requests carry branch-local date-times in whole minutes, without an offset (`2027-03-01T08:00`). The API converts them with the branch's zone and applies the daylight saving rules from Conventions. Responses carry instants with the branch's offset at that instant. A hold, an order or a maintenance block starts no earlier than the current minute and no more than 365 days ahead, and covers at most 365 days.
7. Allocation picks the free assets the caller prefers first: an order that is edited prefers the units it had, and a confirmed quote the units of the holds it converts. It takes the rest by best fit, the unit whose free stretch around the period is shortest first, as the M8 section describes; before M8 it took them in asset-tag order.
8. A hold lasts 15 minutes and can be released early.

**Allocation under concurrency**

In one transaction, run through EF Core's execution strategy so that deadlocks are retried:

1. Lock the candidate assets: `SELECT Id FROM Assets WITH (UPDLOCK, ROWLOCK) WHERE ProductId = @productId AND BranchId = @branchId AND Status = 'InService' ORDER BY Id`.
2. Find which of them have no conflicting live booking, and, from M8, read the free ones' live bookings on either side of the period for best fit (rule 7).
3. If there are fewer than requested, roll back and return 409 `NOT_AVAILABLE` with the number that are free.
4. Otherwise insert the bookings and commit.

Every allocation of the same product at the same branch waits at step 1, so two requests can never take the same unit. Requests for other products or other branches are not blocked. If saving the bookings fails, they are detached from the change tracker, so a retry starts clean.

`IAvailabilityService` is the module's interface for other modules:

- `HoldAsync` places a hold in a transaction of its own, run through the execution strategy.
- `AllocateAsync` runs steps 1 to 4 inside the caller's transaction, short of the commit. Orders use it in M5 to allocate and save the order in one transaction. It can be limited to the units the caller prefers, as a swap at check-out is.
- `BlockAsync` blocks chosen assets for maintenance. It locks them the same way, so a block and a hold for one asset never both succeed. A block has no turnaround and is refused when any of the assets has a conflicting live booking.
- `CountAsync` counts units in service and free, as `GET /api/availability` does, and can count chosen bookings as released, such as those of an order being edited.
- `ReleaseAsync` releases a group's active bookings, and `ReleaseBookingsAsync` releases chosen bookings, such as an order's.
- `EndBookingsAsync` ends chosen bookings at an order's actual return, earlier or later than planned, and keeps the turnaround they were booked with. A booking that had not started by then is released.

**API**

The queries are open to every signed-in user. A unit counts as free for a period when it is in service at the branch and no live booking conflicts with the period plus the product's turnaround, as allocation decides. Periods are branch-local, as in rule 6, and may lie in the past. Queries name the booking status as a literal and seek the bookings index once per asset.

- `GET /api/availability?branchId&productId&from&to`: units in service, units free, and the free asset IDs in tag order, for up to 365 days.
- `GET /api/availability/search?branchId&categoryId&q&from&to&page&pageSize`: active products by name, each with its units in service and free, in one query. A top-level category includes its subcategories.
- `GET /api/availability/nearby?productId&branchId&from&to`: the other active branches of the region with their counts, most free first, for when the chosen branch has none.
- `GET /api/availability/calendar?branchId&productId&month=2027-03`: units in service now, and for each date whether the branch is open and how many units are free for all of that day's opening hours. Closed days have no free count.
- `GET /api/availability/timeline?branchId&productId&from&to`: for up to 31 days, the product's turnaround and each asset that is not retired, by tag, with the live bookings whose period or turnaround falls in the range.
- `POST /api/availability/holds` with `Idempotency-Key`: a branch, a product, 1 to 20 units, and a branch-local start and end.
  - It answers 201, without a `Location` header, with the group ID, the times, the expiry and the held assets.
  - When too few units are free it answers 409 `NOT_AVAILABLE`.
  - Staff hold at their home branch, region managers in their region, and admins anywhere; anyone else gets 403.
- `DELETE /api/availability/holds/{groupId}` releases a hold early, for the same people, and answers 204. Releasing one that has expired or been released changes nothing; an unknown group answers 404.
- `POST /api/availability/maintenance` with `Idempotency-Key`: 1 to 20 assets of one branch, a branch-local start and end, and a note of up to 200 characters.
  - The period may be any time, open or not. Retired assets cannot be blocked.
  - It answers 201 with the group ID, the times, the note and the assets.
  - When any asset is booked in the period, turnaround included, it answers 409 `CONFLICT` with the booked tags in `detail`.
  - Region managers block assets in their region and admins anywhere.
- `DELETE /api/availability/maintenance/{groupId}` ends a block, for the same people, and answers 204 or 404.

**UI**

Three views under Availability, switched at the top of each; the calendar and the timeline keep the branch and the product. Everything chosen is kept in the URL, and branch-local times are entered as the API takes them.

- Availability search: branch, a date-time range in branch time, and a category or text; a top-level category includes its subcategories. Results show free and total counts, coloured by whether all, some or none are free, with links to the product's calendar and timeline, and "check nearby branches" when nothing is free. It starts at the user's home branch, tomorrow from 08:00 to 17:00.
- Product calendar: a month grid, Monday first, with each day coloured by the units free for all of its opening hours and showing those hours or the reason it is closed. A day opens the timeline from that day.
- Timeline: one row per asset and one bar per booking (hold, order, maintenance, with turnaround shaded) for one product at one branch over one or two weeks. Each day is placed by its own midnight at the branch, so the 23- and 25-hour days when daylight saving changes are drawn to scale. A bar's label gives its kind, times, turnaround and expiry.
- A maintenance block dialog for admins and the branch's region manager, opened from the timeline, where they can also remove a block from its bar after a confirmation. The dialog sends an `Idempotency-Key`: it keeps the key to send again after a lost answer, and takes a new one once the API has answered, so a corrected request is not refused as a reused key.

**Tests**

- Unit: an overlap table covering touching periods, turnaround, containment and identical periods, with zero-length periods rejected; conversion at both New Zealand daylight saving changes; opening-hours checks.
- Integration: a hold succeeds or fails depending on availability; an expired hold no longer counts; a repeated request returns the same hold; the same key with a different body returns 422.
- Concurrency: 50 parallel hold requests for the last free unit give exactly one 201 and 49 responses of 409, and the database holds one live booking for that unit. Holds for two different products at the same branch both succeed.
- The calendar and search queries use the bookings index, checked once in the execution plan and noted in the pull request.

**Seed**: maintenance blocks for about one in-service asset in twenty, each from 08:00 on its first day to 17:00 on its last (one to three days) in branch time, starting one to 28 days after the seed runs. They are matched by asset tag: an asset that has ever had a maintenance block gets no other, and a period with another booking is skipped.

**Exit criteria**: the concurrency tests pass in 10 CI runs in a row; every rule above has a test that names it; CI is green.

## M4 Customers and pricing

**Goal**: an exact price for any product, period and customer, with the working shown.

**Data**

| Table | Columns |
| --- | --- |
| Customers | Id, Code, Name, Type (`WalkIn`, `Account`), DiscountPercent, Email, Phone, IsActive, RowVersion |
| PriceLists | Id, Name, RegionId (null for the default list), Currency, ValidFrom, RowVersion |
| PriceRates | PriceListId, ProductId, HalfDayRate (optional), DayRate, WeekRate, MonthRate, MinimumCharge |

All rates and amounts exclude tax.

**Customers**

Customers belong to the whole company, not to a branch:

- Every signed-in user finds, adds and changes customers. Only admins give or change a discount: anyone else gets 403 for a new customer with a discount other than 0, or for an update that changes the stored discount.
- `Code` is `CUS-` and the ID padded to five digits, such as `CUS-00042`, with more digits once the IDs need them. The database computes it.
- A walk-in customer needs a phone number and has no discount. An account customer needs an email, and may have a discount of 0 to 50 percent, in hundredths of a percent. A check constraint keeps the discount rule in the database too.
- Customers are not deleted. An inactive customer keeps its history and cannot be chosen for new orders (M5).

**Price lists**

- Every signed-in user reads price lists; only admins create and change them.
- A list belongs to a region, or is a default list when it has none. A regional list's currency is its region's.
- Each region, and the default prices, have at most one list per `ValidFrom` date. A unique index on (RegionId, ValidFrom) backs this, for lists without a region too.
- A list's region and currency are fixed once it exists. A new version is a copy with a later `ValidFrom`; the old version stays, so earlier quotes can still be explained.
- Rates are whole cents, up to 9,999,999.99. The day, week and month rates are above 0. The half-day rate is optional; when there is one, it is above 0 and at most the day rate. The minimum charge is 0 or more. A check constraint keeps these rules in the database too.
- In JSON, rates are amount strings such as `"180.00"`, without a currency: the list states its currency once.
- `GET /api/price-lists/{id}` has a row for every active product, and for every inactive one the list still prices. A product the list does not price has null rates.
- Saving the rates replaces all of them at once: products left out lose their rates. It needs `If-Match`, and gives the list a new version.

**Choosing the price list**

For a branch and a pickup date, use the region's list with the latest `ValidFrom` on or before that date. If the region has none, use the default list chosen the same way. A list's currency must match its region's currency, so the Australian region needs its own list. A product with no rate in the chosen list cannot be priced: 422 `NO_PRICE`.

The pickup date is the branch's local date. Only regional lists in the region's currency count, so if a region's currency changes, its older lists stop applying. The default list applies only when it is in the region's currency; otherwise there is no price either.

**Chargeable time**

Measured on the branch's local wall clock, so a day across a daylight saving change is still one day:

1. Duration = local return time − local pickup time.
2. Subtract a grace period of 60 minutes.
3. If what is left is 4 hours or less and the product has a half-day rate, the hire is one half day.
4. Otherwise, chargeable days = what is left, rounded up to whole 24-hour periods, and at least 1.

**Rental charge**

For `n` chargeable days, the charge is the cheapest combination of days (1), weeks (7) and months (28). A week or a month may cover more days than remain:

```
cost[0] = 0
cost[n] = min(cost[n - 1] + DayRate,
              cost[max(0, n - 7)] + WeekRate,
              cost[max(0, n - 28)] + MonthRate)
```

Example with DayRate 180, WeekRate 720 and MonthRate 2,160: 3 days cost 540; 5 days cost 720 (a week is cheaper than 5 × 180 = 900); 9 days cost 1,080 (a week plus 2 days); 30 days cost 2,520 (a month plus 2 days). The breakdown records the units used, for example `1 × week, 2 × day`. When two combinations cost the same, the one with fewer units wins, and after that the smaller unit: at these rates 4 days are `1 × week`, and 21 days are `1 × month`.

**Totals**

1. Line gross = rental charge × quantity, but at least MinimumCharge × quantity. A half-day hire uses HalfDayRate as the rental charge, or one day's charge when that is less (M9).
2. Line discount = line gross × the customer's discount percent, rounded to cents.
3. Line net = line gross − line discount.
4. Subtotal = the sum of line nets. Tax = subtotal × the region's tax rate, rounded to cents. Total = subtotal + tax.

Rounding happens at steps 2 and 4 only.

**Pure calculator**

`PriceCalculator.Calculate(PricingInput) → PriceQuote`. The input holds the local pickup and return times, the lines (each with its product's rates and a quantity), the discount and the tax rate; there is no database and no clock. A separate loader resolves the price list and the customer: `IPricingService.QuoteAsync`, which the orders in M5 use too. It returns the quote with the branch, the customer, the price list, each product's rates, the discount and the tax rate it used, so an order can keep them.

Each line has its own chargeable time, because only a product with a half-day rate can be billed a half day. The quote holds each line's chargeable time, units, rental charge for one unit, whether the minimum charge applied, gross, discount and net; then the gross, discount, subtotal, tax and total of the whole quote.

**API**

- `GET /api/customers?q&type&active&sort&page&pageSize`, `POST`, `GET /api/customers/{id}`, `PUT` with `If-Match`. `q` matches part of the code, name, email or phone; `sort` is `name` (the default), `-name`, `code` or `-code`.
- `GET /api/price-lists` (default lists first, then by region name, newest version first), `POST`, `GET /api/price-lists/{id}`, `PUT` for the name and `ValidFrom`, `PUT /api/price-lists/{id}/rates` for all rates at once, and `POST /api/price-lists/{id}/copy` to start a new version with a later `ValidFrom`. The changes need an admin; `PUT` needs `If-Match`.
- `POST /api/pricing/quote`: returns a `PriceQuote` with the breakdown and saves nothing. The request has the branch, an optional customer, `pickupAt` and `returnAt` in the branch's local time (whole minutes, at most 365 days apart), and 1 to 50 lines of a product and 1 to 20 units, each product once. The branch, customer and products must exist and be active. Every signed-in user may get a quote at any branch. The answer gives every amount as money, and the times as instants at the branch's offset.
- `POST /api/pricing/adjust-rates`: the price list editor's "+x %". It takes a percentage from -50 to 100, in hundredths, and rates, and returns each rate × (1 + x / 100), rounded to cents half away from zero. It saves nothing and needs an admin.

**UI**

- **Customers**:
  - The list searches code, name, email and phone. It filters by type and status, sorts by code or name, and pages, with all of it kept in the URL.
  - One form adds and changes a customer, saving with `If-Match`.
  - Everyone sees the discount; only admins can change it. An admin who turns an account into a walk-in clears its discount.
- **Price lists**:
  - Every list, in the API's order. An admin makes a new version by copying one.
  - The editor, for admins, is a grid of products by rates:
    - Changed cells are highlighted, but the same amount typed another way, such as `168` for `168.00`, is no change.
    - "+x %" adjusts the selected products through the API.
    - Saving replaces all rates with `If-Match`. A product whose rates are all empty stops being priced.
    - The API's field errors land on their cells.
  - Everyone else reads the rates.
- **Quote calculator**:
  - In: a branch, a period on its clock, an optional customer, and products with quantities, all kept in the URL.
  - Out, exactly as staff will see it on orders:
    - the price list used;
    - each line's chargeable time, units, rental and minimum charges, discount and net;
    - the totals.
  - Every amount is shown as the API sent it. `NO_PRICE` shows its reason.

**Tests**

- Table-driven cases for every rule, including the examples above, a weekend across a daylight saving change, the grace boundary at exactly 60 minutes, the half-day boundary, the minimum charge, and discount rounding at half a cent.
- Property tests (FsCheck): a longer hire never costs less; the charge never exceeds days × DayRate; no amount is negative.
- Price list choice: region against default list, `ValidFrom` boundaries, currency mismatch rejected.
- Authorization: only admins edit price lists and everyone signed in can get a quote.

**Seed**: 48 made-up customers. 24 are walk-ins with names from Bogus. 24 are account customers named from generic words and native trees, never places; 15 of them have discounts from 5 to 20 %. One customer of each type is inactive. Four price lists:

- the default NZD list and the Australian list, both from 1 January 2026;
- North's own list from the same day, 5 % above the default;
- North's next version from 1 July 2027, 3 % above that, without the inactive products.

Central and South use the default list. A product's day rate follows from its subcategory and its size. A week costs four days and a month twelve. Products up to 150 a day have a half day at 60 % of a day, and products under 80 a day have a minimum charge of 40. Customers are matched by name, and lists by region and start date.

**Exit criteria**: every rule has tests that name it; the property tests run in CI; the calculator page shows the same numbers as the API.

## M5 Orders

**Goal**: the whole rental, from quote to close, built on the earlier modules.

**Data**

| Table | Columns |
| --- | --- |
| Orders | Id, Number, BranchId, CustomerId, Status, PickupAt, ReturnAt, PickupDate, ReturnDate, ActualPickupAt, ActualReturnAt, QuoteValidUntil, PriceListId, Currency, DiscountPercent, TaxRate, Gross, Discount, Subtotal, Tax, Total, Notes, RowVersion, audit columns |
| OrderLines | Id, OrderId, ProductId, Quantity, RatesSnapshot (JSON), IsHalfDay, ChargeableDays, Breakdown (JSON), Gross, Discount, Net |
| OrderLineAssets | Id, OrderLineId, AssetId, BookingId, PickedUpAt, ReturnedAt, ReturnCondition, ReturnNote |
| OrderEvents | Id, OrderId, Type, FromStatus, ToStatus, At, By, Data (JSON); insert only |

Order numbers come from a SQL Server `SEQUENCE` and are formatted as `<BranchCode>-<000000>`; a number taken by a transaction that rolls back is not used again, so numbers can have gaps.

- `PickupDate` and `ReturnDate` are the branch-local dates of the planned times, for the order list's filters and the branch board.
- An order keeps what it was last priced with: the price list, the customer's discount and the region's tax rate, and each line's rates. Check-in prices the actual period from these.
- Check constraints hold the rules the database can see: the status names; actual times only in the statuses that record them, with the return after the pickup; totals that add up; quantities of 1 to 20; one line per product; JSON where JSON is stored; a returned unit with its condition.
- Events are insert only: saving a change to an event, or its removal, throws before anything reaches the database.

**State machine**

```mermaid
stateDiagram-v2
    [*] --> Quote
    Quote --> Quote: edit
    Quote --> Reserved: confirm
    Quote --> Cancelled: cancel
    Reserved --> Reserved: edit
    Reserved --> OnRent: check out
    Reserved --> Cancelled: cancel
    OnRent --> Returned: check in
    Returned --> Closed: close
```

| Action | From → to | Rules |
| --- | --- | --- |
| create | → Quote | Priced with the current list; holds no stock; valid until 14 days later (branch-local date) |
| confirm | Quote → Reserved | The quote is still valid and its pickup date has not passed (branch-local). Re-prices with the current list and stores the rates snapshot, then allocates every line in one transaction. Holds the caller placed at the branch for the order's products are converted: released, and their units preferred. If a line cannot have its units, 409 `NOT_AVAILABLE` leaves the order a quote and the holds as they were |
| edit | Quote → Quote | Re-priced with the current list; valid for 14 days again. An expired quote is edited to price it again |
| edit | Reserved → Reserved | Re-priced with the current list; the order gives up its units and is allocated again, preferring the same units, in one transaction; if any line cannot be allocated, nothing changes |
| check out | Reserved → OnRent | Not before the pickup date (branch-local). Staff send the tag of each unit that goes out, every unit once; tags are read in capitals without surrounding spaces. The allocated tag confirms the unit. Another tag swaps in that unit, which must be the same product, at the branch, in service and free for the order's period; a unit under repair or retired must be swapped. Records the actual pickup |
| check in | OnRent → Returned | Every unit once, with its condition; a damaged unit needs a note and goes to `UnderRepair`. Records the actual return, which comes after the check-out. Re-priced from the actual pickup to the actual return with the rates snapshot. Each booking ends at the actual return. From M8 a check-in may take some of the units, and the order stays on rent until the last is back: see Partial returns in M8 |
| close | Returned → Closed | Totals become final |
| cancel | Quote or Reserved → Cancelled | Releases the bookings; an optional reason is kept in the event |

`OrderStateMachine` is a pure class holding these rules: given the status, the action and the dates at the branch (today, the quote's last valid day and the pickup date), it returns the new status or the reason for refusing (409 `INVALID_TRANSITION`), and lists the actions allowed now. Every action needs `If-Match`, accepts `Idempotency-Key`, writes an `OrderEvents` row in the same transaction, and gives the order a new version, even when only the event is new. Order responses include `allowedActions`, and the UI shows buttons from it instead of repeating the rules.

**Late and early returns**

- An early return shortens the booking, and the unit is free again after turnaround.
- An order still on rent after its return time is overdue. If its unit has another booking that starts in the next 24 hours, the branch board shows a conflict, and staff swap in another unit when they check the later order out.
- A late return extends the booking to the actual return time even when that overlaps a later booking, because the unit really was not back. The overlap shows as a conflict on the board rather than being hidden.

**Branch board**

`GET /api/branches/{id}/board?date=`, for a branch-local date, today at the branch by default. Staff see their home branch's board, region managers their region's, admins every board; another branch's board is 403, since branches are visible to everyone.

- Pickups: reserved orders whose pickup date is the date, by pickup time.
- Returns: orders on rent whose return date is the date and that are not yet overdue, by return time.
- Overdue: orders on rent after their return time, as of now, whatever the date.
- Expiring quotes: quotes whose last valid day is the date or one of the next two.
- Conflicts, as of now:
  - `Overdue`: a unit still out on an overdue order, with another live booking of it that starts within 24 hours or has started.
  - `LateReturn`: a unit returned late that is still in turnaround over another live booking of it, also when other units of its order are still out (from M8).
  - `OutOfService`: a unit of a reserved order that is under repair or retired, which must be swapped at check-out.
- Transfers (from M8): requested transfers leaving the branch whose dispatch date is the date or before, by planned dispatch, and transfers in transit to the branch, as of now, by planned arrival.
- Each order carries its customer, times, total and unit tags; each conflict names the unit, its order and, for a late unit, the booking it runs into; each transfer its number, both branches, its planned times at each branch's offset and its unit tags.

**Seed**: every active branch with no orders gets twelve, relative to the day the seed runs at the branch and moved to the nearest open day, with pickups an hour after opening and returns an hour before closing: two quotes (one whose last valid day is two days away), three reserved orders (one picked up today, and one tomorrow on the unit of the overdue order, which the board shows as a conflict), two orders on rent (one overdue), a returned order with a damaged unit (one with nothing else booked, sent for repair), two closed orders (one returned a day late), a cancelled quote and a cancelled reservation. The pricing and availability services price them and allocate their units, and their events are by the branch's staff member, at plausible times before the seed runs. A branch that already has orders gets none.

**API**

- `GET /api/orders?branchId&status&customerId&from&to&q&page&pageSize`: latest pickup first. `from` and `to` are branch-local pickup dates; `q` matches part of the order number or the customer's code or name. Only orders in the user's scope are listed.
- `POST /api/orders` (creates a quote), `GET /api/orders/{id}`, `PUT /api/orders/{id}` (edits a quote or a reserved order: the customer, the period, the lines and the notes; the branch stays).
- `POST /api/orders/{id}/confirm`, `/check-out`, `/check-in`, `/close` and `/cancel`. `confirm` takes optional `holdGroupIds`, the holds to convert; `cancel` takes an optional `reason` of up to 200 characters. `check-out` takes `units`, each allocated `assetId` with the `assetTag` that went out; `check-in` takes `units`, each `assetId` with its `condition` (`Good` or `Damaged`) and a `note` of up to 200 characters, from M8 for some or all of the units still out; `close` has no body. A problem with the units is a field error under `units`. Each answers with the order.
- `GET /api/orders/{id}/events`: oldest first, with who did each and, where it applies, the new total, the units, swaps, damaged units or a reason.
- `GET /api/orders/{id}/availability?productId&from&to`: what `GET /api/availability` answers at the order's branch, with the order's own units counted as free, since saving an edit gives them up and allocates again. Added in M6, after the M5 walkthrough found the edit form's counts left them out.
- An order response carries the branch, the customer, the price list, each line with its rates, working and units, the totals as money, `allowedActions` and `version`. Times are instants at the branch's offset.
- A quote is created with the same period rules as a hold: the pickup is not in the past and both ends fall in opening hours. The customer, branch and products must be active, as for a quote. Creating an order at a branch outside the user's scope is 403, since branches are visible to everyone; reading one, or acting on it, is 404.
- An edit, and the re-pricing at confirm, follow the same period rules, except that the pickup must not be earlier than the order's current pickup rather than now: an order whose pickup time has passed can still be edited without moving it.
- `GET /api/branches/{id}/board?date=`.

**UI**

- Order list with filters in the URL.
- New order at `/orders/new`, in four steps: the branch and the customer; the pickup and the return, on the branch's clock, with its opening hours; the lines (product and quantity) with live availability and price; then a review, where the order is saved as a quote or confirmed. The dates come before the lines because availability and the price depend on the period. Opening the review holds the units of every line; going back, saving a quote or leaving the form releases them, and confirming converts them. A line that cannot be held does not stop a quote. If confirming fails once the quote exists, trying again only confirms it; if the API refuses, the quote stays and the form opens it. The same form edits a quote or a reserved order at `/orders/{id}/edit`, without holds: the API allocates a reserved order again when it saves. Its free counts come from the order's availability, so they include the order's own units.
- Order page: header, lines with their price breakdown, assigned units, a status timeline from the events, and buttons for `allowedActions`.
- Check-out dialog (type or scan asset tags) and check-in dialog (condition per unit), each at its own address on the order page (`/orders/{id}/check-out` and `/check-in`).
- An action sends the version it was loaded with and an `Idempotency-Key`. The key stays the same while the same request is sent again after the connection failed, and is new after any answer from the API, which keeps that answer under the key for 24 hours.
- Branch board at `/board`, for a branch the user works at and a date, both in the URL; with no date it shows today at the branch, so a bookmark moves on with the days. It lists the date's pickups and returns, and, as of now, overdue orders, conflicts and expiring quotes, each row linking to its order. It is read again every minute and on request.

**Tests**

- State machine: every pair of state and action, allowed or refused, in one table test.
- Integration: the full flow; confirm fails cleanly when stock is gone; an edit that cannot be satisfied leaves the order unchanged; repeats of create and of every action are idempotent; a stale `If-Match` returns 412.
- Authorization: staff of branch A get 404 for branch B's orders, and lists never include them; region managers see only their region.
- Check-in re-pricing uses the snapshot even after the price list has changed.
- Frontend: the new-order form, and action buttons per state.

**Exit criteria**: the full flow works in the UI for every role, as far as each role is allowed; all the tests above pass in CI.

## M6 Hardening and demo

**Goal**: anyone can run it, see it and trust it.

- One command runs the whole stack: `docker compose --profile app up` builds an API image that also serves the SPA.
  - The `Dockerfile` builds the SPA with Node and the API with the .NET SDK. The runtime image serves the SPA's files, and `index.html` for any other path outside `/api`, so client routes load the app; `/api` answers as it does without the SPA. Files under `assets/`, named by their content, may be cached for a year; `index.html` is checked every time.
  - Compose runs it in the `Demo` environment on `http://localhost:8180`, beside SQL Server. On start it applies the migrations to its own database, `RentalMimicDemo`, and seeds it when it is new, before serving. The session cookie is not `Secure` there, since the demo is plain HTTP on localhost.
  - CI builds the image on every push, starts it with SQL Server, and checks the SPA, a client route and a seeded user's sign-in.
- Playwright tests for the main path (sign in, find equipment, quote, confirm, check out, check in, close) and for a staff member blocked from another branch.
  - `scripts/e2e.sh` builds the image and starts it with `compose.e2e.yaml` on a new database, `RentalMimicE2E`, then runs the tests in Chromium and stops the app. CI runs the same script.
  - The app's clock starts at Tuesday 2 March 2027, 9 am in Auckland (`Clock:Start`, which only the `Demo` environment reads), and the browser's starts there too. Check-out needs the pickup date to have come, so a real clock would make the tests depend on when they run.
  - The main path uses whichever loader is free at Auckland for the period, and types the allocated tag in lower case at check-out. A test fails if the content security policy blocks anything.
- A larger seed, about 10,000 assets and 100,000 bookings, to check query plans and indexes.
  - `dotnet run -- seed-large`, in Development only, builds `RentalMimicLarge` from nothing on the configured server, and never opens the configured database. It applies the migrations and the development seed, then adds 9,400 assets in the seed's mix of products and branches. Each new asset is booked one booking after another, with gaps, from 120 days back to 30 days ahead: mostly orders of one line, priced from the branch's price list and in the status their dates give them, some cancelled; also maintenance blocks, released holds, and quotes, which book nothing. Its random values are fixed, but its dates follow the day it runs, so the counts vary a little.
  - The last build had 10,000 assets, 79,150 orders and 99,236 bookings, and took 2 minutes 45 seconds, on SQL Server 2022 in Docker Desktop on an Apple-silicon laptop, where the amd64 image runs under emulation.
  - To measure, the API runs in Release against that database, with `ConnectionStrings__RentalMimic` naming `RentalMimicLarge` and `Database__MigrateOnStartup=false`. `scripts/measure.sh` signs in and times the main reads at Auckland 20 times each, after as many untimed to warm up, and prints the median and the slowest. Without the warm-up the first run is slower: on an API just started, .NET is still optimising the code it runs, and on a database just built, SQL Server creates statistics during the first queries and compiles some plans again (M7). The timings here are from a second run, which has the same effect. `scripts/query-plans.sql` lists the statements SQL Server has cached, with the reads per run and the indexes each plan seeks or scans. The M6 report has the full timings.
  - The availability reads (search, count, calendar, timeline) all seek `IX_Bookings_AssetId_StartAt_Active` and took 7 to 17 ms. They needed no change.
  - The order list without a status read every order and sorted them by pickup date: 15,537 reads across branches and 3,107 at a branch, about 40 ms either way. Two indexes, on `(BranchId, PickupDate)` and on `PickupDate` with the branch and status included, let it read the orders in that order: now 8 ms at a branch, 11 ms at its 50th page and 20 ms across branches.
  - The search tested each order's customer through the join, and counting its matches took 149 ms. It now finds the matching customers first, then the orders with a matching number or one of those customers: the count takes 24 ms, and the request 126 ms instead of 230. Most of what is left is matching the number, a `LIKE '%…%'` that reads every order's number. That is fine at this size; full-text search would be the next step.
  - The branch board takes about 135 ms and is left as it is. Its two slowest statements are the one that finds the late units behind its conflicts (4,964 reads, 46 ms), which also reads every order ever returned late and so grows with history, and the one that finds reserved orders' units that are out of service (868 reads, 40 ms). Auckland has 676 orders on rent, so an index on status would save little over reading the table. If the history grows, a filtered index on the orders that can still conflict would be the next step.
- OpenTelemetry traces and metrics for API requests and SQL, viewed locally in the standalone Aspire dashboard container.
  - Every request under `/api` except the health check is traced, with a child span for each SQL command it sends, holding the command's text; the values it sends as parameters are not in it. Each run of a background job (releasing expired holds, removing old idempotency records) is a span too, with its SQL under it. The metrics are request durations, SQL command durations and the runtime's own.
  - They leave the process over OTLP, with the logs, only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. Compose sets it for the app, pointing at the dashboard beside it on `http://localhost:18888`, which also listens on `127.0.0.1:4317` for an API started with `dotnet run`. The dashboard keeps everything in memory and asks for no sign-in, so it listens on this machine only. The end-to-end tests turn the export off.
  - A test catches the spans and metrics with in-memory exporters: a request has its server span with its SQL commands under it, and the health check and the SPA's files have none. In CI, the image job reads the dashboard's API and checks that its signed-in request arrived with its SQL.
- A security pass: cookie flags, rate limiting on sign-in, security headers, a dependency audit. The Authorization section gives the rules. CI lists vulnerable NuGet packages, transitive ones included, and runs `pnpm audit`; moderate and higher npm advisories fail it, and low ones go in the milestone report.
- The SPA loads each page's code the first time its route is visited. The first load holds the app shell, sign-in and the home page; React, React Router and TanStack Query are in a chunk of their own, which changes only when they do. The first load went from 1,465 kB (451 kB gzipped) to 966 kB (314 kB gzipped), and no chunk is over 500 kB.
- A README with screenshots and a short demo script.

## M7 Performance and upkeep

**Goal**: close what M6 left open: the reads that grow with history or read every row, and keeping the dependencies up to date.

- The first measurement on a database just built is no slower than the next. Updating the statistics when the larger seed finishes was tried and changed nothing: the slower first run came from .NET optimising an API just started, and from SQL Server compiling some plans again as it created statistics. `scripts/measure.sh` now sends every request as many times untimed first. On a new database and a new API, its first run is within a few milliseconds of a second one: the calendar 15.5 and 14.5 ms, where it had been 40.9 ms, and the board 137.1 and 132.6 ms.
- The branch board reads only what it shows. Each list and each kind of conflict finds its orders or units in an index first, and only then reads them: the branch's orders on rent past their return, those returned in the last 7 days (no turnaround is longer), its quotes, and its units not in service. A new index on `Orders` (branch, status and actual return, with the planned return and the quote's last day) serves the first three. Before, the late units and the lists of overdue orders and expiring quotes read every order of the branch, and the units out of service every order line and unit. On the larger seed the board went from 132.6 ms to 23.6 ms, and the late units from 4,982 reads to 713 (29 for the orders, 684 for their units).
- The searches that match any part of a value were measured at size. M6's measurement of the order search had searched for `null`, which no order matches: `scripts/measure.sh` read the customer's name from a field an order response does not have. With real terms the search took about 120 ms, and up to 1.3 s when SQL Server chose to read the orders newest first until it had a page of matches, looking each one up and testing its customer through a subquery: a term that matches few orders never fills the page. The matching customers are now found first and passed as a list of ids (as the subquery when more than 1,000 match, under SQL Server's 2,100 parameters), and the pickup-date index includes each order's number and customer, so the orders are tested in the index. The search now takes 31 ms for a customer, 57 ms for part of an order number and 50 ms when nothing matches. Passing the ids as one JSON parameter was slower, up to 624 ms. The asset search reads all 10,000 assets in about 24 ms whatever the term, and is left as it is. The SQL Server image the project uses has no full-text search.
- Dependabot proposes version updates (`.github/dependabot.yml`) for npm, NuGet, the .NET SDK in `global.json`, GitHub Actions and the images in `compose.yaml`: on Monday mornings, New Zealand time, with the minor and patch updates of each ecosystem in one pull request and major updates one by one, and only for releases at least 7 days old. Major versions of the SDK and of the packages released with the .NET runtime are ignored: they change with the target framework, by hand. So are major versions of `@types/node`, in the back office and the storefront, whose types follow the Node version the project runs (24). Two things are left out. The Dockerfile's base images are floating tags (`node:24-alpine`, `10.0`) that take each patch when the image is built, and their major versions follow the project's Node and .NET versions. The SQL Server image is pinned in both `compose.yaml` and the integration tests and runs the development databases, so it is updated by hand. pnpm 12 writes `pnpm-lock.yaml` as two YAML documents when the project pins its pnpm version, which GitHub's dependency graph does not read: Dependabot still proposes the frontend's updates, but raises no security alerts for it, and `pnpm audit` in CI remains the check.
- Images (M15, `.github/workflows/publish-images.yml`): once CI has passed on `main`, a workflow builds the app image and the storefront image and pushes them to GitHub's container registry as `ghcr.io/<owner>/rental-mimic` and `ghcr.io/<owner>/rental-mimic-storefront`, tagged with the commit. It signs in with the workflow's own token and needs no cloud account; a pull request publishes nothing. Run by hand it only builds, unless asked to push. A package's visibility is the owner's to check on GitHub after the first push.
- CodeQL (M15, `.github/workflows/codeql.yml`) scans the C# and the TypeScript without building them, on pushes to `main`, on pull requests and every Sunday; its findings show under the repository's Security tab.
- minimatch, under ESLint, moves to 11.0.10, past its low advisory, so `pnpm audit` reports nothing. pnpm took it on 8 December, once the fix was 7 days old.

**Exit criteria**: each change is measured on the larger seed before and after, and the design records the numbers; the board and the searches return what they did before, with tests; `pnpm audit` reports nothing; CI is green.

## M8 Transfers and partial returns

**Goal**: move units between branches, take an order's units back one at a time, and allocate units so that long free stretches stay intact.

**Transfers**

A transfer moves 1 to 20 assets from one branch to another, and is the only way an asset changes branch. It belongs to a new module, Transfers, which books the units through Availability, moves the assets through Catalogue and reads the calendars of Branches.

| Table | Columns |
| --- | --- |
| Transfers | Id, Number, FromBranchId, ToBranchId, Status (`Requested`, `InTransit`, `Received`, `Cancelled`), DispatchAt, ArriveAt, DispatchDate, ArriveDate, DispatchedAt, DispatchedBy, ReceivedAt, ReceivedBy, CancelledAt, CancelledBy, CancelReason, Note, RowVersion, audit columns |
| TransferAssets | Id, TransferId, AssetId, BookingId |

- `Number` is `TRF-` and the ID padded to five digits, computed by the database as customer codes are. `DispatchDate` is the planned dispatch's date at the source, and `ArriveDate` the planned arrival's at the destination, for the lists and the board. Indexes: (FromBranchId, Status, DispatchDate) and (ToBranchId, Status, ArriveDate).
- Check constraints hold the rules the database can see: the status names; two different branches; the arrival after the dispatch; the actual times, with who recorded them, only in the statuses that record them, and the receipt after the dispatch.

```mermaid
stateDiagram-v2
    [*] --> Requested
    Requested --> InTransit: dispatch
    Requested --> Cancelled: cancel
    InTransit --> Received: receive
```

| Action | From → to | Rules |
| --- | --- | --- |
| request | → Requested | Two different active branches. Each asset is at the source and not retired. The dispatch is a time on the source's clock and the arrival one on the destination's, as rule 6 of M3 has them; the dispatch falls in the source's opening hours as a start, and the arrival in the destination's as an end. The dispatch is not in the past and at most 365 days ahead; the arrival is after it and at most 30 days later. Books each unit from the dispatch on; a unit with a live booking that blocks it after the dispatch, turnaround included, is refused with 409 `CONFLICT`, its tag in `detail` |
| dispatch | Requested → InTransit | Not before the dispatch date at the source. Every unit is still at the source and not on an order on rent. A unit sent before the planned time must have no other live booking that is not over, and its booking then starts at the actual dispatch. Records the actual dispatch |
| receive | InTransit → Received | Records the actual receipt. Moves the assets to the destination and ends their bookings there. A unit under repair stays under repair |
| cancel | Requested → Cancelled | Releases the bookings; an optional reason of up to 200 characters is kept |

`TransferStateMachine` is pure, as `OrderStateMachine` is: given the status, the action and today and the dispatch date at the source, it returns the new status or the reason for refusing (409 `INVALID_TRANSITION`), and lists the actions allowed now. Every action needs `If-Match`, accepts `Idempotency-Key` and gives the transfer a new version. A transfer response includes `allowedActions`: the actions its status allows that the user may take.

**Units in transit**

- A transfer books each unit with a booking of a new kind, `Transfer`, from the planned dispatch. Until the unit is received the booking has no end: `EndAt` is the planned arrival and `BlockedUntil` is 31 December 9999. So after the dispatch no hold, order or maintenance block can take the unit at the source, and the destination cannot book it before it is there: a unit in transit can be booked at neither branch. The booking's note names the transfer and its destination, such as `TRF-00012 to HAM01`: the request saves the transfer first, in the same transaction, for its number.
- Requesting a transfer locks its assets as a maintenance block does, so a transfer and a hold for one unit never both succeed. Bookings that end before the dispatch stay as they are: a unit can go out on hire up to its dispatch.
- At receipt the booking ends at the actual receipt, with no turnaround, and the asset moves to the destination in the same transaction, through `IAssetMoves` in Catalogue. From then on it is a candidate at the destination.
- Cancelling releases the bookings.
- The availability queries count bookings, so they need no change: a unit in transit is in service at the source and never free. The timeline draws a transfer's bar to the edge of its range, with its number and destination.
- Dispatch reads the order units' table to find a unit on hire, and the branch board reads the transfers' table, as queries may; neither module calls the other.

**Authorization**

| Action | Who |
| --- | --- |
| List and read | Anyone who works at either branch: staff at their home branch, region managers in their region, admins everywhere. Anyone else gets 404 |
| Request and cancel | Region managers when both branches are in their region, and admins for any two branches. Anyone else gets 403 |
| Dispatch | Anyone who works at the source |
| Receive | Anyone who works at the destination |

**API**

- `GET /api/transfers?branchId&direction&status&page&pageSize`: the latest dispatch first. With `branchId`, `direction` is `out`, `in` or both; only transfers in the user's scope are listed.
- `POST /api/transfers` with `Idempotency-Key`: the two branches, `dispatchAt` and `arriveAt` on each branch's clock in whole minutes, the asset IDs, and an optional note of up to 200 characters. It answers 201 with the transfer.
- `GET /api/transfers/{id}`, and `POST /api/transfers/{id}/dispatch`, `/receive` and `/cancel` (with an optional `reason`), each with `If-Match` and `Idempotency-Key`, answering with the transfer.
- `GET /api/transfers/candidates?branchId&productId&dispatchAt`: the product's units at the branch that are not retired, each with whether it can go at that time, or the booking that stops it, for the request form.
- A transfer response carries both branches, the planned and actual times as instants at each branch's offset, who recorded the actual ones, the units with their tags and products, `allowedActions` and `version`.

**Partial returns**

- Check-in takes some of an order's units, each once and at least one, with its condition as before. The order stays on rent until its last unit is back; then it becomes Returned, and its actual return is the last unit's. Each unit's booking ends at its own return.
- For `OrderStateMachine`, check-in keeps an order on rent while units are still out, and makes it Returned with the last ones; the caller says which. Each check-in writes an event with the units that came back.
- Each unit is priced from the actual pickup to its own return, with the order's rates snapshot. A unit still out is priced to the planned return, or to the latest check-in once the planned return has passed, until it comes back, so the total is provisional until then. A line's units that share a period are priced together: a line has one part per period, each with its units, chargeable time, working and rental charge for one unit. The minimum charge applies per unit, a line's gross is the sum of its parts, and the discount and the tax are as before. A line priced for one period has one part, so the calculator's results for whole orders do not change. A breakdown stored before M8 reads as one part.
- The order response gives each unit's return, and each line's `parts`: their quantity, tags and `returnedAt` (null for the units still out), with the chargeable time, working, rental charge and gross. A unit not on the order, or already back, is a field error under `units[i].assetId`. An order with units still out after its return time is overdue. The board's conflicts look at each unit: one still out is `Overdue`, one back late is `LateReturn`.

**Best-fit allocation**

- Rule 7 of M3 changes: after the units the caller prefers, allocation takes the free unit whose free stretch around the period is shortest. A unit's stretch runs from the end of its previous live booking, turnaround included, or from now if that is later, but from no later than the period's start, to the start of its next live booking. A stretch with no next booking has no end, and comes after every stretch that has one, the shortest lead first. The asset tag breaks ties.
- `BestFit` is a pure ranking of the free units, given each one's neighbouring bookings; allocation reads them for the free candidates in its transaction, under the locks it already takes.
- Property tests (FsCheck): only free units are ranked, each once, the preferred ones first; with none preferred, taking the first unit leaves a longest free stretch among the units at least as long as any other choice would, where a stretch without an end is longer than one with an end, and of two without an end the one that starts earlier; the ranking does not depend on the order the units come in.
- Measured on the larger seed with `scripts/measure-allocation.sh`, in Release, at AKL01 for its product with the most free units (160 in service, with 2,034 bookings), 20 timed runs after 20 to warm up, twice for each build. A hold of one unit took a median of 26 and 31 ms before best fit, and 31 ms both times after. Confirming a quote for one unit took 47 and 43 ms before, and 48 and 49 ms after. Reading the free units' neighbours costs a few milliseconds at most, about as much as the runs differ from each other.

**UI**

- Transfers in the menu, for everyone: the list, with its filters in the URL; a transfer page with its units, its times on each branch's clock and the buttons from `allowedActions`; and, for region managers and admins, a form at `/transfers/new`: the two branches, the dispatch and the arrival on each branch's clock with its opening hours, then the units, by product, from the candidates.
- The branch board lists the requested transfers to dispatch on the date or before, and the transfers in transit to the branch, each linking to its transfer.
- The check-in dialog lists the units still out, each with a tick for coming back, all ticked at first, and its condition. The order page shows each unit's return, and a line's parts when it has more than one.

**Seed**: each region with two branches or more gets four transfers from its first branch by code to its second, one in each status: received last week, in transit to arrive tomorrow, requested to go today, and cancelled. Each takes units with nothing booked from its dispatch on. They are requested by the region's manager, dispatched by the source's staff and received by the destination's. Australia, with one branch, gets none. Each branch gets an order on rent with two units, one of them back. `seed-large` adds transfers for new assets in a region with another branch. About one in twenty arrived from that branch by a transfer received before its first booking, and about one in a hundred has a transfer to it requested after its last. These draw on random values of their own, so the rest of the large seed stays as it was.

**Tests**

- Unit: `TransferStateMachine` in one table test; the best-fit ranking in a table and in properties; pricing a line whose units come back at different times.
- Integration: every transfer action, its rules and its authorization failures; a unit in transit free at neither branch, and free at the destination once received; parallel holds and a transfer for the last free unit, of which exactly one succeeds; a return in two steps, with its prices, bookings, events and status; the board's transfer lists and per-unit conflicts.
- Frontend: the transfer form and page, the check-in dialog with some units ticked, and the board's lists.
- End to end: a transfer requested by a region manager, dispatched by the source's staff and received by the destination's.

**Exit criteria**: every rule above has a test that names it; the transfer concurrency test passes in 10 CI runs in a row; holds and confirmations on the larger seed are measured before and after best-fit, and the design records the numbers; CI is green.

## M9 Pricing extensions

**Goal**: price a weekend and a long hire as rental companies do, and give a customer its own rates, without breaking the invariants M4's calculator keeps.

**Data**

| Table | Change |
| --- | --- |
| PriceRates | WeekendRate (optional), LongTermRate (optional) |
| PriceLists | CustomerId (optional): a list belongs to a region, to one customer, or to neither (a default list) |
| OrderLines | PriceListId: the list the line was priced from |

- Both new rates are whole cents, up to 9,999,999.99, like the others. A weekend rate is at least the day rate: a weekend is longer than a day, and the rate never competes with a half day or a single day. A long-term rate is above 0 and at most the month rate. `CK_PriceRates_Amounts` keeps these rules in the database too.
- A list never has both a region and a customer; a check constraint keeps this. The unique index on (RegionId, ValidFrom) covers the lists without a customer. A customer has at most one list per currency and `ValidFrom`, backed by a unique index on (CustomerId, Currency, ValidFrom) for the lists with one.
- `OrderLines.PriceListId` is filled from the order's list for the orders that exist. An order's `RatesSnapshot` written before M9 has neither new rate, and prices as before.

**Weekend rate**

A hire picked up on a Friday from 12:00 and returned by 12:00 on the Monday after costs at most the weekend rate per unit:

- The window runs from 12:00 on Friday to 12:00 on Monday on the branch's wall clock, as chargeable time is measured, so a daylight saving change inside it changes nothing. The return is compared less the grace period: a return at 13:00 on Monday is inside it.
- The pickup may be on any day of the window, as long as both ends are in the same window. A hire picked up on a Thursday, or returned after Monday's grace, has no weekend rate.
- Inside the window, the rental charge for one unit is the weekend rate when that is less than the charge for its chargeable days. The breakdown is then `1 × weekend`. A weekend covers at most 3 chargeable days, so its unit counts as 3 days in the breakdown.
- The minimum charge, the discount and the tax apply after it, as before.

**Long-term rate**

A long-term rate is a rate per 28 days for hires of 84 chargeable days or more:

- For 84 days or more, the rental charge is the cheapest combination of days, weeks and long-term months, as for the month rate. The breakdown names the units `long-term month`.
- A shorter hire never costs more than 84 days at the long-term rate: when that charge is less than the hire's own, the hire costs it, and its breakdown is the 84 days' units. So a longer hire never costs less.
- A half-day hire uses the half-day rate, but never costs more than a single chargeable day would. Only rates where a week, a month or 84 days at the long-term rate cost less than the half-day rate change it: the half day then costs that. The property tests found this (#134).

When two of the month, weekend and long-term workings cost the same, the plain working wins; then the weekend; then the long-term. The quote line says which rate applied: `standard`, `weekend` or `longTerm`.

**Customer price lists**

- An admin starts a list for one account customer, in NZD or AUD, from a `ValidFrom` date; its customer and currency are fixed once it exists. It need not price every product. New versions are copies, as for other lists.
- For each line of a quote, the customer's list in the branch region's currency with the latest `ValidFrom` on or before the pickup date comes first, if it prices the product. Otherwise the line is priced from the regional or default list, as before. A customer's list with a later `ValidFrom` replaces an earlier one entirely: a product the newer version leaves out falls back to the regional or default list, not to the older version.
- The regional or default list must still apply, as M4 says: a customer's list adds to it. A quote's `priceList` stays that list; each line now names its own.
- A line priced from the customer's list gets no customer discount: its rates are already the customer's. Lines from the regional or default list get the discount as before.
- Orders keep each line's list in `OrderLines.PriceListId`; repricing an order (M5's edit) chooses again.
- Everyone signed in reads the customer lists, as they read other lists; only admins start or change them. A list for a walk-in or an inactive customer is refused with a field error.

**API**

- `ProductRates` gains `weekendRate` and `longTermRate`, both optional amount strings; `PUT /api/price-lists/{id}/rates` takes them.
- `POST /api/price-lists` takes `customerId` instead of `regionId` for a customer's list. `GET /api/price-lists?customerId=` lists one customer's lists; without it, the customer lists come after the regional ones, by customer name, then currency, newest version first. A list's summary and page carry its customer.
- Each quote and order line gains `priceList` (the list it was priced from) and `rate` (`standard`, `weekend` or `longTerm`). `ChargeUnit` gains `Weekend` and `LongTermMonth`.

**UI**

- The price list editor has two more columns, Weekend and Long-term, with the same validation and field errors as the others; "+x %" adjusts them too.
- The customer's page lists its price lists, and an admin starts one there. The price lists page shows customer lists in their own group.
- The quote calculator and the order page show each line's price list, and a tag when the weekend or the long-term rate applied. A line from the customer's list shows no discount and says why.

**Tests**

- Table-driven: the weekend window's edges (Friday 11:59 and 12:00, Monday 13:00 and 13:01), across the start and the end of daylight saving, with a half day, with the minimum charge, and with a weekend rate that is not cheaper; the long-term rate at 83, 84 and 85 days, with the week and month rates around them; the tie-breaking order.
- Property tests (FsCheck), extended to random weekend and long-term rates and to pickups on every day of the week: a longer hire from the same pickup never costs less; a weekend or long-term rate never makes a hire cost more than without it; no amount is negative; the discount applies after the rental charge and before tax, and never to a line from a customer's list.
- Integration: the choice of list per line (customer, region, default), currencies, `ValidFrom` boundaries, a newer customer version without a product, the discount rule, the snapshot on orders, and the authorization of customer lists; the new rates through the price list API and their check constraint.
- Frontend: the editor's new columns, the customer's lists, and the quote's working with the rate and list per line.

**Seed**: weekend rates of two day rates for products under 300 a day, and long-term rates of ten day rates for products from 100 a day, in every list; North's lists adjust them with the other rates. Two account customers get an NZD list from 1 January 2026, each named after its customer. The first active account customer with a discount, Totara Earthworks Ltd at 20 %, gets the eight excavators and the first four loaders at 10 % below the default list. The first without one, Basalt Civil Ltd, gets the eight boom lifts at 15 % below. A customer's list is added only for an active account customer, and is matched by customer and start date. `seed-large` leaves out customers with a list of their own, because it prices each product's orders from one quote, from the branch's list.

**Exit criteria**: every rule above has a test that names it; the property tests run in CI with the new generators; the quote calculator shows the same numbers as the API; CI is green.

## M10 Users and real time

**Goal**: let an admin manage the users the seed now creates, protect sign-in with a second factor, keep an insert-only record of who changed access and who signed in, and show a branch's board changing as it happens.

**Data**

| Table | Change |
| --- | --- |
| Users | IsActive (default true). Identity's `TwoFactorEnabled`, `SecurityStamp`, `AccessFailedCount` and `LockoutEnd` columns come into use |
| UserTokens | Identity's table comes into use: each user's authenticator key and unused recovery codes, as Identity keeps them, in plain text |
| AuditEntries | Id, At, Kind, ActorUserId (optional: nobody is signed in when a sign-in fails), SubjectUserId (optional), Email (as typed, for a sign-in), Details (a short English sentence), IpAddress |

- `AuditEntries` is insert-only. A trigger refuses every `UPDATE` and `DELETE` with an error, and the app's `DbContext` refuses to save a changed or removed entry. Test resets switch the trigger off around their own delete.
- An entry is written in the same transaction as the change it records, so a change that fails leaves no entry and an entry never records a change that did not happen.
- The kinds are `UserCreated`, `UserChanged`, `UserDisabled`, `UserEnabled`, `PasswordSet` (by an admin), `PasswordChanged` (by the user), `TwoFactorEnabled`, `TwoFactorDisabled`, `TwoFactorReset` (by an admin), `RecoveryCodesRenewed`, `SignedIn`, `SignInFailed` and `SignedOut`. `UserChanged` names each field that changed, from what to what.

**User management**

- An admin lists the users, with search by name or email and filters by role and active, and opens one.
- An admin creates a user with a name, email, role, a home branch for staff or a region for a region manager, and a first password. Email addresses are unique; an admin has neither a branch nor a region.
- An admin changes a user's name, role, home branch and region, disables or enables the user, and sets a new password. An admin cannot disable themselves or change their own role, so an active admin always remains.
- Every user changes their own password, giving the current one.
- A disabled user cannot sign in: the answer is the same 401 as a wrong password.
- The cookie is checked against the user's security stamp on every request, and its claims are read again from the user. Disabling a user or setting their password renews the stamp, so their sessions stop at their next request. A user whose role, branch or region changed gets the new claims at their next request, without signing in again.
- Changing one's own password or two-factor sign-in renews the stamp too: one's other sessions stop, and the one that made the change is signed in again.
- The check costs a few small reads on each request; the M10 report measures them.

**Two-factor sign-in**

- A user turns it on from their account page with an authenticator app (TOTP, RFC 6238, 30-second steps, six digits): the page shows a new key as a QR code and as text, and the user confirms with a code from the app. Turning it on gives ten recovery codes, shown once; the user can renew them, which ends the old ones.
- Sign-in then takes two steps. The password step answers 200 with `twoFactorRequired` and sets a short-lived cookie for the second step, without signing in. The second step takes a code from the app, or a recovery code, which works once.
- Wrong codes count towards the same lockout as wrong passwords, and the second step shares the sign-in rate limit.
- A user turns it off with a code. An admin can turn it off for a user who has lost their device; the user then signs in with the password alone and can turn it on again.
- Codes follow the real time, as the phone's do: Identity reads the system clock, not the app's `TimeProvider`, so the demo's and the end-to-end tests' clock moves only the app's dates.

**Audit log**

- An admin reads the log on its own page, newest first, filtered by user (as actor or subject), kind and date, and paged.
- Each sign-in is recorded with the email as typed and the client's address; a failed one does not say whether the email exists, as the API's answer does not.

**Live branch board**

- A SignalR hub at `/api/hubs/board` tells the users watching a branch's board when the branch's orders, bookings or transfers change. A client joins a branch's board only if it may read that board (`work-at-branch`), and the hub checks again on each join.
- The changes are collected as they are saved, from the orders, bookings and transfers in the unit of work, with the branches they touch (both ends of a transfer), and sent once the transaction commits. A background job's changes, such as expired holds, are sent the same way. A message carries only the branch id; the board reads itself again.
- The board's page joins its branch's group and reads the board again on each message, at most once a second. It keeps its refresh every minute, live or not, for what changes with time alone, such as a pickup becoming late, and it says whether it is live.

**API**

- `GET /api/users?q&role&active&page&pageSize`, `GET /api/users/{id}`, `POST /api/users`, `PUT /api/users/{id}` (name, role, branch, region, with `If-Match`), `POST /api/users/{id}/disable`, `POST /api/users/{id}/enable`, `POST /api/users/{id}/password`, `DELETE /api/users/{id}/two-factor`: admins only.
- `PUT /api/auth/password` (current and new password). `GET /api/auth/two-factor`, `POST /api/auth/two-factor/key` (a new key), `POST /api/auth/two-factor` (turn on with a code), `DELETE /api/auth/two-factor` (turn off with a code), `POST /api/auth/two-factor/recovery-codes` (renew).
- `POST /api/auth/login` answers `twoFactorRequired`; `POST /api/auth/login/two-factor` takes `code` or `recoveryCode`.
- `GET /api/audit?userId&kind&from&to&page&pageSize`: admins only.
- `/api/hubs/board`: `JoinBoard(branchId)` and `LeaveBoard(branchId)`; the server sends `BoardChanged(branchId)`.

**UI**

- Users: the list and a user's page, where an admin changes the user, disables or enables them, sets a password, and turns off two-factor sign-in.
- Account: the signed-in user's own page, to change the password and to turn two-factor sign-in on or off, with the QR code and the recovery codes.
- Sign-in asks for a code after the password when the account needs one, and takes a recovery code instead.
- Audit log: the admin's page with its filters.
- The board shows whether it is live.

**Tests**

- Integration: each user change and its authorization, the rules about one's own account, a disabled user's sign-in and their open session's next request, claims after a role change; two-factor setup, sign-in with a code and with a recovery code, a recovery code used twice, wrong codes and the lockout, the rate limit on the second step, and the admin's reset; an audit entry for each change, written in the change's transaction and absent when the change fails, and entries that cannot be changed or removed; the hub sending a branch's changes to that branch's users and not to others, refusing a branch outside the user's scope, and sending after commit, not on rollback.
- Frontend: the user screens, the account page, the two sign-in steps, the audit log's filters, and the board reading itself again on a message.
- End to end: a user signs in with two-factor sign-in; a board changes without reloading when another user changes an order.

**Seed**: two more users at Auckland: a staff member who has left and is disabled, and a shift lead with two-factor sign-in, whose authenticator key is fixed in the seed so the end-to-end test can compute codes. The other seeded users keep signing in with a password alone. The audit log starts with an entry for each seeded user, by the admin, then the admin's disabling of the one who left and the shift lead's turning on two-factor sign-in.

**Exit criteria**: every rule above has a test that names it; the two-factor and live board end-to-end tests pass in CI; CI is green.

## M11 Public catalogue

**Goal**: a public website, the storefront, where anyone can browse the equipment and the branches without signing in. Its pages are rendered on the server, so search engines and visitors without JavaScript get the whole page. It only reads: customer accounts come in M12 and online booking in M13.

The storefront is the website of a made-up brand, Mimic Hire. Its words, logo and pictures are made up too.

**Data**

| Table | Change |
| --- | --- |
| Categories, Products, Branches | Slug, unique within the table |
| ProductImages | Id, ProductId, Key (the SHA-256 of the bytes in hex, then the extension), ContentType, Width, Height, ByteSize, AltText, SortOrder |
| StorefrontNotices | Id, Tag, CreatedAt, Attempts, NextAttemptAt: cache tags the storefront has not been told about yet |

**Storefront**

- A Next.js 16 app in `storefront/` (App Router, TypeScript, Tailwind CSS v4) with its own `package.json`, on Node 24 and pnpm 12 like the back office, with the same seven-day `minimumReleaseAge`.
- Its server code calls the API at `API_URL` (`http://localhost:5180` in development). The browser only ever talks to the storefront's own origin: the storefront passes `/api/public/*`, and from M12 `/api/shop/*`, on to the API in its proxy (`src/proxy.ts`), which reads `API_URL` at request time so one image runs anywhere; rewrites in `next.config.ts` would fix the address at build time. No other API path is passed on. Cookies are not kept apart by port, so the back office's endpoints must not be reachable through the storefront.
- The storefront's server sends a shared token with its API requests (`X-Storefront-Token`; `API_TOKEN` in the storefront, `Storefront:ApiToken` in the API). Requests it passes on for a visitor also name the visitor (`X-Storefront-Visitor`): the last address in `X-Forwarded-For`, which Next.js fills from the connection when it is missing. Without the token the API ignores that header.
- In development it runs on `http://localhost:5190`; in compose's `app` profile its image runs on `http://localhost:8280` (`STOREFRONT_PORT`).
- Its image (`storefront/Dockerfile`) is Next.js's standalone server on Node 24 Alpine, run as the `node` user, which owns the app's files so the server can keep its cached API reads under `.next/cache`. It is configured when it runs: `API_URL`, `API_TOKEN`, `REVALIDATE_SECRET`, `SITE_URL` and, for a public demo, `NO_INDEX`. Compose gives the storefront and the app the same throwaway token and secret, and points the app's `Storefront:RevalidateUrl` at the storefront inside compose's network.
- Its client is generated by orval from the same `openapi/rental-mimic.json`, limited to the `Public` tag (and `Shop` from M12), into `storefront/src/api/`, and is never edited by hand.

| Path | Shows | API reads |
| --- | --- | --- |
| `/` | Top-level categories and the branches | Cached |
| `/equipment` | The top-level categories with their subcategories | Cached |
| `/equipment/[category]` | A category's active products, paged; a top-level category also lists its subcategories; `?q=` searches | Cached; a search is read fresh |
| `/equipment/[category]/[product]` | A product: images, description, specifications | Cached |
| `/branches`, `/branches/[branch]` | The branches; one branch's address, phone, opening hours and closures in the next eight weeks | Cached |
| `/privacy`, `/terms` | Short made-up pages | None |
| `/sitemap.xml`, `/robots.txt` | Every page worth finding; what crawlers may read | Cached |

- A product's URL uses its subcategory's slug. A product asked for under another category is redirected (308) to its own URL.
- Times and dates are the branch's, as everywhere else.

**Caching**

- Pages render per request, and the API reads behind them go through Next.js's data cache (`fetch` with `cache: 'force-cache'`), tagged with what they show: `categories`, `products` or `branches`. A search is read fresh each time. A cached read also expires after an hour, which covers a notice that never arrived.
- The tags are coarse on purpose. A product's change can move it to another category or change a category's count, so it would drop the category reads anyway; a tag for each product or branch would need the old slug as well as the new one when a slug changes; and dropping a tag costs nothing until a page is next visited.
- Nothing that reads the API is prerendered when the storefront is built, since the API is not there then, and every page reads the site's own address when it is asked for (below), so in the end no page is prerendered; and no part of a page is streamed in by a script, so a visitor without JavaScript gets the whole page. A missing page answers 404 with `noindex` and the title "Page not found", but its body is drawn by the browser: when a page calls `notFound()`, Next.js sends an empty shell and the page's data for the browser to render, so without JavaScript the page is blank but for its title. Avoiding that would mean asking the API whether each address exists before every page, in the proxy. Cache Components (`'use cache'`) would prerender pages at build time and stream what it could not prerender, so the storefront leaves it off.
- When the back office changes a category, a product or its images, a region, or a branch or its opening hours or closures, the API tells the storefront which tags to drop: `POST /hooks/revalidate` on the storefront with `{"tags": [...]}` and a shared secret as a bearer token (`Storefront:RevalidateSecret` in the API, `REVALIDATE_SECRET` in the storefront, at least 32 characters). The storefront compares the secret in constant time, answers 401 `UNAUTHENTICATED` to a wrong or missing one and 400 `VALIDATION_FAILED` to a tag it does not use, and otherwise expires each tag at once. The API checks `Storefront:RevalidateUrl` and the secret's length when it starts, and does not start with a bad one.
- The notices go through an outbox. A save interceptor in the Shop module adds `StorefrontNotices` rows in the same transaction as the change, so a change that fails sends nothing. A background service sends the due rows every two seconds, deletes them once the storefront answers 2xx, and tries the rest again later: after 5 seconds, doubling up to 5 minutes, at most 20 times.
- Without a storefront (`Storefront:RevalidateUrl` empty, as in the tests and in development by default) nothing is recorded. A change saved around the change tracker (`ExecuteUpdate`) records nothing; the catalogue's and the branches' writes do not do that.
- Availability, prices and anything about a signed-in customer are never cached (M13).

**Public API**

- The endpoints under `/api/public` answer without sign-in, GET only, tagged `Public`. One client address may make 120 requests a minute (`RateLimiting:Public`); over that it gets 429 `TOO_MANY_REQUESTS` with `Retry-After`, like sign-in. A request with the storefront's token counts against the visitor it names; one that names none is the storefront's own read, which is not counted, since the storefront serves every visitor from one address and caches what it reads. With no proxy in front of the storefront a visitor can send `X-Forwarded-For` and name any address, so there the limit slows a visitor down rather than stops one; a deployment puts a proxy in front that sets it (M14).
- Their responses are types of their own that carry only what a visitor may see: no asset tags, serial numbers, stock counts, turnaround times, audit fields or row versions.
- Only active products and active branches appear. A category appears when it holds an active product, directly or in a subcategory.
- `GET /api/public/categories`: the tree, top-level categories with their subcategories, in the back office's order, with slugs and counts of active products.
- `GET /api/public/products?category&q&page&pageSize`: active products in name order, paged like the back office; `category` is a slug, and a top-level one includes its subcategories.
- `GET /api/public/products/{slug}`: an active product with its category and top-level category, specifications and images; 404 otherwise.
- `GET /api/public/branches` and `GET /api/public/branches/{slug}`: active branches; one branch adds its weekly opening hours and its closures from today to eight weeks ahead, today at the branch.
- `GET /api/public/images/{key}`: an image's bytes with `Cache-Control: public, max-age=31536000, immutable`, since the key is the hash of the content; 404 for a key no image uses. It is not counted against the rate limit: one page shows several pictures, and browsers and caches keep each one once they have it.

**Slugs**

- Lower-case letters and digits with single hyphens between them, at most 60 characters. Top-level categories and subcategories share one set, since both appear at `/equipment/[category]`.
- A create request may leave the slug out: the API makes one from the name, adding `-2`, `-3` and so on while it is taken. A slug that is given and taken, or not valid, is a field error. Admins change slugs in the back office.
- The migration makes slugs for the existing rows from their names in SQL, with the same rules, and adds the id to any that would clash.

**Product images**

- At most eight per product, in their order; the first is the product's main picture.
- The bytes live in an image store behind `IImageStore`: a folder (`Storage:ImagesPath`; a volume in compose), so it could become object storage later. The tests use one in memory. A file is deleted with the last row that uses it.
- An admin uploads with `POST /api/products/{id}/images?alt=…`, the image itself as the body, `Content-Type` `image/png`, `image/jpeg` or `image/webp`, at most 2 MB and 8,000 pixels a side, with alt text of 1 to 200 characters. The API checks the bytes' signature against the type and reads the width and height from the header with a small pure reader, `ImageHeader`; there is no imaging library. A body of another type is refused with 415 before the endpoint runs; anything else wrong is a field error. A cross-site form cannot send these types without a preflight, so the JSON-only rule (M6) lets them through on this one endpoint.
- `PUT /api/products/{id}/images/{imageId}` changes the alt text, `PUT /api/products/{id}/images/order` sets the order, `DELETE /api/products/{id}/images/{imageId}` removes one. Admins only.
- The seed draws a simple picture for each product in code (flat shapes in its category's colour, written as PNG), so the demo has pictures and no photograph is involved.

**Search engines and accessibility**

- The storefront's own address is `SITE_URL` (`http://localhost:5190` when it is not set), read when a page is asked for so that one image runs anywhere. Canonical URLs, Open Graph, the JSON-LD, the sitemap and robots.txt are built on it; never on the request's `Host`, which a visitor can set.
- Every page has a title, a description and a canonical URL from its metadata, and Open Graph tags; a product page's Open Graph image is its main picture. Each page of a category is canonical to itself (`?page=2`); a search's results are `noindex, follow` and canonical to the category.
- A product page has `Product` JSON-LD: its name, description, address, pictures, category and specifications as `additionalProperty`, without a price or an offer: a price depends on the branch and the period (M13). Every `<` in it is escaped, so no text in the data can close the script.
- The sitemap lists the home page, the equipment and its categories, the active products (read a hundred at a time, at most 45,000), the branches and the two short pages, without dates: the public API does not say when something changed. robots.txt allows the pages and `/api/public/images/`, disallows the rest of `/api/` and `/hooks/`, and names the sitemap.
- The pages aim at WCAG 2.2 AA: landmarks, a skip link, one `h1`, alt text, enough contrast, and a visible focus ring in the darkest green, which has 3:1 against the white and pale green it sits on. The end-to-end tests check each page with axe.

**Security headers**

- The storefront sends the API's headers (M6) on every response, from `next.config.ts`, and no `X-Powered-By`. Its content security policy is the API's with one difference: scripts may be inline, because Next.js writes each page's data into inline scripts. A nonce would avoid that, but it would make every response unique, so no page could ever be cached whole in front of the storefront, and it would run the proxy on every page. Nothing on the storefront renders HTML from data, and React escapes text, so the risk this leaves is small. Revisit it if the storefront ever shows HTML from data. In development the policy also allows `eval`, which React's fast refresh needs.

**API**

- `/api/public/*` as above.
- The category, product and branch requests and responses gain `slug` (optional on create).
- `POST /api/products/{id}/images`, `PUT /api/products/{id}/images/{imageId}`, `PUT /api/products/{id}/images/order`, `DELETE /api/products/{id}/images/{imageId}`; the product response lists its images.

**UI**

- Back office: slug fields on the category, product and branch forms; a Pictures tab on the product page where admins upload, describe, order and delete images and everyone else sees them.
- Storefront: the pages above, a header with the brand and links to Equipment and Branches, and a footer with the privacy and terms pages.

**Tests**

- Integration: every public endpoint without sign-in, and nothing else open; only active products and branches; each public response against a list of its allowed fields; the public rate limit; slugs made from names, taken, invalid and changed; image uploads by type, signature, size and count, their authorization, and a file deleted with its last row; notices added in the change's transaction and not for a change that fails; the sender's retries against a fake storefront.
- Unit: the slug rules; `ImageHeader` on PNG, JPEG and WebP samples and on bad input; a branch's closures from its today.
- Storefront: components with Vitest, React Testing Library and MSW; the revalidate hook's secret; the redirect for a product under another category.
- End to end (`frontend/e2e/storefront.e2e.ts`, against both images): a product page fetched without JavaScript holds the product's name, description, specifications, canonical URL and JSON-LD without a price; a category and its search work without JavaScript; a missing page answers 404 with its title and `noindex`, and says so once the browser draws it; a product renamed in the back office shows its new name on the storefront within 15 seconds, and the old one again once it is renamed back; axe finds no serious or critical WCAG 2.2 AA problem on any page, the missing one included; nothing is blocked by the content security policy.

**CI and compose**: a `storefront` job runs lint, format, typecheck, tests, the build and the generated-client check; the image job builds and starts both images; the end-to-end job runs the storefront's tests too; Dependabot covers `storefront/`. Compose's `app` profile gains the `storefront` service.

**Seed**: slugs for every category, product and branch, and a picture for each product.

**Exit criteria**: every rule above has a test that names it; a product page fetched without JavaScript holds its content and metadata; a change in the back office reaches the storefront without a restart; both images start with one command; the back office's tests still pass; CI is green.

## M12 Customer accounts

**Goal**: let visitors to the storefront open an account, confirm their email, sign in, reset a forgotten password and keep their details, as a second kind of identity beside staff that can reach nothing of the back office. Staff see in the back office which customers have an online account and can lock it. Online booking comes in M13: an account here only signs in.

**Data**

| Table | Change |
| --- | --- |
| Users | Kind (`Staff` or `Customer`, default `Staff`), CustomerId (optional, unique when set, a foreign key to an `Account` customer), ClosedAt (optional: when a customer closed their own login). Identity's `EmailConfirmed` and `PhoneNumber` come into use for customer logins |
| EmailOutbox | Id, To, Subject, TextBody, HtmlBody, Purpose, CreatedAt, Attempts, NextAttemptAt, SentAt, LastError: emails not yet sent, and when the sent ones went |
| DataProtectionKeys | ASP.NET Core's data protection keys, which sign the cookies and the email links |

- A customer login is a row in Identity's users table with `Kind = Customer`, no role, no home branch and no region. Sharing the table reuses Identity's password hashing, lockout, security stamp and its email confirmation and password reset tokens, and the audit fields can name a customer the way they name staff. The cost is that every staff screen and query must leave customer logins out; M12 does that for the users list, the audit log's user filter and sign-in.
- Email addresses stay unique across the whole table, staff and customers: one person cannot be both with the same address. Staff use their work address, so this does not get in the way here.
- The data protection keys move from the machine's disk into the database, so a restart of the container or a second instance neither ends sessions nor breaks a link in an email already sent.
- A customer login has no customer until its email is confirmed. Confirming binds it to the active `Account` customer with the same email that has no login yet, if staff made one (the oldest, if there are several), so it keeps its discount; otherwise it makes a new `Account` customer with no discount, from the name and phone given at registration. Binding happens only once the address is proved, so nobody takes over a customer by typing its email.

**Two identities, kept apart**

- Staff keep their cookie `rm_auth` (`SameSite=Strict`, 10 hours sliding). Customers get a cookie of their own, `rm_shop`, from a second cookie scheme, `Shop`: `HttpOnly`, `SameSite=Lax` so that a visitor arriving from a search engine or an email link is still signed in, 14 days sliding, and kept across browser restarts. Its path is `/api/shop`, so the browser sends it nowhere else. A cross-site form still cannot use it: the API takes only JSON.
- The separation has three layers, and each has tests:
  1. Each scheme reads only its own cookie. Staff endpoints authenticate with the staff scheme only, the `/api/shop/*` endpoints with the `Shop` scheme only.
  2. Every staff endpoint requires one of the three staff roles; customer logins have none. Staff sign-in answers a customer login like a wrong password.
  3. The `shop-customer` policy requires the `Shop` scheme and the claim `rm:kind` = `customer`. Customer sign-in answers a staff login like a wrong password.
- A test builds its list from the app's own route table: every endpoint outside `/api/public`, `/api/shop/auth` and health answers 401 to a customer's cookie, and every `/api/shop/*` endpoint behind sign-in answers 401 to a staff cookie. A new endpoint is in the list without anyone adding it.
- The `Shop` cookie is checked against the login's security stamp on every request, as staff cookies are (M10): closing the account, a reset password or a lock ends the login's sessions at their next request.
- Customers do not get two-factor sign-in in M12.
- The storefront's proxy passes `/api/shop/*` on to the API as it does `/api/public/*`, with only the `rm_shop` cookie: the staff cookie, which the browser sends to every port on the same host, is dropped. The API's `Set-Cookie` comes back through the proxy.

**Sign-in, registration and the emails**

- `POST /api/shop/auth/register` takes a name, an email, a phone (optional) and a password, with the staff password rules. It answers 202 with "check your email" whether or not the address is in use, and never signs in, so the answer does not say whether someone has an account:
  - a new address gets a login and a confirmation email;
  - an address with an unconfirmed customer login gets the confirmation email again;
  - an address with a confirmed customer login, or a staff user, gets an email saying an account already exists, with a link to reset the password (a staff address gets one saying the address cannot be used for the storefront).

  The password rules are checked first, for every address alike, and the password is hashed in every case, so neither a field error nor the time taken tells the cases apart. A second registration for an unconfirmed login keeps the login's first name and password.
- The links' tokens work like Identity's own: the time they were made, the login's id, their purpose and the login's security stamp, signed with the data protection keys. They are made on the app's clock, so their life can be tested, and written in base64url, so they go into a link as they are. Confirmation and reset each have keys of their own, and any change to the security stamp ends every link already sent.
- `POST /api/shop/auth/confirm` takes the login's id and the token from the email's link, confirms the address, binds or makes the customer, renews the security stamp so the link works once, and signs in. An expired, used or wrong token is a 400 `TOKEN_INVALID`. A confirmation link lasts 3 days. `POST /api/shop/auth/confirm/resend` takes an email and answers 202 either way.
- `POST /api/shop/auth/login` takes an email and a password. Wrong passwords count towards Identity's lockout (5 in a row, 5 minutes), as for staff. A wrong password, an unknown email, a staff login, a locked or closed account all get the same 401. A login whose email is not confirmed signs in, and the answer says so; M13 does not let it book.
- `POST /api/shop/auth/forgot` takes an email and answers 202 either way; a customer login gets a reset link that lasts 1 hour. `POST /api/shop/auth/reset` takes the login's id, the token and a new password; it renews the security stamp, so the link works once and every session ends, and it does not sign in. Only an active customer login gets the link, confirmed or not. A reset also ends a lockout from wrong passwords. With a good link, a password that breaks the rules is a field error, and the link still works.
- `POST /api/shop/auth/logout` ends the session.
- The sign-in rate limit (10 a minute per client, M6) covers sign-in, registration, confirmation, resending, forgetting and resetting, counted per visitor through the storefront (M11).
- Customer sign-ins, failed ones, sign-outs, registrations, confirmations, resets, closings, locks and unlocks go to the audit log (M10) with the new kinds `CustomerRegistered`, `CustomerEmailConfirmed`, `CustomerPasswordReset`, `CustomerClosed`, `CustomerLocked` and `CustomerUnlocked`; sign-ins use the existing kinds.

**Email outbox**

- An email is a row in `EmailOutbox`, written in the same transaction as the change that sends it, so a change that fails sends nothing. A background service sends the due rows every 5 seconds over SMTP (MailKit), each send a trace span, and tries a failure again after 1 minute, doubling up to 1 hour, at most 10 times. A sent row keeps its time and loses its bodies, which hold the links; so does a row given up, which keeps its last error for the logs. Rows sent or given up are deleted after 30 days. A send's trace span carries the email's purpose and its try, and the logs its purpose and id; neither names the recipient.
- Every email has a plain text and an HTML body, built in code from short templates with every value encoded. Links point at the storefront's address, `Email:SiteUrl`.
- Settings: `Email:SmtpHost`, `Email:SmtpPort`, `Email:From`, `Email:SiteUrl` and, for a real mail server (M15), `Email:SmtpUser` and `Email:SmtpPassword` (the transport logs in when they are set) and `Email:SmtpSecurity`: `Auto` (the default: TLS when the server offers it), `StartTls` (TLS or no email), `Tls` (TLS from the first byte) or `None`. Without a host, as in the tests and by default in development, nothing is sent and the rows wait; the tests read the rows. `From` must be a name and an address, `SiteUrl` an absolute http or https URL without a query, the port between 1 and 65535, the security one of the four, and the user and password both set or both empty; they are checked on every start, with a host or without, and a wrong one stops the API from starting. The password is a secret: it belongs in the host's secret store, never in the repository, and an error saved with an email never holds it.
- Development, the demo and the end-to-end tests send to Mailpit, a local mail catcher, in compose: its web page on `http://localhost:8025`, SMTP on 1025. An API run with `dotnet run` sends to it with `Email:SmtpHost=localhost` and `Email:SmtpPort=1025`.

**My account**

- `GET /api/shop/me`: the email, whether it is confirmed, the name, the phone, and the customer's id once there is one. The name and phone are the customer's once there is one, and those given at registration until then. Once there is a customer, its version is the ETag.
- `PUT /api/shop/me` changes the name and phone, with `If-Match` on the customer, as staff may be changing it too; it needs a confirmed email, and a login without one gets a 403.
- `PUT /api/shop/me/password` takes the current and the new password; the login's other sessions end and this one is signed in again. A wrong current password is a field error on `currentPassword`.
- `POST /api/shop/me/close` takes the password and closes the account: the login is disabled and marked closed (`ClosedAt`), and its sessions end; the customer and its orders stay. A login staff locked is disabled without `ClosedAt`. A closed account does not open again from the storefront; a branch can unlock it. Until then, forgetting the password and resending the confirmation send it nothing, and a registration with its address gets an email saying a branch can open it again.
- The password change and closing count towards the sign-in rate limit, as a wrong password there is a guess like any other.

**Back office**

- A customer's page shows its online login, if it has one: the email, and whether it is active, locked or closed. A login is linked to its customer when its email is confirmed, so a login waiting for confirmation shows on no customer.
- Admins and region managers, of any region since customers belong to the whole company, lock and unlock a customer's login (`POST /api/customers/{id}/login/lock`, `/unlock`). A lock disables the login without `ClosedAt` and renews its security stamp, so its sessions end and the links already emailed stop working. Unlocking enables a locked or closed login, clears `ClosedAt` and any lockout from wrong passwords, and renews the stamp. Both answer with the customer, change nothing when there is nothing to change, and write `CustomerLocked` or `CustomerUnlocked` when they do. A customer without a login answers 404.
- The users list, the user screens and the audit log's user filter show staff only.

**Storefront**

- Pages under `/account`: sign in, register, confirm (from the email's link), forgot password, reset password (from the email's link) and the account page with the details, the password and closing. They are `noindex` and rendered for each visitor, and they need JavaScript: their forms are client components that call `/api/shop/*` through the proxy and show field errors under their fields, as the back office does.
- The header shows "Sign in" or the customer's name, read by a small client component, so the cached catalogue pages stay the same for every visitor.
- A signed-in page that a signed-out visitor opens goes to the sign-in page and back.

**API**

- `/api/shop/auth/*` as above, anonymous; `/api/shop/me*` behind `shop-customer`. Both tagged `Shop`; the storefront's client is generated from the `Public` and `Shop` tags.
- `GET /api/customers/{id}` gains `onlineLogin`: null, or the login's email and its status, `Active`, `Locked` or `Closed`. `POST /api/customers/{id}/login/lock` and `/unlock` answer with the customer, under the `manage-customer-logins` policy.

**Tests**

- Integration: the route-table matrix both ways; customer sign-in, its lockout and rate limit, the same 401 for every failure; registration's three answers and their emails, all 202; confirmation binding to the staff's customer and keeping its discount, making a new one, refusing an expired, used or wrong token; a reset ending sessions and refusing a used link; the account endpoints and `If-Match`; closing, locking and unlocking and the sessions they end; outbox rows written in the change's transaction and none when it fails; the sender's retries against a fake SMTP server; the users list without customers.
- Unit: the email templates encode what they are given; the outbox's retry schedule.
- Storefront: the account forms, their field errors and the header's two states.
- End to end: register, read the link from Mailpit's API, confirm, sign out and in, reset the password and sign in with the new one; a customer cannot reach the back office's API and staff cannot reach the account's.

**Seed**: one confirmed customer login for the made-up customer with an account and a discount, so the demo can sign in to the storefront, and none for the others.

**CI and compose**: Mailpit joins compose's `app` profile and the end-to-end run; the app's email settings point at it.

**Exit criteria**: the separation matrix covers every endpoint and passes; no answer tells whether an email has an account; every email in the end-to-end tests arrives in Mailpit; CI is green.

## M13 Online booking

**Goal**: let a customer with a confirmed email choose a branch and a period on the storefront, put equipment in a cart, and place an order that is reserved at once; see their orders and cancel one online while it is early enough. Staff handle online orders with the screens they already use. The customer pays at the branch: no money changes hands online in M13.

**Data**

| Table | Change |
| --- | --- |
| Carts | Id, UserId (the customer login, unique), BranchId, PickupAt, ReturnAt (branch-local, as an order's), RowVersion, the audit columns |
| CartLines | Id, CartId, ProductId (unique within the cart), Quantity, HoldGroupId (the line's live or last hold) |
| Orders | Source (`BackOffice` or `Online`, default `BackOffice`): where the order was placed. Existing orders are `BackOffice` |

- A cart is a set of holds (M3). It has one branch and one period, as an order does, and each line holds its units with a hold group of its own, placed by the customer's login. A hold lasts 15 minutes, as a staff hold does.
- A cart holds at most 20 units over all its lines, and a login has one cart. A cart is deleted when its order is placed, and by an hourly job when it has had no line for a day.
- An online order is an order like any other, with `Source = Online`. Its events name the customer's login as the one who acted; the back office shows that as "Online customer". Picking up, returning and closing it are the staff's usual actions.

**How an order is placed**

```mermaid
sequenceDiagram
    actor C as Customer
    participant S as Storefront
    participant A as API
    participant E as Mailpit
    actor T as Staff
    C->>S: Product page: branch, period, quantity
    S->>A: GET /api/public/availability
    A-->>S: Availability band and list price
    C->>S: Add to cart
    S->>A: POST /api/shop/cart/lines
    A-->>S: The cart, with the line held for 15 minutes
    C->>S: Place the order
    S->>A: POST /api/shop/orders (If-Match, Idempotency-Key, expectedTotal)
    Note over A: One transaction: price again, create the order,<br/>convert the holds, allocate, reserve, queue the email, delete the cart
    A-->>S: 201 and the order, or 409 NOT_AVAILABLE or PRICE_CHANGED
    A--)E: Order confirmation
    T->>A: Order list, filtered to online orders; check out as usual
```

**Availability and prices for the public**

- `GET /api/public/availability?branch&product&quantity&from&to` takes the branch's and the product's slugs, 1 to 20 units, and a branch-local period. It answers with a band, not a count: `Available`, `Few` or `None`, from a pure rule (`AvailabilityBand`): `None` when fewer units than asked are free, `Few` when fewer than two more are free, `Available` otherwise. Counts stay internal.
- The same answer carries the list price of the units for the period: the branch's list (M4, M9) without any customer's discount or own list, with the chargeable days, the tax and the total, in the branch's currency. When the list has no rate for the product, the price is null and the band still shows.
- The period follows the rules of an order: it starts no earlier than now, at most 365 days ahead, within the branch's opening hours at both ends (M3). A period that breaks them is a field error. So is an unknown or inactive branch or product, or a quantity out of range, each keyed by the query's name: the answer is never 404.
- The endpoint is anonymous, falls under the public rate limit (M11), and answers `Cache-Control: no-store`. The storefront reads it from the browser, so the cached product page stays the same for every visitor.

**The cart**

All under `/api/shop/cart`, for a signed-in customer login whose email is confirmed and whose customer is active. Signed out is 401; a login whose email is not confirmed or whose customer is inactive gets 403. Every answer is the whole cart, its version as `ETag`, and `Cache-Control: no-store`.

- `GET` answers with the branch, the period, and each line's product, quantity, whether its hold is live and until when, and the customer's price: the chargeable time, the customer's discount and own price list (M9), with the totals. A login without a cart gets an empty one, with no version.
- `PUT` sets the branch and the period, with `If-Match`. Every line is held again for the new branch and period in one transaction: the old holds are released and new ones placed. If any line cannot be held, nothing changes, and the answer is 409 `NOT_AVAILABLE` naming the product. A login with no cart gets 404.
- `POST /lines` adds a product and a quantity, or adds to its line; the branch and the period come with the first line, and a later line that gives another branch or period is a field error (`branch`): moving the cart is `PUT`. The line is held at once; too few units free is 409 `NOT_AVAILABLE`, and the cart stays as it was.
- `PUT /lines/{product}` changes a line's quantity and holds it again; `DELETE /lines/{product}` removes the line and releases its hold.
- `POST /hold` holds again every line whose hold has run out. A line that cannot be held is reported and keeps its quantity, so the customer can change the period or remove it.
- Cart changes count towards a rate limit of their own, 30 a minute per login (`RateLimiting:Cart`), since each one locks units. It is an endpoint filter: the app's rate limiter runs before the login is known.
- One login's changes sent at once can race for its cart's row or the same line. A change that hits a unique index or a moved version is rolled back and run again on the cart as it is now, up to 10 times, and then answers 409 `CONFLICT`. A stale `If-Match` is still 412.

**Placing an order**

`POST /api/shop/orders` with `If-Match` (the cart's version), `Idempotency-Key` (optional, as on the staff endpoints), and `expectedTotal`: the total the customer saw. In one transaction:

1. The cart is read and checked against its version.
2. It is priced for the customer, as staff would price it now. If the total differs from `expectedTotal`, the answer is 409 `PRICE_CHANGED` with the new total, and nothing changes.
3. The order is created with `Source = Online` and confirmed at once: the customer never sees a quote.
4. The cart's live holds are converted, as a staff confirmation converts the holds its user placed (M5), and every line is allocated. If a line cannot have its units, the answer is 409 `NOT_AVAILABLE` naming the product, and nothing changes.
5. The order is `Reserved`, with the events `Created` and `Confirmed`.
6. A confirmation email is queued (M12), with the number, the branch and its address, the times, the lines and the total, to be paid at the branch, and a link to the order's page.
7. The cart is deleted.

The answer is 201 with the order. A repeated request with the same key answers the same, so a lost answer never makes a second order; a second request without a key finds no cart, 409 `CONFLICT`. The order's answer holds what a customer may see: no unit tags, price lists or staff notes. `PRICE_CHANGED` is a new error code.

The core of creating and confirming an order moves from the staff endpoints into the Orders module's `IOrderBooking`, which both the staff endpoints and the shop call. The staff endpoints keep their checks of branch scope and their answers; their tests do not change.

**My orders**

- `GET /api/shop/orders`: the customer's orders, newest pickup first, whether placed online or at the counter, except quotes, which are the staff's drafts. `GET /api/shop/orders/{number}`: one of them, with its status, branch, times, lines and totals. Another customer's order, or a quote, is 404.
- `POST /api/shop/orders/{number}/cancel` with `If-Match` and an optional `Idempotency-Key` cancels a reserved online order until 24 hours before its pickup, a rule of this made-up company (`OnlineCancelRule`, a pure function of the status, the source, the pickup instant and now). The 24 hours are elapsed time, so across a daylight saving change the cut-off moves an hour on the branch's clock. Later, or for an order staff placed, the answer is 409 `INVALID_TRANSITION` saying to call the branch. Every order's response carries `canCancel`, `cancelUntil` and `cancelReason`. A cancellation releases the bookings, writes the `Cancelled` event by the customer's login and queues an email. Staff and online cancels share `IOrderBooking.CancelAsync`.

**Storefront**

- A booking panel on the product page, a client component: the branch, the pickup and the return, with each branch's opening hours, and the quantity; it shows the band and the list price for them. "Add to cart" sends a signed-out visitor to sign in and back. When the cart already has a branch and a period, the panel uses them; changing them changes the whole cart, after a confirmation.
- `/cart`: the lines with the customer's prices, each hold's time left, changing a quantity, removing a line, holding expired lines again, and moving the whole cart to another branch or period. The order is placed from a review that shows the customer's total; a `PRICE_CHANGED` answer shows the new total to accept. A request that got no answer is sent again with the same key. The header shows "Cart" to a signed-in customer.
- `/account/orders` and `/account/orders/{number}`: the orders, and one order with its cancel button and the rule, or the reason it cannot be cancelled.
- The product page itself stays the same for every visitor and is still cached; its JSON-LD keeps no price, since a price depends on the branch and the period.
- These pages are `noindex` and rendered for each visitor, like the account pages. The whole flow works with the keyboard, and axe finds no serious problem on them.

**Back office**

- The order list shows each order's source and filters by it ("Placed": by staff or online), kept in the address like its other filters; an order's page shows it.
- An event by a customer login shows as "Online customer" with the login's name.
- The branch board marks online orders.

**API**

- `GET /api/public/availability`, tagged `Public`. `/api/shop/cart*` and `/api/shop/orders*`, tagged `Shop`, behind `shop-customer`.
- `GET /api/orders` gains `source` as a filter and in each order; `GET /api/orders/{id}` and the board's orders gain `source`. Each order event gains `byCustomer`: true when a customer's login acted.

**Tests**

- Unit: `AvailabilityBand`, `OnlineCancelRule` at its edges and across a daylight saving change.
- Integration: the band and the list price; the cart's holds, its 20-unit limit, a change of branch or period that cannot be held changing nothing, another customer's holds untouched; placing an order, `PRICE_CHANGED` and `NOT_AVAILABLE` leaving the cart as it was, the same key making one order; my orders and the 404 for another's; cancelling inside and outside the rule; the separation matrix with the new endpoints; the staff order tests unchanged.
- Concurrency: one staff member and five customers order the last unit at once; exactly one order succeeds. The concurrency job (M3) runs it with the hold tests.
- Storefront: the booking panel, the cart and the checkout, and the orders pages.
- End to end (`frontend/e2e/booking.e2e.ts`): browse, sign in, choose dates, add to the cart, place the order, read the confirmation in Mailpit, and staff check it out in the back office; another path cancels online. axe runs on the booking panel, the cart, the orders list and an order.

**Seed**: the seeded customer login (M12) has one online order, reserved, at Auckland, the seed's first branch, a week ahead, so it can still be cancelled online.

**Exit criteria**: the end-to-end path runs from an order on the storefront to its pickup in the back office; the concurrency test shows the last unit is never sold twice; the availability, cart and order answers are never cached; a customer sees only their own orders; the staff order tests pass unchanged; CI is green.

## M14 Payments and going live

**Goal**: take a deposit for each online order in Stripe's test mode, and put the two apps on a public demo site that deploys itself when `main` is green, can roll back, and raises an alert when it fails. The milestone is optional, and its two halves do not depend on each other.

Two steps are the owner's alone. The owner opens a Stripe account and gives its test keys to the environment; they never go into the repository. The owner also chooses a hosting plan and agrees to its cost. Until then nothing is created on a cloud and nothing is charged, and CI never needs a Stripe key.

**Data**

| Table | Change |
| --- | --- |
| Payments | Id, OrderId (unique: one deposit an order), Amount, Currency, Status (`Pending`, `Paid`, `Expired`, `Refunding`, `Refunded`, `RefundFailed`), Provider (`Stripe` or `Fake`), SessionId (unique when set), CheckoutUrl, PaymentIntentId, PayBy, PaidAt, RefundedAt, RefundAttempts, NextRefundAt, LastError, RowVersion, the audit columns |
| PaymentWebhookEvents | EventId (the key), Type, ReceivedAt: the provider's events already handled |
| OrderEvents | Two new types, `DepositPaid` and `DepositRefunded`, in the check on `Type` |

- A deposit belongs to an online order placed from M14 on. Staff orders take none, and online orders placed before M14 have none: their customers pay at the branch, as before.
- The amount is computed on the server only, by a pure rule (`DepositRule`), from the order's total.

**The deposit, a rule of this made-up company**

- 20% of the order's total, rounded to the cent, at least 50 in the branch's currency, and never more than the total.
- An online order is `Reserved` when it is placed, as in M13, with its deposit `Pending`. The customer has 30 minutes to pay it (`PayBy`). The order keeps its units meanwhile; nothing else is held.
- A deposit still unpaid at `PayBy` cancels its order, with the reason "The deposit was not paid in time.", and becomes `Expired`. A job every minute does it, through `IOrderBooking.CancelAsync`, so the units are released as in any cancel. Before it cancels, the job expires the session at the provider, so it can no longer be paid, and reads it: a session the provider has already been paid for is recorded as paid instead. If the provider cannot be reached, the order waits for the next run. An order no longer reserved, such as one staff cancelled first, is left as it is, and only its deposit becomes `Expired`. The job acts as the customer's login for the cancel (`HttpCurrentUser.ActFor`), so the event and the audit columns name them.
- A paid deposit is refunded in full when its order is cancelled, by the customer online (inside the M13 rule) or by staff. The same job finds paid deposits of cancelled orders, marks them `Refunding` and refunds them, with the provider's payment ID as the idempotency key (`refund-pi_…`): a payment's own ID starts again when the demo's database is made anew, and the provider keeps keys for a day. A refund the provider answers as pending waits for its `charge.refunded` event. A fake payment is refunded by the fake even after the app moves to Stripe, as the seed's is; a Stripe payment needs Stripe's keys. Each run takes up to 20 deposits for each step, each in its own transaction, and leaves one that changed meanwhile, such as by the webhook, for the next run. A refund that fails is tried again from 1 minute, doubling to 1 hour, 10 times, as the email outbox does; then it is `RefundFailed` and shows in the back office.
- What is left of the total is paid at the branch at pickup. The order's pages show the deposit and what is left.
- The automatic cancel and the deposit's events are written as the login that placed the order: it is the customer's money and the customer's order. Their data says what caused them.

**How a deposit is paid**

```mermaid
sequenceDiagram
    actor C as Customer
    participant S as Storefront
    participant A as API
    participant P as Stripe (test mode)
    C->>S: Place my order
    S->>A: POST /api/shop/orders
    A->>P: Create a Checkout Session for the deposit
    A-->>S: 201, the order and its deposit's checkout URL
    S->>P: The customer pays on Stripe's page
    P-->>S: Back to /account/orders/{number}
    P--)A: POST /api/hooks/stripe (checkout.session.completed, signed)
    Note over A: Check the signature, skip an event already handled,<br/>record the deposit as paid, write DepositPaid
```

- The order and its `Pending` deposit are saved in M13's transaction; the session is made after it, so no call to the provider runs while the order's rows are locked. If the provider cannot be reached, the order stands, its answer has no checkout URL, and the order's page offers to pay again.
- A session expires at `PayBy`, or 31 minutes after it is made if that is later: Stripe's shortest is 30 minutes, and the minute more keeps a slow request inside it. The job's expiry closes it at `PayBy` either way.

**The gateway**

- `IPaymentGateway`, in a new Payments module: create a Checkout Session for an amount, a currency, the customer's email, a return address and an expiry, with an idempotency key; read a session; expire a session; refund a payment with an idempotency key; and turn a webhook's body and signature into an event, or refuse it.
- `StripeGateway` uses Stripe's .NET library with `Payments:Stripe:SecretKey` and `Payments:Stripe:WebhookSecret` from the environment. Card numbers never reach the API or the storefront: the customer pays on Stripe's own page. Its unit tests send its requests to a stand-in for Stripe's API, never to Stripe.
- `FakeGateway` is for development, CI, the end-to-end tests and the demo until it has keys. Its checkout page is the storefront's `/fake-checkout/{session}`, which pays or gives up through the API. The fake signs its events with Stripe's scheme and a secret of its own, and hands them to the webhook's code, the signature check included. It keeps its sessions in memory: after the API restarts, an unpaid fake session is gone, and its deposit can be paid again from the order's page.
- `Payments:Provider` chooses the gateway; it is `Fake` unless set. Every start checks the settings: `Stripe` needs a test-mode key (`sk_test_` or `rk_test_`) and the webhook's secret (`whsec_`), and `Fake` is refused in Production, except while the build writes the OpenAPI document.

**The webhook**

- `POST /api/hooks/stripe` is anonymous, outside `/api/shop` and the public rate limit, and not in the OpenAPI document, since no client of the app calls it. It reads the raw body, up to 256 KB, and checks the `Stripe-Signature` header against the chosen provider's signing secret, with five minutes of tolerance either way on the app's clock; a bad or missing signature, or a signed body that is not an event, is 400 `BAD_REQUEST`.
- An event whose ID is already in `PaymentWebhookEvents` answers 200 and changes nothing, so a repeated delivery is handled once. The event's row is written in the same transaction as its change.
- `checkout.session.completed` with `payment_status = paid` records the deposit as paid and writes `DepositPaid`. Its amount and currency must match the payment's, or the event is logged and left alone. A payment for an order already cancelled is recorded too, and then refunded by the job.
- `charge.refunded` for a charge refunded in full records its paid deposit as refunded and writes `DepositRefunded`, whether the job or someone in Stripe's dashboard refunded it; a part refund changes nothing. Other event types, sessions and charges the app does not know, and events from live mode are recorded and ignored.
- `DepositPaid` and `DepositRefunded` keep the order's status. Their data has the deposit and what caused it, and the back office's history shows them as "Deposit paid" and "Deposit refunded".
- The fake hands over its event when the test page pays. If recording it fails, the job finds the session paid when it reads it at the deposit's time.

**API**

- `POST /api/shop/orders` answers as in M13, and the order carries `deposit`: the amount, the status, `payBy`, `paidAt`, `refundedAt`, the checkout URL while it can be paid, and `payAtBranch`, what is left of the total.
- `GET /api/shop/orders` and `/{number}` carry the same `deposit`; `null` for an order without one.
- `POST /api/shop/orders/{number}/deposit` answers the deposit with a checkout URL, making a session if there is none or the last one expired, while the deposit is `Pending` and `PayBy` has not passed; otherwise 409 `INVALID_TRANSITION`. An order without a deposit is 404, and a provider that cannot be reached 503 `PAYMENT_UNAVAILABLE`.
- `GET /api/orders/{id}/deposit`, for staff who can see the order, is served by the Payments module, so the staff order answers do not change: the deposit without its checkout URL, with the provider, `changedAt` (its last change), and the refund's attempts, next try and last error; 404 for an order without one or one the user cannot see.
- `GET /api/shop/fake-checkout/{session}` and `POST /api/shop/fake-checkout/{session}/pay` answer only while the fake gateway is on, and only to the customer login whose deposit it is (the deposit's `CreatedBy`); any other session is 404. They sit under `/api/shop` because the storefront passes on only `/api/public` and `/api/shop`, and the customer's cookie only with the latter. Giving up is a link back to the order: the session stays open until it expires, as Stripe's does.
- Placing and cancelling keep their M13 answers and errors.

**Emails**: the confirmation says the deposit, until when it can be paid, and what is left to pay at the branch. The cancellation email, sent for an online cancel and now for the automatic one, gives the reason and says when a paid deposit is refunded: to the card it was paid with, which a bank can take up to 10 days to show. The Shop module writes it for the job, through the Payments module's `IDepositNotices`, since the Payments module does not call the Shop module.

**Storefront**

- After placing, the cart page sends the customer to the checkout URL, if it is an http or https address; otherwise to the order's page. They come back to their order's page (`?paid=1`), which says the deposit is paid once the webhook has arrived. Until then it says the payment is being confirmed and reads the order again, every 2 seconds, 5 times.
- While the deposit is pending, the order's page shows until when it can be paid and a "Pay the deposit" button.
- The fake checkout page (`/fake-checkout/{session}`, kept out of search engines) says plainly that it is a test page, and has "Pay" and "Cancel and go back".

**Back office**

- An online order's page shows its deposit: the amount, the status and when it changed, what is left to pay at the branch, and the attempts and last error of a refund that failed, with a warning to refund it in the provider's dashboard and tell the customer. An online order placed before M14 says it has no deposit.
- The automatic cancel and the deposit's events show in the order's history.

**Going live**

| Option | What runs where | Monthly cost (checked 2026-12-08) | For and against |
| --- | --- | --- | --- |
| A. Azure Container Apps and Azure SQL Database | The two images on the Consumption plan, the storefront scaled to zero when idle and the API always on; the database on Azure SQL's free offer; Australia East, or New Zealand North if it offers both | About NZ$0 to NZ$10 while it stays inside the free grants (for the storefront and the database; the always-on API is above this, see below) (180,000 vCPU-seconds and 360,000 GiB-seconds a month for the apps; 100,000 vCore-seconds and 32 GB for the database). The images come from GitHub's container registry, so no Azure registry is needed | A managed database and certificates, close to New Zealand, almost free at demo traffic. A first visit after idling waits for the apps and the paused database to start; past the free database's limit it pauses until the next month unless paid for |
| B. One small virtual server | The compose file on one server, such as Hetzner's CX33 (4 vCPUs, 8 GB), with SQL Server Express in a container | About €9 (NZ$18) with its IPv4 address; prices rose in 2026, and some sizes are sold out at times | The demo as it runs locally, always warm, the cheapest fixed price. The owner patches the server, keeps the backups and runs the certificates; the nearest regions are Singapore and the US |
| C. Fly.io | The two images and SQL Server in a container, each a Machine, with a volume for the database, in Sydney | About US$25 to US$35 (NZ$45 to NZ$60): about US$6 a GB of memory a month, and SQL Server needs 2 GB | Close to New Zealand, simple deploys and rollbacks. SQL Server is not a managed database there, and it is the dearest of the three |

The prices are the providers' list prices as found on 2026-12-08, before tax; they change, so they are checked again when the owner chooses. The recommendation is A: the cost stays near nothing at demo traffic, and the database is managed.

Once the owner has chosen and agreed to the cost, the rest is written for option A; another choice changes this part of the design first.

- **Infrastructure as code**: the cloud resources are Bicep files in `infra/`, deployed to one resource group in Australia East (or New Zealand North if it offers all the services). `az deployment group what-if` shows what a change would create before it is deployed, and the owner deploys the first time from their own machine after reading it; no resource exists before that. The files hold no secrets: the database password, the Stripe keys and the tokens are secure parameters, set once in the host's secret store. A budget alert at the cost the owner agreed to is part of the files. CI checks that the files build and have no lint warnings (`az bicep build`, `az bicep lint`) and never needs an Azure login to do so. The first deployment makes everything but the apps and jobs (`deployApps` false), since no image exists yet; the images are built and pushed, then a second deployment makes the apps. `infra/README.md` has the steps.
- **What runs**: three Container Apps (the app, the storefront and Mailpit), a Container Apps job that resets the demo's data, an Azure Files share for the product pictures (mounted at `/data/images`), Azure SQL Database, and Application Insights. The images come from GitHub's container registry. The API keeps one replica running and never more than one: the job that cancels unpaid orders, the refund job, the email outbox and SignalR all run inside it, so scaling it to zero would stop them and a second replica would run them twice. The apps run behind the platform's proxy, which sets the client's address and the scheme, so the API runs with `ASPNETCORE_FORWARDEDHEADERS_ENABLED`; the rate limits then count real clients. The storefront may scale to zero. Application Insights and its alerts are added with the monitoring. Because the API stays up, its cost is above the scale-to-zero figure in the table; it is checked with the provider's calculator and the `what-if` before the owner agrees.
- **Deploy**: when CI is green on `main`, a workflow signs in to Azure with GitHub's OIDC identity (no stored password), builds the app and storefront images, tags them with the commit, pushes them to GitHub's container registry, runs the migrations as a step of their own (the app image's `migrate` command, in a Container Apps job: it applies what is pending and exits, in any environment, and a second run changes nothing; the deployed apps run with `Database__MigrateOnStartup` and `Seed__OnStartup` off), then moves the apps to the new images as a new revision. If any step fails, the apps keep their old revision; going back is deploying the previous commit's tag again.
- **The demo's data** is reset every night by a scheduled Container Apps job running the app image's `reset` command, which runs only in the Demo environment: it migrates, empties every table in one transaction (but not the migration history or the cookies' keys, so signed-in visitors keep their sessions; the audit log's delete-refusing trigger is off only inside that transaction), then seeds again. It never drops the database. The seed writes its pictures again; a picture a visitor uploaded stays in the share, unreferenced.
- **Emails** never leave the demo: the app sends them by SMTP to the Mailpit app, which only the app can reach. Its web page is open to the internet only behind a password the owner sets.
- **Search engines** are told not to index the demo: `robots.txt` disallows everything and every page carries `noindex`, switched on by the storefront's `NO_INDEX=true` (off when it is not set).
- **Monitoring**: `/api/health/live` and `/api/health/ready` (the database answers; 503 when it does not, within 5 seconds) on the app, kept out of the OpenAPI document and of the traces, and `/health` on the storefront (it reads nothing from the API), which the platform's probes use; traces and metrics exported over OpenTelemetry to Application Insights; an alert on errors, and an availability test from outside that alerts the owner by email within minutes when the site does not answer.
- **Secrets**: the connection string, the seed password, the Stripe keys, the storefront's token and the revalidate secret go in the host's secret store, never in the repository or the images.

**Tests**

- Unit: `DepositRule` (the 20%, the minimum, a total below the minimum, the rounding); the webhook signature check (a good one, a wrong secret, an old timestamp, a changed body).
- Integration: placing an online order creates a pending deposit and a session through the fake; a provider that fails leaves the order placed and the deposit payable again; the webhook's signature, a repeated event handled once, the paid deposit and its event; a mismatched amount left alone; the job cancelling an unpaid order at `PayBy` and releasing its units, and recording a session paid at the last moment instead; refunds after an online cancel and a staff cancel, a failing refund tried again and then `RefundFailed`; the settings refused at start; staff orders and their answers unchanged.
- Storefront: going to the checkout URL after placing, the order page while the payment is being confirmed and once it is paid, the "Pay the deposit" button, and the fake checkout page.
- End to end, with the fake gateway: book, pay the deposit on the fake page, see it paid on the storefront and in the back office; cancel online and see the deposit refunded. The 30-minute cancel is tested with the integration tests' clock, since the end-to-end tests cannot move the app's clock.
- With the owner's test keys, a local script (`scripts/stripe-demo.sh`) runs the same booking against Stripe's test mode with Stripe's published test card, with the Stripe CLI passing the webhooks on. CI does not run it. It signs in as the seeded customer, books through the API, prints the checkout address to pay at, waits for the webhook, then cancels and waits for the job's refund; `--check-with-fake` runs the same steps with the fake, to check the script without Stripe. The end-to-end test of a refund waits up to two and a half minutes for the job, which runs every minute.

**Seed**: the seeded online order (M13) has its deposit, paid through the fake four minutes after it was placed.

**Exit criteria**: paying, the webhook, the cancel of an unpaid order and the refund all have tests, and CI needs no Stripe key. Going live was paused by the owner on 2026-12-10, after the health checks, the `migrate` and `reset` commands and the Bicep files were built, and its criteria moved to the "Going live (deferred)" milestone: once the owner has chosen a host, `main` goes live by itself when green, can roll back, and raises an alert when the site fails, and the cloud costs stay inside what the owner agreed to. Everything under "Going live" above describes that deferred work.

## M16 Settlement

**Goal**: close the money loop of an order. After a return, staff add what the customer owes beyond the hire (a damaged unit, cleaning), take payment at the branch or give money back, and close the order with an invoice. M14's deposit is the first payment on an online order; M16 is where it is used up. Money still moves nowhere: what staff take at the branch is a record, and Stripe stays in test mode.

**Billing module.** A new module, `Billing`, holds charges, the payments taken at the branch and invoices. It calls the Orders module and reads the Payments module's deposit, so the arrows are `Billing → Orders` and `Billing → Payments`. The Shop module reads Billing for the customer's side (`Shop → Billing`: the settlement and the invoice of a customer's own order) and implements `IInvoiceNotices`. Orders cannot call it back, so closing an order goes through a port that Orders defines, `IOrderSettlement`, and Billing implements, as Payments' `IDepositNotices` is implemented in Shop. The `close` action calls it inside its own transaction.

**Data**

| Table | Columns |
| --- | --- |
| OrderCharges | Id, OrderId, Type (`Damage`, `Cleaning`, `Other`), Description, AssetId (optional, a unit of the order), Net, TaxRate, Tax, Total, audit columns |
| OrderPayments | Id, OrderId, Kind (`Payment`, `Refund`), Method (`Cash`, `Card`, `BankTransfer`), Amount, Reference (optional), At, TakenBy; insert only |
| Invoices | Id, OrderId (unique), Number (unique), IssuedAt, Currency, TaxRate, OrderNumber, CustomerCode, CustomerName, BranchCode, BranchName, Lines (JSON), ChargeLines (JSON), Gross, Discount, Subtotal, HireTax, ChargesNet, ChargesTax, Total, DepositApplied, PaidAtBranch, RefundedAtBranch, WrittenOff, WriteOffReason; insert only. The database checks that the totals add up and that `Total − DepositApplied − PaidAtBranch + RefundedAtBranch − WrittenOff` is zero |
| InvoiceCounters | RegionId, Last: the last invoice number a region has used |
| OrderEvents | Five new types, `ChargeAdded`, `ChargeRemoved`, `PaymentTaken`, `RefundGiven` and `WrittenOff`, in the check on `Type` |

- Amounts are `decimal(19,2)`. A charge's tax is its net times the order's tax rate, rounded half away from zero to the cent, and the rate is copied onto the charge, as an order copies it. The customer's discount applies to the hire only, never to a charge.
- `OrderPayments` and `Invoices` are insert only, like the audit log: a trigger refuses every update and delete, and the interceptor refuses to save one. There is no credit note: a mistake in a payment is a refund, and a mistake in an invoice is put right by a credit note (M21).
- Late returns need no charge of their own. M5 already prices the actual period at check-in, so a unit kept longer costs more days at the order's rates.

**The balance, a rule of this made-up company**

`SettlementCalculator` is pure: its inputs are the order's total, its charges, the deposit if it is paid, and the payments and refunds taken at the branch.

- `Balance = Total + Charges − Deposit − Payments + Refunds`, where `Total` is the order's total (M5), `Charges` the sum of the charges' totals, `Deposit` the deposit's amount when its status is `Paid` and nothing otherwise, and `Payments` and `Refunds` the sums of the two kinds.
- A positive balance is what the customer owes; a negative one is what the branch owes the customer. Zero is settled.
- A payment is accepted only while the balance is positive and is at most the balance; a refund only while it is negative and is at most the balance's size. So no order is ever overpaid, and money is never returned that was not paid.
- All of it is in the order's currency and never calculated in the browser.

**Rules**

- Charges are added and removed only while the order is `Returned`, by staff who work at the order's branch, region managers of its region and admins. A damage charge may name a unit that came back `Damaged` on this order. The amount is more than 0 and at most 100,000; the description is 1 to 200 characters.
- Payments and refunds can be taken while the order is `OnRent` or `Returned`, by the same people. A payment while `OnRent` is an advance on the balance as it will be.
- `close` (Returned → Closed) needs a balance of zero. Otherwise it answers 409 `UNSETTLED`, with the balance, and does nothing. A region manager of the order's region or an admin may close an order that still owes money by sending `writeOff` with a reason (1 to 200 characters): the balance becomes a `WrittenOff` event and the invoice records it. A balance the branch owes the customer cannot be written off; it must be refunded first.
- The invoice is made in the same transaction as the close. Its number is `<RegionCode>-INV-<000000>`, gap-free per region: the close takes the region's row in `InvoiceCounters` with a `MERGE ... WITH (HOLDLOCK)`, which holds the row until the transaction ends, so two closes in one region queue and a close that fails uses no number. (An order's own number comes from a `SEQUENCE` and may have gaps; an invoice's may not.)
- An invoice copies what it needs: the customer, the lines at their rates and breakdowns, the charges, the totals, the deposit applied and what was paid at the branch. Changing a price list, a customer or a product later changes no invoice.
- An order closed before M16 has no invoice, and its page says so.

**API**

- `GET /api/orders/{id}/settlement`: the order's total, its charges, the deposit (amount and status), the payments and refunds, the balance, and whether the caller may write it off. 404 outside the caller's scope.
- `POST /api/orders/{id}/charges` (`type`, `description`, `amount`, optional `assetId`) and `DELETE /api/orders/{id}/charges/{chargeId}`.
- `POST /api/orders/{id}/payments` (`kind`, `method`, `amount`, optional `reference` of up to 100 characters).
- All three need `If-Match`, write an event in the same transaction and give the order a new version, as the order actions do, and answer with the settlement. Adding a charge and taking a payment accept `Idempotency-Key`; removing a charge does not, since a repeat finds nothing to remove.
- `POST /api/orders/{id}/close` takes an optional `writeOff` with a `reason`. A balance that is not zero without it is 409 `UNSETTLED`.
- `GET /api/orders/{id}/invoice`: the invoice, or 404 when the order has none. `GET /api/shop/orders/{number}/invoice`: the same for a customer's own closed order; another customer's order and an order with no invoice are 404.
- The staff order answers do not change. The new errors: 409 `UNSETTLED`; a charge or a payment in the wrong status is 409 `INVALID_TRANSITION`; an amount over the balance is a field error on `amount`.

**Emails**: when an order is closed with an invoice, the customer gets an "Your invoice" email through the outbox (M12) with a link to the invoice on the storefront.

**Back office**

- An order that is on rent, returned or closed shows a Settlement section: the hire's total, the charges, the deposit paid, what was taken and given back at the branch, and the balance, as money with its currency.
- "Add charge", "Take payment" and, when the balance is negative, "Give refund" open dialogs; a charge can be removed while the order is returned.
- "Close and invoice" shows the balance first. A balance still owed offers "Write off" to people who may, with a reason.
- The invoice is a page of its own, `/orders/{id}/invoice`, with a print stylesheet, so the browser's own print makes the paper or PDF copy. No PDF library is added.

**Storefront**: a customer's returned or closed order shows its charges and balance (`settlement` on the order the API answers with, null before it is returned), and a closed one links to its invoice at `/account/orders/{number}/invoice`, which prints the same way.

**Seed**: each branch's two closed orders are paid at the branch and invoiced, and one of them was paid 20.00 too much in cash, with the difference refunded; its returned order has a charge of 100.00 before tax (for its damaged unit, or for cleaning when no unit could be sent for repair) and a balance that is still owed. `InvoiceIssuer` makes the seeded invoices, as it does a close's.

**Tests**

- Unit: `SettlementCalculator` over random orders, charges, deposits and payments with FsCheck (the balance identity; a charge's tax rounded half away from zero and summing; the bounds on a payment and a refund; a deposit that is not paid counts for nothing); the state machine's `close` with and without a settled balance; the invoice number's format.
- Integration: adding and removing a charge (status, scope, event, version, idempotency, the unit that must have come back damaged); payments and refunds and their bounds; `close` refused with a balance owed (409 `UNSETTLED`) and refused with money owed to the customer; a write-off by a region manager and an admin and a 403 for staff; an invoice that keeps its figures when a price list changes; `OrderPayments` and `Invoices` refuse updates and deletes.
- Concurrency: twenty closes in one region at once give invoice numbers 1 to 20 with no gap; a close that fails in the middle leaves no gap; two payments racing for the last of a balance let one in.
- Authorization: staff of another branch get 404; a customer's login is refused every staff endpoint and sees only its own invoice; the new routes are in the separation matrix.
- Storefront and back office (Vitest): the settlement section, the dialogs, `UNSETTLED` and the write-off, the invoice pages.
- End to end: an order for a customer with a storefront login is returned with a damaged unit, a charge is added, closing is refused while money is owed, the balance is paid, the order is closed, the invoice is on the screen, the customer's email arrives in Mailpit, and the customer sees the invoice on the storefront.

**Exit criteria**: an order cannot be closed with money owed except by a write-off that is recorded; every invoice number in a region is used once with no gap, also under concurrency; the balance identity holds over random inputs; the end-to-end path passes in CI; the staff order tests pass, changed only where they close an order that still owes money.
## M17 Reports

**Goal**: let managers see how the business is doing from what it already records: which equipment earns its keep, what was invoiced, and who still owes money. Three read-only reports, each with a CSV export. Nothing is written; every figure comes from M5 to M16's tables. The interesting parts are queries over many rows, the same figure computed one way in SQL and in tested code, and a file that must not turn a customer's name into a spreadsheet formula.

**Reports module.** A new module, `Reports`, only reads. It may read every other module's tables through their public query types, and no module reads it, so the arrow is `Reports → Orders, Availability, Catalogue, Branches, Billing, Payments`. It has no tables of its own.

**Who may read.** Region managers read the branches of their region and admins read every branch; staff and customers get 403, since these are management reports. A branch outside the caller's scope is 404, as everywhere. The reports take `branchId` (one branch) or none (every branch the caller may read).

**Time and money.** A period is two dates in the branch's own time zone, from the first date's opening to the end of the last date (so a report over several branches uses each branch's own days). Money is never added across currencies: the answer has one block per currency, and a report over NZD and AUD branches has two. Amounts are `decimal(19,2)`, summed in the database, and the front end only displays them.

**1. Utilisation.** For each product at each branch: *available unit-days*, *hired unit-days* and their ratio.

- A unit is available on a day while it is `InService` and not under a maintenance block or repair (M3, M8). Status changes are in `AssetStatusChanges`, so the answer is for the period asked, not for the units as they are today.
- Hired unit-days come from the order bookings (M3), clipped to the period: a booking from before the period counts only its days inside it, and a booking ended early by a return counts to the actual return (M5, M8). Transfers and maintenance blocks are not hire. Hire counts only while the unit was available, and a unit counts from the day it was acquired, so hired never exceeds available.
- `UtilisationCalculator` is pure: it takes the period, each unit's availability intervals and each booking's interval and answers the two figures per product. It uses the interval code of M3 (`BookingOverlap`), takes no `DbContext` and no clock, and is tested with FsCheck: hired never exceeds available, clipping to two halves of a period gives the sum of the halves, an empty period gives zero, and a booking outside the period counts for nothing.
- The ratio is `hired / available`, or null when nothing was available. It is calculated in the API and sent as a decimal; the browser does not divide.

**2. Revenue.** What was invoiced (M16), by month of the invoice's `IssuedAt` in the branch's time zone, by branch, and, for the hire, by product category. Charges are their own row, split by type.

- Revenue is what was invoiced, before tax: `Subtotal` and `ChargesNet`. Tax is shown beside it, not counted in it. An order is revenue when it is closed, not when it is paid.
- Alongside it, the money taken at the branch by method, and written off, for the same months, from `OrderPayments` and the invoices' `WrittenOff`.
- The hire by category reads each invoice's line copy (`Lines`, JSON), so a product renamed or moved to another category later changes no past month. The invoice copies a SKU and a name, not the category, so M17 adds the category's name to the line copy for invoices from now on; an earlier invoice's lines are put under "Not recorded". (This is a change to `InvoiceLine`; invoices are insert only, so it is not back-filled.)

**3. Receivables.** Orders that are `Returned` or `OnRent` with a balance above zero, and closed orders that were written off, with the age of the debt.

- Age is the days since the order's actual return (or its planned return while it is still out), in the branch's time zone, in the buckets 0 to 7, 8 to 30, 31 to 60 and over 60 days. A bucket totals the balance by currency.
- The balance is `SettlementCalculator`'s, calculated by `SettlementCalculator` itself, the code behind the settlement endpoint, so the report and the order page cannot disagree. The figures it takes (charges, the paid deposit, what was taken and given back at the branch) are read for all open orders of a branch at once, not order by order, which is what keeps the report fast at size. A test checks that the report's total equals the sum of the orders' settlement balances. A written-off order is listed for the amount written off, from its invoice.
- It lists each order with its customer, branch, age and balance, newest debt last, and links to the order.

**API**

- `GET /api/reports/utilisation`, `/revenue` and `/receivables`, with `from` and `to` (dates, not for receivables), optional `branchId`, and `Accept: application/json` (the default) or `text/csv`.
- A period longer than 366 days, `to` before `from`, or a branch outside the caller's scope gives 400 or 404 with a field error; a branch the caller may read but that has no data gives empty blocks.
- The JSON answers are paged where they list rows (receivables, utilisation by product: 100 a page); totals are always over everything, not the page.

**CSV export**

- `text/csv; charset=utf-8` with a byte-order mark so a spreadsheet opens it as UTF-8, a header row, CRLF line ends, `Content-Disposition: attachment` with a file name that holds the report and the period. It is written row by row as the rows are read, not built in memory.
- A cell is quoted when it holds a comma, a quote, a line break or a leading or trailing space, with quotes doubled. A cell that begins with `=`, `+`, `-`, `@`, a tab or a carriage return gets a single quote put in front, so a spreadsheet does not run a customer's name as a formula. A negative number is not text: amounts are written as numbers and never get the quote. `CsvWriter` is pure and tested with FsCheck: whatever the cells, reading the file back with a CSV reader gives the cells, apart from that one added quote, and no unquoted cell starts with a formula character.
- Exports answer with the same totals as the screen, and are limited like it (366 days). Utilisation and receivables export every row, not the page. Revenue is one table, with a `Section` column (`Total`, `Month`, `Branch`, `Category`, `Charge`, `Payment`) and the figures that apply to each section.
- The back office downloads a CSV with the same filters through `fetch` and `Accept: text/csv`, since a plain link cannot send that header. The OpenAPI file describes the JSON answer only.

**Back office.** A Reports area in the menu for those who may read it. Each report has the filters (branch, period) in the address, so a report can be linked, a table, a "Download CSV" button, and, for utilisation and revenue, a bar for each row drawn with plain CSS (no chart library is added). Amounts show with their currency, one table for each. An empty result says so.

**Seed and size.** The seed gets a closed, invoiced order in each of the ten weeks before it runs (so twelve closed orders a branch, a two-line one every third week and a refund of an overpayment every fourth), so a month of revenue has more than M16's two closed orders per branch. `seed-large` issues an invoice and a card payment for every closed order, numbered from each region's counter, so revenue can be measured at size. The large seed (about 100,000 bookings) is where the queries are measured.

**Performance.** Each report's query is measured on the large seed before and after any index, as M7 did, and the design records the numbers. The targets are a median under 300 ms for one branch and 1.5 s for all branches, over a quarter. The indexes, if any, are added in a migration with the plan that asked for them. Reports are not cached: a manager who has just closed an order expects to see it.

**Measured.** On the large seed (10,000 assets, 100,168 bookings, 79,423 orders, 43,761 invoices over the quarter, 3,101 orders owing or written off), in Release, 10 timed runs after 10 to warm up, a quarter ending today: utilisation took a median of 101 ms for one branch and 1,150 ms for all seven; revenue 164 ms and 912 ms; receivables 56 ms and 371 ms. All are inside the targets, and no index was added. The first receivables query read each order's settlement one order at a time and took 2.7 s for one branch and 12.3 s for all; it now reads the charges, deposits and branch payments of every open order in one query each and applies `SettlementCalculator` in memory, which is the same calculator, and a test checks that the report's total is the sum of the settlement endpoint's balances. `seed-large` now issues an invoice and a card payment for each closed order, so revenue can be measured at size.

**Tests**

- Unit: `UtilisationCalculator` and `CsvWriter` with FsCheck, as above; the age buckets' edges (day 7 and 8, 30 and 31, 60 and 61) over random dates; a receivables total's identity.
- Integration: each report against orders built through the API (a hire and a partial return for utilisation, a closed order with a charge and a write-off for revenue, orders owing for receivables); a period cut through a booking; an asset that was under repair for part of the period; a product moved to another category after an invoice; two currencies; the scope matrix (admin, own region's manager, another region's manager, staff, customer, signed out) for every route; the CSV's headers, byte-order mark and an order whose customer is named `=HYPERLINK(...)`.
- Frontend (Vitest): the filters in the address, the tables, a currency block each, the empty state, the download link.
- Performance: `scripts/measure.sh` times the three reports; the design records the medians.
- End to end: a manager signs in, opens each report, changes the period, and downloads a CSV whose first rows match the screen.

**Exit criteria**: the three reports agree with the order pages and invoices they are made from (tests that compute the same figure from the settlement endpoint and from the report); no spreadsheet formula can be planted through a CSV, shown by a test; the large seed's medians meet the targets or the design says why not; the scope matrix passes; CI is green.

## M18 Finding equipment

**Goal**: help a visitor find what they need and see what it costs before they commit. The storefront (M11, M13) already shows a band and a list price once a visitor has picked a product, a branch and dates, and the catalogue API already searches by name; what is missing is the way there. Prices only appear on a product page after a choice. Search only works inside one category, and the storefront has no search box on every page. A visitor cannot ask "what is free next weekend at Hamilton?", and a visitor told "none" is left alone. M18 adds those four things. It adds no table and no new kind of customer data; it reads what M3, M4, M9 and M13 already know.

**What stays as it is.** Catalogue pages stay cached and the same for every visitor (M11), so anything that depends on a branch, dates or today's prices is read from the browser, as the booking panel does. A price is always the list price (no customer's discount), before any hold. Counts of free units stay internal: the public sees bands (M13). Public endpoints stay anonymous, rate limited and `no-store`.

**1. Prices on the catalogue.** Each product card and product page shows "from NZ$xx a day": the lowest full-day list rate for the product over the branches of the visitor's chosen region, or every branch when none is chosen.

- `GET /api/public/rates?product=<slug>&product=...` (up to 50 slugs) answers, for each product, the lowest list day rate per currency and the branch that has it, or none when no price list has a rate. It reads the same price lists as `PriceCalculator` through `IPriceCalculator` (no second copy of the rules), and only for active branches and products. A currency is never converted or compared with another: a product priced in NZD and AUD shows one line each.
- A product page's rates are read by the browser after the page loads; a category page reads one request for its whole page. A failed read shows nothing, not an error.
- Structured data stays without a price (M11), since it is cached.

**2. Search across the site.** A search box in the storefront's header, and `/search?q=` listing active products from every category, paged, with the category and the "from" price of each.

- The catalogue endpoint already takes a search with no category; this adds ranking: a name that starts with the text, then one that contains it, then one whose description does, then by name. The rank is computed in the query.
- Text is trimmed, at most 80 characters, and matched as text: `%`, `_` and `[` match themselves, not any characters (EF Core's `Contains` escapes them, and a test says so). An empty search lists nothing, with the popular categories.
- Search results are read fresh and are not indexed by search engines (`noindex`).

**3. What is free on these dates.** A category page and the search page take a branch and a period (the same fields as the booking panel) and then show each product's band and price for it, and can hide those with band `None`.

- `GET /api/public/availability/products?branch&from&to&product=...` is the list form of M13's endpoint, for the products of one page (up to 50 slugs, as for the rates): for each, in the order asked, the band for one unit and the list price of one unit for the period. The storefront's server chooses the page of products (by name, or by the search's rank) as it does today and the browser asks for their bands, so paging and ranking exist once and the cached page stays the same for every visitor. The period follows M13's rules and gives field errors the same way. The free units of all the page's products are counted in one query, and the prices come from one read of the branch's list (`IPricingService.ListPricesAsync`), priced one unit at a time as a quote would, so a test can ask both endpoints and compare.
- Hiding "none" is done by the browser on the page it has, after the bands are known, so a page can hold fewer than a full page's products; the page says how many it hid. Filtering before paging is left out for now (see Open questions).
- The choice is kept in the address, and it carries to the product page, where the booking panel starts with it.

**4. When the answer is none.** The booking panel, instead of a dead end, offers: the same product and dates at other branches (with their bands), and the same branch with the pickup moved by up to seven days either way that has at least `Available` or `Few`.

- A pure `AlternativeFinder` takes the bands as data and returns the nearest options, by distance in days then by branch name; it takes no `DbContext` and no clock. Its tests: no alternative is returned that was not offered to it, the order is stable, and a search with nothing free returns nothing.
- `GET /api/public/availability/alternatives?branch&product&quantity&from&to` checks the choice as M13's endpoint does and returns at most five alternatives: the same wall-clock dates at each other active branch, and the same branch with the pickup and the return moved together by 1 to 7 days either way. A candidate must be allowed (the branch open at both ends, the pickup not in the past or more than 365 days ahead) and have the quantity free. The same branch's moved periods are counted from one read of its units and their live bookings for the whole span (`ShiftedAvailability`, pure, uses M3's conflict rule), not one read for each day; each other branch is one read. Prices are read only for the alternatives chosen. Each alternative is a branch, a period of the same length as the choice (instants at that branch's offset), the days moved, and its band and list price for the quantity.
- Alternatives are suggestions: a visitor still adds to the cart through M13's rules, and a hold can still be refused.

**5. Pages that answer questions.** A few static pages, written once: How hiring works (choose, book, pick up, return, pay and invoice, with a late return priced to the actual return) and Deposits and cancelling (the deposit, how long a hold lasts, the 24-hour online cancel rule), linked from the footer. Each branch page links the top-level categories and how hiring works. Every page gets a title, a description and Open Graph and Twitter tags, with the product's picture where it has one and a default card (`public/og-default.png`) otherwise; the sitemap lists the new pages.

**Performance.** The three new reads (rates, product bands, alternatives) and the search are measured on the large seed before and after any index, as M7 did, and the design records the numbers. The target is a median under 150 ms for a page of 24 products, since a visitor is waiting for each.

**Measured.** On the large seed (60 products, 10,000 assets, 100,168 bookings), in Release, 10 timed runs after 10 to warm up, at Auckland for a Wednesday to a Friday, with the public rate limit raised so the runs are not refused: the rates of a page of 24 products took a median of 11.9 ms (slowest 19.9 ms), their bands and prices for the dates 18.3 ms (24.9 ms), the alternatives for one product 77.6 ms (127.5 ms), a search for "excavator" 8.9 ms (10.5 ms) and a search that finds nothing 7.9 ms (11.6 ms). All are under the 150 ms target, so no index was added. The alternatives cost the most: they read each of the six other branches, the units and bookings of Auckland once for the fourteen moved periods, and the prices of the five chosen. The catalogue has only 60 products, so the search is over a small table; the page of bands is the read that grows with bookings, and it is one query.

**Tests**

- Unit: `AlternativeFinder` with FsCheck, as above; the search rank's order; the escaping of search text.
- Integration: rates take the lowest day rate per currency, ignore inactive branches and products, and show nothing for a product with no rate; a price list change shows at once; the product list's bands agree with M13's endpoint for the same product, branch and period (a test that asks both); a branch outside the booking window gives a field error; the alternatives of a product that is fully booked at one branch and free at another; every endpoint is anonymous and `no-store`; the rate limit applies.
- Frontend (Vitest): the "from" price and its failure; the search box; the date and branch choice kept in the address; hiding none; the alternatives.
- Without JavaScript: a category page and the search page still list the products; the price, the bands and the alternatives need JavaScript, and the page says so.
- Accessibility: axe passes on the new pages; the search box has a label and the results are announced.
- End to end: a visitor searches for a product from the home page, narrows by branch and weekend, opens a product, sees the same band and price in the booking panel, and, for a fully booked weekend, takes an alternative, which fills the booking panel with a free choice. It reads only, so it leaves the shared cart to M13's test.

**Open questions.** Filtering out "none" before paging would need the free units of every product in one query; it is a later step if the large seed shows it is cheap. Whether to show "from" prices when a customer is signed in with their own list is also left out: it would make the cached page depend on who is looking.

**Exit criteria**: a visitor can find a product from any page, see what it costs and whether it is free before adding it, and is offered something when it is not; the product list's bands and prices agree with the booking panel's for the same choice, shown by a test; no page that is cached depends on the visitor; the measured medians meet the target or the design says why not; the end-to-end path passes in CI.

## M19 Reminders and servicing

**Goal**: look ahead from what the app already records. Today it reacts: a customer forgets a pickup, a return runs late and the branch finds out on the board, a machine is hired until it breaks. M19 adds two things that watch the calendar: reminder emails to customers about a pickup or a return, and a service schedule that tells a branch which units are due for servicing and lets it book the time. It uses the email outbox (M12), the background services (M3, M14), maintenance blocks (M3) and the order state machine (M5); the only new table holds what was sent; what was serviced is read from maintenance blocks.

**1. Reminders.** A background service, `ReminderJob`, runs every 15 minutes on the app's clock and writes emails to the outbox in the same transaction as the record that says it did.

- Three kinds, each sent at most once for an order: `PickupTomorrow` (a `Reserved` order whose first pickup is within the next 24 hours), `ReturnTomorrow` (an `OnRent` order whose planned return is within the next 24 hours) and `ReturnOverdue` (an `OnRent` order more than 2 hours past its planned return). A cancelled, returned or closed order gets nothing; an order made or changed inside the window gets the reminder at once, once.
- The pure `ReminderPlanner` takes the orders as data (status, times, whether the customer has an email, what was already sent) and the current time, and answers which reminders are due. It takes no `DbContext` and no clock. Its tests (FsCheck): a reminder is never planned twice for one order and kind, a status that cannot be reminded plans nothing, a reminder comes only inside its window (24 hours before a pickup or a return, 2 hours after a planned return for the overdue one), and once everything due is sent nothing is due.
- A new table `OrderReminders` (OrderId, Kind, SentAt) with a unique key on (OrderId, Kind): two instances of the job cannot both send, whichever commits second fails and is ignored. The email is written to `EmailOutbox` with `Purpose = Reminder`.
- The email says what and when, in the branch's own time zone: the order number, the branch with its address and phone, the pickup or return time and the branch's opening hours that day. For an online order it links to the order on the storefront. The overdue email says who to call; it never states a late charge, since staff decide that at check-in (M5).
- Reminders go to the customer's email when the customer has one (an online login's, or the email staff recorded). An order with no email is skipped and the order page says so.
- Staff see on the order page which reminders were sent and when. `GET /api/orders/{id}/reminders` answers what was sent (at the branch's offset), whether the branch sends reminders and whether the customer has an email, for anyone who may see the order. A branch can switch them off: `Branches.RemindersEnabled`, default on, set by an admin with `PUT /api/branches/{id}/reminders` and `If-Match` like the branch's other settings; the change shows in the branch's `UpdatedBy` and `UpdatedAt`. The email also gives the branch's opening hours that day, and for an online order a link to it on the storefront.

**2. Service schedule.** A unit that is hired out is serviced on a schedule, by calendar days.

- `Products.ServiceIntervalDays` (null: no schedule; 1 to 730), set where the product is edited (M2). A unit's *last service* is the end of its latest finished service block, or its `AcquiredOn` date if it has none; it is *due* when today (in its branch's time zone) is at least the interval after that.
- A service is a maintenance block (M3) with `Purpose = Service`; ordinary maintenance blocks stay as they are and do not count. A service is finished when its block is still active and its end has passed; one released before it ended does not count.
- The pure `ServiceDueCalculator` takes the unit's acquired date, its interval and its service blocks as data and answers the last service, the due date and the days overdue. Its tests (FsCheck): a service never makes a unit due sooner, a longer interval never makes a unit due sooner, and a unit with no interval is never due.
- `GET /api/branches/{id}/service-due?within=<days>` lists units due now or within the next `within` days (0 to 60, default 14), most overdue first, with the product, tag, last service, due date, days overdue, the usual service time, when a service already booked from now starts, and why the unit cannot be serviced now (`UnderRepair` or `OnRent`). `POST /api/assets/{id}/service` books the block through the same code as a maintenance block, with a start, an end and a note, and refuses a period that conflicts with an order as M3 does, listing the conflicts. Authorization is per branch, as for maintenance blocks.
- The back office gets a "Service due" tab on the branch page (staff of the branch may read it, region managers and admins book): a table with the days overdue, a "Book service" action that suggests tomorrow at 8 am for the product's usual service length (the API says if that is taken), and a count on the branch board. `Products.ServiceMinutes` (default one day, 1 to 10,080) is that usual length.
- A unit under repair is refused (field error on `assetId`) and one on rent conflicts with its order, as any block does; such a unit is listed with the reason, and a retired unit is not listed at all.

**3. Measurement and tests.** The due list is a query over every unit of a branch and its blocks; on the large seed (10,000 assets) it is measured with the others in `scripts/measure.sh`, and the design records the numbers (target: a median under 300 ms for one branch). The job is measured as one pass over the large seed's orders.

**Measured.** On the large seed, in Release, 10 timed runs after 10 to warm up, with every one of Auckland's units due or overdue (the seed gives each product an interval of 180 days, or 365 for the products with a short turnaround, and its units were acquired from 2019): the due list took a median of 69 ms within 14 days and 73 ms within 60, against a target of 300 ms, so no index was added. The first reminder run after the API started, which meets the large seed's orders in the window, handled one batch of 100 orders (39 emails queued, 61 with no email) in about 1.4 s with every SQL statement logged. A customer with no email records nothing, so the order is due again at the next run; to keep such orders from filling every batch, a run remembers the orders it has seen and asks for others, up to 20 batches. `Reminders:IntervalMinutes` (default 15) sets how often the job runs; the end-to-end test sets it to 1.

**Tests**

- Unit: `ReminderPlanner` and `ServiceDueCalculator` with FsCheck, as above.
- Integration: each reminder kind is written once however often the job runs, and not for the wrong status, for an order outside the window, or for a branch with reminders off; two jobs at once send one email; the email carries the right times in the branch's time zone (a branch in Sydney); a service block makes a unit not due and a plain maintenance block does not; a released service does not count; orders with no email do not starve the orders behind them when a batch is small; the due list is limited to the branch and its order is by days overdue; booking a service over an order is refused with the conflicts; every new endpoint in the role matrix (admin, own region's manager, another region's manager, staff of the branch, staff of another branch, signed out).
- Back office (Vitest): the Service due page and its booking, the reminder list on the order page, the branch switch.
- End to end: a unit is overdue for service in the seed; an admin books a service from the branch's Service due tab, the free count of its product for those hours falls by one, and the same unit cannot be booked again for them; a reserved order due to be picked up tomorrow gets its reminder in Mailpit once, however many times the job then runs.

**Exit criteria**: a reminder is sent once for each order and kind and never for an order that no longer needs it, shown by tests that run the job repeatedly and concurrently; a unit is due for service by the rule above and the due list agrees with a hand count in the tests; a booked service blocks the unit in availability like any maintenance block; every new endpoint passes the role matrix; the measured medians meet the target or the design says why not; the end-to-end path passes in CI.

## M20 Repairs

**Goal**: manage a broken unit as a job. Today a unit that comes back damaged goes to `UnderRepair` (M5) and stays there until someone changes its status by hand. Nothing says what is wrong beyond one line of reason, how long it has been out, what mending it cost, or whether the customer paid for it. M20 adds a repair as a record of its own: opened when a unit goes under repair, closed when it is mended or written off, with its cost, and a report that sets the cost of repairs against the damage charged to customers (M16). It uses assets and their status history (M1), check-in (M5), charges (M16), reports (M17) and the service tab of M19; the one new table is the repairs.

**1. Repairs.** A repair belongs to one unit and is either `Open` or `Closed`.

| Table | Columns |
| --- | --- |
| Repairs | Id, AssetId, OrderId (null unless a check-in opened it), Description, OpenedAt, OpenedBy, Status (`Open`, `Closed`), Outcome (`Repaired`, `Retired`; null while open), Cost (null until closed, may stay null), ClosedAt, ClosedBy, ClosingNote, RowVersion |

- A unit has at most one open repair: a filtered unique index on `AssetId` where `Status = Open`. Whoever opens a second one at the same moment fails and gets 409 `CONFLICT`.
- A unit is `UnderRepair` exactly while it has an open repair. The two change together in one transaction and one `AssetStatusChanges` row, whose reason is the description (opening) or the closing note (closing).
- A repair is opened by check-in, through `IAssetRepairs` as today, with the order and the damage note as its description. It is opened by hand with `POST /api/assets/{id}/repairs` (a description of up to 500 characters) for a unit that is in service and not out on rent, by staff of the unit's branch, region managers of its region and admins. A unit already under repair or retired is refused (409 `INVALID_TRANSITION`).
- `POST /api/repairs/{id}/close` with `If-Match` takes an outcome, an optional cost (0 to 1,000,000, two decimals, in the currency of the branch's region, tax not included) and an optional note of up to 500 characters. `Repaired` puts the unit back in service and may be done by the same people who may open a repair; `Retired` retires it, as a status change does, and only region managers and admins may do it. A closed repair cannot be changed or opened again; a unit that breaks again gets a new repair. `PUT /api/repairs/{id}` with `If-Match` corrects the description of an open repair.
- The status endpoint of M1 no longer moves a unit to or from `UnderRepair`: it answers 409 `INVALID_TRANSITION` and says to use repairs. A unit retired while in service is unchanged. This replaces the M1 rule that region managers and admins change status by hand.
- The migration opens a repair for each unit that is under repair already, with the reason of its latest status change as the description and the time of that change as `OpenedAt`; the order, if the reason names one, is not guessed.
- Reads: `GET /api/branches/{id}/repairs?status=open|closed&page&pageSize` (open ones oldest first, with the unit, its product, the description, the days open, the order if any; closed ones newest first), `GET /api/assets/{id}/repairs` (the unit's history, newest first) and `GET /api/orders/{id}/repairs` (the repairs its check-in opened). Anyone who works at the branch, its region manager and admins may read. Every write is checked against the unit's branch as it is now, since a transfer can move a unit (M8).
- Time open is counted in calendar days of the branch's time zone, from the day it opened to the day it closed or today.

**2. Cost against what the customer paid.** The pure `RepairRecoveryCalculator` takes a repair's cost and the `Damage` charges (M16) of its order that name its unit, and answers the amount charged to the customer (their net, before tax), the amount recovered (the smaller of the two) and the amount not recovered (cost less recovered). A repair with no order, no cost or no damage charge recovers nothing. It takes no `DbContext` and no clock. Its tests (FsCheck): recovered never exceeds the cost or the charge, recovered plus unrecovered is the cost, a larger charge never lowers what is recovered, and a repair with no cost has nothing to recover.

**3. Repairs report.** `GET /api/reports/repairs?from&to&branchId` and `Accept: text/csv`, as the reports of M17: for repairs closed in the period (the branch's days), by product at each branch, the number of repairs, the days the units were out, the cost, the damage charged, the amount not recovered, and how many ended in retirement. Totals come first and cover everything; the rows are paged as the utilisation report's are; money has one block per currency. Region managers and admins read it, staff get 403. A repair still open is counted in none of it, and the page says how many are open. A repair is counted at the branch its unit is at now, and a row carries its currency, so the totals are a list with one entry per currency while the rows are one page.

**Back office.** A "Repairs" tab on the branch page (the open repairs with their age, a "Close repair" dialog for the outcome, cost and note, and the closed ones below); a count of open repairs on the branch board next to the service count of M19; on the unit's page its repairs; on the order page the repairs its check-in opened; the status dialog no longer offers repair and has "Send for repair" instead. A "Repairs" report under Reports with the same filters in the address and a CSV button.

**4. Seed, measurement and tests.** As built, the seed opens a repair for each unit it seeds under repair (some days old) and for each unit its orders return damaged (one of them with a damage charge on its order), gives about one in twenty units in service a closed repair from the last four months (repaired, with a cost for four in five), and adds a history of services to the units of M19: about three in four units of a product with an interval were serviced, between 75 days ago and a little over the interval, so the Service due tab shows a mix of due and not due instead of every unit overdue. A retired unit is not seeded with a closed repair. The repairs list for a branch and the report are measured on the large seed with the others in `scripts/measure.sh` (target: a median under 300 ms).

**Measured.** On the large seed (60 products, 10,000 assets, 99,576 bookings), in Release, 10 timed runs after 10 to warm up, at Auckland: the branch's open repairs took a median of 7.8 ms (slowest 10.0 ms), its closed repairs 7.9 ms (10.8 ms), the report for a quarter at one branch 7.4 ms (9.2 ms) and for all branches 19.5 ms (22.7 ms), against a target of 300 ms, so no index was added. The large seed adds no repairs of its own, so these are read over the development seed's few dozen; the reads filter on the branch and the status of a table that stays small, because repairs are only as many as the units that break.

**Tests**

- Unit: `RepairRecoveryCalculator` with FsCheck, as above.
- Integration: check-in of a damaged unit opens exactly one repair and the unit is `UnderRepair`; opening and closing keep the status, the status history and the repair in step, also when the second of two requests at once fails; a repair cannot be opened for a unit on rent, under repair or retired, or closed twice; `Retired` needs a region manager or an admin; the status endpoint refuses to move a unit to or from `UnderRepair`; the migration's backfill (a unit under repair gets one open repair with its last reason); the branch's list is limited to the branch and ordered as above; the report agrees with a hand count of orders built through the API (a repair with a damage charge, one with a smaller charge than its cost, one with none, one retired), and by currency; every new endpoint in the role matrix (admin, own region's manager, another region's manager, staff of the branch, staff of another branch, signed out).
- Back office (Vitest): the Repairs tab and its dialog, the open dialog on the unit's page, the status dialog without repair, the board's count, the report page.
- End to end: a repair is opened for a unit through the API (the check-in path is covered by integration tests), its product's free count falls by one, an admin closes it from the branch's Repairs tab as repaired with a cost, the count rises again, and the Repairs report shows the cost.

**Open questions.** Parts and labour as lines of a repair, an outside repairer, and a repair that blocks the unit only from a future date are left out; the cost is one amount. Whether a unit that is due for service should be serviced when it is repaired is left to staff.

**Exit criteria**: a unit is under repair exactly while it has one open repair, shown by tests that open and close repairs concurrently and by the migration's backfill; check-in opens a repair for each damaged unit once; the cost against the damage charged agrees with a hand count in the tests; every new endpoint passes the role matrix; the measured medians meet the target or the design says why not; the end-to-end path passes in CI.

## M21 Credit notes

**Goal**: put right an invoice that was wrong. An invoice (M16) is insert only, and until M21 nothing corrects one: a damage charge that should not have been made, or a hire billed a day too long, stays on the books, and money given back for it has nowhere to go. A credit note takes back all or part of what an invoice billed, without changing the invoice. It only ever lowers what the customer owes.

**1. Credit notes.** A credit note belongs to one invoice. An invoice can have several.

| Table | Columns |
| --- | --- |
| CreditNotes | Id, InvoiceId, OrderId, Number (unique), IssuedAt, IssuedBy, Reason, Lines (JSON), HireNet, HireTax, ChargesNet, ChargesTax, Total; insert only |
| CreditNoteCounters | RegionId, Last: the last credit note number a region has used |
| OrderEvents | A new type, `CreditNoteIssued`, in the check on `Type` |

- A credit note names lines of its invoice, each a hire line or a charge line, with a net amount for each: more than 0 and at most what is left of that line, which is the line's net less what earlier credit notes took from it. A reason of 1 to 200 characters is required.
- `CreditNoteCalculator` is pure. Its inputs are the invoice's figures, the net already credited on each line and the amounts asked for; it answers the credit note's figures or says which line asks for too much.
- **Tax** follows the way the invoice's tax was worked out. The invoice taxes the hire once, on its subtotal (M5), and each charge on its own (M16). So the tax of a credit is the tax of everything credited so far with this one, less the tax of what was credited before, at the invoice's rate, rounded half away from zero to the cent: once for the hire as a whole, and once for each charge line. However many parts an invoice is credited in, crediting all of it gives back exactly its tax and its total.
- The number is `<RegionCode>-CN-<000000>`, gap-free per region, taken from the region's row in `CreditNoteCounters` in the same transaction, as an invoice number is.
- `CreditNotes` is insert only, like `Invoices`: a trigger refuses every update and delete, and the interceptor refuses to save one. The database checks that the figures add up. A wrong credit note has no correction; it can only be issued with care.
- Region managers of the invoice's region and admins issue credit notes, since each one gives money up. Staff and everyone who can see the invoice can read them.

**2. The balance of a closed order.** A closed order was settled: paid, or partly written off (M16). A credit note lowers what it should have cost.

- `net = Total − Credited − Deposit − Payments + Refunds`, where `Total` is the invoice's total and `Credited` the totals of its credit notes. For an open order `Credited` is zero and nothing changes.
- When `net` is negative the branch owes the customer that much, and it is given back with a refund at the branch (M16), which is accepted on a closed order for this and only up to that amount. When `net` is positive it is what is still written off: a credit note first reduces a debt that was never paid, and money is returned only for money that was received. So the written-off amount of an order is `max(0, net)`, and its balance is `min(0, net)`.
- As built, a settlement answers `credited` and `writtenOff` beside the balance, so a closed order that was written off reports a balance of zero.
- The order stays `Closed`. No payment is taken on a closed order, and nothing is added to it: an invoice that billed too little is not corrected.
- A credit note and a refund change the order's version and write an event, as every settlement action does, so two credit notes made at once cannot both take the same remainder: the second finds its version out of date.

**3. What else reads an invoice.**

- **Revenue** (M17) counts a credit note in the month it is issued, not the month of its invoice, so a past month never changes: each block has a `Credited` figure, before tax, and revenue is what was invoiced less what was credited. Its tax is taken from the tax shown. A month can be negative. The hire of a credit note is taken from the category its invoice line records.
- **Receivables** (M17) lists a written-off order for what is still written off, and drops it when nothing is. A new block lists the closed orders the branch owes money, with the amount and the age since the credit note.
- **Repairs** (M20) counts as charged the damage charges less what was credited from them.

**API**

- `GET /api/orders/{id}/credit-notes`: the invoice's credit notes, newest first, and what is left to credit on each of its lines. 404 outside the caller's scope or when the order has no invoice.
- `POST /api/orders/{id}/credit-notes` (`reason`, `lines` of `kind`, `index` and `amount`), with `If-Match` and an optional `Idempotency-Key`. Too much on a line is a field error on that line; an order with no invoice is 409 `INVALID_TRANSITION`.
- `GET /api/orders/{id}/settlement` shows the credited total, the balance of a closed order and what is still written off. `POST /api/orders/{id}/payments` takes a refund on a closed order with a negative balance.
- `GET /api/shop/orders/{number}/credit-notes`: the credit notes of a customer's own order.

**Emails**: the customer gets "Your credit note" through the outbox (M12), with the amount, the reason and a link, and whether money will be given back.

**Back office.** The invoice page lists the credit notes under the invoice and offers "Issue credit note" to those who may: a dialog with each line, what is left of it, an amount, and the reason. Each credit note is a page of its own with a print stylesheet, `/orders/{id}/credit-notes/{creditNoteId}`. The order's Settlement section shows what was credited and offers "Give refund" when money is owed.

**Storefront**: a customer's closed order lists its credit notes, each with a page that prints.

**4. Seed, measurement and tests.** The seed gives each branch two credit notes on closed orders: one that was refunded and one whose refund is still owed. The reports are measured again on the large seed, to which `seed-large` adds a credit note to about one invoice in twenty (targets as in M17: a median under 300 ms for one branch and 1.5 s for all).

**Measured.** As built, the seed credits up to 40.00 of hire on two closed orders a branch, and `seed-large` up to 20.00 on every twentieth invoice and refunds nine in ten of them. On the large seed (10,000 assets, 100,168 bookings, 51,001 invoices, 2,559 credit notes, 3,091 orders owing or written off and 261 owed a refund), in Release, 10 timed runs after 10 to warm up, at Auckland, a quarter ending today, on a development machine that was also busy with other work: revenue took a median of 230 ms for one branch and 1,272 ms for all seven; receivables 167 ms and 1,058 ms; the repairs report 10 ms and 26 ms. All are inside the targets, and no index was added. The list of refunds due is not paged, as it is expected to stay short.

**Tests**

- Unit: `CreditNoteCalculator` with FsCheck: no line is ever credited beyond its net; crediting everything in any number of parts, in any order, gives exactly the invoice's tax and total; a credit note's figures add up; the balance identity of a closed order.
- Integration: a credit note in full and in parts; too much on a line; the number with no gap under concurrency and after a failed issue; two credit notes racing for the same remainder; the refund and its bounds; a written-off invoice credited below and above what was written off; the database refuses updates and deletes; the revenue, receivables and repairs reports against credit notes made through the API; the role matrix.
- Back office and storefront (Vitest): the dialog, the pages, the settlement section.
- End to end: a manager credits a charge of a closed order, gives the refund, the settlement is zero again, and the customer sees the credit note on the storefront and gets the email.

**Open questions.** An invoice that billed too little needs a second invoice, which is left out: an order has one invoice. Undoing a credit note is left out too. Refunding the online deposit through the provider for a credit note is left out: the refund is recorded at the branch, as M16's are.

**Exit criteria**: no invoice line is credited beyond its net, also under concurrency; every credit note number in a region is used once with no gap; an invoice never changes; a closed order is never refunded more than it was paid; the reports agree with the invoices and credit notes; every new endpoint passes the role matrix; the measured medians meet the targets or the design says why not; the end-to-end path passes in CI.

## M22 What was left out

**Goal**: build what M18 to M21 and the customer accounts of M12 named and left out. Going live stays paused. Everything that needs an outside service uses a fake one, as payments do in development.

**1. Debit notes and reversing a credit note.** An invoice that billed too little is put right by a **debit note**: a second document that adds charge lines (type, description, amount before tax, and for damage optionally the unit) to one invoice, with a reason.

- `DebitNotes` is insert only, numbered without gaps in each region from `DebitNoteCounters` (`<region>-DN-000001`), at the invoice's tax rate, rounded once for each line. Region managers of the region and admins issue them.
- A debit note's lines can be credited like the invoice's charges: in `CreditNoteCalculator` they are charge lines after the invoice's own.
- A **reversal** takes a credit note back. It is a debit note that names the credit note and repeats its amounts and tax exactly. Only the latest credit note of an invoice that is not yet reversed can be reversed, so the tax of the others still adds up, and a credit note is reversed at most once. A reversed credit note no longer counts against what a line has left.
- The balance of a closed order: `writtenOff = max(0, invoice.writtenOff − credited)`, where `credited` leaves out reversed credit notes, and `balance = total + debited − credited − deposit − payments + refunds − writtenOff`. A debit note does not add a reversal's amount twice: `debited` counts only debit notes that are not reversals. A closed order with a positive balance takes payments up to it.
- Revenue counts a debit note, and a reversal, in the month it is issued, as `Debited`; revenue is invoiced plus debited less credited. Receivables lists a closed order that owes money from the date of its latest debit note. Repairs counts damage lines of debit notes as charged.
- The customer is emailed, and reads and prints debit notes on the storefront beside the credit notes.

**2. Giving the online deposit back.** When the branch owes money on an order whose online deposit was paid, a region manager or an admin can return up to that amount to the card: at most the deposit less what has already gone back to it. The payment gateway refunds part of a payment, with a key made from the order and its version, so a repeated request refunds once; the refund is recorded as a refund at the branch with the method `Online`, which only this path can use. Development and CI use the fake gateway.

**3. Repairs.**

- A repair can list **parts and labour**: lines of kind, description, quantity and unit cost. With lines, the cost is their sum; without them it is one amount, as before.
- A repair can name an **outside repairer** and their reference.
- A repair can be **scheduled** to start later, with a number of days. It books a maintenance block for them and leaves the unit in service. Staff start it, which opens it and moves the unit to `UnderRepair`, or cancel it, which releases the block. A unit has at most one repair that is open or scheduled. The block of a scheduled repair cannot be released on its own, and checking the unit in damaged starts the booked repair.

**4. Finding equipment and reminders.**

- A category or search page with a branch and dates can list **only what is available**, paged after filtering: `GET /api/public/availability/search`.
- A signed-in customer with a price list of their own sees **their own "from" prices**, read by the browser from `GET /api/shop/rates`; cached pages stay the same for everyone.
- A **quote about to lapse** is one more reminder: a quote whose validity ends today or tomorrow, once.
- **Text messages**: a reminder also goes by text to a customer with a phone number, when the branch's reminders are on. There is only a fake sender: messages are kept in `SmsOutbox` and logged.

**5. Accounts.**

- A customer can turn on **two-factor sign-in** on the storefront, with an authenticator app and recovery codes, as staff can since M10. The sign-in request carries the code, or a recovery code, together with the password, so the API keeps no half-signed-in state; a wrong code counts towards the lockout. Staff cannot turn it off for a customer: one who loses both the app and the recovery codes cannot sign in.
- A daily job deletes **customer logins whose email was never confirmed** seven days after they registered, unless the login has a cart or is linked to a customer. The audit log keeps what it says about them, so `AuditEntries` no longer has foreign keys to the users, and the deletion adds an entry without the email address.

**6. Seed, measurement and tests.** The seed gives each branch a debit note, a reversed credit note, a repair with lines and a repairer, and a scheduled repair. The reports and the new searches are measured on the large seed (targets as in M17 and M18). Unit tests cover the calculators and planners, integration tests every endpoint with the role matrix, Vitest the screens, and the end-to-end tests a debit note, a deposit returned to the card, a scheduled repair and a customer with two-factor sign-in.

**Measured.** On the large seed (10,000 assets, 99,747 bookings), in Release, 10 timed runs after 10 to warm up, at Auckland, a quarter ending today, on a development machine busy with other work: revenue took a median of 208 ms for one branch and 1,149 ms for all seven; receivables 208 ms and 1,359 ms; utilisation 262 ms and 1,495 ms; the public search that lists only what is free 28 ms, and 18 ms with a word to find. All are inside the targets, and no index was added. Two earlier runs on the same machine under a heavier load went over the targets for receivables or revenue; the M22 report has them.

**Open questions.** Real text messages and a real card refund need outside services and keys, and are not part of M22. A debit note has no due date and no interest.

**Exit criteria**: an invoice never changes; a credit note is reversed at most once; numbers have no gap; the online deposit is never returned beyond what was paid; a unit is under repair exactly while it has an open repair; every new endpoint passes the role matrix; the measured medians meet the targets or the design says why not; the end-to-end paths pass in CI.

## Roadmap

| Milestone | Theme | Main things learned |
| --- | --- | --- |
| M1 | Foundations and branches | A full vertical slice, Identity, OpenAPI to a typed client, Testcontainers |
| M2 | Catalogue | Relationships, server-side search and paging, seed data |
| M3 | Availability | Interval logic, locking, idempotency, time zones, a background service |
| M4 | Customers and pricing | Pure domain logic, property tests, money |
| M5 | Orders | A state machine, transactions, ETags, resource-based authorization |
| M6 | Hardening and demo | Containers, end-to-end tests, performance, observability |
| M7 | Performance and upkeep | Query plans and statistics at volume, automated dependency updates |
| M8 | Transfers and partial returns | A second state machine, authorization at both ends of a move, pricing per unit, property tests for allocation |
| M9 | Pricing extensions | Rules that compete for the cheapest price, keeping invariants as rules are added, data that belongs to one customer |
| M10 | Users and real time | Identity's security stamp and two-factor sign-in, an insert-only log the database enforces, pushing changes to the browser with SignalR |
| M11 | Public catalogue | A second front end in Next.js, server rendering and caching with tags, an outbox, search engines and accessibility |
| M12 | Customer accounts | A second kind of identity beside staff, email confirmation and password reset, an email outbox |
| M13 | Online booking | Holds as a cart, ordering in one transaction across modules, concurrency between staff and the public |
| M14 | Payments and going live | A payment provider's test mode and webhooks, health checks, `migrate` and `reset` commands and Bicep files. Going live itself (deployment and monitoring) is paused by the owner, in the "Going live (deferred)" milestone |
| M15 | Upkeep | Code scanning, a time zone test that depended on the machine, SMTP login settings, publishing images to a registry |
| M16 | Settlement | Money that adds up: a pure balance calculation, gap-free invoice numbers under concurrency, tables that cannot be changed, an invoice that never changes after it is issued |
| M17 | Reports | Queries over many rows measured at size, the same figure in SQL and in tested code, no sums across currencies, CSV that cannot run as a formula |
| M18 | Finding equipment | Reading prices and bands for a whole page in one query, ranking a search, suggestions computed from data in a pure function, keeping cached pages the same for every visitor |
| M19 | Reminders and servicing | A background job that must send once however often it runs, a pure planner for what is due, a schedule computed from history, booking time through the same code as maintenance |
| M20 | Repairs | A state that must follow a record, a unique index for one open job per unit, a migration that backfills from history, money recovered against money spent in a pure function |
| M21 | Credit notes | Correcting an immutable record with a second one, tax rounded so that parts add up to the whole, money owed back to the customer, past periods that do not change |
| M22 | What was left out | A second correcting document, a partial refund that is safe to repeat, scheduled work, filtering before paging |

When a milestone starts, it becomes a GitHub milestone with one issue per task.

When a milestone ends, a delivery report goes into `docs/reports/M<n>.md`, with a Chinese translation beside it. The report lists what was built (issues and pull requests), how it was verified (commands, test counts, CI runs), each exit criterion with its evidence, deviations from this design, and findings and open items. The same pull request updates this design to what was actually built. Then the GitHub milestone is closed.

## Later ideas

- Deploying the container to a cloud service: planned in M14 and paused by the owner on 2026-12-10; the "Going live (deferred)" milestone holds its tasks.

## Open questions

- Licence: answered in M6: MIT, in `LICENSE`.
- Whether to make the repository public: answered on 2026-12-06: it is public.
- The hosting plan and its cost: the owner's to choose, from the comparison in M14, when going live is taken up again. Azure's free account gives a US$200 credit for 30 days and then needs an upgrade to pay-as-you-go, and the always-on API costs more than the free grants cover, so the cost is checked before the choice.
