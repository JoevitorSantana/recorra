using Recorra.BuildingBlocks.Domain.SeedWork;

namespace Recorra.Payments.Domain.Mandates.Events;

public sealed record MandateActivated(MandateId MandateId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

/// <summary>Rejeitado pelo pagador ou cancelado: o Pix Automático deixa de valer para a assinatura.</summary>
public sealed record MandateEnded(MandateId MandateId, MandateStatus Status, string Reason, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);