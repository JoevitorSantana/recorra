using Recorra.BuildingBlocks.Domain.SeedWork;

namespace Recorra.Payments.Domain.Charges.Events;

public sealed record ChargeAwaitingPayment(ChargeId ChargeId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

/// <param name="PreviousStatus">De onde veio: Canceled ou Expired indicam dinheiro que pode precisar voltar.</param>
public sealed record ChargeSettled(
    ChargeId ChargeId, string PaymentReference, DateTimeOffset SettledAt, ChargeStatus PreviousStatus, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record ChargeFailed(ChargeId ChargeId, string Reason, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record ChargeCanceled(ChargeId ChargeId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record ChargeRefunded(ChargeId ChargeId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);