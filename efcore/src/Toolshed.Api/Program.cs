using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Toolshed.Api.Data;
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
var config = builder.Configuration;

var databaseUrl = config["DATABASE_URL"] ?? throw new InvalidOperationException("DATABASE_URL must be set.");
var testHooksEnabled = config["TEST_HOOKS"] == "1";

builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(10));
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = JsonBody.MaxBytes);
var connectionString = DatabaseUrl.ToConnectionString(databaseUrl);
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
// EF Core interceptors registered as services (IInterceptor) apply to every context.
builder.Services.AddDbContext<ToolshedDb>((sp, options) => options
    .UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>())
    .AddInterceptors(sp.GetServices<IInterceptor>()));
builder.Services.AddSingleton<IInterceptor, VersionBumper>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ClockService>();
builder.Services.AddSingleton<IClock>(sp => sp.GetRequiredService<ClockService>());
builder.Services.AddScoped<RequestContext>();
builder.Services.AddSingleton<CursorCodec>();
builder.Services.AddSingleton<IdempotencyFilter>();
builder.Services.AddSingleton<ExpirySweeper>();
builder.Services.AddSingleton<IResetListener>(sp => sp.GetRequiredService<ExpirySweeper>());

var app = builder.Build();

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    app.Logger.UnhandledException(error, context.Request.Method, context.Request.Path);
    await Problems.Internal().ExecuteAsync(context);
}));
app.UseDotSegmentRejection();
app.UseMiddleware<AuthenticationMiddleware>();

app.MapHealth();
if (testHooksEnabled)
{
    app.Logger.TestHooksEnabled();
    app.MapTestHooks();
}
// Every API endpoint runs GEN-8 steps 2–5 (idempotency, 404, 403, suspended) in the shared request pipeline.
var api = app.MapGroup("").UseRequestPipeline();
api.MapMembers();
api.MapTools();
api.MapReservations();
api.MapLoans();
api.MapLedger();
api.MapReports();
app.VerifyAccessPolicies();
// An explicit pattern: the parameterless overload uses {*path:nonfile} and misses paths like /x.json (GEN-14).
app.MapFallback("{*path}", () => Problems.NotFound());

// OPS-1/OPS-2: the schema is ready before the server starts listening.
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ToolshedDb>();
    await db.Database.MigrateAsync();
    var clock = app.Services.GetRequiredService<ClockService>();
    await clock.LoadAsync();
    app.Services.GetRequiredService<CursorCodec>()
        .UseKey(await ServerSecrets.LoadOrCreateAsync(db, ServerSecret.CursorKey, CursorCodec.KeyLength));
    await Bootstrap.EnsureAdminAsync(db, config["ADMIN_API_KEY"], clock.UtcNow);
}

await app.RunAsync();

public partial class Program;
