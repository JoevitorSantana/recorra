using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.Validation;

namespace Recorra.Billing.Domain.Dunning;

public enum DunningAction
{
    RetryCharge = 1,
    GiveUp = 2,
}

public sealed record DunningStep(int DaysAfterDue, DunningAction Action);

/// <summary>A régua de cobrança: o que fazer, e quando, depois do vencimento.</summary>
public sealed class DunningPolicy
{
    /// <summary>Retentativas do Pix Automático só nos 7 dias seguintes ao vencimento (FAQ do BCB).</summary>
    public const int MaxRetryDaysAfterDue = 7;

    public static readonly DunningPolicy Default = new(
    [
        new DunningStep(1, DunningAction.RetryCharge),
        new DunningStep(3, DunningAction.RetryCharge),
        new DunningStep(5, DunningAction.RetryCharge),
        new DunningStep(7, DunningAction.GiveUp),
    ]);

    public DunningPolicy(IReadOnlyList<DunningStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        if (steps.Count == 0)
            throw new DomainException("A régua de cobrança precisa de pelo menos um passo.");

        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            Guard.EnumDefined(step.Action, "Ação da régua");

            if (step.DaysAfterDue < 1)
                throw new DomainException("Os passos da régua começam, no mínimo, 1 dia depois do vencimento.");

            if (i > 0 && step.DaysAfterDue <= steps[i - 1].DaysAfterDue)
                throw new DomainException("Os passos da régua devem estar em ordem crescente de dias.");

            if (step.Action == DunningAction.RetryCharge && step.DaysAfterDue > MaxRetryDaysAfterDue)
                throw new DomainException(
                    $"Retentativas só são permitidas até {MaxRetryDaysAfterDue} dias depois do vencimento.");

            var isLast = i == steps.Count - 1;
            if ((step.Action == DunningAction.GiveUp) != isLast)
                throw new DomainException("A régua deve terminar com um único passo de desistência, que é o último.");
        }

        Steps = [.. steps];
    }

    public IReadOnlyList<DunningStep> Steps { get; }

    public DateOnly DateOf(int stepIndex, DateOnly dueDate) => dueDate.AddDays(Steps[stepIndex].DaysAfterDue);
}