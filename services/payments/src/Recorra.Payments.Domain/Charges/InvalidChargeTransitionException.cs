using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.Payments.Domain.Charges;

public sealed class InvalidChargeTransitionException(ChargeStatus from, ChargeStatus to)
    : DomainException($"Não é possível mudar uma cobrança de {from} para {to}.")
{
    public ChargeStatus From { get; } = from;

    public ChargeStatus To { get; } = to;
}