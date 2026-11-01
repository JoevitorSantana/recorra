using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.CancelSubscription;
public sealed class CancelSubscriptionCommandHandler(
    ISubscriptionRepository subscriptionRepository,
    TimeProvider timeProvider)
    : ICommandHandler<CancelSubscriptionCommand>
{
    public async Task<Result> Handle(CancelSubscriptionCommand command, CancellationToken cancellationToken)
    {
        var subscription = await subscriptionRepository.GetByIdAsync(
            command.TenantId, command.SubscriptionId, cancellationToken);

        if (subscription is null)
            return SubscriptionErrors.NotFound(command.SubscriptionId);

        // Idempotente no domínio: cancelar de novo não faz nada e devolve sucesso.
        subscription.Cancel(command.Reason, timeProvider.GetUtcNow());

        return Result.Success();
    }
}