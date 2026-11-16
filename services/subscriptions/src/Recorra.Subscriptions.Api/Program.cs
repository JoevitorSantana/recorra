using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Recorra.BuildingBlocks.Messaging;
using Recorra.Subscriptions.Api.ErrorHandling;
using Recorra.Subscriptions.Api.Idempotency;
using Recorra.Subscriptions.Api.Tenancy;
using Recorra.Subscriptions.Application;
using Recorra.Subscriptions.Infra.Data;
using Recorra.Subscriptions.Infra.Data.Persistence;
using Recorra.Subscriptions.Infra.Messaging;

var builder = WebApplication.CreateBuilder(args);

// ---------- Composição das camadas ----------

var connectionString = builder.Configuration.GetConnectionString("SubscriptionsDb")
    ?? throw new InvalidOperationException("A connection string 'SubscriptionsDb' não foi configurada.");

builder.Services.AddSubscriptionsApplication();
builder.Services.AddSubscriptionsInfrastructure(connectionString);
// Mensageria pode ser desligada (testes E2E da Parte 4 não têm Kafka).
if (builder.Configuration.GetValue("Messaging:Enabled", defaultValue: true))
{
    builder.Services.AddSubscriptionsMessaging(kafka =>
        builder.Configuration.GetSection(KafkaOptions.SectionName).Bind(kafka));
}
builder.Services.AddTenancy();

// ---------- HTTP ----------

builder.Services
    .AddControllers(options =>
    {
        // A validação de campos obrigatórios é do FluentValidation (com mensagens e 'code' nossos),
        // não do atributo [Required] implícito que o MVC criaria para cada string não anulável.
        options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
    })
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .ConfigureApiBehaviorOptions(options =>
        options.InvalidModelStateResponseFactory = InvalidModelStateFactory.Create);

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddOpenApi();

builder.Services.AddHealthChecks()
    .AddDbContextCheck<SubscriptionsDbContext>("postgres", tags: ["ready"]);

var app = builder.Build();

// ---------- Pipeline (a ordem importa) ----------

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

// Tenant e idempotência só para a API de negócio; health checks e OpenAPI ficam de fora.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/v1"),
    v1 =>
    {
        v1.UseMiddleware<TenantResolutionMiddleware>();
        v1.UseMiddleware<IdempotencyMiddleware>();
    });

app.MapControllers();

// Liveness: o processo está vivo? (nenhuma dependência é consultada)
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });

// Readiness: posso receber tráfego? (o banco responde?)
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.Run();

/// <summary>Exposto para os testes End-to-End (WebApplicationFactory&lt;Program&gt;).</summary>
public partial class Program
{
}