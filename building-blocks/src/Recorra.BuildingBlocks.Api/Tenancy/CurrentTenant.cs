using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.BuildingBlocks.Api.Tenancy;

/// <summary>O tenant (merchant) da requisição atual.</summary>
public interface ICurrentTenant
{
    TenantId TenantId { get; }
}

/// <summary>Preenchido uma vez por requisição pelo TenantResolutionMiddleware.</summary>
public sealed class CurrentTenant : ICurrentTenant
{
    private TenantId? _tenantId;

    public TenantId TenantId =>
        _tenantId ?? throw new InvalidOperationException("O tenant não foi resolvido para esta requisição.");

    public void Set(TenantId tenantId) => _tenantId = tenantId;
}

/// <summary>PROVISÓRIO (até a Parte 10): identifica o tenant pelo cabeçalho X-Tenant-Id.</summary>
public sealed class TenantResolutionMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Tenant-Id";

    public async Task InvokeAsync(HttpContext context, CurrentTenant currentTenant)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(currentTenant);

        var header = context.Request.Headers[HeaderName].ToString();

        if (!Guid.TryParse(header, out var tenantGuid) || tenantGuid == Guid.Empty)
        {
            await Results.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "Tenant não identificado",
                    detail: $"Informe o cabeçalho {HeaderName} com um identificador válido.",
                    extensions: new Dictionary<string, object?> { ["code"] = "tenant_required" })
                .ExecuteAsync(context);
            return;
        }

        currentTenant.Set(new TenantId(tenantGuid));
        await next(context);
    }
}

public static class TenancyServiceCollectionExtensions
{
    public static IServiceCollection AddTenancy(this IServiceCollection services)
    {
        services.AddScoped<CurrentTenant>();
        services.AddScoped<ICurrentTenant>(provider => provider.GetRequiredService<CurrentTenant>());
        return services;
    }
}