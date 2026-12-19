namespace Recorra.Billing.Worker.Time;

/// <summary>O relógio do sistema adiantado (ou atrasado) em um intervalo fixo.</summary>
internal sealed class OffsetTimeProvider(TimeSpan offset) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => TimeProvider.System.GetUtcNow() + offset;
}

internal static class BusinessClockExtensions
{
    /// <summary>
    /// Registra o relógio. 'Clock:OffsetDays' desloca o tempo de negócio, para simular vencimentos
    /// e réguas. Proibido fora de Development: em produção, isso faturaria no dia errado.
    /// </summary>
    public static IServiceCollection AddBusinessClock(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var offsetDays = configuration.GetValue("Clock:OffsetDays", 0);

        if (offsetDays != 0 && !environment.IsDevelopment())
            throw new InvalidOperationException("Clock:OffsetDays só pode ser usado em desenvolvimento.");

        services.AddSingleton(offsetDays == 0 ? TimeProvider.System : new OffsetTimeProvider(TimeSpan.FromDays(offsetDays)));
        return services;
    }
}