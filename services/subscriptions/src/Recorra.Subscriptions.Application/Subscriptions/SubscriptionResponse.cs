using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions;

public sealed record SubscriptionResponse(
    Guid Id,
    Guid CustomerId,
    Guid PlanId,
    SubscriptionStatus Status,
    decimal Price,
    string Currency,
    BillingCycle Cycle,
    DateOnly StartDate,
    DateOnly? TrialEndsOn,
    DateOnly BillingAnchor,
    int LastPaidPeriodIndex,
    DateTimeOffset? CanceledAt,
    DateTimeOffset CreatedAt)
{
    public static SubscriptionResponse FromDomain(Subscription subscription) => new(
        subscription.Id.Value,
        subscription.CustomerId.Value,
        subscription.PlanId.Value,
        subscription.Status,
        subscription.Price.Amount,
        subscription.Price.Currency,
        subscription.Cycle,
        subscription.StartDate,
        subscription.TrialEndsOn,
        subscription.BillingAnchor,
        subscription.LastPaidPeriodIndex,
        subscription.CanceledAt,
        subscription.CreatedAt);
}

/// <summary>
/// Linha da listagem: junta dados de três agregados (assinatura, cliente e plano).
/// Esse é o tipo de DTO que só o lado de leitura do CQRS consegue montar de forma barata.
/// </summary>
public sealed record SubscriptionSummary(
    Guid Id,
    Guid CustomerId,
    string CustomerName,
    Guid PlanId,
    string PlanName,
    SubscriptionStatus Status,
    decimal Price,
    string Currency,
    DateTimeOffset CreatedAt);