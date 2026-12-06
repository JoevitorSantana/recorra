namespace Recorra.Billing.Domain.Dunning;

public readonly record struct DunningProcessId(Guid Value)
{
    public static DunningProcessId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}