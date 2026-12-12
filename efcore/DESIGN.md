# Toolshed API: design in one page

The back end of a community tool-lending library (spec: stage-1 v0.10). Members reserve and borrow tools; staff check
tools out and in; a ledger records fees, payments and waivers. C# on .NET 10, ASP.NET Core minimal APIs, EF Core 10 with
Npgsql, PostgreSQL. The detailed design is `docs/superpowers/specs/2026-12-03-toolshed-api-design.md`.

## The choices

**Feature slices, no repository layer.** Each feature folder (`Members`, `Tools`, `Reservations`, `Loans`, `Ledger`,
`Reports`) holds one static handler per endpoint, its validation and its DTOs. Handlers use the `DbContext` directly. Rules
shared across features (fees, booking rules, blocking intervals, visibility) live in `Domain/`.

**Error precedence is owned by one pipeline.** The spec's GEN-8 order (401 → idempotency → 404 → 403 → suspended →
428/412 → 400 → cursor → business rules) is the hardest cross-cutting rule. Steps 1–5 are not written in handlers. Each
endpoint declares its access where it is mapped, e.g. `.Access(Visible.Loan, Allowed.Staff).WithIdempotency()`, and one
group filter runs those steps in order. Handlers start at step 6. Startup fails if an endpoint declares no access.

**Hand-written input readers.** `JsonBody` and `QueryReader` implement the spec's exact validation semantics: absent vs
null, a wrong type keyed alone, every invalid input reported, integral numbers like `300.0`, code-point lengths. Model
binding could not express these rules.

**Correctness under concurrency comes from the database.** State changes run in READ COMMITTED transactions with explicit
`FOR NO KEY UPDATE` row locks in a fixed order (member → tool → reservation → loan → ledger entry). Unique indexes cover
email and asset-tag races. Versions (and so ETags) are bumped by a `SaveChanges` interceptor, never by hand.

**Idempotency commits with the work.** A request with an `Idempotency-Key` first commits a claim holding its fingerprint.
It then takes a session advisory lock on its own connection, which marks the key as in progress. The handler joins the
request's transaction, and the stored response commits in it with the work. A server crash can neither repeat work nor
block a key: the lock dies with the connection.

**Lazy expiry.** Reservations that were not picked up expire on the first authenticated request of a new day. One locked
sweep expires them and posts their no-show fees. No background scheduler is needed, and every read sees the current clock.

**Keyset pagination with signed cursors.** Each list declares its order once (`KeysetOrder<T>.By(key, codec)`), from which
the sort, the cursor key and the SQL predicate are built. Cursors are HMAC-signed and tied to the endpoint and the effective
filters. The key is stored in the database, so cursors survive restarts.

**A persisted test clock.** The test clock is stored as an offset from real time, so a set clock survives a restart.

**Tests are part of the design.** 543 black-box HTTP tests run on real Kestrel against reused scratch databases:
- each test is named for the requirement it pins, and a script fails if any requirement has none;
- a precedence matrix covers every endpoint, and architecture tests keep access checks, transactions and version bumps in
  their owners;
- generated-input tests cover cursors, request fingerprints and paging order;
- concurrency tests check the spec's invariants, and fault injection checks atomicity;
- key tests were mutation-checked by breaking the code they guard.

`scripts/ci.sh` runs a build with warnings as errors, the suite with coverage (98% of lines), and a rehearsal of the smoke
check.

## Why it is good

- **The risky rules each have one owner.** Precedence, idempotency, versioning, visibility and paging each live in one
  place, enforced by tests that fail if a new endpoint skips them. Adding an endpoint is mostly declaring it.
- **Concurrency is the database's job.** Row locks, unique indexes and transactions make the races the spec names behave
  "as some serial order". It does not rest on in-process locks, so it would hold across server instances.
- **Failure modes are deliberate.** Crashes, failed saves, oversized or malformed bodies and stale cursors give defined
  answers, and tests pin them.
- **It is easy to read.** Handlers are short and linear. The `*Endpoints.cs` files read as the API's access table.

## Weaknesses

- **Cost is spent per request.** Authentication is a database query on every request. Balances are summed from the ledger
  on every member read and booking check, and text search is an unindexed substring scan. Load tests show reads at 2–4 ms
  at this data size; large data sets would need a stored balance, a key cache and trigram indexes.
- **Single-process assumptions remain.** Migrations are not locked across processes, and the expiry memo is per process.
  A reservation created exactly as the clock crosses midnight can expire a day late.
- **The cleverest code is the riskiest.** The idempotency protocol, which mixes a committed claim, a session lock,
  savepoints and a joined transaction, and the expression-tree keyset builder, are the hardest parts to change safely.
  Both have targeted tests, but a final review still found three regressions in the first version of the idempotency
  protocol before they were fixed.
- **The spec's parsing rules cost code.** The hand-written readers and canonical JSON are a few hundred lines that a
  framework would normally provide.
- **Rules live in handlers, not in a domain model.** This is fine at this size, but some business logic (checkout,
  return) would need extracting if a second caller, such as a batch job, appeared.
- **Known spec gaps.** Each is in `SUBMISSION.md`: JSON nested deeper than 1000 levels is rejected as invalid rather
  than ignored, and the midnight expiry race above.
