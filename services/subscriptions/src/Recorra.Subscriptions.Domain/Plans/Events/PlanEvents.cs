using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Domain.Plans.Events;

public sealed record PlanCreated(
    PlanId PlanId,
    TenantId TenantId,
    string Name,
    Money Price,
    BillingCycle Cycle,
    int TrialDays,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record PlanPriceChanged(
    PlanId PlanId,
    Money OldPrice,
    Money NewPrice,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record PlanDeactivated(
    PlanId PlanId,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);