using Recorra.Billing.Domain.Common;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Domain.Invoices;

public interface IInvoiceRepository
{
    Task AddAsync(Invoice invoice, CancellationToken cancellationToken);

    Task<Invoice?> GetByIdAsync(TenantId tenantId, InvoiceId invoiceId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Invoice>> ListOpenBySubscriptionAsync(
        TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken);

    /// <summary>Quais períodos destas assinaturas já têm fatura (uma consulta para o lote inteiro).</summary>
    Task<IReadOnlySet<IssuedPeriod>> GetIssuedPeriodsAsync(
        IReadOnlyCollection<SubscriptionId> subscriptionIds, CancellationToken cancellationToken);

    /// <summary>Reserva faturas em aberto com vencimento anterior a <paramref name="today"/>. Exige transação.</summary>
    Task<IReadOnlyList<Invoice>> ClaimOverdueAsync(DateOnly today, int limit, CancellationToken cancellationToken);
}