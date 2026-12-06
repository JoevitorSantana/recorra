using Recorra.Billing.Domain.Invoices;

namespace Recorra.Billing.Domain.Dunning;

public interface IDunningProcessRepository
{
    Task AddAsync(DunningProcess process, CancellationToken cancellationToken);

    Task<DunningProcess?> GetByInvoiceAsync(InvoiceId invoiceId, CancellationToken cancellationToken);

    /// <summary>Reserva processos em andamento com ação vencida até <paramref name="today"/>. Exige transação.</summary>
    Task<IReadOnlyList<DunningProcess>> ClaimDueAsync(DateOnly today, int limit, CancellationToken cancellationToken);
}