using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Recorra.PspSimulator.Webhooks;

public sealed record PspWebhook(string Id, string Tipo, DateTimeOffset Horario, object Dados);

public sealed record WebhookLogEntry(string Id, string Tipo, int Attempt, string Outcome, DateTimeOffset At);

/// <summary>
/// Entrega os avisos ao recebedor como um PSP real: assinados, com retentativa e, quando o caos manda,
/// duplicados, fora de ordem ou perdidos.
/// </summary>
public sealed class WebhookDispatcher(
    IHttpClientFactory httpClientFactory,
    SimulatorOptions options,
    TimeProvider timeProvider,
    ILogger<WebhookDispatcher> logger) : BackgroundService
{
    public const string SignatureHeader = "Psp-Signature";
    private const int MaxAttempts = 5;
    private const int MaxLogEntries = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Channel<(PspWebhook Webhook, int Attempt)> _queue =
        Channel.CreateUnbounded<(PspWebhook, int)>();

    private readonly ConcurrentQueue<WebhookLogEntry> _log = new();
    private CancellationToken _stopping;

    public IEnumerable<WebhookLogEntry> RecentLog => _log.Reverse();

    public void Publish(string tipo, object dados)
    {
        var chaos = options.Chaos;
        var webhook = new PspWebhook(Guid.NewGuid().ToString("N"), tipo, timeProvider.GetUtcNow(), dados);

        if (Random.Shared.NextDouble() < chaos.WebhookDropRate)
        {
            Record(webhook, 0, "PERDIDO (caos)");
            return;
        }

        EnqueueLater(webhook, attempt: 1, Jitter(chaos));

        // Duplicata: o MESMO id, como um PSP que reenviou sem receber a confirmação a tempo.
        if (Random.Shared.NextDouble() < chaos.WebhookDuplicateRate)
            EnqueueLater(webhook, attempt: 1, Jitter(chaos));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stopping = stoppingToken;

        await foreach (var (webhook, attempt) in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            var delivered = await TryDeliverAsync(webhook, attempt, stoppingToken);

            if (!delivered && attempt < MaxAttempts)
                EnqueueLater(webhook, attempt + 1, TimeSpan.FromSeconds(Math.Pow(2, attempt)));   // 2, 4, 8, 16 s
        }
    }

    private async Task<bool> TryDeliverAsync(PspWebhook webhook, int attempt, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(webhook, Json);
        var timestamp = timeProvider.GetUtcNow().ToUnixTimeSeconds();

        using var request = new HttpRequestMessage(HttpMethod.Post, options.WebhookUrl)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(SignatureHeader, Sign(options.WebhookSecret, timestamp, body));

        try
        {
            using var client = httpClientFactory.CreateClient("webhooks");
            using var response = await client.SendAsync(request, cancellationToken);

            Record(webhook, attempt, ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException
                                          && !cancellationToken.IsCancellationRequested)
        {
            Record(webhook, attempt, "FALHA: " + exception.Message);
            return false;
        }
    }

    /// <summary>Formato "t=&lt;unix&gt;,v1=&lt;hex&gt;", assinando "&lt;t&gt;.&lt;corpo&gt;" (o mesmo esquema da Stripe).</summary>
    public static string Sign(string secret, long timestamp, string body)
    {
        ArgumentNullException.ThrowIfNull(secret);

        var payload = Encoding.UTF8.GetBytes($"{timestamp.ToString(CultureInfo.InvariantCulture)}.{body}");
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload);

        return $"t={timestamp.ToString(CultureInfo.InvariantCulture)},v1={Convert.ToHexStringLower(hash)}";
    }

    private void EnqueueLater(PspWebhook webhook, int attempt, TimeSpan delay) =>
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, timeProvider, _stopping);
                _queue.Writer.TryWrite((webhook, attempt));
            }
            catch (OperationCanceledException)
            {
                // O simulador está desligando.
            }
        });

    private static TimeSpan Jitter(ChaosOptions chaos) =>
        TimeSpan.FromMilliseconds(chaos.WebhookMaxJitterMs <= 0 ? 0 : Random.Shared.Next(0, chaos.WebhookMaxJitterMs));

    private void Record(PspWebhook webhook, int attempt, string outcome)
    {
        logger.LogInformation("Webhook {Tipo} {Id} (tentativa {Attempt}): {Outcome}", webhook.Tipo, webhook.Id, attempt, outcome);

        _log.Enqueue(new WebhookLogEntry(webhook.Id, webhook.Tipo, attempt, outcome, timeProvider.GetUtcNow()));
        while (_log.Count > MaxLogEntries)
            _log.TryDequeue(out _);
    }
}