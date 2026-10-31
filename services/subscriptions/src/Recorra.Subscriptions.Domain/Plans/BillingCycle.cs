using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Validation;

namespace Recorra.Subscriptions.Domain.Plans;

/// <summary>Frequência de cobrança. O valor numérico é a quantidade de meses.</summary>
public enum BillingCycle
{
    Monthly = 1,
    Quarterly = 3,
    Semiannual = 6,
    Yearly = 12,
}

public static class BillingCycleExtensions
{
    public static int ToMonths(this BillingCycle cycle) =>
        (int)Guard.EnumDefined(cycle, "Ciclo de cobrança");
}