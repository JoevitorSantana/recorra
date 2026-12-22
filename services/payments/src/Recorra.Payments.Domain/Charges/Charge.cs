using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Domain.Validation;
using Recorra.Payments.Domain.Charges.Events;
using Recorra.Payments.Domain.Common;

namespace Recorra.Payments.Domain.Charges;

/// <summary>
/// Uma tentativa de cobrar uma fatura no PSP. A liquidação (settlement) faz parte dela:
/// uma cobrança Pix é paga no máximo uma vez, e o pagamento nunca muda depois.
/// </summary>
public sealed class Charge : AggregateRoot<ChargeId>
{
    public const int MaxPspAttempts = 10;
    public const int ErrorMaxLength = 500;
    public const int ReferenceMaxLength = 100;

    /// <summary>Por quantos dias depois do vencimento o QR Code continua pagável (cobre a régua).</summary>
    public const int PixValidityDaysAfterDue = 8;

    private static readonly Dictionary<ChargeStatus, ChargeStatus[]> AllowedTransitions = new()
    {
        [ChargeStatus.Pending] = [ChargeStatus.AwaitingPayment, ChargeStatus.Settled, ChargeStatus.Failed, ChargeStatus.Canceled],
        [ChargeStatus.AwaitingPayment] =
            [ChargeStatus.Settled, ChargeStatus.Failed, ChargeStatus.Expired, ChargeStatus.CancellationRequested],
        [ChargeStatus.CancellationRequested] =
            [ChargeStatus.Canceled, ChargeStatus.AwaitingPayment, ChargeStatus.Settled, ChargeStatus.Failed],
        [ChargeStatus.Failed] = [ChargeStatus.Settled],
        [ChargeStatus.Expired] = [ChargeStatus.Settled],
        [ChargeStatus.Canceled] = [ChargeStatus.Settled],
        [ChargeStatus.Settled] = [ChargeStatus.RefundRequested],
        [ChargeStatus.RefundRequested] = [ChargeStatus.RefundInProgress, ChargeStatus.Refunded, ChargeStatus.RefundFailed],
        [ChargeStatus.RefundInProgress] = [ChargeStatus.Refunded],
        [ChargeStatus.Refunded] = [],
        [ChargeStatus.RefundFailed] = [],
    };

    private Charge(
        ChargeId id,
        TenantId tenantId,
        InvoiceId invoiceId,
        SubscriptionId subscriptionId,
        CustomerId customerId,
        int attempt,
        ChargeMethod method,
        Money amount,
        DateOnly dueDate,
        string? pspRecurrenceId,
        DateTimeOffset createdAt)
        : base(id)
    {
        TenantId = tenantId;
        InvoiceId = invoiceId;
        SubscriptionId = subscriptionId;
        CustomerId = customerId;
        Attempt = attempt;
        Method = method;
        Amount = amount;
        DueDate = dueDate;
        PspRecurrenceId = pspRecurrenceId;
        Txid = id.Value.ToString("N");
        Status = ChargeStatus.Pending;
        CreatedAt = createdAt;
    }

#pragma warning disable CS8618 // Usado apenas pelo EF Core.
    private Charge()
    {
    }
#pragma warning restore CS8618

    public TenantId TenantId { get; }

    public InvoiceId InvoiceId { get; }

    public SubscriptionId SubscriptionId { get; }

    public CustomerId CustomerId { get; }

    /// <summary>1 = primeira cobrança da fatura; 2+ = retentativas da régua. Com InvoiceId, a chave natural.</summary>
    public int Attempt { get; }

    public ChargeMethod Method { get; }

    public Money Amount { get; }

    public DateOnly DueDate { get; }

    /// <summary>A recorrência do Pix Automático no PSP (só para PixAutomatic).</summary>
    public string? PspRecurrenceId { get; }

    /// <summary>Identificador da cobrança no PSP, escolhido por nós: o próprio Id, sem hífens.</summary>
    public string Txid { get; }

    public ChargeStatus Status { get; private set; }

    public string? PixCopyPaste { get; private set; }

    /// <summary>EndToEndId do Pix: a referência do pagamento que o Billing usa na baixa.</summary>
    public string? PaymentReference { get; private set; }

    public DateTimeOffset? SettledAt { get; private set; }

    public string? FailureReason { get; private set; }

