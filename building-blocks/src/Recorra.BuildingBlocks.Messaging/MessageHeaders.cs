using System.Text;
using Confluent.Kafka;

namespace Recorra.BuildingBlocks.Messaging;

/// <summary>Metadados que viajam fora do payload: permitem rotear e deduplicar sem desserializar.</summary>
public static class MessageHeaders
{
    public const string EventId = "event-id";
    public const string EventType = "event-type";
    public const string TenantId = "tenant-id";
    public const string OccurredAt = "occurred-at";

    // Retentativas
    public const string RetryAttempt = "retry-attempt";
    public const string RetryNotBefore = "retry-not-before";
    public const string OriginalTopic = "original-topic";
    public const string Error = "error";

    public static string? GetString(this Headers? headers, string key) =>
        headers is not null && headers.TryGetLastBytes(key, out var bytes)
            ? Encoding.UTF8.GetString(bytes)
            : null;
}