using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.BuildingBlocks.UnitTests.SharedKernel;
public class MoneyTests
{
    [Fact(DisplayName = nameof(Of_ValidAmount_ShouldCreate))]
    [Trait("BuildingBlocks", "Money")]
    public void Of_ValidAmount_ShouldCreate()
    {
        var money = Money.Of(99.90m);

        money.Amount.ShouldBe(99.90m);
        money.Currency.ShouldBe("BRL");
    }

    [Fact(DisplayName = nameof(Of_NegativeAmount_ShouldThrow))]
    [Trait("BuildingBlocks", "Money")]
    public void Of_NegativeAmount_ShouldThrow()
    {
        Should.Throw<DomainException>(() => Money.Of(-0.01m));
    }

    [Theory(DisplayName = nameof(Of_MoreThanTwoDecimalPlaces_ShouldThrow))]
    [Trait("BuildingBlocks", "Money")]
    [InlineData(10.999)]
    [InlineData(0.001)]
    public void Of_MoreThanTwoDecimalPlaces_ShouldThrow(double amount)
    {
        Should.Throw<DomainException>(() => Money.Of((decimal)amount));
    }

    [Theory(DisplayName = nameof(Of_InvalidCurrency_ShouldThrow))]
    [Trait("BuildingBlocks", "Money")]
    [InlineData("")]
    [InlineData("brl")]
    [InlineData("BR")]
    [InlineData("BRLL")]
    [InlineData("R$")]
    public void Of_InvalidCurrency_ShouldThrow(string currency)
    {
        Should.Throw<DomainException>(() => Money.Of(10m, currency));
    }

    [Fact(DisplayName = nameof(Equality_SameAmountAndCurrency_ShouldBeEqual))]
    [Trait("BuildingBlocks", "Money")]
    public void Equality_SameAmountAndCurrency_ShouldBeEqual()
    {
        // 10.0m e 10.00m têm escalas diferentes, mas representam o mesmo valor
        Money.Of(10.0m).ShouldBe(Money.Of(10.00m));
        Money.Of(10m).GetHashCode().ShouldBe(Money.Of(10.00m).GetHashCode());
        Money.Of(10m, "BRL").ShouldNotBe(Money.Of(10m, "USD"));
    }

    [Fact(DisplayName = nameof(Add_SameCurrency_ShouldSum))]
    [Trait("BuildingBlocks", "Money")]
    public void Add_SameCurrency_ShouldSum()
    {
        var total = Money.Of(10.50m) + Money.Of(0.25m);

        total.ShouldBe(Money.Of(10.75m));
    }

    [Fact(DisplayName = nameof(Add_DifferentCurrencies_ShouldThrow))]
    [Trait("BuildingBlocks", "Money")]
    public void Add_DifferentCurrencies_ShouldThrow()
    {
        Should.Throw<DomainException>(() => Money.Of(10m, "BRL") + Money.Of(10m, "USD"));
    }

    [Fact(DisplayName = nameof(Subtract_ResultingNegative_ShouldThrow))]
    [Trait("BuildingBlocks", "Money")]
    public void Subtract_ResultingNegative_ShouldThrow()
    {
        Should.Throw<DomainException>(() => Money.Of(5m) - Money.Of(5.01m));
    }

    [Fact(DisplayName = nameof(Subtract_ShouldReturnDifference))]
    [Trait("BuildingBlocks", "Money")]
    public void Subtract_ShouldReturnDifference()
    {
        var result = Money.Of(100m) - Money.Of(0.10m);

        result.ShouldBe(Money.Of(99.90m));
    }

    [Fact(DisplayName = nameof(ToString_ShouldUseInvariantFormat))]
    [Trait("BuildingBlocks", "Money")]
    public void ToString_ShouldUseInvariantFormat()
    {
        Money.Of(1234.5m).ToString().ShouldBe("BRL 1234.50");
    }
}