using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.Subscriptions.Domain.Subscriptions.Events;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.Subscriptions;

public class SubscriptionLifecycleTests
{
    // ---------- EndTrial ----------

    [Fact(DisplayName = nameof(EndTrial_FromTrialing_ShouldActivate))]
    [Trait("Domain", "Subscription")]
    public void EndTrial_FromTrialing_ShouldActivate()
    {
        var subscription = new SubscriptionBuilder().InStatus(SubscriptionStatus.Trialing).Build();

        subscription.EndTrial(TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        subscription.DomainEvents.Single().ShouldBeOfType<SubscriptionActivated>();
    }

    [Theory(DisplayName = nameof(EndTrial_WhenNotTrialing_ShouldThrow))]
    [Trait("Domain", "Subscription")]
    [InlineData(SubscriptionStatus.Active)]
    [InlineData(SubscriptionStatus.PastDue)]
    [InlineData(SubscriptionStatus.Suspended)]
    [InlineData(SubscriptionStatus.Canceled)]
    public void EndTrial_WhenNotTrialing_ShouldThrow(SubscriptionStatus status)
    {
        var subscription = new SubscriptionBuilder().InStatus(status).Build();

        Should.Throw<InvalidSubscriptionTransitionException>(() => subscription.EndTrial(TestClock.Now));
    }

    // ---------- RegisterPayment ----------

    [Fact(DisplayName = nameof(RegisterPayment_WhenActive_ShouldRecordPeriodAndRaiseEvent))]
    [Trait("Domain", "Subscription")]
    public void RegisterPayment_WhenActive_ShouldRecordPeriodAndRaiseEvent()
    {
        var subscription = new SubscriptionBuilder().Build();

        subscription.RegisterPayment(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        subscription.LastPaidPeriodIndex.ShouldBe(0);
        var paid = subscription.DomainEvents.Single().ShouldBeOfType<SubscriptionPaymentRegistered>();
        paid.PeriodIndex.ShouldBe(0);
    }

    [Fact(DisplayName = nameof(RegisterPayment_Duplicate_ShouldBeIgnored))]
    [Trait("Domain", "Subscription")]
    public void RegisterPayment_Duplicate_ShouldBeIgnored()
    {
        var subscription = new SubscriptionBuilder().Build();
        subscription.RegisterPayment(0, TestClock.Now);
        subscription.ClearDomainEvents();

        // O banco reenviou o webhook do mesmo pagamento
        subscription.RegisterPayment(0, TestClock.Now);

        subscription.LastPaidPeriodIndex.ShouldBe(0);
        subscription.DomainEvents.ShouldBeEmpty();
    }

    [Fact(DisplayName = nameof(RegisterPayment_OlderPeriod_ShouldBeIgnored))]
    [Trait("Domain", "Subscription")]
    public void RegisterPayment_OlderPeriod_ShouldBeIgnored()
    {
        var subscription = new SubscriptionBuilder().Build();
        subscription.RegisterPayment(2, TestClock.Now);
        subscription.ClearDomainEvents();

        subscription.RegisterPayment(1, TestClock.Now);

        subscription.LastPaidPeriodIndex.ShouldBe(2);
        subscription.DomainEvents.ShouldBeEmpty();
    }

    [Theory(DisplayName = nameof(RegisterPayment_WhenPastDueOrSuspended_ShouldReactivate))]
    [Trait("Domain", "Subscription")]
    [InlineData(SubscriptionStatus.PastDue)]
    [InlineData(SubscriptionStatus.Suspended)]
    public void RegisterPayment_WhenPastDueOrSuspended_ShouldReactivate(SubscriptionStatus status)
    {
        var subscription = new SubscriptionBuilder().InStatus(status).Build();

        subscription.RegisterPayment(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        var reactivated = subscription.DomainEvents.OfType<SubscriptionReactivated>().Single();
        reactivated.PreviousStatus.ShouldBe(status);
        subscription.DomainEvents.OfType<SubscriptionPaymentRegistered>().ShouldHaveSingleItem();
    }

    [Fact(DisplayName = nameof(RegisterPayment_WhenTrialing_ShouldActivate))]
    [Trait("Domain", "Subscription")]
    public void RegisterPayment_WhenTrialing_ShouldActivate()
    {
        var subscription = new SubscriptionBuilder().InStatus(SubscriptionStatus.Trialing).Build();

        subscription.RegisterPayment(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        subscription.DomainEvents.OfType<SubscriptionActivated>().ShouldHaveSingleItem();
    }

    [Fact(DisplayName = nameof(RegisterPayment_WhenCanceled_ShouldStayCanceledAndFlagPayment))]
    [Trait("Domain", "Subscription")]
    public void RegisterPayment_WhenCanceled_ShouldStayCanceledAndFlagPayment()
    {
        var subscription = new SubscriptionBuilder().InStatus(SubscriptionStatus.Canceled).Build();

        subscription.RegisterPayment(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Canceled);
        var flagged = subscription.DomainEvents.Single().ShouldBeOfType<PaymentReceivedAfterCancellation>();
        flagged.PeriodIndex.ShouldBe(0);
    }

    [Fact(DisplayName = nameof(RegisterPayment_NegativePeriod_ShouldThrow))]
    [Trait("Domain", "Subscription")]
    public void RegisterPayment_NegativePeriod_ShouldThrow()
    {
        var subscription = new SubscriptionBuilder().Build();

        Should.Throw<DomainException>(() => subscription.RegisterPayment(-1, TestClock.Now));
    }

    // ---------- MarkPastDue ----------

    [Fact(DisplayName = nameof(MarkPastDue_WhenActive_ShouldMoveToPastDue))]
    [Trait("Domain", "Subscription")]
    public void MarkPastDue_WhenActive_ShouldMoveToPastDue()
    {
        var subscription = new SubscriptionBuilder().Build();

        subscription.MarkPastDue(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.PastDue);
        subscription.DomainEvents.Single().ShouldBeOfType<SubscriptionPastDue>().PeriodIndex.ShouldBe(0);
    }

    [Fact(DisplayName = nameof(MarkPastDue_ForAlreadyPaidPeriod_ShouldBeIgnored))]
    [Trait("Domain", "Subscription")]
    public void MarkPastDue_ForAlreadyPaidPeriod_ShouldBeIgnored()
    {
        // Corrida: o pagamento foi processado antes do evento de vencimento
        var subscription = new SubscriptionBuilder().Build();
        subscription.RegisterPayment(0, TestClock.Now);
        subscription.ClearDomainEvents();

        subscription.MarkPastDue(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        subscription.DomainEvents.ShouldBeEmpty();
    }

    [Theory(DisplayName = nameof(MarkPastDue_WhenAlreadyDelinquentOrCanceled_ShouldBeNoOp))]
    [Trait("Domain", "Subscription")]
    [InlineData(SubscriptionStatus.PastDue)]
    [InlineData(SubscriptionStatus.Suspended)]
    [InlineData(SubscriptionStatus.Canceled)]
    public void MarkPastDue_WhenAlreadyDelinquentOrCanceled_ShouldBeNoOp(SubscriptionStatus status)
    {
        var subscription = new SubscriptionBuilder().InStatus(status).Build();

        subscription.MarkPastDue(1, TestClock.Now);

        subscription.Status.ShouldBe(status);
        subscription.DomainEvents.ShouldBeEmpty();
    }

    [Fact(DisplayName = nameof(MarkPastDue_WhenTrialEndsUnpaid_ShouldMoveToPastDue))]
    [Trait("Domain", "Subscription")]
    public void MarkPastDue_WhenTrialEndsUnpaid_ShouldMoveToPastDue()
    {
        // A primeira fatura vence no fim do trial. Não paga, a assinatura fica inadimplente.
        var subscription = new SubscriptionBuilder().InStatus(SubscriptionStatus.Trialing).Build();

        subscription.MarkPastDue(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.PastDue);
        subscription.DomainEvents.Single().ShouldBeOfType<SubscriptionPastDue>();
    }

    // ---------- Suspend ----------

    [Fact(DisplayName = nameof(Suspend_FromPastDue_ShouldSuspend))]
    [Trait("Domain", "Subscription")]
    public void Suspend_FromPastDue_ShouldSuspend()
    {
        var subscription = new SubscriptionBuilder().InStatus(SubscriptionStatus.PastDue).Build();

        subscription.Suspend(TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Suspended);
        subscription.DomainEvents.Single().ShouldBeOfType<SubscriptionSuspended>();
    }

    [Fact(DisplayName = nameof(Suspend_Twice_ShouldBeIdempotent))]
    [Trait("Domain", "Subscription")]
    public void Suspend_Twice_ShouldBeIdempotent()
    {
        var subscription = new SubscriptionBuilder().InStatus(SubscriptionStatus.Suspended).Build();

        subscription.Suspend(TestClock.Now);

        subscription.DomainEvents.ShouldBeEmpty();
    }

    [Theory(DisplayName = nameof(Suspend_FromInvalidStatus_ShouldThrow))]
    [Trait("Domain", "Subscription")]
    [InlineData(SubscriptionStatus.Trialing)]
    [InlineData(SubscriptionStatus.Active)]
    [InlineData(SubscriptionStatus.Canceled)]
    public void Suspend_FromInvalidStatus_ShouldThrow(SubscriptionStatus status)
    {
        var subscription = new SubscriptionBuilder().InStatus(status).Build();

        var exception = Should.Throw<InvalidSubscriptionTransitionException>(() => subscription.Suspend(TestClock.Now));
        exception.From.ShouldBe(status);
        exception.To.ShouldBe(SubscriptionStatus.Suspended);
    }

    // ---------- Cancel ----------

    [Theory(DisplayName = nameof(Cancel_FromAnyNonFinalStatus_ShouldCancel))]
    [Trait("Domain", "Subscription")]
    [InlineData(SubscriptionStatus.Trialing)]
    [InlineData(SubscriptionStatus.Active)]
    [InlineData(SubscriptionStatus.PastDue)]
    [InlineData(SubscriptionStatus.Suspended)]
    public void Cancel_FromAnyNonFinalStatus_ShouldCancel(SubscriptionStatus status)
    {
        var subscription = new SubscriptionBuilder().InStatus(status).Build();

        subscription.Cancel("Cliente pediu", TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Canceled);
        subscription.CancellationReason.ShouldBe("Cliente pediu");
        subscription.CanceledAt.ShouldBe(TestClock.Now);
        subscription.DomainEvents.Single().ShouldBeOfType<SubscriptionCanceled>();
    }

    [Fact(DisplayName = nameof(Cancel_WhenAlreadyCanceled_ShouldBeIdempotent))]
    [Trait("Domain", "Subscription")]
    public void Cancel_WhenAlreadyCanceled_ShouldBeIdempotent()
    {
        var subscription = new SubscriptionBuilder().InStatus(SubscriptionStatus.Canceled).Build();
        var originalReason = subscription.CancellationReason;

        subscription.Cancel("Outro motivo", TestClock.Now.AddDays(1));

        subscription.CancellationReason.ShouldBe(originalReason);
        subscription.DomainEvents.ShouldBeEmpty();
    }

    [Theory(DisplayName = nameof(Cancel_WithoutReason_ShouldThrow))]
    [Trait("Domain", "Subscription")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Cancel_WithoutReason_ShouldThrow(string? reason)
    {
        var subscription = new SubscriptionBuilder().Build();

        Should.Throw<DomainException>(() => subscription.Cancel(reason!, TestClock.Now));
        subscription.Status.ShouldBe(SubscriptionStatus.Active);
    }

    // ---------- SuspendForNonPayment ----------

    [Fact(DisplayName = nameof(SuspendForNonPayment_WhenPastDue_ShouldSuspend))]
    [Trait("Domain", "Subscription")]
    public void SuspendForNonPayment_WhenPastDue_ShouldSuspend()
    {
        var subscription = new SubscriptionBuilder().InStatus(SubscriptionStatus.PastDue).Build();

        subscription.SuspendForNonPayment(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Suspended);
        subscription.DomainEvents.Single().ShouldBeOfType<SubscriptionSuspended>();
    }

    [Fact(DisplayName = nameof(SuspendForNonPayment_WhenActive_ShouldPassThroughPastDue))]
    [Trait("Domain", "Subscription")]
    public void SuspendForNonPayment_WhenActive_ShouldPassThroughPastDue()
    {
        var subscription = new SubscriptionBuilder().Build();

        subscription.SuspendForNonPayment(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Suspended);
        subscription.DomainEvents.Select(e => e.GetType())
            .ShouldBe(new[] { typeof(SubscriptionPastDue), typeof(SubscriptionSuspended) });
    }

    [Fact(DisplayName = nameof(SuspendForNonPayment_WhenPeriodAlreadyPaid_ShouldBeNoOp))]
    [Trait("Domain", "Subscription")]
    public void SuspendForNonPayment_WhenPeriodAlreadyPaid_ShouldBeNoOp()
    {
        var subscription = new SubscriptionBuilder().Build();
        subscription.RegisterPayment(0, TestClock.Now);
        subscription.ClearDomainEvents();

        subscription.SuspendForNonPayment(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        subscription.DomainEvents.ShouldBeEmpty();
    }

    [Theory(DisplayName = nameof(SuspendForNonPayment_WhenSuspendedOrCanceled_ShouldBeNoOp))]
    [Trait("Domain", "Subscription")]
    [InlineData(SubscriptionStatus.Suspended)]
    [InlineData(SubscriptionStatus.Canceled)]
    public void SuspendForNonPayment_WhenSuspendedOrCanceled_ShouldBeNoOp(SubscriptionStatus status)
    {
        var subscription = new SubscriptionBuilder().InStatus(status).Build();

        subscription.SuspendForNonPayment(1, TestClock.Now);

        subscription.Status.ShouldBe(status);
        subscription.DomainEvents.ShouldBeEmpty();
    }
}