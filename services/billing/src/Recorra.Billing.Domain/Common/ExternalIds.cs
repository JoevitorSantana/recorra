namespace Recorra.Billing.Domain.Common;

// Ids que pertencem a OUTRO bounded context (Subscriptions). O Billing nunca os cria:
// por isso não há New(). Eles só chegam pelos eventos.

/// <summary>Assinatura no Subscriptions. No Billing, também identifica a agenda (1 para 1).</summary>
public readonly record struct SubscriptionId(Guid Value)
{
    public override string ToString() => Value.ToString();
}

public readonly record struct CustomerId(Guid Value)
{
    public override string ToString() => Value.ToString();
}