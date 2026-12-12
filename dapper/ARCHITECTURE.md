# Toolshed architecture

The Toolshed API (`/packets/stage-1-v0.8/requirements.md`) is one ASP.NET Core process (.NET 10) over one PostgreSQL
database, with all SQL written by hand and run through Dapper. This page explains how a request flows through the code, the
rules every endpoint follows, and how to add one. Decisions and their reasons are logged in `docs/decisions.md`.

## Layout

```
src/Toolshed/
  Program.cs                 host, middleware order, startup (migrations, clock, cursor key, admin, idempotency cleanup);
                             startup retries a database that is still starting for up to 30 s
  Infrastructure/            cross-cutting pieces; AuthenticationMiddleware is the one that reads a feature table (members)
    Auth/                    API keys, AuthenticationMiddleware, Caller (role, suspension, AUTH-5 visibility)
    Clock/                   AppClock (server clock, settable by test hooks), RequestClock (one instant per request)
    Database/                migrations (embedded SQL), RequestDb (the request's unit of work), Dapper setup
    Errors/                  ApiException, Problem (every §13 type), ProblemMiddleware (RFC 9457 bodies)
    Http/                    RequestChecks (GEN-8 steps 3–6), RequestTransactionFilter (commit + §7), ETags, dot segments
    Idempotency/             Idempotent marker, key header rules, Fingerprint, IdempotencyStore (SQL)
    Json/, Paging/           body and query readers (GEN-7 validation), cursors (PAGE-*)
    (top level)              AuditLog, Ids (generation, CouldExist), TextRules (GEN-10), Formats, Base64Url
  Health/                    GET /health (OPS-1)
  Members/ Tools/ Reservations/ Loans/ Ledger/ Reports/   one folder per feature
  Testing/                   OPS-3 test hooks, mapped only when TEST_HOOKS=1
```

Each feature folder has the same parts:

| File | Holds |
|---|---|
| `*Endpoints.cs` | routes and thin handlers: read input, run the checks, call a query or operation, render |
| `*Queries.cs` | the feature's SQL. Exceptions, each with one job: `Reservations/ExpirySweep` (RES-8) and `BlockingIntervals` (RES-6, a SQL fragment shared by Tools and Loans), `Members/AdminSeeder` (AUTH-2) |
| `*Row.cs`, `*Resource.cs` | the database row, and the JSON resource built from it |
| `*Input.cs` | validation of request bodies (where it is more than a few lines) |
| operation classes | business rules that span several statements, named for what they do: `Enrollment` and `MemberUpdate`; `ToolCatalog`; `Booking`; `Checkout` and `LoanReturn`; `LedgerPostings` and `Statement`; `UtilizationReport` |

## A request, start to finish

0. **`RequestLogMiddleware`** writes one line per request when it ends (`Toolshed.Requests`: method, route pattern, status,
   milliseconds, request id).
1. **`ProblemMiddleware`** turns every `ApiException` into a problem response (GEN-6), and anything unexpected into a 500
   without internals.
2. **Routing**, then **`AuthenticationMiddleware`** (GEN-8 step 1): every route except `/health` and `/_test/*` needs a
   bearer key, looked up by its SHA-256 hash. The `Caller` (member id, role, suspended) goes on the `HttpContext`.
3. **`DotSegmentMiddleware`**: a `.` or `..` path segment is 404 (Kestrel would otherwise collapse it before routing).
4. **`ExpirySweepMiddleware`**: expires reservations whose start date has passed and posts their no-show fees (RES-8), so
   every handler sees the state as of the request's clock.
5. **`RequestTransactionFilter`** (an endpoint filter on every API route): for `Idempotent` endpoints with a valid key it
   claims the key or answers from the stored record (GEN-8 step 2). Then it runs the handler.
6. **The handler**: `RequestChecks` (GEN-8 steps 3–6), then validation (step 7, all errors at once), cursor checks
   (step 8), then the business rules (step 9) through a query or operation class.
7. **Back in the filter**: the handler's transaction commits *before* the response is written. For idempotent requests the
   response is rendered to a buffer and stored in the same transaction first.

### GEN-8 in code

| Step | Where |
|---|---|
| 1 authentication (401) | `AuthenticationMiddleware` |
| 2 idempotency replay / conflict | `RequestTransactionFilter` |
| 3 path resource missing or not visible (404) | `RequestChecks.ResourceAsync` (`load`, `owner`) |
| 4 role and permission rules (403 `forbidden`) | `RequestChecks` (`minimumRole`, `forbidden`) |
| 5 suspended caller (403 `member-suspended`) | `RequestChecks`, for every POST, PATCH and DELETE |
| 6 `If-Match` (428, then 412) | `RequestChecks` (`etag`) |
| 7 validation (400) | `BodyReader` / `QueryReader` collecting into `ValidationErrors`, thrown once |
| 8 cursor (400 `invalid-cursor`) | `CursorCodec.DecodeAsync` |
| 9 business rules (409, 403 `member-suspended` as RES-3 rule 2) | operation classes, inside the transaction |

A handler never calls the role, suspension or `If-Match` checks itself, so the order cannot drift between endpoints.

## Unit of work

`RequestDb` (scoped) gives a request one connection, opened on first use, and at most one transaction.

- A handler that writes calls `db.BeginAsync(...)` before its first statement, and never commits.
- `RequestTransactionFilter` commits after the handler returns. If the handler throws, nothing commits; disposal rolls back.
- Read-only handlers use `db.ConnectionAsync(...)`; reads that must agree with each other (a statement, a report) begin a
  `RepeatableRead` transaction.
