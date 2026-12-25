# rental-mimic

A simplified back office for an equipment rental company: branches, an equipment catalogue, availability, pricing and orders. It is a practice project for React, ASP.NET Core and SQL Server. The company, branches, products, customers and prices are all made up.

- **[Design](docs/design.md)** ([中文版](docs/design.zh-CN.md)): the domain, the architecture and the plan, milestone by milestone.

> Status: M1 to M22 are done, except that M14's going-live half is paused. M1 (foundations and branches), M2 (catalogue), M3 (availability), M4 (customers and pricing) and M5 (orders) built sign-in, regions, branches, opening hours and closures; categories, products and assets with their status history; holds, maintenance blocks and availability by search, calendar and timeline, with no unit booked twice under concurrency; customers, versioned price lists and quotes from a pure, property-tested calculator; orders from quote to close, with check-out and check-in by asset tag and a branch board; and seed data for all of it. M6 (hardening and demo) added the whole app in one image, started by one command; Playwright tests against it; traces and metrics in the Aspire dashboard; a security pass; a larger seed to check query plans; and a frontend split by page. M7 (performance and upkeep) made the branch board and the order search read only what they need, warmed the measurement up first, and set Dependabot to propose weekly updates. M8 (transfers and partial returns) added transfers between branches, returns of some of an order's units first, each priced to its own return, and best-fit allocation. M9 (pricing extensions) added weekend and long-term rates and price lists for one account customer, with the calculator's invariants checked over the new rates. M10 (users and real time) added user management, a session check on every request, two-factor sign-in, an insert-only audit log, and a branch board that changes as it happens. M11 (public catalogue) added a Next.js storefront where anyone browses the equipment and the branches, rendered on the server and cached until the back office changes something. M12 (customer accounts) let visitors open an account there, with email confirmation and password reset through an email outbox and a sign-in of their own that reaches nothing of the back office, and showed each customer's online login to staff. M13 (online booking) let those customers choose a branch and dates on a product page, hold equipment in a cart and place an order that is reserved at once, see their orders and cancel one online while it is early enough, with staff handling online orders on the screens they already use. M14 (payments and going-live groundwork) took a deposit for each online order in Stripe's test mode, with a webhook, a job that cancels unpaid orders and refunds paid deposits, and a fake provider for development and CI; it also built the health checks, the `migrate` and `reset` commands and Bicep files for hosting the demo, which waits for the owner. M15 (upkeep) added CodeQL, a time zone check that no longer depends on lookup order, SMTP login settings and published container images. M16 (settlement) let staff add charges to a returned order, take payments and give refunds at the branch, and close the order with an invoice numbered without gaps, with the same invoice for the customer on the storefront. M17 (reports) gave region managers and admins three read-only reports, utilisation, revenue and receivables, each with a CSV export that cannot run as a spreadsheet formula, measured on the large seed. M18 (finding equipment) gave the public storefront prices on the catalogue, a search on every page, what is free on chosen dates, alternatives when nothing is free, and pages that answer questions, with the new reads measured on the large seed. M19 (reminders and servicing) emailed customers a day before a pickup or a return and when a return is late, once each, with a switch for each branch, and gave products a service schedule that tells a branch which units are due, with the service booked as a maintenance block. M20 (repairs) turned a damaged unit into a job: a repair opened at check-in or by hand, closed as repaired or retired with its cost, and a report of what repairs cost against what customers were charged. M21 (credit notes) let managers put right an invoice that was wrong with a numbered credit note that never changes the invoice, gave the money back as a refund at the branch, showed the note to the customer, and counted it in the reports in the month it was issued. M22 (what was left out) added debit notes and the reversal of a credit note, the online deposit back to the card, repair lines, outside repairers and booked repairs, lists of only what is free, customers' own prices, quote reminders and texts through a fake sender, two-factor sign-in for customers, and the deletion of logins never confirmed. See the delivery reports for [M1](docs/reports/M1.md) ([中文版](docs/reports/M1.zh-CN.md)), [M2](docs/reports/M2.md) ([中文版](docs/reports/M2.zh-CN.md)), [M3](docs/reports/M3.md) ([中文版](docs/reports/M3.zh-CN.md)), [M4](docs/reports/M4.md) ([中文版](docs/reports/M4.zh-CN.md)), [M5](docs/reports/M5.md) ([中文版](docs/reports/M5.zh-CN.md)), [M6](docs/reports/M6.md) ([中文版](docs/reports/M6.zh-CN.md)), [M7](docs/reports/M7.md) ([中文版](docs/reports/M7.zh-CN.md)), [M8](docs/reports/M8.md) ([中文版](docs/reports/M8.zh-CN.md)), [M9](docs/reports/M9.md) ([中文版](docs/reports/M9.zh-CN.md)), [M10](docs/reports/M10.md) ([中文版](docs/reports/M10.zh-CN.md)), [M11](docs/reports/M11.md) ([中文版](docs/reports/M11.zh-CN.md)), [M12](docs/reports/M12.md) ([中文版](docs/reports/M12.zh-CN.md)), [M13](docs/reports/M13.md) ([中文版](docs/reports/M13.zh-CN.md)), [M14](docs/reports/M14.md) ([中文版](docs/reports/M14.zh-CN.md)), [M15](docs/reports/M15.md) ([中文版](docs/reports/M15.zh-CN.md)), [M16](docs/reports/M16.md) ([中文版](docs/reports/M16.zh-CN.md)) [M17](docs/reports/M17.md) ([中文版](docs/reports/M17.zh-CN.md)), [M18](docs/reports/M18.md) ([中文版](docs/reports/M18.zh-CN.md)) [M19](docs/reports/M19.md) ([中文版](docs/reports/M19.zh-CN.md)), [M20](docs/reports/M20.md) ([中文版](docs/reports/M20.zh-CN.md)), [M21](docs/reports/M21.md) ([中文版](docs/reports/M21.zh-CN.md)) and [M22](docs/reports/M22.md) ([中文版](docs/reports/M22.zh-CN.md)).

