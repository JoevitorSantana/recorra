using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Recorra.BuildingBlocks.Messaging;

namespace Recorra.BuildingBlocks.Infrastructure.Outbox;

public sealed class OutboxOptions
{
    public int BatchSize { get; set; } = 100;

    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Lê o Outbox e publica no Kafka. Várias réplicas podem rodar ao mesmo tempo:
/// o FOR UPDATE SKIP LOCKED faz cada uma pegar um lote diferente.
/// </summary>
public sealed class OutboxPublisher<TDbContext>(
    IServiceScopeFactory scopeFactory,
    IKafkaProducer producer,
    TimeProvider timeProvider,
    IOptions<OutboxOptions> options,
    ILogger<OutboxPublisher<TDbContext>> logger) : BackgroundService
    where TDbContext : DbContext
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var published = 0;
            try
            {
                published = await PublishPendingAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Falha ao processar o Outbox");
            }

            // Lote cheio: provavelmente há mais pendentes, então segue sem esperar.
            if (published < options.Value.BatchSize)
                await Task.Delay(options.Value.PollingInterval, timeProvider, stoppingToken);
        }
    }

    /// <summary>Publica um lote. Público para os testes de integração chamarem diretamente.</summary>
    public async Task<int> PublishPendingAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TDbContext>();

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        var batch = await dbContext.Set<OutboxMessage>()
            .FromSql($"""
                SELECT * FROM messaging.outbox_messages
                 WHERE processed_at IS NULL
                 ORDER BY occurred_at, id
                 LIMIT {options.Value.BatchSize}
                   FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);

        var published = 0;

        foreach (var message in batch)
        {
            try
            {
                await producer.ProduceAsync(
                    message.Topic,
                    message.MessageKey,
                    Encoding.UTF8.GetBytes(message.Payload),
                    new Dictionary<string, string>
                    {
                        [MessageHeaders.EventId] = message.Id.ToString(),
                        [MessageHeaders.EventType] = message.EventType,
                        [MessageHeaders.TenantId] = message.TenantId.ToString(),
                        [MessageHeaders.OccurredAt] = message.OccurredAt.ToString("O", CultureInfo.InvariantCulture),
                    },
                    cancellationToken);

                message.ProcessedAt = timeProvider.GetUtcNow();
                published++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                message.Attempts++;
                message.LastError = exception.Message.Length > 2000 ? exception.Message[..2000] : exception.Message;
                logger.LogWarning(exception, "Falha ao publicar a mensagem {MessageId} do Outbox", message.Id);

                // Para o lote: as próximas podem ser do mesmo agregado, e publicá-las
                // agora quebraria a ordem. Na próxima rodada, tenta de novo a partir desta.
                break;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return published;
    }
}