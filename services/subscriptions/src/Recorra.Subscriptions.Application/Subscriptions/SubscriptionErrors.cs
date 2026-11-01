using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions;
public static class SubscriptionErrors
{
    public static Error NotFound(SubscriptionId subscriptionId) =>
        Error.NotFound("subscription_not_found", $"Assinatura {subscriptionId} não encontrada.");
}
