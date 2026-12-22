namespace Recorra.Payments.Domain.Charges;

public enum ChargeStatus
{
    /// <summary>Gravada aqui, ainda não aceita pelo PSP. O job de sincronização envia.</summary>
    Pending = 1,

    AwaitingPayment = 2,

    Settled = 3,

    Failed = 4,

    Expired = 5,

    /// <summary>Pedimos o cancelamento; falta o PSP confirmar.</summary>
    CancellationRequested = 6,

    Canceled = 7,

    /// <summary>Estorno pedido; o job envia ao PSP.</summary>
    RefundRequested = 8,

    RefundInProgress = 9,

    Refunded = 10,

    /// <summary>O PSP recusou o estorno de vez: exige intervenção humana.</summary>
    RefundFailed = 11,
}