    public string? RefundId { get; private set; }

    public string? RefundReason { get; private set; }

    /// <summary>Tentativas da operação pendente com o PSP (envio, cancelamento ou estorno).</summary>
    public int PspAttempts { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>Backoff: antes disto, o job não tenta de novo a operação pendente.</summary>
    public DateTimeOffset? NextPspAttemptAt { get; private set; }

    public DateTimeOffset CreatedAt { get; }

    public DateTimeOffset? UpdatedAt { get; private set; }

    public static Charge Create(
        TenantId tenantId,
        InvoiceId invoiceId,
        SubscriptionId subscriptionId,
        CustomerId customerId,
        int attempt,
        ChargeMethod method,
        Money amount,
        DateOnly dueDate,
        string? pspRecurrenceId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(amount);
        Guard.NotDefault(tenantId, "Tenant");
        Guard.NotDefault(invoiceId, "Fatura");
        Guard.NotDefault(subscriptionId, "Assinatura");
        Guard.NotDefault(customerId, "Cliente");
        Guard.EnumDefined(method, "Método de cobrança");

        if (attempt < 1)
            throw new DomainException("A tentativa de cobrança começa em 1.");

        if (amount.Amount <= 0)
            throw new DomainException("Não existe cobrança de valor zero: faturas zeradas não chegam ao PSP.");

        if (method == ChargeMethod.PixAutomatic && string.IsNullOrWhiteSpace(pspRecurrenceId))
            throw new DomainException("Cobrança do Pix Automático exige uma recorrência (mandato) aprovada.");

        return new Charge(
            ChargeId.New(), tenantId, invoiceId, subscriptionId, customerId, attempt, method, amount, dueDate,
            method == ChargeMethod.PixAutomatic ? pspRecurrenceId : null, now);
    }

    /// <summary>Até quando o QR Code do Pix pode ser pago.</summary>
    public DateTimeOffset PixExpiresAt() =>
        new(DueDate.AddDays(PixValidityDaysAfterDue).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    // ---------- Envio ao PSP ----------

    public void MarkSubmitted(string? pixCopyPaste, DateTimeOffset now)
    {
        if (Status != ChargeStatus.Pending)
            return;   // o webhook (ou outra réplica) já levou a cobrança adiante

        TransitionTo(ChargeStatus.AwaitingPayment, now);
        PixCopyPaste = pixCopyPaste;
        ResetPspOperation();
        Raise(new ChargeAwaitingPayment(Id, now));
    }

    /// <summary>
    /// A operação pendente com o PSP falhou. Transitória: tenta de novo no próximo ciclo do job.
    /// Permanente (ou tentativas esgotadas): desiste da operação.
    /// </summary>
    public void RegisterPspFailure(string error, bool permanent, DateTimeOffset now)
    {
        LastError = Truncate(error);
        PspAttempts++;
        UpdatedAt = now;

        if (!permanent && PspAttempts < MaxPspAttempts)
        {
            NextPspAttemptAt = now + Backoff(PspAttempts);
            return;
        }

        NextPspAttemptAt = null;

        switch (Status)
        {
            case ChargeStatus.Pending:
                Fail($"Recusada pelo PSP: {LastError}", now);
                break;
            case ChargeStatus.CancellationRequested:
                // Não conseguimos cancelar: a cobrança continua pagável (e o estorno cobre o resto).
                TransitionTo(ChargeStatus.AwaitingPayment, now);
                break;
            case ChargeStatus.RefundRequested:
                TransitionTo(ChargeStatus.RefundFailed, now);
                break;
        }
    }

    // ---------- Resultado do pagamento (webhooks e conciliação) ----------

    public void Settle(string paymentReference, DateTimeOffset settledAt, DateTimeOffset now)
    {
        var reference = Guard.Length(
            Guard.NotNullOrWhiteSpace(paymentReference, "Referência do pagamento"), 1, ReferenceMaxLength, "Referência do pagamento");

        if (PaymentReference is not null)
        {
            // Já liquidada. Mesma referência: o mesmo aviso de novo. Outra: dado inconsistente.
            if (PaymentReference == reference)
                return;

            throw new DomainException(
                $"A cobrança {Txid} já foi liquidada por {PaymentReference}; recebida outra liquidação: {reference}.");
        }

        var previous = Status;
        TransitionTo(ChargeStatus.Settled, now);
        PaymentReference = reference;
        SettledAt = settledAt;
        Raise(new ChargeSettled(Id, reference, settledAt, previous, now));
    }

    public void Fail(string reason, DateTimeOffset now)
    {
        // Liquidada, cancelada, expirada ou já falhada: um "falhou" atrasado não muda nada.
        if (Status is not (ChargeStatus.Pending or ChargeStatus.AwaitingPayment or ChargeStatus.CancellationRequested))
            return;

        TransitionTo(ChargeStatus.Failed, now);
        FailureReason = Truncate(reason);
        Raise(new ChargeFailed(Id, FailureReason, now));
    }

    public void Expire(DateTimeOffset now)
    {
        if (Status != ChargeStatus.AwaitingPayment)
            return;

        TransitionTo(ChargeStatus.Expired, now);
        FailureReason = "expired";
        Raise(new ChargeFailed(Id, "expired", now));
    }

    // ---------- Cancelamento ----------

    public void RequestCancellation(DateTimeOffset now)
    {
        switch (Status)
        {
            case ChargeStatus.Pending:
                // Nunca foi ao PSP: cancela aqui mesmo.
                TransitionTo(ChargeStatus.Canceled, now);
                Raise(new ChargeCanceled(Id, now));
                break;
            case ChargeStatus.AwaitingPayment:
                TransitionTo(ChargeStatus.CancellationRequested, now);
                ResetPspOperation();
                break;

            // Os outros: já terminou (paga, falhou, expirou, cancelada) ou o cancelamento já foi pedido.
        }
    }

    public void ConfirmCancellation(DateTimeOffset now)
    {
        if (Status != ChargeStatus.CancellationRequested)
            return;

        TransitionTo(ChargeStatus.Canceled, now);
        Raise(new ChargeCanceled(Id, now));
    }

    /// <summary>O PSP não cancelou porque a cobrança já foi paga: o aviso do pagamento está a caminho.</summary>
    public void RejectCancellation(DateTimeOffset now)
    {
        if (Status == ChargeStatus.CancellationRequested)
            TransitionTo(ChargeStatus.AwaitingPayment, now);
    }

    // ---------- Estorno ----------

    public void RequestRefund(string paymentReference, string reason, DateTimeOffset now)
    {
        if (Status is ChargeStatus.RefundRequested or ChargeStatus.RefundInProgress or ChargeStatus.Refunded)
            return;   // o mesmo pedido de estorno chegando de novo

        if (Status != ChargeStatus.Settled)
            throw new DomainException($"Só uma cobrança liquidada pode ser estornada (status atual: {Status}).");

        if (paymentReference != PaymentReference)
            throw new DomainException(
                $"O estorno pedido é do pagamento {paymentReference}, mas esta cobrança foi paga por {PaymentReference}.");

        TransitionTo(ChargeStatus.RefundRequested, now);
        RefundId = "DV" + Id.Value.ToString("N");
        RefundReason = Truncate(Guard.NotNullOrWhiteSpace(reason, "Motivo do estorno"));
        ResetPspOperation();
    }

    public void MarkRefundSubmitted(DateTimeOffset now)
    {
        if (Status == ChargeStatus.RefundRequested)
            TransitionTo(ChargeStatus.RefundInProgress, now);
    }

    public void CompleteRefund(DateTimeOffset now)
    {
        if (Status is not (ChargeStatus.RefundRequested or ChargeStatus.RefundInProgress))
            return;

        TransitionTo(ChargeStatus.Refunded, now);
        Raise(new ChargeRefunded(Id, now));
    }

    private void TransitionTo(ChargeStatus next, DateTimeOffset now)
    {
        if (!AllowedTransitions[Status].Contains(next))
            throw new InvalidChargeTransitionException(Status, next);

        Status = next;
        UpdatedAt = now;
    }

    private void ResetPspOperation()
    {
        PspAttempts = 0;
        LastError = null;
        NextPspAttemptAt = null;
    }

    /// <summary>2, 4, 8, 16... segundos, até 5 minutos.</summary>
    private static TimeSpan Backoff(int attempts) => TimeSpan.FromSeconds(Math.Min(300, Math.Pow(2, attempts)));

    private static string Truncate(string value) =>
        value.Length <= ErrorMaxLength ? value : value[..ErrorMaxLength];
}