## Screenshots

| | |
| --- | --- |
| ![Availability search at Auckland for three days: each excavator with its free units, and one with none offering nearby branches](docs/screenshots/availability-search.png) | ![The timeline of a trash pump's units over two weeks, with their orders](docs/screenshots/availability-timeline.png) |
| **Availability**: free units of each product for a period; one with none offers the branches nearby. | **Timeline**: each unit's holds, orders and maintenance, with the turnaround after each hire. |
| ![A new order at the products step: two lines, each with its free count, priced as they are added](docs/screenshots/new-order-lines.png) | ![An order on rent: its lines with their price breakdown and the units out on it](docs/screenshots/order-on-rent.png) |
| **New order**: the free count and the price update as lines are added. | **Order**: lines with their price breakdown, the units out on it, and the actions its status allows. |
| ![The check-in dialog: a condition and a note for each unit](docs/screenshots/check-in.png) | ![The branch board for a day: pickups, returns and overdue orders](docs/screenshots/branch-board.png) |
| **Check-in**: a condition for each unit; the order is priced again for the time it was out. | **Branch board**: a day's pickups and returns at a branch, and, as of now, what is overdue. |

## Milestones

| Milestone | Theme |
| --- | --- |
| M1 | Foundations and branches: walking skeleton, sign-in, regions, branches, opening hours, closures |
| M2 | Catalogue: categories, products, assets |
| M3 | Availability: holds, maintenance blocks, no double booking under concurrency |
| M4 | Customers and pricing: price lists, chargeable days, a pure and property-tested calculator |
| M5 | Orders: quote, reserve, check out, check in, close; branch board |
| M6 | Hardening and demo: one-command stack, end-to-end tests, performance, observability |
| M7 | Performance and upkeep: statistics after the large seed, the board's conflict queries, search at size, dependency updates |
| M8 | Transfers and partial returns: moving assets between branches, returning some units first, best-fit allocation |
| M9 | Pricing extensions: weekend and long-term rates, price lists for one customer |
| M10 | Users and real time: user management, two-factor sign-in, an audit log, a live branch board |
| M11 | Public catalogue: a Next.js storefront to browse the equipment and branches without signing in |
| M12 | Customer accounts: online sign-up, email confirmation and password reset, a sign-in of their own that reaches nothing of the back office |
| M13 | Online booking: a cart of holds, ordering online, staff handling online orders |
| M14 | Payments and going live: a deposit in Stripe's test mode, its webhook, refunds and unpaid orders; health checks, `migrate` and `reset` commands and Bicep files. Hosting the demo is paused by the owner |
| M15 | Upkeep: code scanning, SMTP login settings, published container images |
| M16 | Settlement: charges, payments and refunds at the branch, close with an invoice, the invoice for the customer |
| M17 | Reports: utilisation, revenue and receivables for managers, with CSV export |
| M18 | Finding equipment: prices on the catalogue, search, what is free on chosen dates, alternatives |
| M19 | Reminders and servicing: reminder emails before pickups and returns, a service schedule and the units due |
| M20 | Repairs: a damaged unit as a job with a cost, and a report of repair cost against damage charged |
| M21 | Credit notes: putting an invoice right without changing it, and giving the money back |
| M22 | What was left out: debit notes, more about repairs, filtering before paging, two-factor sign-in for customers |

## Stack

- Backend: .NET 10, ASP.NET Core minimal APIs, EF Core 10, ASP.NET Core Identity
- Database: SQL Server 2022 (Developer edition, in Docker)
- Frontend: React 19, TypeScript, Vite, Ant Design, TanStack Query, client generated from OpenAPI with orval
- Tests: xUnit, FsCheck, Testcontainers, Vitest, React Testing Library, Playwright

## Prerequisites

- .NET 10 SDK (`global.json` pins 10.0.404 or a later feature band)
- Node.js 24 and pnpm 12
- Docker. On Apple Silicon, turn on Rosetta for x86_64/amd64 emulation in Docker Desktop: SQL Server images are amd64 only.

## Try it

Only Docker is needed. From the repository root:

```bash
docker compose --profile app up --build
```

This builds two images, one holding the API and the back office and one holding the storefront, starts them with SQL Server, applies the migrations and seeds the made-up company. Once the log says the app is listening, open the back office on http://localhost:8180 and the public storefront on http://localhost:8280 (set `APP_PORT` and `STOREFRONT_PORT` to use other ports). A change made in the back office shows on the storefront within a few seconds. Every seeded user's password is `Seed__Password` in [`compose.yaml`](compose.yaml). The data lives in its own database, `RentalMimicDemo`, beside the development one; `docker compose --profile app down -v` deletes both.

The API's traces and metrics, with the SQL each request sent, are in the Aspire dashboard on http://localhost:18888, and the emails it sends are in Mailpit on http://localhost:8025.

## A short demo

In the app from [Try it](#try-it), on the day it first started: the seeded orders are dated from that day, so each branch has a pickup due today, an order on rent and an overdue one.

1. Sign in as `akl.staff@example.test`, a staff member at Auckland.
2. **Branch board**: today's pickups and returns at Auckland, the overdue order, the conflict it makes with tomorrow's pickup of the same unit, and a quote about to expire.
3. **Availability**: choose a period in the next few days and search for `excavator`. Each product shows how many of its units are free; one with none free offers the nearby branches that have one. Open a product's timeline to see each unit's bookings.
4. **Orders**, then **New order** in another window: choose a customer, the pickup and the return, then a product or two; the free count and the price follow each change. Opening the review holds the units, and **Confirm order** turns them into the order's bookings. The board in the first window, marked **Live**, shows the new pickup without reloading.
5. From the board, open today's pickup and **Check out**: type the asset tag shown, in any case.
6. Open the overdue order and **Check in**, marking its unit damaged and saying what is damaged; the unit goes for repair. The order is priced again for the time it was out. Then **Close** it.
7. Sign in as `hlz.staff@example.test`, at Hamilton. Auckland's orders are not in the list, and opening one by its address shows *Not found*.
8. Sign in as `akl.lead@example.test`, who signs in with a code from an authenticator app: add the key from the table below to one, or compute the code from it.
9. Sign in as `admin@example.test`: **Users** to change, disable or enable a user, and **Audit log** for who changed access and who signed in, including the sign-ins above.
10. On the storefront, http://localhost:8280, **Sign in** as `accounts@totara-earthworks.example`, the login of Totara Earthworks Ltd, an account customer with a discount; or open an account of your own, and confirm it from the email in Mailpit on http://localhost:8025. Back in the back office, the customer's page shows its online login, which an admin or a region manager can lock.
11. Open the Aspire dashboard on http://localhost:18888 to see those requests, each with the SQL it sent.

## Run it for development

From the repository root, each long-running command in its own terminal:

```bash
docker compose up -d --wait                                      # SQL Server on 127.0.0.1:51433
(cd backend && dotnet run --project src/RentalMimic.Api -- seed)  # once: the made-up company
(cd backend && dotnet run --project src/RentalMimic.Api)          # API on http://localhost:5180
(cd frontend && pnpm install && pnpm dev)                         # UI on http://localhost:5173
```

To see the development API's traces too, start the dashboard with `docker compose up -d dashboard` and run the API with `OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317`.

Sign in with any of the seeded users. In development they all share the password `Seed:Password` in [`appsettings.Development.json`](backend/src/RentalMimic.Api/appsettings.Development.json).

| Role | Email | Can |
| --- | --- | --- |
| Admin | `admin@example.test` | Everything, including regions, branch details, users and the audit log |
| Region manager | `north.manager@example.test`, also `central.`, `south.` and `aus.manager@example.test` | Opening hours, closures and maintenance blocks of the branches in their region, and their holds, orders and boards |
| Staff | `akl.staff@example.test`, also `hlz.`, `wlg.`, `pmr.`, `chc.`, `dud.` and `syd.staff@example.test` | Customers; holds, orders and the board at their home branch; read access to the rest |
| Staff, with two-factor sign-in | `akl.lead@example.test` | As staff at Auckland. After the password, a code from an authenticator app with the key `SFW7 NTZF HB5I TCQF LDQY NONH DX5B TK5D`, made up and public like the password |
| Staff who has left | `akl.former@example.test` | Nothing: the user is disabled and cannot sign in |
| Customer, on the storefront | `accounts@totara-earthworks.example` | Its own account on the storefront; nothing in the back office |

Tests: `dotnet test` in `backend/`; `pnpm test` in `frontend/`; `scripts/e2e.sh` for the Playwright tests against the app image (once: `pnpm exec playwright install chromium` in `frontend/`).

Payments (M14): an online order takes a deposit through a fake payment provider, whose test page moves no money, unless `Payments:Provider` is `Stripe`. With a Stripe account's test keys, `scripts/stripe-demo.sh` books, pays, cancels and refunds an order against Stripe's test mode, by hand; its header says what it needs. The keys stay in the environment, never in the repository, and CI needs none.

## Licence

MIT; see [LICENSE](LICENSE). All data in the repository is made up.
