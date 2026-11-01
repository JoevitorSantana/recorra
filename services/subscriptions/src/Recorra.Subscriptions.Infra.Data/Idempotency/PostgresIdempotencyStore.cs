using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Idempotency;

internal sealed class PostgresIdempotencyStore(SubscriptionsDbContext dbContext) : IIdempotencyStore
{
    /// <summary>Reserva "em andamento" mais antiga que isso é considerada abandonada.</summary>
    public static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(30);

    public async Task<IdempotencyAcquisition> TryAcquireAsync(
        TenantId tenantId, string key, string requestHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var nowUtc = now.ToUniversalTime();
        var inProgress = nameof(IdempotencyStatus.InProgress);

        // 1) Reserva atômica: só UMA requisição consegue inserir a chave.
        var inserted = await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO subscriptions.idempotency_requests
                (tenant_id, idempotency_key, request_hash, status, created_at)
            VALUES ({tenantId.Value}, {key}, {requestHash}, {inProgress}, {nowUtc})
            ON CONFLICT (tenant_id, idempotency_key) DO NOTHING
            """, cancellationToken);

        if (inserted == 1)
            return new IdempotencyAcquisition(IdempotencyOutcome.Acquired);

        // 2) Retomada atômica de uma reserva abandonada (o processo morreu no meio).
        var abandonedBefore = nowUtc - LockTimeout;
        var takenOver = await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE subscriptions.idempotency_requests
               SET created_at = {nowUtc}
             WHERE tenant_id = {tenantId.Value}
               AND idempotency_key = {key}
               AND request_hash = {requestHash}
               AND status = {inProgress}
               AND created_at < {abandonedBefore}
            """, cancellationToken);

        if (takenOver == 1)
            return new IdempotencyAcquisition(IdempotencyOutcome.Acquired);

        // 3) A chave existe e não é nossa: decidir com base no registro.
        var existing = await dbContext.IdempotencyRecords
            .AsNoTracking()
            .SingleOrDefaultAsync(record => record.TenantId == tenantId && record.Key == key, cancellationToken);

        if (existing is null)
            return new IdempotencyAcquisition(IdempotencyOutcome.InProgress);   // liberada agora há pouco; o cliente tenta de novo

        if (existing.RequestHash != requestHash)
            return new IdempotencyAcquisition(IdempotencyOutcome.HashMismatch);

        return existing.Status == IdempotencyStatus.Completed
            ? new IdempotencyAcquisition(IdempotencyOutcome.Completed, existing)
            : new IdempotencyAcquisition(IdempotencyOutcome.InProgress);
    }

    public Task CompleteAsync(
        TenantId tenantId,
        string key,
        int statusCode,
        string? contentType,
        string? location,
        byte[] body,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        dbContext.IdempotencyRecords
            .Where(record => record.TenantId == tenantId && record.Key == key)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(record => record.Status, IdempotencyStatus.Completed)
                .SetProperty(record => record.ResponseStatusCode, statusCode)
                .SetProperty(record => record.ResponseContentType, contentType)
                .SetProperty(record => record.ResponseLocation, location)
                .SetProperty(record => record.ResponseBody, body)
                .SetProperty(record => record.CompletedAt, now),
                cancellationToken);

    public Task ReleaseAsync(TenantId tenantId, string key, CancellationToken cancellationToken) =>
        dbContext.IdempotencyRecords
            .Where(record => record.TenantId == tenantId
                && record.Key == key
                && record.Status == IdempotencyStatus.InProgress)
            .ExecuteDeleteAsync(cancellationToken);
}