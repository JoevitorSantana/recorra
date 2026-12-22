namespace Recorra.Payments.Domain.Charges;

public readonly record struct ChargeId(Guid Value)
{
    public static ChargeId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}