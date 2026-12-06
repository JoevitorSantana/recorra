using System.Text;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Recorra.BuildingBlocks.Infrastructure.Inbox;
using Recorra.BuildingBlocks.Infrastructure.Outbox;
using Recorra.BuildingBlocks.Messaging;
using Recorra.BuildingBlocks.Messaging.Consuming;
using Recorra.BuildingBlocks.Messaging.Serialization;
using Recorra.Contracts.Billing;
using Recorra.Contracts.Subscriptions;
using Recorra.Subscriptions.Application;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data;
using Recorra.Subscriptions.Infra.Data.Persistence;
using Recorra.Subscriptions.Infra.Data.Repositories;
using Recorra.Subscriptions.IntegrationTests.Infrastructure;
using Testcontainers.Kafka;

namespace Recorra.Subscriptions.IntegrationTests.Messaging;

[Collection(nameof(PostgresCollection))]
public sealed class MessagingTests(PostgresFixture fixture) : DatabaseTestBase(fixture), IAsyncLifetime
{
    private const string Consumer = "tests.billing-invoices";
    private readonly PostgresFixture _fixture = fixture;
    private readonly KafkaContainer _kafka = new KafkaBuilder()
        .WithImage("confluentinc/cp-kafka:7.8.0")   // multi-arquitetura: roda em x64 e ARM (OCI Ampere)
        .Build();

    public Task InitializeAsync() => _kafka.StartAsync();

    public Task DisposeAsync() => _kafka.DisposeAsync().AsTask();

    // ---------------- Outbox ----------------

    [Fact(DisplayName = nameof(Commit_ShouldWriteIntegrationEventToOutbox))]
    [Trait("Integration", "Outbox")]
    public async Task Commit_ShouldWriteIntegrationEventToOutbox()
    {
        var subscription = await CreateSubscriptionThroughUnitOfWorkAsync();

        await using var dbContext = NewDbContext();
        var message = await dbContext.Set<OutboxMessage>()
            .SingleAsync(m => m.MessageKey == subscription.Id.ToString() && m.EventType == nameof(SubscriptionCreatedV1));

        message.Topic.ShouldBe(SubscriptionTopics.Subscription);
        message.TenantId.ShouldBe(Tenant.Value);
        message.Payload.ShouldContain(subscription.Id.Value.ToString());
        message.ProcessedAt.ShouldBeNull();
    }

