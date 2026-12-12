# Toolshed: design in one page

## The problem

The task was a lending library's HTTP API with an exacting contract. It has a nine-step error precedence (GEN-8), races
that must have exactly one winner, idempotent retries, signed cursors that survive inserts and deletes, a settable clock,
and fees that depend on dates. A hidden black-box suite checks it, and the code will keep growing with the spec. So the
design optimises for two things: behaviour that is right by construction, and code that a new person can extend safely.

## Choices and the solution they produced

- **One ASP.NET Core process with plain SQL.** The rules required Dapper and nothing else, so the database does the hard
  parts: row locks for races, unique indexes as backstops, `REPEATABLE READ` for statements and reports, and keyset
  pagination on indexed sort keys. Migrations are numbered SQL files, applied at startup under an advisory lock.
- **Feature folders with the same parts in each.** Every feature has endpoints, queries, rows and resources, plus named
  operation classes: `Booking`, `Checkout`, `LoanReturn`, `LedgerPostings`, `ToolCatalog`. Endpoints only read input,
  run checks, call an operation and render. The business rules sit in classes that read like the spec sections they
  implement.
- **One unit of work per request (`RequestDb`).** A request gets one connection and at most one transaction. Handlers
  begin the transaction but never commit it; a single endpoint filter commits before any response is written. For
  `Idempotency-Key` requests, that filter stores the response in the same transaction as the work it describes, so the
  two can't disagree. A failed request frees its key on a fresh connection.
- **Error precedence in one function (`RequestChecks`).** Steps 3–6 of GEN-8 (404, forbidden, suspended, `If-Match`)
  run in a fixed order for every endpoint. Suspension is derived from the HTTP method, so no handler can forget it.
  Convention tests flag any feature code that does these checks, or commits, by hand.
- **One lock discipline.** Locks are taken member then tool, or existing row then its tool, always `for no key update`.
  That ordering makes deadlocks impossible, and the lock mode lets inserts that reference a locked row proceed.
- **Time and text as explicit modules.** `AppClock` is real time plus a stored offset, so a set clock keeps running and
  survives restarts. `RequestClock` reads it once per request, so a fee can't straddle midnight. `TextRules` holds
  GEN-10 (code points, Unicode trimming, simple case mapping, storable text). Comparison columns are stored lower-cased
  with `collate "C"`.
- **Signed cursors bound to their meaning.** A cursor carries its sort keys and an HMAC over the endpoint, a named
  record of the effective filters, the caller's scope and a format version. Keys too long for a cursor are stored
  server-side as anchors.
- **Tests at the HTTP boundary, and tests of those tests.**
  - About 800 of the 996 tests drive the real server: in process, on real Kestrel where the raw request matters, and
    across restarts.
  - FsCheck property tests cover the pure pieces.
  - A catalog of 67 deliberate bugs (`scripts/mutation-check.sh`) proves that the tests catch what matters. Every one
    is caught, by named tests.
  - Independent reviews found the gaps, and each fix began with a failing test. The last review included an
    old-versus-new differential run of about 1,400 requests, which found no regressions.

## Why it is good

- **Correct by construction where it counts.** Precedence, commits, idempotency, locking and the clock each live in
  one place, so a new endpoint inherits them instead of re-implementing them.
- **Evidence over assertion.** About 98% line coverage, mutation-proven tests, two passing external smoke checks, and a
  written decision log (`docs/decisions.md`) that records each choice the spec left open and what it costs if wrong.
- **Readable.** Spec IDs are cited in doc comments, operation classes are named after the domain, and `ARCHITECTURE.md`
  describes the request flow and how to add an endpoint.
- **Operable.** It logs one structured line per request and audits privileged and money changes only after commit. It
  retries the database at startup, caps request bodies, and warns when test hooks are enabled.

## Weaknesses

- **One server per database is assumed.** At startup the server frees unfinished idempotency claims, which is unsafe
  if two servers share a database. Scaling out needs leases or advisory locks instead.
- **Conventions are checked by regex, not types.** `ConventionTests` catches the common ways to bypass the pipeline, not
  all of them (`JsonElement.ToString()`, for example), so review still matters.
- **The tests need a database.** They need a live PostgreSQL (reusable scratch databases) and take about 15 seconds.
  The mutation catalog takes about 5 minutes and is hand-maintained, so a new rule only gets a catalog entry if someone
  writes one. Concurrency tests are probabilistic, though each is strengthened by repeated rounds.
- **Static operation classes over raw connections.** This keeps the code simple, but the business rules can only be
  tested against a database, not in memory.
- **Per-request costs.** The expiry sweep runs as a statement on every authenticated request. Request bodies are
  buffered whole, which the 6 MiB cap bounds. An oversize cursor anchor takes a second connection.
- **Edges left as recorded decisions:**
  - `/tools/` is the collection route rather than a 404.
  - A 405 has no problem body.
  - Kestrel answers a raw `%00` in the path, or non-UTF-8 header bytes, with a bare 400 (untested since v0.9).
  - Upgrading the build invalidates cursors issued by the previous build.
  - API keys are stored as unsalted SHA-256 hashes, which is strong for the 192-bit generated keys but not for a weak
    `ADMIN_API_KEY`, and failed logins aren't rate-limited.
