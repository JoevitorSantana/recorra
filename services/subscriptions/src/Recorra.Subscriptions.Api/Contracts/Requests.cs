using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Api.Contracts;

// Só o que o cliente PODE mandar. TenantId nunca aparece aqui.

public sealed record CreatePlanRequest(
    string Name,
    decimal Price,
    string Currency,
    BillingCycle Cycle,
    int TrialDays);

public sealed record RegisterCustomerRequest(
    string Name,
    string Document,
    string Email);

public sealed record CreateSubscriptionRequest(
    Guid CustomerId,
    Guid PlanId,
    DateOnly? StartDate);

public sealed record CancelSubscriptionRequest(string Reason);