using Recorra.Billing.Domain.Common;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Domain.Schedules;

public interface IBillingScheduleRepository
{
    Task AddAsync(BillingSchedule schedule, CancellationToken cancellationToken);

    Task<BillingSchedule?> GetAsync(TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(SubscriptionId subscriptionId, CancellationToken cancellationToken);

    /// <summary>
    /// Reserva até <paramref name="limit"/> agendas ativas com fatura a emitir até <paramref name="today"/>,
    /// pulando as que outro worker já reservou. Exige uma transação aberta: a reserva dura até o commit.
    /// </summary>
    Task<IReadOnlyList<BillingSchedule>> ClaimDueAsync(DateOnly today, int limit, CancellationToken cancellationToken);
}