using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Toolshed.Api.Data;

/// <summary>Lets `dotnet ef migrations add` build the model without a database or the web host.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<ToolshedDb>
{
    public ToolshedDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ToolshedDb>().UseNpgsql("Host=localhost;Database=design").Options);
}
