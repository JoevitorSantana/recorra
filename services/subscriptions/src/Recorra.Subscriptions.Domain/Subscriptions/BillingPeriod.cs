using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Domain.Subscriptions;

/// <summary>
/// Janela concreta de cobrança, sempre calculada a partir da data-âncora
/// para que o vencimento não "escorregue" em meses curtos.
/// </summary>
public sealed record BillingPeriod
{
    private BillingPeriod(int index, DateOnly start, DateOnly end)
    {
        Index = index;
        Start = start;
        End = end;
    }

    /// <summary>Posição do período na assinatura: 0 é o primeiro.</summary>
    public int Index { get; }

    public DateOnly Start { get; }

    /// <summary>Último dia do período (inclusivo).</summary>
    public DateOnly End { get; }

    public int Days => End.DayNumber - Start.DayNumber + 1;

    public static BillingPeriod For(DateOnly anchor, BillingCycle cycle, int index)
    {
        if (index < 0)
            throw new DomainException("O índice do período não pode ser negativo.");

        var months = cycle.ToMonths();
        var start = anchor.AddMonths(months * index);
        var nextStart = anchor.AddMonths(months * (index + 1));

        return new BillingPeriod(index, start, nextStart.AddDays(-1));
    }

    public bool Contains(DateOnly date) => date >= Start && date <= End;
}