using System.Net;
using System.Net.Http.Json;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.Subscriptions.Application.Subscriptions;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.EndToEndTests.Infrastructure;

namespace Recorra.Subscriptions.EndToEndTests.Api;

[Collection(nameof(ApiCollection))]
public class SubscriptionsApiTests(RecorraApiFactory factory) : ApiTestBase(factory)
{
    [Fact(DisplayName = nameof(Lifecycle_CreateGetCancel_ShouldWork))]
    [Trait("EndToEnd", "Subscriptions")]
    public async Task Lifecycle_CreateGetCancel_ShouldWork()
    {
        var plan = await CreatePlanAsync(trialDays: 7);
        var customer = await CreateCustomerAsync();

        var subscription = await CreateSubscriptionAsync(customer.Id, plan.Id);
        subscription.Status.ShouldBe(SubscriptionStatus.Trialing);

        var cancel = await Client.PostAsJsonAsync(
            $"/v1/subscriptions/{subscription.Id}/cancel", new { reason = "Cliente pediu" }, Json);
        cancel.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var fetched = await Client.GetFromJsonAsync<SubscriptionResponse>($"/v1/subscriptions/{subscription.Id}", Json);
        fetched!.Status.ShouldBe(SubscriptionStatus.Canceled);

        // Cancelar de novo: idempotente, 204 de novo.
        var cancelAgain = await Client.PostAsJsonAsync(
            $"/v1/subscriptions/{subscription.Id}/cancel", new { reason = "De novo" }, Json);
        cancelAgain.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact(DisplayName = nameof(Create_WithInactivePlan_ShouldReturn422))]
    [Trait("EndToEnd", "Subscriptions")]
    public async Task Create_WithInactivePlan_ShouldReturn422()
    {
        var plan = await CreatePlanAsync();
        var customer = await CreateCustomerAsync();
        (await Client.PostAsync($"/v1/plans/{plan.Id}/deactivate", content: null))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var response = await Client.PostAsJsonAsync(
            "/v1/subscriptions", new { customerId = customer.Id, planId = plan.Id }, Json);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadProblemAsync(response)).GetProperty("code").GetString().ShouldBe("business_rule_violation");
    }

    [Fact(DisplayName = nameof(List_ShouldFilterByStatus))]
    [Trait("EndToEnd", "Subscriptions")]
    public async Task List_ShouldFilterByStatus()
    {
        var plan = await CreatePlanAsync();
        var first = await CreateSubscriptionAsync((await CreateCustomerAsync()).Id, plan.Id);
        await CreateSubscriptionAsync((await CreateCustomerAsync()).Id, plan.Id);
        await Client.PostAsJsonAsync($"/v1/subscriptions/{first.Id}/cancel", new { reason = "Teste" }, Json);

        var canceled = await Client.GetFromJsonAsync<PagedResult<SubscriptionSummary>>(
            "/v1/subscriptions?status=Canceled", Json);
        var all = await Client.GetFromJsonAsync<PagedResult<SubscriptionSummary>>("/v1/subscriptions", Json);

        canceled!.TotalItems.ShouldBe(1);
        canceled.Items.Single().Id.ShouldBe(first.Id);
        all!.TotalItems.ShouldBe(2);
    }

    [Fact(DisplayName = nameof(List_PageSizeAboveLimit_ShouldReturn400))]
    [Trait("EndToEnd", "Subscriptions")]
    public async Task List_PageSizeAboveLimit_ShouldReturn400()
    {
        var response = await Client.GetAsync($"/v1/subscriptions?pageSize={PageRequest.MaxPageSize + 1}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}