# Toolshed API

The back end of Toolshed, a community tool-lending library: an HTTP API in C# on .NET 10 (ASP.NET Core minimal APIs)
with PostgreSQL through raw Npgsql. The spec is under `/packets` (`/packets/CURRENT` names the newest version).

## Build, run, test

| Task                        | Command                          | Notes                                                       |
|-----------------------------|----------------------------------|-------------------------------------------------------------|
| Build (run contract §2)     | `./build.sh`                     | Offline; publishes to `.out/`. Packages come from `~/.nuget/packages`. |
| Run (run contract §2)       | `./run.sh`                       | Needs `PORT`, `DATABASE_URL`, `ADMIN_API_KEY`, `TEST_HOOKS`. |
| Tests                       | `dotnet test tests/Toolshed.Tests` | Needs `DATABASE_URL` for a role with `CREATEDB` (see below). |
| Local smoke check           | `scripts/local-smoke.sh`         | The run contract §9 procedure against a scratch database.    |
| Everything before a commit  | `scripts/ci.sh`                  | Build, vulnerability scan, tests with coverage floors, smoke. Needs network. |

The tests use real PostgreSQL, never mocks. Most of them drive the real HTTP pipeline in process
(`WebApplicationFactory`). They keep a small pool of scratch databases, `toolshed_test_01`, `toolshed_test_02` and so
on, on the development server. Each test class gets a wiped database, and the databases are reused across runs, because
dropping a database forces a slow checkpoint. Test names start with the requirement ID they cover, for example
`RES4_burst_for_the_same_tool_and_range_one_wins`.

## Layout

```
src/Toolshed.Api/
  Program.cs                 service registration and route mapping
  Infrastructure/            cross-cutting pieces: clock, auth, problems, input readers, paging, idempotency, ETags,
                             lazy reservation expiry, migrator
  Migrations/NNNN_*.sql      plain SQL, embedded, applied once each at startup
  Features/<Area>/           endpoints, validation, SQL and response types per area
tests/Toolshed.Tests/
  Infrastructure/            fixtures (server per test class, database pool), HTTP client and problem assertions
  <Area>/                    HTTP-level tests
  Unit/                      pure logic: parsing, text rules, fees, rounding, fingerprints
scripts/                     local-smoke.sh (run contract procedure) and ci.sh (every check)
docs/superpowers/            design document and implementation plan
```

## Design in brief

- **Error precedence (GEN-8)** is straight-line code in each handler: authenticate, check idempotency, load the path
  resource (404), check role (403), check for a suspended caller, check preconditions (428/412), validate (400), check
  the cursor, then apply the business rules.
- **Concurrency** relies on PostgreSQL row locks, always taken in the same order (member, then reservation, loan or
  ledger entry, then tool), plus unique indexes for emails, asset tags, waivers and no-show fees.
- **Time** comes only from `AppClock`, which the test hooks can set. A set clock is persisted, so it survives a restart.
- **Reservation expiry** is lazy. At most once per day, before handling a request, the server expires the reservations
  that are due and posts their no-show fees.
- **Cursors** are stored on the server. A cursor is an opaque id for the endpoint, its effective filters and the last
  sort key. A boundary already issued gets the same cursor again, so repeated walks add no rows.
- **Idempotency** stores the response in the same transaction as the change it reports. While a request runs, an
  advisory lock marks its key in progress; a crash releases the lock, so a later request can take the key over.
  Expired records are purged hourly by `Housekeeping`.
- **Logs** have one line per request, without the query string.
- **One instance.** The test clock and the daily-sweep marker are cached in memory, so run a single server. The design
  document (§17) says what several instances would need.

## Adding to the API

- **Handlers** keep GEN-8 order as straight-line code: load and check visibility, role, suspended caller, preconditions,
  validation, cursor, then business rules. Copy the shape of a neighbouring handler.
- **SQL** goes in the feature's `*Queries` class, reads and writes alike. Take row locks with `FOR NO KEY UPDATE`, in
  the order member, then reservation, loan or ledger entry, then tool.
- **A list endpoint** goes through `Pager.FetchAsync`, with every filter and visibility rule in its SQL conditions.
  Never drop fetched rows in C#: a page with a `nextCursor` must hold exactly `limit` items (PAGE-1).
- **An endpoint that takes `Idempotency-Key`** hands its work to `Idempotency.RunAsync`. The work runs on the
  connection and transaction it is given, and must not commit.
- **Schema changes** go in a new `Migrations/NNNN_*.sql`. Never edit a script that has shipped. A script must leave the
  previous release's binary working (rollbacks, rolling deploys), so new columns get a default or stay nullable. Avoid
  rewriting large tables at startup. Extend `Ops/MigrationTests` when existing data or old inserts have to keep working.
- **Enum values** live in one C# constants class per column. `Ops/SchemaConstantsTests` fails if a `CHECK` constraint
  and its constants differ.
- **Tests** start their names with the requirement ID, run against real PostgreSQL through HTTP, and assert what a
  client can see. Use SQL only for storage that has no API.

See `docs/superpowers/specs/2026-12-03-toolshed-stage1-design.md` for the full design.
