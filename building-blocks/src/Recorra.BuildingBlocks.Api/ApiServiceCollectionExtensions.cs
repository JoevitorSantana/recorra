using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Recorra.BuildingBlocks.Api.ErrorHandling;
using Recorra.BuildingBlocks.Api.Tenancy;

namespace Recorra.BuildingBlocks.Api;

public static class ApiServiceCollectionExtensions
{
    /// <summary>Controllers, JSON, ProblemDetails, tratamento de exceções e tenant: o padrão de toda API do Recorra.</summary>
    public static IServiceCollection AddRecorraApi(this IServiceCollection services)
    {
        services
            .AddControllers(options =>
                options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true)
            .AddJsonOptions(options =>
                options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .ConfigureApiBehaviorOptions(options =>
                options.InvalidModelStateResponseFactory = InvalidModelStateFactory.Create);

        services.AddProblemDetails();
        services.AddExceptionHandler<GlobalExceptionHandler>();
        services.AddTenancy();

        return services;
    }
}