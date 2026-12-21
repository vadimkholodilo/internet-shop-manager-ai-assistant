using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ShopConnector.Persistence;

/// <summary>
/// Lets <c>dotnet ef</c> (migrations, the schema script, the compiled model at publish) create the context without the
/// host and without a database: the connection string is never opened.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ConnectorDbContext>
{
    public ConnectorDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ConnectorDbContext>().UseNpgsql("Host=design-time-only").Options);
}
