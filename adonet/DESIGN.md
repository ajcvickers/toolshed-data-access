# Toolshed API: design in one page

Toolshed is a lending-library back end: members, tools, reservations, loans, a fee ledger and reports. It is built in
C# on .NET 10 minimal APIs, with PostgreSQL 18 through raw Npgsql (no ORM). The full design is
`docs/superpowers/specs/2026-12-03-toolshed-stage1-design.md`.

## The choices, and the solution they produced

- **PostgreSQL enforces the rules that races can break.** Each write takes row locks (`FOR NO KEY UPDATE`) in one fixed
  order: member, then reservation, loan or ledger entry, then tool. Unique indexes back them up for emails, asset tags,
  waivers and no-show fees. Concurrency rules such as "at most 3 active items", "no overlapping bookings" and "one
  winner per checkout" hold because the database serializes the conflicting requests, not because of timing.
- **Plain code that follows the spec.** Every handler runs the spec's error-precedence steps (GEN-8) in order, as
  straight-line code. All SQL is hand-written and sits in each feature's `*Queries` class. Request bodies and query
  strings go through small readers of our own (`BodyReader`, `QueryReader`). ASP.NET model binding can't tell "absent"
  from `null` from the wrong type, and the spec depends on that difference.
- **All state lives in the database.** That includes the test clock, idempotency records and pagination cursors, so
  every piece survives a restart. Balances are computed from the ledger rather than stored, so they have one source of
  truth.
- **Time comes from one place.** `AppClock` supplies every "now" and "today"; SQL never calls `now()`. Reservation
  expiry is lazy: the first request each day expires what is due, under an advisory lock, so no background scheduler
  is needed.
- **Idempotency is atomic.** The stored response commits in the same transaction as the change it reports. A session
  advisory lock marks a key as in progress and dies with a crashed request. Per-claim ids stop a dying request from
  disturbing the request that took its key over.
- **Cursors are server-side.** A cursor is an opaque id for a stored keyset position. That makes tampering trivially
  detectable and keeps long sort keys within the spec's 512-character limit. A page boundary that was already issued
  gets the same cursor again.
- **Tests run against real PostgreSQL, never mocks.** The 668 tests drive the real HTTP pipeline in process and are
  named after requirement IDs. They include parallel bursts for every race the spec names, crash and failure injection
  (a trigger, `pg_terminate_backend`), schema upgrades, and checks that the code's enum values match the schema's.
  `scripts/ci.sh` runs the build, a vulnerability scan, the tests with coverage floors (98.9% of lines, 94.7% of
  branches) and a local version of the run contract's smoke check.

## Why it is good

- **Correct under concurrency by construction.** Every race the spec names has a database mechanism and a burst test.
  The final review found two narrow idempotency races, both now fixed with deterministic tests.
- **Easy to follow.** A request reads top to bottom, from route to SQL, with no repositories, services or interfaces
  in between. The spec's IDs appear in comments and test names, so a requirement can be traced to its code and tests.
- **Cheap to extend.** A new endpoint copies a neighbour's shape, and a schema change is a new SQL script. The README
  lists the conventions: lock order, where SQL lives, migrations that keep the previous release's binary working, and
  tests that assert what a client can see.
- **Operationally simple.** It needs one dependency (Npgsql) and no scheduler, cache or queue. It is ready when
  `/health` answers, and it is graceful on SIGTERM. Logs have one line per request, without query strings.

## Weaknesses

- **One instance only.** The test-clock offset and the "already swept today" marker are cached in memory. Running
  several instances would need both read from the database (design doc §17).
- **Error precedence is repeated in every handler.** That is clear to read, but a new endpoint can get the order
  wrong. Only the per-endpoint precedence tests guard it.
- **We own infrastructure a framework would otherwise provide:** the JSON readers, the problem responses, the migrator,
  the cursor store and idempotency. Each is small and tested, but each is ours to maintain.
- **Idempotency is the most intricate code in the system.** Advisory locks, savepoints, claim ids and a bounded wait all
  interact. It is well tested, but it is where a future change is most likely to go wrong.
- **Growth and speed are not measured.** No load test has been run. Balances are summed on each read, and cursor rows
  grow with each distinct filter and page boundary. Both are fine at library scale, but neither has been measured.
- **An oversized body gets a type of our own:** a body over 8 MiB gets 413 `payload-too-large`, which §13 doesn't list.
  Since v0.9 that response is untested, so any answer is acceptable. A client that keeps sending may see the
  connection closed rather than the 413.
- **Tests are mostly end-to-end.** That is good for confidence, but a failure points at an endpoint rather than a
  function. The suite also needs a PostgreSQL role that can create databases.
