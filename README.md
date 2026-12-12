# Toolshed: one API, three data access libraries

Toolshed is the back end for a tool-lending library. Three AI agents (Claude Code with Claude Opus 5.5) each built it from
the same spec, on .NET 10 and PostgreSQL.

| Folder | Data access | To compare, start with how it makes a reservation |
|---|---|---|
| [`efcore/`](efcore) | EF Core | [`CreateReservation.cs`](efcore/src/Toolshed.Api/Features/Reservations/CreateReservation.cs) |
| [`dapper/`](dapper) | Dapper | [`ReservationsEndpoints.cs`](dapper/src/Toolshed/Reservations/ReservationsEndpoints.cs), then [`Booking.cs`](dapper/src/Toolshed/Reservations/Booking.cs) |
| [`adonet/`](adonet) | ADO.NET (Npgsql) | [`ReservationEndpoints.cs`](adonet/src/Toolshed.Api/Features/Reservations/ReservationEndpoints.cs) |

## What's here

The code, tests and build scripts are as each agent left them.

The spec, the agents' plans and process notes, and the tests used to judge the work are not included. Some comments and
documents refer to files you won't find here, or to a "run contract" or "tech lead" from the experiment.

The build scripts were written for the containers the agents worked in, so expect to adjust them.
