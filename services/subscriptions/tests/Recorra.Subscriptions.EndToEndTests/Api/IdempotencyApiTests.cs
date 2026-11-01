using System.Net;
using System.Net.Http.Json;
using Recorra.Subscriptions.Application.Customers;
using Recorra.Subscriptions.EndToEndTests.Infrastructure;

namespace Recorra.Subscriptions.EndToEndTests.Api;

[Collection(nameof(ApiCollection))]
public class IdempotencyApiTests(RecorraApiFactory factory) : ApiTestBase(factory)
{
    private const string IdempotencyHeader = "Idempotency-Key";

    [Fact(DisplayName = nameof(DuplicateDocument_WithoutKey_ShouldReturn409))]
    [Trait("EndToEnd", "Customers")]
    public async Task DuplicateDocument_WithoutKey_ShouldReturn409()
    {
        var body = NewCustomerBody("529.982.247-25");
        (await Client.PostAsJsonAsync("/v1/customers", body, Json)).StatusCode.ShouldBe(HttpStatusCode.Created);

        var duplicate = await Client.PostAsJsonAsync("/v1/customers", body, Json);

        duplicate.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadProblemAsync(duplicate)).GetProperty("code").GetString().ShouldBe("customer_document_conflict");
    }

    [Fact(DisplayName = nameof(SameKeyAndBody_ShouldReplayOriginalResponse))]
    [Trait("EndToEnd", "Idempotency")]
    public async Task SameKeyAndBody_ShouldReplayOriginalResponse()
    {
        var key = Guid.NewGuid().ToString();
        var body = NewCustomerBody();

        var first = await PostCustomerAsync(body, key);
        var second = await PostCustomerAsync(body, key);

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.Headers.TryGetValues("Idempotent-Replayed", out var replayed).ShouldBeTrue();
        replayed!.Single().ShouldBe("true");
        second.Headers.Location.ShouldBe(first.Headers.Location);

        var firstCustomer = await first.Content.ReadFromJsonAsync<CustomerResponse>(Json);
        var secondCustomer = await second.Content.ReadFromJsonAsync<CustomerResponse>(Json);
        secondCustomer!.Id.ShouldBe(firstCustomer!.Id);   // NÃO criou um segundo cliente
    }

    [Fact(DisplayName = nameof(SameKeyDifferentBody_ShouldReturn422))]
    [Trait("EndToEnd", "Idempotency")]
    public async Task SameKeyDifferentBody_ShouldReturn422()
    {
        var key = Guid.NewGuid().ToString();
        await PostCustomerAsync(NewCustomerBody(), key);

        var reused = await PostCustomerAsync(NewCustomerBody(), key);

        reused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadProblemAsync(reused)).GetProperty("code").GetString().ShouldBe("idempotency_key_reused");
    }

    [Fact(DisplayName = nameof(SameKeyInParallel_ShouldCreateExactlyOneCustomer))]
    [Trait("EndToEnd", "Idempotency")]
    public async Task SameKeyInParallel_ShouldCreateExactlyOneCustomer()
    {
        var key = Guid.NewGuid().ToString();
        var body = NewCustomerBody();

        // 5 tentativas simultâneas com a mesma chave.
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => PostCustomerAsync(body, key)));

        // Cada uma recebe 201 (a original ou o replay) ou 409 (ainda em processamento)...
        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created || r.StatusCode == HttpStatusCode.Conflict);

        // ...mas todas as que receberam 201 apontam para o MESMO cliente.
        var createdIds = new HashSet<Guid>();
        foreach (var response in responses.Where(r => r.StatusCode == HttpStatusCode.Created))
            createdIds.Add((await response.Content.ReadFromJsonAsync<CustomerResponse>(Json))!.Id);

        createdIds.Count.ShouldBe(1);
    }

    private Task<HttpResponseMessage> PostCustomerAsync(object body, string idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/customers")
        {
            Content = JsonContent.Create(body, options: Json),
        };
        request.Headers.Add(IdempotencyHeader, idempotencyKey);

        return Client.SendAsync(request);
    }
}