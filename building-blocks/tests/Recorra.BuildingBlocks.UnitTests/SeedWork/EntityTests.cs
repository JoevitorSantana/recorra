using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.BuildingBlocks.UnitTests.SeedWork;

public class EntityTests
{
    [Fact(DisplayName = nameof(Constructor_WithDefaultId_ShouldThrow))]
    [Trait("BuildingBlocks", "Entity")]
    public void Constructor_WithDefaultId_ShouldThrow()
    {
        Should.Throw<DomainException>(() => new FakeEntity(default));
    }

    [Fact(DisplayName = nameof(Equals_SameTypeAndSameId_ShouldBeEqual))]
    [Trait("BuildingBlocks", "Entity")]
    public void Equals_SameTypeAndSameId_ShouldBeEqual()
    {
        var id = FakeId.New();
        var first = new FakeEntity(id);
        var second = new FakeEntity(id);

        first.Equals(second).ShouldBeTrue();
        (first == second).ShouldBeTrue();
        (first != second).ShouldBeFalse();
        first.GetHashCode().ShouldBe(second.GetHashCode());
    }

    [Fact(DisplayName = nameof(Equals_DifferentIds_ShouldNotBeEqual))]
    [Trait("BuildingBlocks", "Entity")]
    public void Equals_DifferentIds_ShouldNotBeEqual()
    {
        var first = new FakeEntity(FakeId.New());
        var second = new FakeEntity(FakeId.New());

        first.Equals(second).ShouldBeFalse();
        (first == second).ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(Equals_DifferentTypesWithSameId_ShouldNotBeEqual))]
    [Trait("BuildingBlocks", "Entity")]
    public void Equals_DifferentTypesWithSameId_ShouldNotBeEqual()
    {
        var id = FakeId.New();
        var entity = new FakeEntity(id);
        var other = new OtherFakeEntity(id);

        entity.Equals(other).ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(Equals_WithNull_ShouldNotBeEqual))]
    [Trait("BuildingBlocks", "Entity")]
    public void Equals_WithNull_ShouldNotBeEqual()
    {
        var entity = new FakeEntity(FakeId.New());
        FakeEntity? nothing = null;

        entity.Equals(nothing).ShouldBeFalse();
        (entity == nothing).ShouldBeFalse();
        (nothing == entity).ShouldBeFalse();
    }
}