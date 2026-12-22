using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Payments.Domain.Common;

namespace Recorra.Payments.Domain.Charges;

public interface IChargeRepository
{
    Task AddAsync(Charge charge, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(InvoiceId invoiceId, int attempt, CancellationToken cancellationToken);

    Task<IReadOnlyList<Charge>> ListByInvoiceAsync(TenantId tenantId, InvoiceId invoiceId, CancellationToken cancellationToken);

    /// <summary>Webhooks e conciliação: o txid vem do PSP, sem tenant.</summary>
    Task<Charge?> GetByTxidAsync(string txid, CancellationToken cancellationToken);

    Task<Charge?> GetByPaymentReferenceAsync(string paymentReference, CancellationToken cancellationToken);

    Task<IReadOnlyList<Charge>> ListSettledBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>
    /// Reserva cobranças no status informado cujo backoff já passou (FOR UPDATE SKIP LOCKED). Exige transação.
    /// </summary>
    Task<IReadOnlyList<Charge>> ClaimAsync(ChargeStatus status, DateTimeOffset now, int limit, CancellationToken cancellationToken);
}