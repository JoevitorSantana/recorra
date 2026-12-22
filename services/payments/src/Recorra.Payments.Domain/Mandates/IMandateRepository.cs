using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Payments.Domain.Common;

namespace Recorra.Payments.Domain.Mandates;

public interface IMandateRepository
{
    Task AddAsync(Mandate mandate, CancellationToken cancellationToken);

    Task<Mandate?> GetByIdAsync(TenantId tenantId, MandateId mandateId, CancellationToken cancellationToken);

    Task<Mandate?> GetByRecurrenceIdAsync(string pspRecurrenceId, CancellationToken cancellationToken);

    /// <summary>Sempre com o tenant: veja a nota abaixo.</summary>
    Task<Mandate?> GetActiveAsync(TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken);

    /// <summary>Existe mandato pendente, aguardando o pagador ou ativo para a assinatura?</summary>
    Task<bool> HasOpenAsync(TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Mandate>> ClaimPendingAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
}