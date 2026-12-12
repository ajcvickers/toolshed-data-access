namespace Toolshed.Api.Infrastructure;

/// <summary>The run contract's environment (§3), read through configuration.</summary>
public sealed class ToolshedSettings(IConfiguration configuration)
{
    public string DatabaseUrl => configuration["DATABASE_URL"]
        ?? throw new InvalidOperationException("DATABASE_URL is not set.");

    /// <summary>The built-in admin's initial key, read at the moment it is needed (AUTH-2).</summary>
    public string AdminApiKey => configuration["ADMIN_API_KEY"]
        ?? throw new InvalidOperationException("ADMIN_API_KEY is not set.");

    public bool TestHooksEnabled => configuration["TEST_HOOKS"] == "1";

    public int MaxPoolSize => int.TryParse(configuration["DB_MAX_POOL_SIZE"], out var size) ? size : 80;
}
