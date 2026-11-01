using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Api.Tenancy;

/// <summary>
/// PROVISÓRIO (até a Parte 10): identifica o tenant pelo cabeçalho X-Tenant-Id.
/// </summary>
internal sealed class TenantResolutionMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Tenant-Id";

    public async Task InvokeAsync(HttpContext context, CurrentTenant currentTenant)
    {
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

internal static class TenancyServiceCollectionExtensions
{
    public static IServiceCollection AddTenancy(this IServiceCollection services)
    {
        services.AddScoped<CurrentTenant>();
        services.AddScoped<ICurrentTenant>(provider => provider.GetRequiredService<CurrentTenant>());
        return services;
    }
}