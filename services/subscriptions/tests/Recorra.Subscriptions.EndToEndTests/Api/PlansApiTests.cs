using System.Net;
using System.Net.Http.Json;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.EndToEndTests.Infrastructure;

namespace Recorra.Subscriptions.EndToEndTests.Api;

[Collection(nameof(ApiCollection))]
public class PlansApiTests(RecorraApiFactory factory) : ApiTestBase(factory)
{
    [Fact(DisplayName = nameof(Create_ShouldReturn201WithLocationAndEnumAsText))]
    [Trait("EndToEnd", "Plans")]
    public async Task Create_ShouldReturn201WithLocationAndEnumAsText()
    {
        var response = await Client.PostAsJsonAsync(
            "/v1/plans",
            new { name = "Plano Ouro", price = 149.90m, currency = "BRL", cycle = "Monthly", trialDays = 7 },
            Json);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        response.Headers.Location.ShouldNotBeNull();
        (await response.Content.ReadAsStringAsync()).ShouldContain("\"cycle\":\"Monthly\"");

        var created = await response.Content.ReadFromJsonAsync<PlanResponse>(Json);
        var fetched = await Client.GetFromJsonAsync<PlanResponse>(response.Headers.Location, Json);

        fetched!.Id.ShouldBe(created!.Id);
        fetched.Name.ShouldBe("Plano Ouro");
        fetched.Price.ShouldBe(149.90m);
        fetched.Cycle.ShouldBe(BillingCycle.Monthly);

        // CreatedAt: o .NET tem precisão de 100 ns e o Postgres de 1 µs. Comparar com tolerância.
        (fetched.CreatedAt - created.CreatedAt).Duration().ShouldBeLessThan(TimeSpan.FromMilliseconds(1));
    }

    [Fact(DisplayName = nameof(Create_Invalid_ShouldReturn400WithEveryFieldError))]
    [Trait("EndToEnd", "Plans")]
    public async Task Create_Invalid_ShouldReturn400WithEveryFieldError()
    {
        var response = await Client.PostAsJsonAsync(
            "/v1/plans",
            new { name = "", price = 0m, currency = "BRL", cycle = "Monthly", trialDays = 0 },
            Json);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await ReadProblemAsync(response);
        problem.GetProperty("code").GetString().ShouldBe("validation_failed");

        var errors = problem.GetProperty("errors");
        errors.TryGetProperty("name", out _).ShouldBeTrue();
        errors.TryGetProperty("price", out _).ShouldBeTrue();
    }

    [Fact(DisplayName = nameof(Create_UnknownEnum_ShouldReturn400InvalidRequest))]
    [Trait("EndToEnd", "Plans")]
    public async Task Create_UnknownEnum_ShouldReturn400InvalidRequest()
    {
        var response = await Client.PostAsJsonAsync(
            "/v1/plans",
            new { name = "Plano", price = 10m, currency = "BRL", cycle = "Weekly", trialDays = 0 },
            Json);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadProblemAsync(response)).GetProperty("code").GetString().ShouldBe("invalid_request");
    }

    [Fact(DisplayName = nameof(Request_WithoutTenant_ShouldReturn401))]
    [Trait("EndToEnd", "Plans")]
    public async Task Request_WithoutTenant_ShouldReturn401()
    {
        using var anonymous = Factory.CreateClient();

        var response = await anonymous.GetAsync($"/v1/plans/{Guid.NewGuid()}");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ReadProblemAsync(response)).GetProperty("code").GetString().ShouldBe("tenant_required");
    }

    [Fact(DisplayName = nameof(Get_FromAnotherTenant_ShouldReturn404))]
    [Trait("EndToEnd", "Plans")]
    public async Task Get_FromAnotherTenant_ShouldReturn404()
    {
        var plan = await CreatePlanAsync();
        using var otherTenant = Factory.CreateTenantClient();

        var response = await otherTenant.GetAsync($"/v1/plans/{plan.Id}");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ReadProblemAsync(response)).GetProperty("code").GetString().ShouldBe("plan_not_found");
    }

    [Fact(DisplayName = nameof(HealthReady_ShouldReturn200))]
    [Trait("EndToEnd", "Health")]
    public async Task HealthReady_ShouldReturn200()
    {
        using var anonymous = Factory.CreateClient();

        var response = await anonymous.GetAsync("/health/ready");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}