using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Recorra.BuildingBlocks.UnitTests.SeedWork;

public class AggregateRootTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.FromHours(-3));

    [Fact(DisplayName = nameof(NewAggregate_ShouldHaveNoEvents))]
    [Trait("BuildingBlocks", "AggregateRoot")]
    public void NewAggregate_ShouldHaveNoEvents()
    {
        var aggregate = new FakeAggregate(FakeId.New());

        aggregate.DomainEvents.ShouldBeEmpty();
    }

    [Fact(DisplayName = nameof(Raise_ShouldRegisterEvent))]
    [Trait("BuildingBlocks", "AggregateRoot")]
    public void Raise_ShouldRegisterEvent()
    {
        var aggregate = new FakeAggregate(FakeId.New());

        aggregate.DoSomething(Now);

        var domainEvent = aggregate.DomainEvents.Single().ShouldBeOfType<FakeHappened>();
        domainEvent.OccurredAt.ShouldBe(Now);
    }

    [Fact(DisplayName = nameof(Raise_ShouldGenerateUniqueVersion7EventIds))]
    [Trait("BuildingBlocks", "AggregateRoot")]
    public void Raise_ShouldGenerateUniqueVersion7EventIds()
    {
        var aggregate = new FakeAggregate(FakeId.New());

        aggregate.DoSomething(Now);
        aggregate.DoSomething(Now);

        var ids = aggregate.DomainEvents.Select(e => e.EventId).ToList();
        ids.Distinct().Count().ShouldBe(2);
        ids.ShouldAllBe(id => id.Version == 7);
    }

    [Fact(DisplayName = nameof(ClearDomainEvents_ShouldRemoveAllEvents))]
    [Trait("BuildingBlocks", "AggregateRoot")]
    public void ClearDomainEvents_ShouldRemoveAllEvents()
    {
        var aggregate = new FakeAggregate(FakeId.New());
        aggregate.DoSomething(Now);

        aggregate.ClearDomainEvents();

        aggregate.DomainEvents.ShouldBeEmpty();
    }
}
