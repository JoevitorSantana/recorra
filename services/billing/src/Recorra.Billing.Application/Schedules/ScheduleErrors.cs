using Recorra.Billing.Domain.Common;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Billing.Application.Schedules;

public static class ScheduleErrors
{
    /// <summary>
    /// Um evento de ciclo de vida chegou antes do de criação (que pode estar no tópico de retry).
    /// Conflict = transitório: o consumidor tenta de novo mais tarde (seção 6.1.6).
    /// </summary>
    public static Error NotReady(SubscriptionId subscriptionId) =>
        Error.Conflict(
            "billing_schedule_not_ready",
            $"A agenda da assinatura {subscriptionId} ainda não existe; o evento de criação pode estar atrasado.");
}