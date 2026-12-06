using Recorra.Billing.Domain.Dunning;
using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.Billing.UnitTests.Dunning;

public class DunningPolicyTests
{
    private static readonly DunningStep Retry1 = new(1, DunningAction.RetryCharge);
    private static readonly DunningStep Retry3 = new(3, DunningAction.RetryCharge);
    private static readonly DunningStep GiveUp7 = new(7, DunningAction.GiveUp);

    [Fact(DisplayName = nameof(Default_ShouldRetryInsidePixWindowAndGiveUpLast))]
    [Trait("Domain", "Dunning")]
    public void Default_ShouldRetryInsidePixWindowAndGiveUpLast()
    {
        var steps = DunningPolicy.Default.Steps;

        steps.Select(step => step.DaysAfterDue).ShouldBe(new[] { 1, 3, 5, 7 });
        steps[^1].Action.ShouldBe(DunningAction.GiveUp);
        steps.SkipLast(1).ShouldAllBe(step => step.Action == DunningAction.RetryCharge);
    }

    [Fact(DisplayName = nameof(Create_Valid_ShouldKeepSteps))]
    [Trait("Domain", "Dunning")]
    public void Create_Valid_ShouldKeepSteps()
    {
        var policy = new DunningPolicy([Retry1, Retry3, GiveUp7]);

        policy.Steps.Count.ShouldBe(3);
    }

    [Fact(DisplayName = nameof(Create_Empty_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void Create_Empty_ShouldThrow() =>
        Should.Throw<DomainException>(() => new DunningPolicy([]));

    [Fact(DisplayName = nameof(Create_NotAscending_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void Create_NotAscending_ShouldThrow() =>
        Should.Throw<DomainException>(() => new DunningPolicy([Retry3, Retry1, GiveUp7]));

    [Fact(DisplayName = nameof(Create_WithoutGiveUpAtTheEnd_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void Create_WithoutGiveUpAtTheEnd_ShouldThrow() =>
        Should.Throw<DomainException>(() => new DunningPolicy([Retry1, Retry3]));

    [Fact(DisplayName = nameof(Create_GiveUpBeforeTheEnd_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void Create_GiveUpBeforeTheEnd_ShouldThrow() =>
        Should.Throw<DomainException>(() => new DunningPolicy([Retry1, new DunningStep(2, DunningAction.GiveUp), GiveUp7]));

    [Fact(DisplayName = nameof(Create_RetryAfterPixWindow_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void Create_RetryAfterPixWindow_ShouldThrow() =>
        Should.Throw<DomainException>(() =>
            new DunningPolicy([Retry1, new DunningStep(8, DunningAction.RetryCharge), new DunningStep(10, DunningAction.GiveUp)]));

    [Fact(DisplayName = nameof(Create_StepOnDueDate_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void Create_StepOnDueDate_ShouldThrow() =>
        Should.Throw<DomainException>(() => new DunningPolicy([new DunningStep(0, DunningAction.RetryCharge), GiveUp7]));
}