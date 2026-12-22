namespace Recorra.Payments.Domain.Mandates;

public readonly record struct MandateId(Guid Value)
{
    public static MandateId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}