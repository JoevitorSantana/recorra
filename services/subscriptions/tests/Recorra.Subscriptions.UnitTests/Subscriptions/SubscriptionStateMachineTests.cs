using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.Subscriptions;

public class SubscriptionStateMachineTests
{
    public enum Operation
    {
        EndTrial,
        RegisterPayment,
        MarkPastDue,
        Suspend,
        Cancel,
    }

    /// <summary>
    /// Especificação executável: (estado de origem, operação) → estado final,
    /// ou null quando a operação deve ser rejeitada.
    /// </summary>
    public static TheoryData<SubscriptionStatus, Operation, SubscriptionStatus?> Specification => new()
    {
        { SubscriptionStatus.Trialing,  Operation.EndTrial,        SubscriptionStatus.Active },
        { SubscriptionStatus.Trialing,  Operation.RegisterPayment, SubscriptionStatus.Active },
        { SubscriptionStatus.Trialing,  Operation.MarkPastDue,     SubscriptionStatus.PastDue },
        { SubscriptionStatus.Trialing,  Operation.Suspend,         null },
        { SubscriptionStatus.Trialing,  Operation.Cancel,          SubscriptionStatus.Canceled },

        { SubscriptionStatus.Active,    Operation.EndTrial,        null },
        { SubscriptionStatus.Active,    Operation.RegisterPayment, SubscriptionStatus.Active },
        { SubscriptionStatus.Active,    Operation.MarkPastDue,     SubscriptionStatus.PastDue },
        { SubscriptionStatus.Active,    Operation.Suspend,         null },
        { SubscriptionStatus.Active,    Operation.Cancel,          SubscriptionStatus.Canceled },

        { SubscriptionStatus.PastDue,   Operation.EndTrial,        null },
        { SubscriptionStatus.PastDue,   Operation.RegisterPayment, SubscriptionStatus.Active },
        { SubscriptionStatus.PastDue,   Operation.MarkPastDue,     SubscriptionStatus.PastDue },
        { SubscriptionStatus.PastDue,   Operation.Suspend,         SubscriptionStatus.Suspended },
        { SubscriptionStatus.PastDue,   Operation.Cancel,          SubscriptionStatus.Canceled },

        { SubscriptionStatus.Suspended, Operation.EndTrial,        null },
        { SubscriptionStatus.Suspended, Operation.RegisterPayment, SubscriptionStatus.Active },
        { SubscriptionStatus.Suspended, Operation.MarkPastDue,     SubscriptionStatus.Suspended },
        { SubscriptionStatus.Suspended, Operation.Suspend,         SubscriptionStatus.Suspended },
        { SubscriptionStatus.Suspended, Operation.Cancel,          SubscriptionStatus.Canceled },

        { SubscriptionStatus.Canceled,  Operation.EndTrial,        null },
        { SubscriptionStatus.Canceled,  Operation.RegisterPayment, SubscriptionStatus.Canceled },
        { SubscriptionStatus.Canceled,  Operation.MarkPastDue,     SubscriptionStatus.Canceled },
        { SubscriptionStatus.Canceled,  Operation.Suspend,         null },
        { SubscriptionStatus.Canceled,  Operation.Cancel,          SubscriptionStatus.Canceled },
    };

    [Theory(DisplayName = nameof(Transitions_ShouldMatchSpecification))]
    [Trait("Domain", "Subscription")]
    [MemberData(nameof(Specification))]
    public void Transitions_ShouldMatchSpecification(
        SubscriptionStatus from, Operation operation, SubscriptionStatus? expected)
    {
        var subscription = new SubscriptionBuilder().InStatus(from).Build();

        var act = () => Apply(subscription, operation);

        if (expected is null)
        {
            Should.Throw<InvalidSubscriptionTransitionException>(act);
            subscription.Status.ShouldBe(from);
        }
        else
        {
            act();
            subscription.Status.ShouldBe(expected.Value);
        }
    }

    private static void Apply(Subscription subscription, Operation operation)
    {
        // Período 1: ainda não pago em nenhum estado produzido pelo builder.
        const int period = 1;

        switch (operation)
        {
            case Operation.EndTrial:
                subscription.EndTrial(TestClock.Now);
                break;
            case Operation.RegisterPayment:
                subscription.RegisterPayment(period, TestClock.Now);
                break;
            case Operation.MarkPastDue:
                subscription.MarkPastDue(period, TestClock.Now);
                break;
            case Operation.Suspend:
                subscription.Suspend(TestClock.Now);
                break;
            case Operation.Cancel:
                subscription.Cancel("Especificação", TestClock.Now);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
        }
    }
}