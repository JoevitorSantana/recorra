using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bogus;
using Bogus.Extensions.Brazil;
using Recorra.Subscriptions.Application.Customers;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Application.Subscriptions;

namespace Recorra.Subscriptions.EndToEndTests.Infrastructure;

public abstract class ApiTestBase(RecorraApiFactory factory)
{
    /// <summary>Mesmas opções da API: camelCase e enums como texto.</summary>
    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    protected RecorraApiFactory Factory { get; } = factory;

    /// <summary>Cliente HTTP de um tenant exclusivo deste teste.</summary>
    protected HttpClient Client { get; } = factory.CreateTenantClient();

    protected async Task<PlanResponse> CreatePlanAsync(string name = "Plano Ouro", int trialDays = 0)
    {
        var response = await Client.PostAsJsonAsync(
            "/v1/plans",
            new { name, price = 149.90m, currency = "BRL", cycle = "Monthly", trialDays },
            Json);

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PlanResponse>(Json))!;
    }

    protected async Task<CustomerResponse> CreateCustomerAsync(string? document = null)
    {
        var response = await Client.PostAsJsonAsync("/v1/customers", NewCustomerBody(document), Json);

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CustomerResponse>(Json))!;
    }

    protected async Task<SubscriptionResponse> CreateSubscriptionAsync(Guid customerId, Guid planId)
    {
        var response = await Client.PostAsJsonAsync("/v1/subscriptions", new { customerId, planId }, Json);

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SubscriptionResponse>(Json))!;
    }

    protected static object NewCustomerBody(string? document = null)
    {
        var faker = new Faker("pt_BR");
        return new
        {
            name = faker.Person.FullName,
            document = document ?? faker.Person.Cpf(),
            email = faker.Internet.Email(provider: "exemplo.com"),
        };
    }

    /// <summary>Lê um ProblemDetails como JSON livre (para acessar 'code' e 'errors').</summary>
    protected static async Task<JsonElement> ReadProblemAsync(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }
}