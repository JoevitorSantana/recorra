using System.Text.Json;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Messaging;
using Recorra.BuildingBlocks.Messaging.Consuming;
using Recorra.BuildingBlocks.Messaging.Serialization;
using Recorra.Contracts;

namespace Recorra.BuildingBlocks.Infrastructure.Inbox;

public sealed class InboxMessageProcessor<TDbContext>(
    IServiceScopeFactory scopeFactory,
    IntegrationEventTypeRegistry typeRegistry,
    TimeProvider timeProvider,
    ILogger<InboxMessageProcessor<TDbContext>> logger) : IMessageProcessor
    where TDbContext : DbContext
{
    /// <summary>Código do PersistenceConflictBehavior (Parte 3): conflito de concorrência é transitório.</summary>
    private const string ConcurrencyConflictCode = "concurrency_conflict";

    public async Task<ProcessingResult> ProcessAsync(
        Message<string, byte[]> message, string consumerName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var eventIdText = message.Headers.GetString(MessageHeaders.EventId);
        var eventTypeName = message.Headers.GetString(MessageHeaders.EventType);

        if (!Guid.TryParse(eventIdText, out var eventId) || string.IsNullOrWhiteSpace(eventTypeName))
            return ProcessingResult.Permanent("Mensagem sem os cabeçalhos event-id/event-type.");

        // Tolerant reader: um tópico pode ter tipos de evento que este serviço não conhece. Ignora.
        if (!typeRegistry.TryResolve(eventTypeName, out var eventType))
            return ProcessingResult.Succeeded;

        await using var scope = scopeFactory.CreateAsyncScope();

        // Conhece o tipo, mas não tem handler para ele: também ignora.
        if (scope.ServiceProvider.GetService(IntegrationEventInvoker.HandlerTypeFor(eventType)) is null)
            return ProcessingResult.Succeeded;

        IIntegrationEvent integrationEvent;
        try
        {
            integrationEvent = IntegrationEventSerializer.Deserialize(message.Value, eventType);
        }
        catch (JsonException exception)
        {
            return ProcessingResult.Permanent($"Payload inválido: {exception.Message}");
        }

        var dbContext = scope.ServiceProvider.GetRequiredService<TDbContext>();

        try
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

            var inserted = await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO messaging.inbox_messages (consumer, event_id, event_type, received_at)
                VALUES ({consumerName}, {eventId}, {eventTypeName}, {timeProvider.GetUtcNow()})
                ON CONFLICT (consumer, event_id) DO NOTHING
                """, cancellationToken);

            if (inserted == 0)
            {
                logger.LogInformation("Evento {EventId} já processado por {Consumer}; ignorado", eventId, consumerName);
                return ProcessingResult.Succeeded;   // o 'await using' desfaz a transação
            }

            var result = await IntegrationEventInvoker.InvokeAsync(scope.ServiceProvider, integrationEvent, cancellationToken);

            if (result.IsFailure)
            {
                // Sem commit: a linha do inbox também é desfeita, e o evento poderá ser reprocessado (da DLQ, por exemplo).
                return result.Error.Code == ConcurrencyConflictCode
                    ? ProcessingResult.Retryable(result.Error.Message)
                    : ProcessingResult.Permanent($"{result.Error.Code}: {result.Error.Message}");
            }

            await transaction.CommitAsync(cancellationToken);
            return ProcessingResult.Succeeded;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Banco fora, timeout de rede... qualquer exceção é tratada como transitória.
            logger.LogWarning(exception, "Falha transitória ao processar {EventId}", eventId);
            return ProcessingResult.Retryable(exception.Message);
        }
    }
}