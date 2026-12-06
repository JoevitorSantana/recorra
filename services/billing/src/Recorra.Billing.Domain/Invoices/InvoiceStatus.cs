namespace Recorra.Billing.Domain.Invoices;

public enum InvoiceStatus
{
    /// <summary>Emitida, aguardando pagamento.</summary>
    Open = 1,

    /// <summary>Passou do vencimento sem pagamento; a régua de cobrança está em andamento.</summary>
    Overdue = 2,

    Paid = 3,

    /// <summary>Anulada (por exemplo, a assinatura foi cancelada antes do vencimento).</summary>
    Void = 4,

    /// <summary>A régua desistiu. Ainda pode ser paga depois.</summary>
    Uncollectible = 5,
}