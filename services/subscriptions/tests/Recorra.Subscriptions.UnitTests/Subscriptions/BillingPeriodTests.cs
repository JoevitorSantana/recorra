using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.BuildingBlocks.UnitTests.Subscriptions;

public class BillingPeriodTests
{
    [Theory(DisplayName = nameof(For_ShouldCalculateFromAnchorWithoutDrift))]
    [Trait("Domain", "BillingPeriod")]
    // Âncora no dia 31: o vencimento volta ao dia 31 nos meses que o têm
    [InlineData("2026-01-31", BillingCycle.Monthly, 0, "2026-01-31", "2026-02-27")]
    [InlineData("2026-01-31", BillingCycle.Monthly, 1, "2026-02-28", "2026-03-30")]
    [InlineData("2026-01-31", BillingCycle.Monthly, 2, "2026-03-31", "2026-04-29")]
    [InlineData("2026-01-31", BillingCycle.Monthly, 3, "2026-04-30", "2026-05-30")]
    // Ano bissexto
    [InlineData("2028-01-31", BillingCycle.Monthly, 0, "2028-01-31", "2028-02-28")]
    // Âncora em 29/02 com plano anual
    [InlineData("2028-02-29", BillingCycle.Yearly, 0, "2028-02-29", "2029-02-27")]
    [InlineData("2028-02-29", BillingCycle.Yearly, 1, "2029-02-28", "2030-02-27")]
    // Trimestral
    [InlineData("2026-11-15", BillingCycle.Quarterly, 0, "2026-11-15", "2027-02-14")]
    [InlineData("2026-11-15", BillingCycle.Quarterly, 1, "2027-02-15", "2027-05-14")]
    public void For_ShouldCalculateFromAnchorWithoutDrift(
        string anchor, BillingCycle cycle, int index, string expectedStart, string expectedEnd)
    {
        var period = BillingPeriod.For(Date(anchor), cycle, index);

        period.Index.ShouldBe(index);
        period.Start.ShouldBe(Date(expectedStart));
        period.End.ShouldBe(Date(expectedEnd));
    }

    [Fact(DisplayName = nameof(Days_ShouldCountInclusively))]
    [Trait("Domain", "BillingPeriod")]
    public void Days_ShouldCountInclusively()
    {
        var period = BillingPeriod.For(Date("2026-11-01"), BillingCycle.Monthly, 0);

        period.End.ShouldBe(Date("2026-11-30"));
        period.Days.ShouldBe(30);
    }

    [Theory(DisplayName = nameof(Contains_ShouldIncludeBothEdges))]
    [Trait("Domain", "BillingPeriod")]
    [InlineData("2026-10-31", false)]
    [InlineData("2026-11-01", true)]
    [InlineData("2026-11-15", true)]
    [InlineData("2026-11-30", true)]
    [InlineData("2026-12-01", false)]
    public void Contains_ShouldIncludeBothEdges(string date, bool expected)
    {
        var period = BillingPeriod.For(Date("2026-11-01"), BillingCycle.Monthly, 0);

        period.Contains(Date(date)).ShouldBe(expected);
    }

    [Fact(DisplayName = nameof(For_NegativeIndex_ShouldThrow))]
    [Trait("Domain", "BillingPeriod")]
    public void For_NegativeIndex_ShouldThrow()
    {
        Should.Throw<DomainException>(() => BillingPeriod.For(Date("2026-11-01"), BillingCycle.Monthly, -1));
    }

    [Fact(DisplayName = nameof(For_UndefinedCycle_ShouldThrow))]
    [Trait("Domain", "BillingPeriod")]
    public void For_UndefinedCycle_ShouldThrow()
    {
        Should.Throw<DomainException>(() => BillingPeriod.For(Date("2026-11-01"), (BillingCycle)2, 0));
    }

    private static DateOnly Date(string value) =>
        DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}