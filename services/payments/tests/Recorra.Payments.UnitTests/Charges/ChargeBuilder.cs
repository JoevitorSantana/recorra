using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Payments.Domain.Charges;
using Recorra.Payments.Domain.Common;
using static Recorra.Payments.UnitTests.TestClock;

namespace Recorra.Payments.UnitTests.Charges;

internal sealed class ChargeBuilder
{
    public const string FirstPayment = "E9999999920261126120000000001";

    private ChargeStatus _status = ChargeStatus.Pending;
    private ChargeMethod _method = ChargeMethod.Pix;

    public ChargeBuilder InStatus(ChargeStatus status)
    {
        _status = status;
        return this;
    }

    public ChargeBuilder WithMethod(ChargeMethod method)
    {
        _method = method;
        return this;
    }

    public Charge Build()
    {
        var charge = Charge.Create(
            TenantId.New(),
            new InvoiceId(Guid.CreateVersion7()),
            new SubscriptionId(Guid.CreateVersion7()),
            new CustomerId(Guid.CreateVersion7()),
            attempt: 1,
            _method,
            Money.Of(149.90m),
            Date("2026-12-01"),
            _method == ChargeMethod.PixAutomatic ? "RN0192f8a0000070008000000000000001" : null,
            Now);

        // Só métodos de negócio, como nos outros builders.
        switch (_status)
        {
            case ChargeStatus.Pending:
                break;
            case ChargeStatus.AwaitingPayment:
                charge.MarkSubmitted("pix-copia-e-cola", Now);
                break;
            case ChargeStatus.Settled:
                charge.MarkSubmitted("pix-copia-e-cola", Now);
                charge.Settle(FirstPayment, Now, Now);
                break;
            case ChargeStatus.Failed:
                charge.MarkSubmitted("pix-copia-e-cola", Now);
                charge.Fail("SALDO_INSUFICIENTE", Now);
                break;
            case ChargeStatus.Expired:
                charge.MarkSubmitted("pix-copia-e-cola", Now);
                charge.Expire(Now);
                break;
            case ChargeStatus.CancellationRequested:
                charge.MarkSubmitted("pix-copia-e-cola", Now);
                charge.RequestCancellation(Now);
                break;
            case ChargeStatus.Canceled:
                charge.RequestCancellation(Now);
                break;
            case ChargeStatus.RefundRequested:
                charge.MarkSubmitted("pix-copia-e-cola", Now);
                charge.Settle(FirstPayment, Now, Now);
                charge.RequestRefund(FirstPayment, "duplicate_payment", Now);
                break;
            default:
                throw new InvalidOperationException($"Status não suportado pelo builder: {_status}.");
        }

        charge.ClearDomainEvents();
        return charge;
    }
}