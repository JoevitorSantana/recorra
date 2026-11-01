using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Api.Tenancy;

/// <summary>O tenant (merchant) da requisição atual.</summary>
public interface ICurrentTenant
{
    TenantId TenantId { get; }
}

/// <summary>
/// Preenchido uma vez por requisição pelo TenantResolutionMiddleware.
/// Scoped: cada requisição tem a sua instância.
/// </summary>
internal sealed class CurrentTenant : ICurrentTenant
{
    private TenantId? _tenantId;

    public TenantId TenantId =>
        _tenantId ?? throw new InvalidOperationException("O tenant não foi resolvido para esta requisição.");

    public void Set(TenantId tenantId) => _tenantId = tenantId;
}