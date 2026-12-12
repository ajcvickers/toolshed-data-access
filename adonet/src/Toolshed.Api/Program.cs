using Npgsql;
using Toolshed.Api.Features.Health;
using Toolshed.Api.Features.Ledger;
using Toolshed.Api.Features.Loans;
using Toolshed.Api.Features.Members;
using Toolshed.Api.Features.Reports;
using Toolshed.Api.Features.Reservations;
using Toolshed.Api.Features.TestHooks;
using Toolshed.Api.Features.Tools;
using Toolshed.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Per-request logging comes from RequestLogging, which leaves out query strings.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

if (builder.Configuration["PORT"] is { Length: > 0 } port)
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

// GEN-1 requires accepting bodies of at least 5 MiB; anything over this is answered 413 (ProblemMiddleware).
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = 8 * 1024 * 1024);

builder.Services.AddSingleton<ToolshedSettings>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp =>
{
    var settings = sp.GetRequiredService<ToolshedSettings>();
    return NpgsqlDataSource.Create(DatabaseUrl.ToConnectionString(settings.DatabaseUrl, settings.MaxPoolSize));
});
builder.Services.AddSingleton<AppClock>();
builder.Services.AddSingleton<ExpirySweeper>();
builder.Services.AddSingleton<Pager>();
builder.Services.AddSingleton<Idempotency>();
builder.Services.AddHostedService<Startup>();
builder.Services.AddHostedService<Housekeeping>(); // after Startup, which migrates the database

var app = builder.Build();

app.UseMiddleware<RequestLogging>();
app.UseMiddleware<ProblemMiddleware>();

app.MapHealth();
app.MapTestHooks();

var api = app.MapAuthenticated();
api.MapMembers();
api.MapTools();
api.MapReservations();
api.MapLoans();
api.MapLedger();
api.MapReports();

// GEN-14. The explicit pattern also catches paths that look like file names ("/x.json"), which the default skips.
app.MapFallback("{*path}", () => { throw Problems.NotFound(); });

app.Run();

public partial class Program;
