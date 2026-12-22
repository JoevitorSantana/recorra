using System.Globalization;
using Recorra.PspSimulator.Ledger;
using Recorra.PspSimulator.Webhooks;

namespace Recorra.PspSimulator.Bank;

public enum CreateOutcome
{
    Created,
    AlreadyExists,
    Conflict,
    Invalid,
}

public enum CancelOutcome
{
    Canceled,
    AlreadyPaid,
    NotFound,
}

/// <summary>As regras do "banco". Cada mudança de estado de uma cobrança acontece dentro de um lock nela.</summary>
public sealed class PspBank(
    PspLedger ledger,
    WebhookDispatcher webhooks,
    SimulatedPayer payer,
    TimeProvider timeProvider)
{
    // ---------- Pix imediato ----------

    public (CreateOutcome Outcome, SimCharge? Charge) CreateImmediate(string txid, decimal amount, int expiresInSeconds)
    {
        var fingerprint = string.Create(CultureInfo.InvariantCulture, $"cob|{amount}|{expiresInSeconds}");
        var candidate = new SimCharge
        {
            Txid = txid,
            Kind = SimChargeKind.Immediate,
            Amount = amount,
            Fingerprint = fingerprint,
            CreatedAt = timeProvider.GetUtcNow(),
        };

        var (outcome, charge) = AddOrCompare(candidate);
        if (outcome == CreateOutcome.Created)
            payer.MaybePay(this, charge!);

        return (outcome, charge);
    }

    // ---------- Pix Automático ----------

    public (CreateOutcome Outcome, SimRecurrence? Recurrence) CreateRecurrence(
        string id, string payerName, string payerDocument, decimal maxAmount)
    {
        var candidate = new SimRecurrence
        {
            Id = id,
            Fingerprint = string.Create(CultureInfo.InvariantCulture, $"rec|{payerDocument}|{maxAmount}"),
            PayerName = payerName,
            PayerDocument = payerDocument,
            MaxAmount = maxAmount,
        };

        var stored = ledger.Recurrences.GetOrAdd(id, candidate);
        if (!ReferenceEquals(stored, candidate))
            return (stored.Fingerprint == candidate.Fingerprint ? CreateOutcome.AlreadyExists : CreateOutcome.Conflict, stored);

        payer.DecideOnMandate(this, stored);
        return (CreateOutcome.Created, stored);
    }

    public (CreateOutcome Outcome, SimCharge? Charge) CreateRecurring(string txid, string recurrenceId, decimal amount)
    {
        if (!ledger.Recurrences.TryGetValue(recurrenceId, out var recurrence) || recurrence.Status != "APROVADA")
            return (CreateOutcome.Invalid, null);

        if (amount > recurrence.MaxAmount)
            return (CreateOutcome.Invalid, null);

        var candidate = new SimCharge
        {
            Txid = txid,
            Kind = SimChargeKind.Recurring,
            Amount = amount,
            RecurrenceId = recurrenceId,
            Fingerprint = string.Create(CultureInfo.InvariantCulture, $"cobr|{recurrenceId}|{amount}"),
            CreatedAt = timeProvider.GetUtcNow(),
        };

        var (outcome, charge) = AddOrCompare(candidate);
        if (outcome == CreateOutcome.Created)
            payer.ProcessAutomaticDebit(this, charge!);

        return (outcome, charge);
    }

    public void SetRecurrenceStatus(SimRecurrence recurrence, string status, string tipo)
    {
        ArgumentNullException.ThrowIfNull(recurrence);

        lock (recurrence)
        {
            if (recurrence.Status is "REJEITADA" or "CANCELADA" || recurrence.Status == status)
                return;

            recurrence.Status = status;
        }

        webhooks.Publish(tipo, new { idRec = recurrence.Id, status });
    }

    // ---------- Transições de uma cobrança ----------

    /// <summary>O pagador pagou (Pix imediato) ou o débito foi feito (Pix Automático).</summary>
    public bool Pay(SimCharge charge)
    {
        ArgumentNullException.ThrowIfNull(charge);

        lock (charge)
        {
            if (charge.Status != "ATIVA")
                return false;

            charge.Status = "CONCLUIDA";
            charge.PaidAt = timeProvider.GetUtcNow();
            charge.EndToEndId = NewEndToEndId(charge.PaidAt.Value);
        }

        webhooks.Publish(charge.Kind == SimChargeKind.Immediate ? "cob.concluida" : "cobr.concluida", new
        {
            txid = charge.Txid,
            endToEndId = charge.EndToEndId,
            valor = Money(charge.Amount),
            horario = charge.PaidAt,
        });
        return true;
    }

    public bool Fail(SimCharge charge, string reason)
    {
        ArgumentNullException.ThrowIfNull(charge);

        lock (charge)
        {
            if (charge.Status != "ATIVA")
                return false;

            charge.Status = "NAO_REALIZADA";
        }

        webhooks.Publish("cobr.falhou", new { txid = charge.Txid, motivo = reason });
        return true;
    }

    public bool Expire(SimCharge charge)
    {
        ArgumentNullException.ThrowIfNull(charge);

        lock (charge)
        {
            if (charge.Status != "ATIVA")
                return false;

            charge.Status = "EXPIRADA";
        }

        webhooks.Publish("cob.expirada", new { txid = charge.Txid });
        return true;
    }

    /// <summary>O recebedor cancela. Sem webhook: a resposta síncrona é a confirmação.</summary>
    public CancelOutcome Cancel(string txid)
    {
        if (!ledger.Charges.TryGetValue(txid, out var charge))
            return CancelOutcome.NotFound;

        lock (charge)
        {
            if (charge.Status == "CONCLUIDA")
                return CancelOutcome.AlreadyPaid;

            if (charge.Status == "ATIVA")
                charge.Status = "REMOVIDA_PELO_USUARIO_RECEBEDOR";

            return CancelOutcome.Canceled;
        }
    }

    // ---------- Devoluções ----------

    public (CreateOutcome Outcome, SimRefund? Refund) CreateRefund(string endToEndId, string refundId, decimal amount)
    {
        var charge = ledger.FindByEndToEndId(endToEndId);
        if (charge is null || amount <= 0 || amount > charge.Amount)
            return (CreateOutcome.Invalid, null);

        var candidate = new SimRefund { Id = refundId, EndToEndId = endToEndId, Amount = amount };
        var stored = ledger.Refunds.GetOrAdd($"{endToEndId}/{refundId}", candidate);

        if (!ReferenceEquals(stored, candidate))
            return (stored.Amount == amount ? CreateOutcome.AlreadyExists : CreateOutcome.Conflict, stored);

        payer.CompleteRefundLater(this, stored);
        return (CreateOutcome.Created, stored);
    }

    public void CompleteRefund(SimRefund refund)
    {
        ArgumentNullException.ThrowIfNull(refund);

        lock (refund)
        {
            if (refund.Status == "DEVOLVIDO")
                return;

            refund.Status = "DEVOLVIDO";
        }

        webhooks.Publish("devolucao.concluida", new
        {
            endToEndId = refund.EndToEndId,
            id = refund.Id,
            valor = Money(refund.Amount),
        });
    }

    // ---------- Extrato ----------

    public IEnumerable<SimCharge> ReceivedBetween(DateTimeOffset from, DateTimeOffset to) =>
        ledger.Charges.Values
            .Where(charge => charge.PaidAt is { } paidAt && paidAt >= from && paidAt < to)
            .OrderBy(charge => charge.PaidAt);

    public static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private (CreateOutcome, SimCharge?) AddOrCompare(SimCharge candidate)
    {
        var stored = ledger.Charges.GetOrAdd(candidate.Txid, candidate);

        if (ReferenceEquals(stored, candidate))
            return (CreateOutcome.Created, stored);

        // Mesmo txid: se o pedido é igual, é uma repetição (idempotência); se é diferente, é erro do cliente.
        return (stored.Fingerprint == candidate.Fingerprint ? CreateOutcome.AlreadyExists : CreateOutcome.Conflict, stored);
    }

    /// <summary>Formato do EndToEndId: "E" + ISPB (8) + data e hora (12) + 11 caracteres.</summary>
    private static string NewEndToEndId(DateTimeOffset at) =>
        string.Create(CultureInfo.InvariantCulture, $"E99999999{at:yyyyMMddHHmm}")
        + Guid.NewGuid().ToString("N")[..11].ToUpperInvariant();
}