using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Infra.Data.Idempotency;

public enum IdempotencyStatus
{
    InProgress = 1,
    Completed = 2,
}

/// <summary>Registro técnico (não é agregado de domínio): uma requisição idempotente.</summary>
public sealed class IdempotencyRecord
{
    public required TenantId TenantId { get; init; }

    public required string Key { get; init; }

    public required string RequestHash { get; init; }

    public required IdempotencyStatus Status { get; set; }

    public int? ResponseStatusCode { get; set; }

    public string? ResponseContentType { get; set; }

    public string? ResponseLocation { get; set; }

    public byte[]? ResponseBody { get; set; }

    public required DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}