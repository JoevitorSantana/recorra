using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Payments.Domain.Charges;
using Recorra.Payments.Domain.Common;
using Recorra.Payments.Domain.Mandates;
using static Recorra.Payments.UnitTests.TestClock;

namespace Recorra.Payments.UnitTests.Charges;

public class ChargeMethodSelectorTests
{
    private static readonly DateOnly DueDate = Date("2026-12-01");

    [Theory(DisplayName = nameof(Choose_FirstAttempt_ShouldRespectTheLeadTime))]
    [Trait("Domain", "Charge")]
    [InlineData("2026-11-26", ChargeMethod.PixAutomatic)]   // 5 dias antes: o normal
    [InlineData("2026-11-29", ChargeMethod.PixAutomatic)]   // 2 dias antes: o limite
    [InlineData("2026-11-30", ChargeMethod.Pix)]            // 1 dia antes: tarde demais para o Automático
    public void Choose_FirstAttempt_ShouldRespectTheLeadTime(string today, ChargeMethod expected)
    {
        ChargeMethodSelector.Choose(ActiveMandate(), Money.Of(149.90m), DueDate, Date(today), isRetry: false)
            .ShouldBe(expected);
    }

    [Theory(DisplayName = nameof(Choose_Retry_ShouldUseAutomaticOnlyInsideTheRetryWindow))]
    [Trait("Domain", "Charge")]
    [InlineData("2026-12-08", ChargeMethod.PixAutomatic)]   // D+7
    [InlineData("2026-12-09", ChargeMethod.Pix)]            // D+8
    public void Choose_Retry_ShouldUseAutomaticOnlyInsideTheRetryWindow(string today, ChargeMethod expected)
    {
        ChargeMethodSelector.Choose(ActiveMandate(), Money.Of(149.90m), DueDate, Date(today), isRetry: true)
            .ShouldBe(expected);
    }

    [Fact(DisplayName = nameof(Choose_WithoutMandate_ShouldUsePix))]
    [Trait("Domain", "Charge")]
    public void Choose_WithoutMandate_ShouldUsePix() =>
        ChargeMethodSelector.Choose(null, Money.Of(149.90m), DueDate, Date("2026-11-26"), isRetry: false)
            .ShouldBe(ChargeMethod.Pix);

    [Fact(DisplayName = nameof(Choose_AmountAboveMandateLimit_ShouldUsePix))]
    [Trait("Domain", "Charge")]
    public void Choose_AmountAboveMandateLimit_ShouldUsePix() =>
        ChargeMethodSelector.Choose(ActiveMandate(maxAmount: 100m), Money.Of(149.90m), DueDate, Date("2026-11-26"), isRetry: false)
            .ShouldBe(ChargeMethod.Pix);

    private static Mandate ActiveMandate(decimal maxAmount = 500m)
    {
        var mandate = Mandate.Create(
            TenantId.New(), new SubscriptionId(Guid.CreateVersion7()), new CustomerId(Guid.CreateVersion7()),
            "Joe Silva", "52998224725", Money.Of(maxAmount), Now);
        mandate.Approve(Now);
        return mandate;
    }
}