- `db.AfterCommit(...)` runs an action only once the transaction commits. `AuditLog` uses it, so the audit lines
  (`Toolshed.Audit`: members created or changed, keys rotated, payments, waivers) describe only committed changes.

## Concurrency and locks

Rules that must hold under concurrent requests (GEN-17) rely on row locks taken inside the request's transaction:

- **Order:** a new booking locks the member, then the tool (`Booking.LockAsync`). An operation on an existing
  reservation, loan or ledger entry locks that row first, then its tool. Nothing locks in the other direction, so there
  are no deadlocks.
- **Mode:** explicit locks are always `for no key update`, never `for update`, so a locked member or tool still
  accepts inserts that reference it. One statement takes the stronger lock implicitly: rotating an API key (MEM-8)
  updates `api_key_hash`, which has a unique index, so PostgreSQL treats it as a key update; it takes no other lock, so
  this can only delay, not deadlock, a concurrent insert that references the member.
- **Uniqueness races** (emails, asset tags, one waiver per entry, one active loan per tool) are backed by unique indexes;
  their violations map to the spec's 409s.

## Idempotency (§7)

- The fingerprint is SHA-256 of method, raw path (no query) and the body as canonical JSON (keys sorted ordinally,
  numbers by value, `-0` as `0`); a body that isn't valid JSON, or holds an unpaired surrogate, is compared by its bytes.
- A claim is one committed `insert ... on conflict` statement, so a concurrent request with the same key sees it at once:
  a different fingerprint gives 422, the same one gives 409 until the first completes, and then the stored response.
- The response is stored in the handler's transaction, so the work and its stored response commit together. A 4xx rolls
  the work back and is stored on its own; a 5xx frees the key.
- At startup, unfinished claims are deleted: one server runs per database (run contract), so they belong to requests that
  died with the previous process.

## Time

`AppClock` is the server clock: real time plus an offset that `PUT /_test/clock` sets and stores in `app_state`, so a set
clock keeps running and survives restarts. `RequestClock` (scoped, registered as `IClock`) reads it once per request, so a
request's "today" and its timestamps never straddle midnight.

## Pagination

Lists use keyset pagination on their sort key plus `id`. A cursor carries the last item's sort keys and an HMAC over the
endpoint, the effective filters and the keys; the key lives in `app_state`. Sort keys too long for a 512-character cursor
are stored in `cursor_anchors` and the cursor carries their digest.

## Input rules

- `BodyReader` and `QueryReader` record every invalid input and report them together (GEN-7). Strings with U+0000 or an
  unpaired surrogate are invalid inputs, not 500s; so is a body with such a property name (`JsonBody`). JSON is accepted
  to a depth of 1000. Two edges sit below the application: Kestrel answers a raw `%00` in the path, or non-UTF-8 header
  bytes, with its own bare 400.
- Read request JSON strings only through `BodyReader` or `JsonBody.TryGetStorableString`: `JsonElement.GetString()`
  throws for an escaped unpaired surrogate. `Unit/ConventionTests` scans feature code (everything outside
  `Infrastructure/`) for the usual ways to break this rule — and for GEN-8 checks or connection and transaction handling
  outside `RequestChecks` and `RequestDb`. It matches text, not types, so it catches the common forms, not every one
  (`JsonElement.ToString()` would slip through).
- `Ids.CouldExist` short-circuits lookups of strings that can't be IDs (GEN-3): they are simply not found. An ID *filter* that can't exist
  matches nothing (an empty list); only free text (`q`) is rejected for U+0000 or unpaired surrogates.
- `TextRules` holds GEN-10: code-point lengths, Unicode trimming, simple lower-case mapping. Text columns used for
  comparison and sorting are stored lower-cased with `collate "C"` (code-point order).

## Schema

Migrations are embedded SQL files (`Infrastructure/Database/Migrations/NNNN_name.sql`) applied in order at startup under an
advisory lock and recorded in `schema_migrations`. Never edit an applied migration; add a new one.

## Tests

- `tests/Toolshed.Tests` drives the real server in-process over HTTP. Each test class leases a scratch database from a reusable set (emptied before use, never dropped); tests
  that need a date set the clock and reset (`StartAtAsync`). `Operations/KestrelTests` run on real Kestrel for raw request
  targets and body limits.
- `scripts/coverage.sh` reports line and branch coverage. `scripts/mutation-check.sh` re-applies a catalog of deliberate
  bugs (`scripts/mutations.txt`), names the tests that catch each one, and fails if any survives, no longer applies, or
  is "caught" only by a build break or a crash. It needs a clean `src/` and edits files while it runs. Add an entry when
  you add a rule whose break no test would catch.
- `scripts/local-smoke.sh` replays the run contract's smoke check (build, start, restart, SIGTERM).

## Adding an endpoint

1. Add the route in the feature's `*Endpoints.cs` (inside the `api` group, so the transaction filter applies). Mark it
   `.WithMetadata(Idempotent.Instance)` if the spec says it supports `Idempotency-Key`, and call
   `IdempotencyKey.AddHeaderError` where you create its `ValidationErrors`.
2. Take `RequestDb`, `IClock` and `HttpContext`; begin the transaction first if the endpoint writes.
3. Call `RequestChecks.ResourceAsync` (path resource) or `RequestChecks.Authorize` before reading the body's values.
4. Validate with `BodyReader` / `QueryReader`, then `errors.ThrowIfAny()` once.
5. Put SQL in `*Queries.cs` and multi-statement rules in an operation class; lock rows in the order above.
6. Write the tests first, over HTTP, including the error-precedence cases your endpoint can hit.