    [Fact(DisplayName = nameof(FailedCommit_ShouldNotWriteOutbox))]
    [Trait("Integration", "Outbox")]
    public async Task FailedCommit_ShouldNotWriteOutbox()
    {
        await SeedAsync(TestData.NewCustomer(Tenant, document: "529.982.247-25"));
        var duplicate = TestData.NewCustomer(Tenant, document: "529.982.247-25");
        var eventId = duplicate.DomainEvents.Single().EventId;

        await using (var dbContext = NewDbContext())
        {
            await new CustomerRepository(dbContext).AddAsync(duplicate, CancellationToken.None);
            await Should.ThrowAsync<BuildingBlocks.Application.Abstractions.UniqueConstraintViolationException>(
                () => new UnitOfWork(dbContext, Mapper).CommitAsync(CancellationToken.None));
        }

        // A transação inteira foi desfeita: nenhum evento "fantasma".
        await using var readContext = NewDbContext();
        (await readContext.Set<OutboxMessage>().AnyAsync(m => m.Id == eventId)).ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(OutboxPublisher_ShouldPublishToKafkaAndMarkProcessed))]
    [Trait("Integration", "Outbox")]
    public async Task OutboxPublisher_ShouldPublishToKafkaAndMarkProcessed()
    {
        var subscription = await CreateSubscriptionThroughUnitOfWorkAsync();
        await using var services = BuildServices();
        var publisher = ActivatorUtilities.CreateInstance<OutboxPublisher<SubscriptionsDbContext>>(services);

        // Pode haver mensagens pendentes de outros testes: publica até esvaziar.
        while (await publisher.PublishPendingAsync(CancellationToken.None) > 0)
        {
        }

        var received = ConsumeUntil(
            SubscriptionTopics.Subscription,
            message => message.Key == subscription.Id.ToString());

        received.Headers.GetString(MessageHeaders.EventType).ShouldBe(nameof(SubscriptionCreatedV1));
        received.Headers.GetString(MessageHeaders.TenantId).ShouldBe(Tenant.Value.ToString());

        await using var dbContext = NewDbContext();
        var outbox = await dbContext.Set<OutboxMessage>().SingleAsync(m => m.MessageKey == subscription.Id.ToString());
        outbox.ProcessedAt.ShouldNotBeNull();
    }

    // ---------------- Inbox ----------------

    [Fact(DisplayName = nameof(InboxProcessor_DuplicateEvent_ShouldApplyOnlyOnce))]
    [Trait("Integration", "Inbox")]
    public async Task InboxProcessor_DuplicateEvent_ShouldApplyOnlyOnce()
    {
        var subscription = await CreateSubscriptionThroughUnitOfWorkAsync();
        await using var services = BuildServices();
        var processor = ActivatorUtilities.CreateInstance<InboxMessageProcessor<SubscriptionsDbContext>>(services);
        var message = InvoicePaidMessage(subscription.Id.Value, periodIndex: 0);

        // A mesma mensagem entregue duas vezes (at-least-once).
        var first = await processor.ProcessAsync(message, Consumer, CancellationToken.None);
        var second = await processor.ProcessAsync(message, Consumer, CancellationToken.None);

        first.Status.ShouldBe(ProcessingStatus.Success);
        second.Status.ShouldBe(ProcessingStatus.Success);

        await using var dbContext = NewDbContext();
        var reloaded = await new SubscriptionRepository(dbContext).GetByIdAsync(Tenant, subscription.Id, CancellationToken.None);
        reloaded!.LastPaidPeriodIndex.ShouldBe(0);

        // Aplicado UMA vez: um único evento de saída gerado pelo consumo.
        (await dbContext.Set<OutboxMessage>().CountAsync(m =>
            m.MessageKey == subscription.Id.ToString()
            && m.EventType == nameof(SubscriptionPaymentRegisteredV1))).ShouldBe(1);
    }

    [Fact(DisplayName = nameof(InboxProcessor_InvalidPayload_ShouldBePermanentFailure))]
    [Trait("Integration", "Inbox")]
    public async Task InboxProcessor_InvalidPayload_ShouldBePermanentFailure()
    {
        await using var services = BuildServices();
        var processor = ActivatorUtilities.CreateInstance<InboxMessageProcessor<SubscriptionsDbContext>>(services);
        var message = InvoicePaidMessage(Guid.NewGuid(), periodIndex: 0);
        message.Value = Encoding.UTF8.GetBytes("{ isto não é json");

        var result = await processor.ProcessAsync(message, Consumer, CancellationToken.None);

        result.Status.ShouldBe(ProcessingStatus.PermanentFailure);
    }

    [Fact(DisplayName = nameof(InboxProcessor_UnknownSubscription_ShouldBePermanentAndNotRecorded))]
    [Trait("Integration", "Inbox")]
    public async Task InboxProcessor_UnknownSubscription_ShouldBePermanentAndNotRecorded()
    {
        await using var services = BuildServices();
        var processor = ActivatorUtilities.CreateInstance<InboxMessageProcessor<SubscriptionsDbContext>>(services);
        var message = InvoicePaidMessage(Guid.NewGuid(), periodIndex: 0);
        var eventId = Guid.Parse(message.Headers.GetString(MessageHeaders.EventId)!);

        var result = await processor.ProcessAsync(message, Consumer, CancellationToken.None);

        result.Status.ShouldBe(ProcessingStatus.PermanentFailure);
        result.Error!.ShouldContain("subscription_not_found");

        // Sem commit: o inbox não registrou, então o evento pode ser reprocessado depois.
        await using var dbContext = NewDbContext();
        (await dbContext.Set<InboxMessage>().AnyAsync(m => m.EventId == eventId)).ShouldBeFalse();
    }

    // ---------------- Helpers ----------------

    private async Task<Subscription> CreateSubscriptionThroughUnitOfWorkAsync()
    {
        var plan = TestData.NewPlan(Tenant);
        var customer = TestData.NewCustomer(Tenant);
        await SeedAsync(plan, customer);

        var subscription = Subscription.Create(customer, plan, new DateOnly(2026, 11, 1), TestData.Now);

        await using var dbContext = NewDbContext();
        await new SubscriptionRepository(dbContext).AddAsync(subscription, CancellationToken.None);
        await new UnitOfWork(dbContext, Mapper).CommitAsync(CancellationToken.None);

        return subscription;
    }

    private Message<string, byte[]> InvoicePaidMessage(Guid subscriptionId, int periodIndex)
    {
        var integrationEvent = new InvoicePaidV1(
            Guid.CreateVersion7(), TestData.Now, Tenant.Value, Guid.CreateVersion7(),
            subscriptionId, periodIndex, 99.90m, "BRL");

        return new Message<string, byte[]>
        {
            Key = subscriptionId.ToString(),
            Value = Encoding.UTF8.GetBytes(IntegrationEventSerializer.Serialize(integrationEvent)),
            Headers = new Headers
            {
                { MessageHeaders.EventId, Encoding.UTF8.GetBytes(integrationEvent.EventId.ToString()) },
                { MessageHeaders.EventType, Encoding.UTF8.GetBytes(nameof(InvoicePaidV1)) },
            },
        };
    }

    private ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSubscriptionsApplication();
        services.AddSubscriptionsInfrastructure(_fixture.ConnectionString);
        services.AddKafkaMessaging(kafka => kafka.BootstrapServers = _kafka.GetBootstrapAddress());
        services.AddOptions<OutboxOptions>();
        return services.BuildServiceProvider();
    }

    private Message<string, byte[]> ConsumeUntil(string topic, Func<Message<string, byte[]>, bool> predicate)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = _kafka.GetBootstrapAddress(),
            GroupId = $"tests-{Guid.NewGuid()}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
        }).Build();

        consumer.Subscribe(topic);
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (DateTime.UtcNow < deadline)
        {
            var result = consumer.Consume(TimeSpan.FromSeconds(1));
            if (result?.Message is { } message && predicate(message))
                return message;
        }

        throw new TimeoutException($"Nenhuma mensagem esperada chegou em {topic} em 30 segundos.");
    }
}