using System.Globalization;
using Confluent.Kafka;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Recorra.BuildingBlocks.Messaging.Consuming;

/// <summary>
/// Loop de consumo com commit manual (at-least-once), retentativas em memória,
/// encaminhamento para tópico de retry e para a DLQ.
/// </summary>
public sealed class KafkaConsumerWorker(
    ConsumerRegistration registration,
    ConsumerMode mode,
    IMessageProcessor processor,
    IKafkaProducer producer,
    IOptions<KafkaOptions> options,
    TimeProvider timeProvider,
    ILogger<KafkaConsumerWorker> logger) : BackgroundService
{
    private const int InMemoryAttempts = 3;

    // O Consume() do Confluent é BLOQUEANTE: rodar em outra thread evita travar a
    // inicialização da aplicação inteira esperando a primeira mensagem.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Run(() => ConsumeLoopAsync(stoppingToken), stoppingToken);

    private async Task ConsumeLoopAsync(CancellationToken cancellationToken)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = options.Value.BootstrapServers,
            ClientId = $"{options.Value.ClientId}-{registration.Name}-{mode}",
            GroupId = mode == ConsumerMode.Main ? registration.GroupId : registration.RetryGroupId,
            AutoOffsetReset = AutoOffsetReset.Earliest,

            // Commit manual, SÓ depois de processar: at-least-once.
            EnableAutoCommit = false,
        };

        IEnumerable<string> topics = mode == ConsumerMode.Main
            ? registration.Topics
            : new[] { registration.RetryTopic };

        using var consumer = new ConsumerBuilder<string, byte[]>(config).Build();
        consumer.Subscribe(topics);

        logger.LogInformation("Consumidor {Consumer} ({Mode}) iniciado em {Topics}",
            registration.Name, mode, string.Join(", ", topics));

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ConsumeResult<string, byte[]> result;
                try
                {
                    result = consumer.Consume(cancellationToken);
                }
                catch (ConsumeException exception)
                {
                    logger.LogWarning(exception, "Erro ao consumir em {Consumer}", registration.Name);
                    continue;
                }

                if (mode == ConsumerMode.Retry)
                    await WaitUntilDueAsync(result.Message, cancellationToken);

                await HandleAsync(result, cancellationToken);

                // Confirma o offset só depois que a mensagem foi processada OU encaminhada.
                consumer.Commit(result);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Encerramento normal da aplicação.
        }
        finally
        {
            // Sai do grupo de forma limpa: as partições são redistribuídas na hora,
            // sem esperar o timeout de sessão.
            consumer.Close();
        }
    }

    private async Task HandleAsync(ConsumeResult<string, byte[]> result, CancellationToken cancellationToken)
    {
        var outcome = ProcessingResult.Succeeded;

        // Camada 1: retentativas rápidas em memória, para falhas que passam em milissegundos.
        for (var attempt = 1; attempt <= InMemoryAttempts; attempt++)
        {
            outcome = await processor.ProcessAsync(result.Message, registration.Name, cancellationToken);

            if (outcome.Status != ProcessingStatus.RetryableFailure)
                break;

            if (attempt < InMemoryAttempts)
                await Task.Delay(TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt - 1)), timeProvider, cancellationToken);
        }

        switch (outcome.Status)
        {
            case ProcessingStatus.Success:
                return;

            case ProcessingStatus.PermanentFailure:
                await ForwardAsync(registration.DeadLetterTopic, result, retryAttempt: null, outcome.Error, cancellationToken);
                return;

            case ProcessingStatus.RetryableFailure:
                // Camada 2: tópico de retry, com atraso crescente. Camada 3: DLQ.
                var nextAttempt = ReadRetryAttempt(result.Message) + 1;
                var destination = nextAttempt <= registration.RetryDelays.Count
                    ? registration.RetryTopic
                    : registration.DeadLetterTopic;
                var attemptHeader = destination == registration.RetryTopic ? nextAttempt : (int?)null;

                await ForwardAsync(destination, result, attemptHeader, outcome.Error, cancellationToken);
                return;

            default:
                throw new InvalidOperationException($"Status desconhecido: {outcome.Status}.");
        }
    }

    private async Task ForwardAsync(
        string topic,
        ConsumeResult<string, byte[]> result,
        int? retryAttempt,
        string? error,
        CancellationToken cancellationToken)
    {
        // Preserva os cabeçalhos originais (event-id, event-type...) e acrescenta os de controle.
        var headers = result.Message.Headers?
            .GroupBy(header => header.Key)
            .ToDictionary(group => group.Key, group => System.Text.Encoding.UTF8.GetString(group.Last().GetValueBytes()))
            ?? new Dictionary<string, string>();

        headers[MessageHeaders.OriginalTopic] = result.Message.Headers.GetString(MessageHeaders.OriginalTopic) ?? result.Topic;
        headers[MessageHeaders.Error] = error ?? "desconhecido";

        if (retryAttempt is { } attempt)
        {
            var notBefore = timeProvider.GetUtcNow() + registration.RetryDelays[attempt - 1];
            headers[MessageHeaders.RetryAttempt] = attempt.ToString(CultureInfo.InvariantCulture);
            headers[MessageHeaders.RetryNotBefore] = notBefore.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        }

        await producer.ProduceAsync(topic, result.Message.Key, result.Message.Value, headers, cancellationToken);

        logger.LogWarning(
            "Mensagem {EventId} encaminhada para {Topic} (tentativa {Attempt}): {Error}",
            result.Message.Headers.GetString(MessageHeaders.EventId), topic, retryAttempt, error);
    }

    private async Task WaitUntilDueAsync(Message<string, byte[]> message, CancellationToken cancellationToken)
    {
        var notBeforeText = message.Headers.GetString(MessageHeaders.RetryNotBefore);
        if (!long.TryParse(notBeforeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var notBeforeMs))
            return;

        var wait = DateTimeOffset.FromUnixTimeMilliseconds(notBeforeMs) - timeProvider.GetUtcNow();
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait, timeProvider, cancellationToken);
    }

    private static int ReadRetryAttempt(Message<string, byte[]> message) =>
        int.TryParse(message.Headers.GetString(MessageHeaders.RetryAttempt), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var attempt)
            ? attempt
            : 0;
}