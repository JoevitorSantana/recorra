using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Infra.Data.Idempotency;

public enum IdempotencyOutcome
{
    /// <summary>A chave é nossa: execute a requisição.</summary>
    Acquired,

    /// <summary>Já existe resposta guardada: devolva-a.</summary>
    Completed,

    /// <summary>Outra requisição está processando esta chave agora.</summary>
    InProgress,

    /// <summary>A chave já foi usada com outro conteúdo.</summary>
    HashMismatch,
}

public sealed record IdempotencyAcquisition(IdempotencyOutcome Outcome, IdempotencyRecord? Record = null);

public interface IIdempotencyStore
{
    Task<IdempotencyAcquisition> TryAcquireAsync(
        TenantId tenantId, string key, string requestHash, DateTimeOffset now, CancellationToken cancellationToken);

    Task CompleteAsync(
        TenantId tenantId,
        string key,
        int statusCode,
        string? contentType,
        string? location,
        byte[] body,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task ReleaseAsync(TenantId tenantId, string key, CancellationToken cancellationToken);
}