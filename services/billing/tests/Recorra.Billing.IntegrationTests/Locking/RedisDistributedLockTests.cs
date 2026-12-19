using Recorra.Billing.IntegrationTests.Infrastructure;

namespace Recorra.Billing.IntegrationTests.Locking;

public sealed class RedisDistributedLockTests(BillingFixture fixture) : BillingTestBase(fixture)
{
    [Fact(DisplayName = nameof(TryAcquire_WhenHeld_ShouldFailForOthers))]
    [Trait("Integration", "Lock")]
    public async Task TryAcquire_WhenHeld_ShouldFailForOthers()
    {
        var resource = NewResource();

        await using var first = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);
        var second = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);

        first.ShouldNotBeNull();
        second.ShouldBeNull();
    }

    [Fact(DisplayName = nameof(Release_ShouldAllowTheNextOwner))]
    [Trait("Integration", "Lock")]
    public async Task Release_ShouldAllowTheNextOwner()
    {
        var resource = NewResource();

        var first = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);
        await first!.DisposeAsync();

        await using var second = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);
        second.ShouldNotBeNull();
    }

    [Fact(DisplayName = nameof(ExpiredOwner_CannotRenewOrReleaseTheNewOwnersLock))]
    [Trait("Integration", "Lock")]
    public async Task ExpiredOwner_CannotRenewOrReleaseTheNewOwnersLock()
    {
        var resource = NewResource();

        // A pega o lock por 300 ms e "pausa" (GC, rede) por mais tempo que isso.
        var ownerA = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromMilliseconds(300), CancellationToken.None);
        await Task.Delay(TimeSpan.FromMilliseconds(700));

        // B entra, porque o lease de A expirou.
        await using var ownerB = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);
        ownerB.ShouldNotBeNull();

        // A acorda: não consegue renovar, e o Dispose dele NÃO apaga o lock de B (o token é diferente).
        (await ownerA!.RenewAsync(TimeSpan.FromSeconds(30), CancellationToken.None)).ShouldBeFalse();
        await ownerA.DisposeAsync();

        var ownerC = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);
        ownerC.ShouldBeNull();
    }

    [Fact(DisplayName = nameof(Renew_WhileHeld_ShouldExtendTheLease))]
    [Trait("Integration", "Lock")]
    public async Task Renew_WhileHeld_ShouldExtendTheLease()
    {
        var resource = NewResource();

        await using var owner = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromMilliseconds(300), CancellationToken.None);
        (await owner!.RenewAsync(TimeSpan.FromSeconds(30), CancellationToken.None)).ShouldBeTrue();
        await Task.Delay(TimeSpan.FromMilliseconds(700));

        var other = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);
        other.ShouldBeNull();
    }

    private static string NewResource() => $"tests:{Guid.NewGuid():N}";
}