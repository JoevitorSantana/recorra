namespace Recorra.Payments.Domain.Mandates;

public enum MandateStatus
{
    Pending = 1,

    /// <summary>Enviado ao PSP; o pagador ainda não respondeu.</summary>
    AwaitingApproval = 2,

    Active = 3,

    Rejected = 4,

    Canceled = 5,
}