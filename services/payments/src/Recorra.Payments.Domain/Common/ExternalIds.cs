namespace Recorra.Payments.Domain.Common;

// Ids de outros bounded contexts: chegam pelos eventos, nunca são criados aqui.

public readonly record struct InvoiceId(Guid Value)
{
    public override string ToString() => Value.ToString();
}

public readonly record struct SubscriptionId(Guid Value)
{
    public override string ToString() => Value.ToString();
}

public readonly record struct CustomerId(Guid Value)
{
    public override string ToString() => Value.ToString();
}