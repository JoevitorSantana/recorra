using Confluent.Kafka;

namespace Recorra.BuildingBlocks.Messaging.Consuming;

public enum ProcessingStatus
{
    Success,
    RetryableFailure,
    PermanentFailure,
}

public sealed record ProcessingResult(ProcessingStatus Status, string? Error = null)
{
    public static readonly ProcessingResult Succeeded = new(ProcessingStatus.Success);

    public static ProcessingResult Retryable(string error) => new(ProcessingStatus.RetryableFailure, error);

    public static ProcessingResult Permanent(string error) => new(ProcessingStatus.PermanentFailure, error);
}

/// <summary>Processa UMA mensagem e diz se deu certo, se vale tentar de novo, ou se nunca vai dar.</summary>
public interface IMessageProcessor
{
    Task<ProcessingResult> ProcessAsync(
        Message<string, byte[]> message, string consumerName, CancellationToken cancellationToken);
}

/// <summary>Um consumidor lógico: o que ele lê e para onde manda o que falhar.</summary>
public sealed record ConsumerRegistration(
    string Name,
    IReadOnlyList<string> Topics,
    string RetryTopic,
    string DeadLetterTopic,
    IReadOnlyList<TimeSpan> RetryDelays)
{
    public string GroupId => Name;

    public string RetryGroupId => $"{Name}.retry";
}

public enum ConsumerMode
{
    Main,
    Retry,
}