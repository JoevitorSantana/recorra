namespace Recorra.PspSimulator;

public sealed class SimulatorOptions
{
    public const string SectionName = "Simulator";

    /// <summary>Token que o Payments manda no Authorization. Num PSP real: OAuth2 com mTLS.</summary>
    public string ClientSecret { get; set; } = "psp-dev-client-secret";

    public string WebhookUrl { get; set; } = "http://localhost:5050/webhooks/psp";

    /// <summary>Segredo compartilhado para assinar os webhooks (HMAC-SHA256).</summary>
    public string WebhookSecret { get; set; } = "whsec-dev-troque-em-producao";

    public ChaosOptions Chaos { get; set; } = new();

    public PayerOptions Payer { get; set; } = new();
}

public sealed class ChaosOptions
{
    public int LatencyMinMs { get; set; }

    public int LatencyMaxMs { get; set; }

    /// <summary>Falha ANTES de processar: nada mudou no banco.</summary>
    public double ErrorRate { get; set; }

    /// <summary>Processa e DEPOIS responde 500: mudou, mas o cliente não sabe.</summary>
    public double ErrorAfterProcessingRate { get; set; }

    public double WebhookDuplicateRate { get; set; }

    public double WebhookDropRate { get; set; }

    /// <summary>Atraso aleatório extra em cada webhook: embaralha a ordem de chegada.</summary>
    public int WebhookMaxJitterMs { get; set; }
}

/// <summary>O comportamento do "pagador" simulado.</summary>
public sealed class PayerOptions
{
    public double AutoPayRate { get; set; } = 0.8;

    public int ActionDelayMinMs { get; set; } = 2000;

    public int ActionDelayMaxMs { get; set; } = 8000;

    public double MandateRejectionRate { get; set; } = 0.1;

    public double AutomaticChargeFailureRate { get; set; } = 0.2;
}