using Microsoft.Extensions.Options;
using Recorra.Billing.Application.Dunning.AdvanceDunning;
using Recorra.Billing.Application.Invoices.MarkOverdueInvoices;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Time;
using Recorra.BuildingBlocks.Infrastructure.Locking;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Worker.Jobs;

/// <summary>
/// Vencimento de faturas e passos da régua. Um pod por vez (lock de EFICIÊNCIA no Redis):
/// se dois rodarem juntos por causa de uma falha do lock, SKIP LOCKED e xmin mantêm tudo correto.
/// </summary>
internal sealed class DunningJob(
    TransactionalCommandRunner<BillingDbContext> runner,
    IDistributedLock distributedLock,
    TimeProvider timeProvider,
    IOptions<BillingJobsOptions> options,
    ILogger<DunningJob> logger) : BackgroundService
{
    public const string LockResource = "billing:dunning-job";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Falha no job da régua de cobrança");
            }

            await Task.Delay(options.Value.DunningInterval, timeProvider, stoppingToken);
        }
    }

    /// <summary>Uma rodada. Interno para os testes de integração.</summary>
    internal async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        var leaseDuration = options.Value.DunningLease;

        await using var lease = await distributedLock.TryAcquireAsync(LockResource, leaseDuration, stoppingToken);
        if (lease is null)
        {
            logger.LogDebug("Outra réplica está rodando a régua; nada a fazer nesta rodada");
            return;
        }

        // Trabalha só enquanto o lease vale, com margem. O que sobrar fica para a próxima rodada:
        // cada lote é uma transação completa, então parar no meio é seguro.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        budget.CancelAfter(leaseDuration * 0.8);

        var businessDate = timeProvider.GetBusinessToday();
        var batchSize = options.Value.BatchSize;

        try
        {
            var overdue = await DrainAsync(new MarkOverdueInvoicesCommand(businessDate, batchSize), budget.Token);
            var advanced = await DrainAsync(new AdvanceDunningCommand(businessDate, batchSize), budget.Token);

            if (overdue > 0 || advanced > 0)
                logger.LogInformation("Régua: {Overdue} faturas vencidas, {Advanced} passos executados", overdue, advanced);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning("Tempo do lease esgotado; o restante da régua fica para a próxima rodada");
        }
    }

    /// <summary>Lote após lote, em sequência, até a fila esvaziar.</summary>
    private async Task<int> DrainAsync(ICommand<int> command, CancellationToken cancellationToken)
    {
        var total = 0;

        while (true)
        {
            var result = await runner.SendAsync(command, cancellationToken);

            if (result.IsFailure)
            {
                logger.LogWarning("Lote da régua recusado: {Code} {Message}", result.Error.Code, result.Error.Message);
                return total;
            }

            total += result.Value;
            if (result.Value == 0)
                return total;
        }
    }
}