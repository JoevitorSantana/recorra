using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.SeedWork;

namespace Recorra.BuildingBlocks.UnitTests.SeedWork;

internal readonly record struct FakeId(Guid Value)
{
    public static FakeId New() => new(Guid.CreateVersion7());
}
internal sealed class FakeEntity : Entity<FakeId>
{
    public FakeEntity(FakeId id)
        : base(id)
    {
    }
}

internal sealed class OtherFakeEntity : Entity<FakeId>
{
    public OtherFakeEntity(FakeId id)
        : base(id)
    {
    }
}

internal sealed record FakeHappened(DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

internal sealed class FakeAggregate : AggregateRoot<FakeId>
{
    public FakeAggregate(FakeId id)
        : base(id)
    {
    }

    public void DoSomething(DateTimeOffset now) => Raise(new FakeHappened(now));
}