using Recorra.Billing.Application;
using Recorra.Billing.Infra.Data;
using Recorra.Billing.Infra.Messaging;
using Recorra.Billing.Worker.Jobs;
using Recorra.Billing.Worker.Time;
using Recorra.BuildingBlocks.Infrastructure.Locking;
using Recorra.BuildingBlocks.Messaging;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("BillingDb")
    ?? throw new InvalidOperationException("A connection string 'BillingDb' não foi configurada.");
var redisConnection = builder.Configuration.GetConnectionString("Redis")
    ?? throw new InvalidOperationException("A connection string 'Redis' não foi configurada.");

// Antes de tudo: os TryAdd das outras camadas respeitam o relógio registrado aqui.
builder.Services.AddBusinessClock(builder.Configuration, builder.Environment);

builder.Services.AddBillingApplication();
builder.Services.AddBillingInfrastructure(connectionString);
builder.Services.AddBillingMessaging(kafka =>
    builder.Configuration.GetSection(KafkaOptions.SectionName).Bind(kafka));
builder.Services.AddRedisDistributedLock(redisConnection);
builder.Services.AddBillingJobs(builder.Configuration);

var host = builder.Build();
host.Run();