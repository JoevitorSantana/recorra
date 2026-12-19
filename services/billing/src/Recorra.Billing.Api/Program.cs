using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Recorra.Billing.Application;
using Recorra.Billing.Infra.Data;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Api;
using Recorra.BuildingBlocks.Api.Tenancy;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("BillingDb")
    ?? throw new InvalidOperationException("A connection string 'BillingDb' não foi configurada.");

builder.Services.AddBillingApplication();
builder.Services.AddBillingInfrastructure(connectionString);
builder.Services.AddRecorraApi();
builder.Services.AddOpenApi();

builder.Services.AddHealthChecks()
    .AddDbContextCheck<BillingDbContext>("postgres", tags: ["ready"]);

var app = builder.Build();

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/v1"),
    v1 => v1.UseMiddleware<TenantResolutionMiddleware>());

app.MapControllers();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.Run();

/// <summary>Exposto para testes E2E (WebApplicationFactory&lt;Program&gt;).</summary>
public partial class Program
{
}