using Npgsql;
using Toolshed.Health;
using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Clock;
using Toolshed.Infrastructure.Database;
using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Errors;
using Toolshed.Infrastructure.Http;
using Toolshed.Infrastructure.Idempotency;
using Toolshed.Infrastructure.Paging;
using Toolshed.Ledger;
using Toolshed.Loans;
using Toolshed.Members;
using Toolshed.Reports;
using Toolshed.Reservations;
using Toolshed.Testing;
using Toolshed.Tools;

var builder = WebApplication.CreateBuilder(args);

// Run contract §3: listen on all interfaces on $PORT. Tests host the app in-process and set no PORT.
if (builder.Configuration["PORT"] is { Length: > 0 } port)
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
}

// GEN-1: bodies of at least 5 MiB are accepted. The cap above that bounds the memory a request can take (bodies are
// buffered for JSON parsing and idempotency fingerprints); a larger body is a 400 validation problem.
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 6 * 1024 * 1024);

// Run contract §6: SIGTERM, then SIGKILL after 15 seconds.
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(10));

DapperConfiguration.Apply();
builder.Services.AddSingleton(services =>
{
    var url = services.GetRequiredService<IConfiguration>()["DATABASE_URL"]
        ?? throw new InvalidOperationException("DATABASE_URL is not set.");
    return NpgsqlDataSource.Create(DatabaseUrl.ToConnectionString(url));
});
builder.Services.AddSingleton<AppClock>();
builder.Services.AddScoped<IClock>(services => new RequestClock(services.GetRequiredService<AppClock>()));
builder.Services.AddScoped<RequestDb>();
builder.Services.AddSingleton<AuditLog>();

// Our own request line (RequestLogMiddleware) replaces the framework's two per request.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Logging.AddSimpleConsole(options => { options.SingleLine = true; options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ "; options.UseUtcTimestamp = true; });
builder.Services.AddSingleton(services => new CursorCodec(services.GetRequiredService<NpgsqlDataSource>()));

var app = builder.Build();

app.UseMiddleware<RequestLogMiddleware>();
app.UseMiddleware<ProblemMiddleware>();
app.UseRouting();
app.UseMiddleware<AuthenticationMiddleware>();
app.UseMiddleware<DotSegmentMiddleware>();
app.UseMiddleware<ExpirySweepMiddleware>();

app.MapHealth();
// Every API endpoint ends its unit of work in the same filter (commit, and §7 idempotency).
var api = app.MapGroup("").AddEndpointFilter<RequestTransactionFilter>();
api.MapMembers();
api.MapTools();
api.MapReservations();
api.MapLoans();
api.MapLedger();
api.MapReports();
if (app.Configuration["TEST_HOOKS"] == "1")
{
    app.Logger.LogWarning("TEST_HOOKS=1: the /_test endpoints (reset, clock) are enabled and need no authentication. Never enable them in production.");
    app.MapTestHooks();
}

// Run contract: the database may still be starting; wait up to 30 seconds for it.
await StartupRetry.RunAsync(_ => InitializeDatabaseAsync(app), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1),
    StartupRetry.IsTransient, app.Logger, app.Lifetime.ApplicationStopping);

await app.RunAsync();

// OPS-1/OPS-2/AUTH-2: schema, clock, cursor key and built-in admin are in place before the server accepts its first request.
static async Task InitializeDatabaseAsync(WebApplication app)
{
    var cancellationToken = app.Lifetime.ApplicationStopping;
    var dataSource = app.Services.GetRequiredService<NpgsqlDataSource>();
    var clock = app.Services.GetRequiredService<AppClock>();

    await Migrator.MigrateAsync(dataSource, cancellationToken);
    await clock.LoadAsync(cancellationToken);
    await app.Services.GetRequiredService<CursorCodec>().LoadAsync(cancellationToken);

    await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
    await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
    await AdminSeeder.SeedIfEmptyAsync(connection, transaction, AdminSeeder.AdminKeyFrom(app.Configuration), clock.UtcNow);
    await IdempotencyStore.ForgetUnfinishedAsync(connection, transaction);
    await transaction.CommitAsync(cancellationToken);
}

public partial class Program;
