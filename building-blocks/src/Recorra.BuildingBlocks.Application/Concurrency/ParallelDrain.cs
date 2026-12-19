namespace Recorra.BuildingBlocks.Application.Concurrency;

public static class ParallelDrain
{
    /// <summary>
    /// Executa <paramref name="batch"/> repetidamente, com no máximo <paramref name="maxParallelism"/>
    /// execuções simultâneas, até um lote devolver 0 (não há mais trabalho) ou falhar.
    /// Devolve a soma do que os lotes processaram.
    /// </summary>
    public static async Task<int> RunAsync(
        Func<CancellationToken, Task<int>> batch, int maxParallelism, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxParallelism, 1);

        using var gate = new SemaphoreSlim(maxParallelism, maxParallelism);
        var inFlight = new List<Task>();
        var total = 0;
        var drained = 0;   // 0 = pode haver trabalho; 1 = um lote voltou vazio ou falhou

        try
        {
            while (Volatile.Read(ref drained) == 0)
            {
                // Espera uma vaga: com 'maxParallelism' lotes rodando, fica parado aqui.
                await gate.WaitAsync(cancellationToken);

                if (Volatile.Read(ref drained) == 1)
                {
                    gate.Release();
                    break;
                }

                inFlight.Add(RunBatchAsync());

                // Esquece os que terminaram bem. Os que falharam ficam, para a exceção não se perder.
                inFlight.RemoveAll(task => task.IsCompletedSuccessfully);
            }
        }
        finally
        {
            // Nunca sai (nem por cancelamento) com lotes em voo: eles ainda vão chamar
            // gate.Release(), e o 'using' vai descartar o semáforo. Espera todos, sem lançar aqui.
            await Task.WhenAll(inFlight).ContinueWith(
                static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        // Propaga a falha de um lote, se houve.
        await Task.WhenAll(inFlight);
        return total;

        async Task RunBatchAsync()
        {
            try
            {
                var processed = await batch(cancellationToken);
                Interlocked.Add(ref total, processed);

                if (processed == 0)
                    Interlocked.Exchange(ref drained, 1);
            }
            catch
            {
                Interlocked.Exchange(ref drained, 1);
                throw;
            }
            finally
            {
                gate.Release();
            }
        }
    }
}