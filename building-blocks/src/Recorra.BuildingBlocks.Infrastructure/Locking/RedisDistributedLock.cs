using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Recorra.BuildingBlocks.Infrastructure.Locking;

/// <summary>Lock distribuído com expiração. Use para EFICIÊNCIA; a correção vem do banco.</summary>
public interface IDistributedLock
{
    /// <summary>Tenta adquirir sem esperar. Devolve null se outro processo já tem o lock.</summary>
    Task<IDistributedLease?> TryAcquireAsync(string resource, TimeSpan duration, CancellationToken cancellationToken);
}

/// <summary>Posse temporária do lock. Liberada no Dispose.</summary>
public interface IDistributedLease : IAsyncDisposable
{
    string Resource { get; }

    /// <summary>Estende a validade. Devolve false se o lock já expirou e foi perdido.</summary>
    Task<bool> RenewAsync(TimeSpan duration, CancellationToken cancellationToken);
}

public sealed class RedisDistributedLock(IConnectionMultiplexer redis, ILogger<RedisDistributedLock> logger)
    : IDistributedLock
{
    private const string KeyPrefix = "recorra:lock:";

    private const string RenewScript = """
        if redis.call('get', KEYS[1]) == ARGV[1] then
          return redis.call('pexpire', KEYS[1], ARGV[2])
        end
        return 0
        """;

    private const string ReleaseScript = """
        if redis.call('get', KEYS[1]) == ARGV[1] then
          return redis.call('del', KEYS[1])
        end
        return 0
        """;

    public async Task<IDistributedLease?> TryAcquireAsync(
        string resource, TimeSpan duration, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        cancellationToken.ThrowIfCancellationRequested();

        var database = redis.GetDatabase();
        var key = new RedisKey(KeyPrefix + resource);
        var token = Guid.NewGuid().ToString("N");

        // SET key token NX PX duration: atômico; só um processo consegue.
        var acquired = await database.StringSetAsync(key, token, duration, When.NotExists);

        return acquired ? new RedisLease(database, key, resource, token, logger) : null;
    }

    private sealed class RedisLease(IDatabase database, RedisKey key, string resource, string token, ILogger logger)
        : IDistributedLease
    {
        public string Resource => resource;

        public async Task<bool> RenewAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = await database.ScriptEvaluateAsync(
                RenewScript, new RedisKey[] { key }, new RedisValue[] { token, (long)duration.TotalMilliseconds });

            return (long)result == 1;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await database.ScriptEvaluateAsync(ReleaseScript, new RedisKey[] { key }, new RedisValue[] { token });
            }
            catch (RedisException exception)
            {
                // Sem problema: o lock expira sozinho. Liberar antes é só cortesia.
                logger.LogWarning(exception, "Não foi possível liberar o lock {Resource}; ele vai expirar", resource);
            }
        }
    }
}

public static class DistributedLockServiceCollectionExtensions
{
    public static IServiceCollection AddRedisDistributedLock(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var configuration = ConfigurationOptions.Parse(connectionString);

        // Não derruba a aplicação na inicialização se o Redis ainda não estiver de pé:
        // a conexão é refeita em segundo plano.
        configuration.AbortOnConnectFail = false;

        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(configuration));
        services.AddSingleton<IDistributedLock, RedisDistributedLock>();
        return services;
    }
}