using Microsoft.Extensions.Options;
using Recorra.Billing.Application.Invoices.IssueDueInvoices;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Application.Concurrency;
using Recorra.BuildingBlocks.Application.Time;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Worker.Jobs;

/// <summary>
/// Varre as agendas vencidas e emite as faturas. Roda em TODAS as réplicas:
/// o SKIP LOCKED divide o trabalho entre elas, sem coordenação.
/// </summary>
internal sealed class InvoiceIssuingJob(
    TransactionalCommandRunner<BillingDbContext> runner,
    TimeProvider timeProvider,
    IOptions<BillingJobsOptions> options,
    ILogger<InvoiceIssuingJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processed = await RunOnceAsync(stoppingToken);
                if (processed > 0)
                    logger.LogInformation("Faturamento: {Processed} agendas processadas", processed);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // O lote que falhou foi desfeito por inteiro (transação). Tenta de novo no próximo ciclo.
                logger.LogError(exception, "Falha no job de faturamento");
            }

            await Task.Delay(options.Value.IssuingInterval, timeProvider, stoppingToken);
        }
    }

    /// <summary>Esvazia a fila de hoje. Interno para os testes de integração chamarem.</summary>
    internal Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        // A data de negócio é fixada no início da rodada: um lote que cruze a meia-noite
        // não muda de critério no meio do caminho.
        var businessDate = timeProvider.GetBusinessToday();

        return ParallelDrain.RunAsync(
            token => IssueBatchAsync(businessDate, token),
            options.Value.IssuingParallelism,
            cancellationToken);
    }

    private async Task<int> IssueBatchAsync(DateOnly businessDate, CancellationToken cancellationToken)
    {
        var result = await runner.SendAsync(
            new IssueDueInvoicesCommand(businessDate, options.Value.BatchSize), cancellationToken);

        if (result.IsFailure)
        {
            // Ex.: conflito de concorrência (alguém alterou uma agenda do lote ao mesmo tempo).
            // O lote foi desfeito; devolver 0 encerra esta rodada, e a próxima tenta de novo.
            logger.LogWarning("Lote de faturamento recusado: {Code} {Message}", result.Error.Code, result.Error.Message);
            return 0;
        }

        return result.Value;
    }
}