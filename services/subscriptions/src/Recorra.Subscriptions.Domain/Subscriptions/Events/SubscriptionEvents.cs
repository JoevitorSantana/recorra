using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Domain.Subscriptions.Events;

public sealed record SubscriptionCreated(
    SubscriptionId SubscriptionId,
    TenantId TenantId,
    CustomerId CustomerId,
    PlanId PlanId,
    Money Price,
    BillingCycle Cycle,
    SubscriptionStatus Status,
    DateOnly BillingAnchor,
    DateOnly? TrialEndsOn,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record SubscriptionActivated(
    SubscriptionId SubscriptionId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record SubscriptionPaymentRegistered(
    SubscriptionId SubscriptionId,
    int PeriodIndex,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record SubscriptionReactivated(
    SubscriptionId SubscriptionId,
    SubscriptionStatus PreviousStatus,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record SubscriptionPastDue(
    SubscriptionId SubscriptionId,
    int PeriodIndex,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record SubscriptionSuspended(
    SubscriptionId SubscriptionId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record SubscriptionCanceled(
    SubscriptionId SubscriptionId,
    string Reason,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

/// <summary>Dinheiro recebido para uma assinatura já cancelada: exige ação (ex.: estorno).</summary>
public sealed record PaymentReceivedAfterCancellation(
    SubscriptionId SubscriptionId,
    int PeriodIndex,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);