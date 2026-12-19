using Recorra.BuildingBlocks.Application.Concurrency;

namespace Recorra.BuildingBlocks.UnitTests.Concurrency;

public class ParallelDrainTests
{
    [Fact(DisplayName = nameof(RunAsync_ShouldProcessEverythingWithinTheParallelismLimit))]
    [Trait("BuildingBlocks", "Concurrency")]
    public async Task RunAsync_ShouldProcessEverythingWithinTheParallelismLimit()
    {
        var remaining = 40;
        var current = 0;
        var observedMax = 0;

        var total = await ParallelDrain.RunAsync(async cancellationToken =>
        {
            if (Interlocked.Decrement(ref remaining) < 0)
                return 0;   // fila vazia

            var now = Interlocked.Increment(ref current);
            InterlockedMax(ref observedMax, now);
            await Task.Delay(10, cancellationToken);   // "falando com o banco"
            Interlocked.Decrement(ref current);
            return 1;
        }, maxParallelism: 4, CancellationToken.None);

        total.ShouldBe(40);
        observedMax.ShouldBeLessThanOrEqualTo(4);
        observedMax.ShouldBeGreaterThan(1);   // houve paralelismo de verdade
    }

    [Fact(DisplayName = nameof(RunAsync_WithNoWork_ShouldReturnZero))]
    [Trait("BuildingBlocks", "Concurrency")]
    public async Task RunAsync_WithNoWork_ShouldReturnZero()
    {
        var total = await ParallelDrain.RunAsync(_ => Task.FromResult(0), maxParallelism: 4, CancellationToken.None);

        total.ShouldBe(0);
    }

    [Fact(DisplayName = nameof(RunAsync_WhenABatchFails_ShouldStopAndPropagate))]
    [Trait("BuildingBlocks", "Concurrency")]
    public async Task RunAsync_WhenABatchFails_ShouldStopAndPropagate()
    {
        var calls = 0;

        await Should.ThrowAsync<InvalidOperationException>(() => ParallelDrain.RunAsync(async cancellationToken =>
        {
            if (Interlocked.Increment(ref calls) == 3)
                throw new InvalidOperationException("Banco fora do ar");

            await Task.Delay(5, cancellationToken);
            return 1;
        }, maxParallelism: 2, CancellationToken.None));

        calls.ShouldBeLessThan(10);   // parou logo depois da falha, sem esvaziar uma fila "infinita"
    }

    [Fact(DisplayName = nameof(RunAsync_InvalidParallelism_ShouldThrow))]
    [Trait("BuildingBlocks", "Concurrency")]
    public async Task RunAsync_InvalidParallelism_ShouldThrow()
    {
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() =>
            ParallelDrain.RunAsync(_ => Task.FromResult(0), maxParallelism: 0, CancellationToken.None));
    }

    /// <summary>"max = Math.Max(max, value)" atômico: o laço de compare-and-swap clássico.</summary>
    private static void InterlockedMax(ref int target, int value)
    {
        int snapshot;
        do
        {
            snapshot = Volatile.Read(ref target);
            if (value <= snapshot)
                return;
        }
        while (Interlocked.CompareExchange(ref target, value, snapshot) != snapshot);
    }
}