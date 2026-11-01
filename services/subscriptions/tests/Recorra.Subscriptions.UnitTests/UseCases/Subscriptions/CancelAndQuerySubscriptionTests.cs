using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NSubstitute;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Subscriptions.CancelSubscription;
using Recorra.Subscriptions.Application.Subscriptions.GetSubscription;
using Recorra.Subscriptions.Application.Subscriptions.ListSubscriptions;
using Recorra.Subscriptions.Application.Subscriptions;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.UseCases.Subscriptions;
public class CancelAndQuerySubscriptionTests
{
    private readonly ISubscriptionRepository _subscriptionRepository = Substitute.For<ISubscriptionRepository>();
    private readonly ISubscriptionQueries _subscriptionQueries = Substitute.For<ISubscriptionQueries>();

    [Fact(DisplayName = nameof(Cancel_ExistingSubscription_ShouldCancel))]
    [Trait("Application", "CancelSubscription")]
    public async Task Cancel_ExistingSubscription_ShouldCancel()
    {
        var subscription = new SubscriptionBuilder().Build();
        _subscriptionRepository
            .GetByIdAsync(subscription.TenantId, subscription.Id, Arg.Any<CancellationToken>())
            .Returns(subscription);
        var handler = new CancelSubscriptionCommandHandler(_subscriptionRepository, ApplicationTestClock.Create());

        var result = await handler.Handle(
            new CancelSubscriptionCommand(subscription.TenantId, subscription.Id, "Cliente pediu"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        subscription.Status.ShouldBe(SubscriptionStatus.Canceled);
        subscription.CanceledAt.ShouldBe(ApplicationTestClock.UtcNow);
    }

    [Fact(DisplayName = nameof(Cancel_AlreadyCanceled_ShouldStillSucceed))]
    [Trait("Application", "CancelSubscription")]
    public async Task Cancel_AlreadyCanceled_ShouldStillSucceed()
    {
        var subscription = new SubscriptionBuilder().InStatus(SubscriptionStatus.Canceled).Build();
        _subscriptionRepository
            .GetByIdAsync(subscription.TenantId, subscription.Id, Arg.Any<CancellationToken>())
            .Returns(subscription);
        var handler = new CancelSubscriptionCommandHandler(_subscriptionRepository, ApplicationTestClock.Create());

        var result = await handler.Handle(
            new CancelSubscriptionCommand(subscription.TenantId, subscription.Id, "De novo"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact(DisplayName = nameof(Cancel_Missing_ShouldReturnNotFound))]
    [Trait("Application", "CancelSubscription")]
    public async Task Cancel_Missing_ShouldReturnNotFound()
    {
        var handler = new CancelSubscriptionCommandHandler(_subscriptionRepository, ApplicationTestClock.Create());

        var result = await handler.Handle(
            new CancelSubscriptionCommand(TenantId.New(), SubscriptionId.New(), "Motivo"), CancellationToken.None);

        result.Error!.Code.ShouldBe("subscription_not_found");
    }

    [Fact(DisplayName = nameof(Get_Missing_ShouldReturnNotFound))]
    [Trait("Application", "GetSubscription")]
    public async Task Get_Missing_ShouldReturnNotFound()
    {
        var handler = new GetSubscriptionQueryHandler(_subscriptionQueries);

        var result = await handler.Handle(
            new GetSubscriptionQuery(TenantId.New(), SubscriptionId.New()), CancellationToken.None);

        result.Error!.Code.ShouldBe("subscription_not_found");
    }

    [Fact(DisplayName = nameof(List_ShouldPassFiltersAndPagingToReadSide))]
    [Trait("Application", "ListSubscriptions")]
    public async Task List_ShouldPassFiltersAndPagingToReadSide()
    {
        var tenantId = TenantId.New();
        var page = new PagedResult<SubscriptionSummary>([], 2, 10, 0);
        _subscriptionQueries
            .ListAsync(tenantId, SubscriptionStatus.PastDue, new PageRequest(2, 10), Arg.Any<CancellationToken>())
            .Returns(page);
        var handler = new ListSubscriptionsQueryHandler(_subscriptionQueries);

        var result = await handler.Handle(
            new ListSubscriptionsQuery(tenantId, SubscriptionStatus.PastDue, 2, 10), CancellationToken.None);

        result.Value.ShouldBe(page);
    }
}