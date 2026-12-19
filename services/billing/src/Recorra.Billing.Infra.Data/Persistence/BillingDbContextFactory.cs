using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Recorra.Billing.Infra.Data.Persistence;

/// <summary>Usada apenas pelo 'dotnet ef' (migrations).</summary>
public sealed class BillingDbContextFactory : IDesignTimeDbContextFactory<BillingDbContext>
{
    private const string EnvironmentVariable = "RECORRA_BILLING_DB";

    private const string LocalDevelopmentConnection =
        "Host=localhost;Port=5432;Database=recorra_billing;Username=recorra;Password=recorra";

    public BillingDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(EnvironmentVariable) ?? LocalDevelopmentConnection;

        var builder = new DbContextOptionsBuilder<BillingDbContext>();
        BillingDbContextOptions.Configure(builder, connectionString);

        return new BillingDbContext(builder.Options);
    }
}