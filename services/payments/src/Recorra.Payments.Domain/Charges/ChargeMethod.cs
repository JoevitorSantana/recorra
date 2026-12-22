namespace Recorra.Payments.Domain.Charges;

public enum ChargeMethod
{
    /// <summary>Cobrança Pix: o pagador lê o QR Code e paga.</summary>
    Pix = 1,

    /// <summary>Débito sobre uma recorrência (mandato) autorizada pelo pagador.</summary>
    PixAutomatic = 2,
}