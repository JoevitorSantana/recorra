namespace Recorra.Billing.Worker.Jobs;

public sealed class BillingJobsOptions
{
    public const string SectionName = "BillingJobs";

    /// <summary>Agendas por lote (= por transação).</summary>
    public int BatchSize { get; set; } = 200;

    /// <summary>Lotes simultâneos por processo. Cada um usa uma conexão do pool.</summary>
    public int IssuingParallelism { get; set; } = 4;

    public TimeSpan IssuingInterval { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan DunningInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Validade do lock da régua no Redis (seção 6.6).</summary>
    public TimeSpan DunningLease { get; set; } = TimeSpan.FromMinutes(2);
}