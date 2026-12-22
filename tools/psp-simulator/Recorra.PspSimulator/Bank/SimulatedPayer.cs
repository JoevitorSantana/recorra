using Recorra.PspSimulator.Ledger;

namespace Recorra.PspSimulator.Bank;

/// <summary>O "mundo lá fora": pagadores que pagam (ou não), aprovam mandatos e têm (ou não) saldo.</summary>
public sealed class SimulatedPayer(SimulatorOptions options, TimeProvider timeProvider, IHostApplicationLifetime lifetime)
{
    public void MaybePay(PspBank bank, SimCharge charge)
    {
        if (Random.Shared.NextDouble() < options.Payer.AutoPayRate)
            Later(() => bank.Pay(charge));
    }

    public void DecideOnMandate(PspBank bank, SimRecurrence recurrence) =>
        Later(() =>
        {
            if (Random.Shared.NextDouble() < options.Payer.MandateRejectionRate)
                bank.SetRecurrenceStatus(recurrence, "REJEITADA", "rec.rejeitada");
            else
                bank.SetRecurrenceStatus(recurrence, "APROVADA", "rec.aprovada");
        });

    /// <summary>No mundo real, o débito acontece na data de vencimento. Aqui, alguns segundos depois.</summary>
    public void ProcessAutomaticDebit(PspBank bank, SimCharge charge) =>
        Later(() =>
        {
            if (Random.Shared.NextDouble() < options.Payer.AutomaticChargeFailureRate)
                bank.Fail(charge, "SALDO_INSUFICIENTE");
            else
                bank.Pay(charge);
        });

    public void CompleteRefundLater(PspBank bank, SimRefund refund) => Later(() => bank.CompleteRefund(refund));

    private void Later(Action action)
    {
        var delay = TimeSpan.FromMilliseconds(
            Random.Shared.Next(options.Payer.ActionDelayMinMs, Math.Max(options.Payer.ActionDelayMinMs, options.Payer.ActionDelayMaxMs) + 1));

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, timeProvider, lifetime.ApplicationStopping);
                action();
            }
            catch (OperationCanceledException)
            {
                // Desligando.
            }
        });
    }
}