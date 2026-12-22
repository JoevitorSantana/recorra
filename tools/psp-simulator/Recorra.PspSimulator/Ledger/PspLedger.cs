using System.Collections.Concurrent;

namespace Recorra.PspSimulator.Ledger;

public enum SimChargeKind
{
    Immediate,
    Recurring,
}

public sealed class SimCharge
{
    public required string Txid { get; init; }

    public required SimChargeKind Kind { get; init; }

    public required decimal Amount { get; init; }

    /// <summary>Resumo do pedido original: o mesmo txid com outro conteúdo é conflito.</summary>
    public required string Fingerprint { get; init; }

    public string? RecurrenceId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>ATIVA, CONCLUIDA, REMOVIDA_PELO_USUARIO_RECEBEDOR, EXPIRADA, NAO_REALIZADA.</summary>
    public string Status { get; set; } = "ATIVA";

    public string? EndToEndId { get; set; }

    public DateTimeOffset? PaidAt { get; set; }
}

public sealed class SimRecurrence
{
    public required string Id { get; init; }

    public required string Fingerprint { get; init; }

    public required string PayerName { get; init; }

    public required string PayerDocument { get; init; }

    public required decimal MaxAmount { get; init; }

    /// <summary>CRIADA, APROVADA, REJEITADA, CANCELADA.</summary>
    public string Status { get; set; } = "CRIADA";
}

public sealed class SimRefund
{
    public required string Id { get; init; }

    public required string EndToEndId { get; init; }

    public required decimal Amount { get; init; }

    /// <summary>EM_PROCESSAMENTO, DEVOLVIDO.</summary>
    public string Status { get; set; } = "EM_PROCESSAMENTO";
}

/// <summary>O "banco de dados" do simulador. Some quando o processo reinicia, e tudo bem.</summary>
public sealed class PspLedger
{
    public ConcurrentDictionary<string, SimCharge> Charges { get; } = new(StringComparer.Ordinal);

    public ConcurrentDictionary<string, SimRecurrence> Recurrences { get; } = new(StringComparer.Ordinal);

    public ConcurrentDictionary<string, SimRefund> Refunds { get; } = new(StringComparer.Ordinal);

    public SimCharge? FindByEndToEndId(string endToEndId) =>
        Charges.Values.FirstOrDefault(charge => charge.EndToEndId == endToEndId);
}