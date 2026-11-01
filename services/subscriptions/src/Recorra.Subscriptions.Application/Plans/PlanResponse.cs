using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans;

public sealed record PlanResponse(
    Guid Id,
    string Name,
    decimal Price,
    string Currency,
    BillingCycle Cycle,
    int TrialDays,
    bool IsActive,
    DateTimeOffset CreatedAt)
{
    public static PlanResponse FromDomain(Plan plan) => new(
        plan.Id.Value,
        plan.Name,
        plan.Price.Amount,
        plan.Price.Currency,
        plan.Cycle,
        plan.TrialDays,
        plan.IsActive,
        plan.CreatedAt);
}