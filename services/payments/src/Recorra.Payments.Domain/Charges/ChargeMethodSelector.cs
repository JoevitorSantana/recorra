using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Payments.Domain.Mandates;

namespace Recorra.Payments.Domain.Charges;

/// <summary>Serviço de domínio: a regra depende da fatura e do mandato, e não pertence a nenhum dos dois.</summary>
public static class ChargeMethodSelector
{
    /// <summary>A instrução do Pix Automático chega ao PSP de 10 a 2 dias antes do vencimento.</summary>
    public const int AutomaticMinLeadDays = 2;

    /// <summary>Retentativas do Pix Automático só nos 7 dias seguintes ao vencimento.</summary>
    public const int AutomaticMaxRetryDaysAfterDue = 7;

    public static ChargeMethod Choose(Mandate? mandate, Money amount, DateOnly dueDate, DateOnly today, bool isRetry)
    {
        ArgumentNullException.ThrowIfNull(amount);

        if (mandate is null || !mandate.CanCharge(amount))
            return ChargeMethod.Pix;

        if (isRetry)
            return today <= dueDate.AddDays(AutomaticMaxRetryDaysAfterDue) ? ChargeMethod.PixAutomatic : ChargeMethod.Pix;

        return dueDate.DayNumber - today.DayNumber >= AutomaticMinLeadDays ? ChargeMethod.PixAutomatic : ChargeMethod.Pix;
    }
}