# Toolshed API

Back end of a community tool-lending library. The spec lives in `/packets/<CURRENT>/`.

- Build (offline, from the local NuGet cache): `./build.sh` → `out/`
- Run: `PORT=8080 DATABASE_URL=postgresql://user:pass@host:5432/db ADMIN_API_KEY=... TEST_HOOKS=1 ./run.sh`
- Tests: `scripts/test.sh` (or `dotnet test tests/Toolshed.Tests`; needs `DATABASE_URL` pointing at a role with
  `CREATEDB`; each run leases one of the reused, never-dropped `toolshed_scratch_N` databases and empties it first)
- Everything a change must pass: `scripts/ci.sh` (strict build, tests with coverage, spec index, contract check)
- Which tests pin a requirement: `scripts/spec-coverage.sh -v`; rough load numbers: `scripts/load.sh`
- Migrations: `dotnet ef migrations add <Name> -p src/Toolshed.Api -o Data/Migrations` (the `dotnet-ef` local tool)

Design: `DESIGN.md` (one page), in detail `docs/superpowers/specs/2026-12-03-toolshed-api-design.md`. Plan:
`docs/superpowers/plans/`.
