using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.Subscriptions.Domain.Subscriptions;

public sealed class InvalidSubscriptionTransitionException(SubscriptionStatus from, SubscriptionStatus to)
    : DomainException($"Transição de status inválida: {from} → {to}.")
{
    public SubscriptionStatus From { get; } = from;

    public SubscriptionStatus To { get; } = to;
}