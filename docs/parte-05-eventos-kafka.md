# Parte 5 — Arquitetura Orientada a Eventos com Kafka

> **Objetivo da parte:** fazer os eventos de domínio, que até agora ficavam guardados nos agregados, **saírem do serviço** de forma confiável, e fazer o serviço **reagir** a eventos de outros serviços sem processar nada duas vezes.
>
> **Ao final você terá:**
> - contratos de **eventos de integração** versionados, separados dos eventos de domínio;
> - o **Transactional Outbox**: o dado e o evento gravados na mesma transação, e um publicador que leva o evento ao Kafka;
> - um **consumidor idempotente** com **Inbox**: o mesmo evento entregue duas vezes é aplicado uma vez só;
> - **retentativas em camadas** (em memória, *retry topic* com atraso) e uma **Dead Letter Queue**;
> - o Subscriptions reagindo a `InvoicePaidV1` e `InvoiceOverdueV1`, que o Billing vai publicar na Parte 6;
> - testes de integração com Postgres **e** Kafka reais.

> 🔧 **Compatibilidade:** `Confluent.Kafka` 2.6.1 e pacotes `Microsoft.Extensions.*` 9.0.4 (.NET 9). No .NET 10, use as versões 10.0.x dos `Microsoft.Extensions.*`.

---

## 5.0 Conceitos antes do código

### 5.0.1 Kafka em 5 minutos

```
Tópico "subscriptions.subscription.v1"  (6 partições)
┌──────────────────────────────────────────────────────────┐
│ P0: [m0][m1][m2][m3] ...        ← log append-only, ordenado │
│ P1: [m0][m1] ...                                            │
│ P2: [m0][m1][m2] ...                                        │
│ ...                                                         │
└──────────────────────────────────────────────────────────┘
        ▲ produtor escolhe a partição pela CHAVE: hash(chave) % 6

Consumer group "billing.subscriptions"      Consumer group "notifications.subscriptions"
  consumidor A ← P0, P1, P2                    consumidor X ← P0..P5
  consumidor B ← P3, P4, P5                    (cada grupo lê TUDO, independente)
```

| Conceito | O que significa na prática |
|---|---|
| **Tópico** | Um "canal" nomeado. Guarda mensagens por um tempo (retenção), mesmo depois de lidas |
| **Partição** | A unidade de paralelismo e de **ordem**. A ordem só é garantida **dentro** de uma partição |
| **Chave** | Decide a partição. **Mesma chave → mesma partição → mesma ordem** |
| **Offset** | A posição de uma mensagem na partição. O consumidor "anota" até onde leu (*commit*) |
| **Consumer group** | Consumidores que dividem as partições entre si. Grupos diferentes leem o tópico inteiro, cada um no seu ritmo |
| **Rebalance** | Quando um consumidor entra ou sai do grupo, as partições são redistribuídas |

**Por isso a chave é o Id do agregado** (ADR 0002): todos os eventos de uma assinatura caem na mesma partição, e chegam ao consumidor **na ordem em que aconteceram**. Eventos de assinaturas diferentes são processados em paralelo.

> **Paralelismo máximo = número de partições.** Com 6 partições, o 7º consumidor do grupo fica ocioso. Na Parte 14, o KEDA vai escalar consumidores pelo *lag* (mensagens pendentes) até esse limite.

### 5.0.2 Garantias de entrega

| Semântica | Como acontece | Consequência |
|---|---|---|
| *At-most-once* | Confirma (commit) **antes** de processar | Se cair no meio, a mensagem **se perde** |
| ***At-least-once*** ✅ | Processa e **depois** confirma | Se cair entre os dois, a mensagem é **reentregue** |
| *Exactly-once* | Transações do Kafka (só entre tópicos Kafka) | Não cobre efeitos em banco externo, como o nosso Postgres |

Vamos usar ***at-least-once*** e tornar os consumidores **idempotentes**. Essa é a combinação que funciona na prática: "exatamente uma vez" de ponta a ponta, envolvendo um banco de dados, não existe sem a ajuda do consumidor.

### 5.0.3 O problema do *dual write* (relembrando o ADR 0004)

```csharp
await dbContext.SaveChangesAsync();          // 1. grava a assinatura
await kafka.ProduceAsync(evento);            // 2. publica o evento
```

| Falha | Resultado |
|---|---|
| Cai entre 1 e 2 | Assinatura criada, **evento perdido**: o Billing nunca vai faturá-la |
| Publica antes de gravar, e a gravação falha | **Evento fantasma**: o Billing fatura uma assinatura que não existe |

O **Transactional Outbox** resolve: o evento vira uma **linha na tabela `outbox_messages`**, gravada no **mesmo `SaveChanges`** da assinatura. Ou os dois existem, ou nenhum. Um processo separado (o *publisher*) lê a tabela e publica no Kafka.

```
┌──────────────── transação única ────────────────┐
│ INSERT subscriptions ...                         │
│ INSERT messaging.outbox_messages (evento) ...    │
└──────────────────────────────────────────────────┘
                     │
          OutboxPublisher (a cada 1 s)
          SELECT ... FOR UPDATE SKIP LOCKED
                     │ publica
                     ▼
                   Kafka  ──► consumidores
```

### 5.0.4 Evento de domínio × evento de integração

| | Evento de **domínio** | Evento de **integração** |
|---|---|---|
| Exemplo | `SubscriptionCreated` (Parte 1) | `SubscriptionCreatedV1` |
| Público | Dentro do serviço | **Outros serviços** |
| Tipos | Do domínio (`SubscriptionId`, `Money`, enums) | **Primitivos** (`Guid`, `decimal`, `string`) |
| Pode mudar? | Livremente (refatoração) | **É um contrato**: mudança exige versão nova |
| Todos saem? | — | **Não.** `PlanCreated` e `CustomerContactUpdated` são internos |

Se publicássemos os eventos de domínio direto, cada refatoração interna quebraria os outros serviços. O **mapeador** (seção 5.3) é a fronteira: a **Published Language** do Context Map da Parte 0.

---

## 5.1 Preparação

### 5.1.1 Novos projetos

São três projetos novos nos building blocks:

| Projeto | Conteúdo | Depende de |
|---|---|---|
| `Recorra.Contracts` | Records dos eventos de integração (o contrato público) | **nada** |
| `Recorra.BuildingBlocks.Messaging` | Kafka: produtor, consumidor, retries, DLQ, serialização | Contracts, Confluent.Kafka |
| `Recorra.BuildingBlocks.Infrastructure` | Outbox e Inbox com EF Core | Application, Messaging, EF Core |

```bash
dotnet new classlib -n Recorra.Contracts -o building-blocks/src/Recorra.Contracts
dotnet new classlib -n Recorra.BuildingBlocks.Messaging -o building-blocks/src/Recorra.BuildingBlocks.Messaging
dotnet new classlib -n Recorra.BuildingBlocks.Infrastructure -o building-blocks/src/Recorra.BuildingBlocks.Infrastructure

dotnet sln add --solution-folder building-blocks/src \
  building-blocks/src/Recorra.Contracts \
  building-blocks/src/Recorra.BuildingBlocks.Messaging \
  building-blocks/src/Recorra.BuildingBlocks.Infrastructure
```

> **Pelo Visual Studio:** três **Bibliotecas de Classes** na pasta de solução `building-blocks/src`, com **Local** `...\recorra\building-blocks\src` (seção 0.5.8). Apague os `Class1.cs`.

**Referências entre projetos:**

```bash
# Contratos são usados pela Application (mapeador) e pelo Messaging (serialização)
dotnet add building-blocks/src/Recorra.BuildingBlocks.Application reference building-blocks/src/Recorra.Contracts
dotnet add building-blocks/src/Recorra.BuildingBlocks.Messaging reference building-blocks/src/Recorra.Contracts

dotnet add building-blocks/src/Recorra.BuildingBlocks.Infrastructure reference \
  building-blocks/src/Recorra.BuildingBlocks.Application \
  building-blocks/src/Recorra.BuildingBlocks.Messaging

# Subscriptions
dotnet add services/subscriptions/src/Recorra.Subscriptions.Infra.Data reference building-blocks/src/Recorra.BuildingBlocks.Infrastructure
dotnet add services/subscriptions/src/Recorra.Subscriptions.Infra.Messaging reference services/subscriptions/src/Recorra.Subscriptions.Infra.Data

# Testes
dotnet add building-blocks/tests/Recorra.BuildingBlocks.UnitTests reference building-blocks/src/Recorra.BuildingBlocks.Messaging
```

```
                 Recorra.Contracts  (zero dependências)
                   ▲             ▲
BuildingBlocks.Application    BuildingBlocks.Messaging ── Confluent.Kafka
                   ▲             ▲
              BuildingBlocks.Infrastructure ── EF Core
                         ▲
          Subscriptions.Infra.Data ◄── Subscriptions.Infra.Messaging ◄── Api
```

> **Por que `Recorra.Contracts` não depende de nada?** Ele será referenciado por **todos** os serviços. Se dependesse do Kafka ou do EF, todo serviço carregaria essas bibliotecas só para ler um record. Contrato é dado puro.

### 5.1.2 Pacotes

No `Directory.Packages.props`:

```xml
  <ItemGroup Label="Mensageria">
    <PackageVersion Include="Confluent.Kafka" Version="2.6.1" />
    <PackageVersion Include="Microsoft.Extensions.Hosting.Abstractions" Version="9.0.4" />
    <PackageVersion Include="Microsoft.Extensions.Options" Version="9.0.4" />
    <PackageVersion Include="Testcontainers.Kafka" Version="4.1.0" />
  </ItemGroup>
```

`building-blocks/src/Recorra.BuildingBlocks.Messaging/Recorra.BuildingBlocks.Messaging.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="Confluent.Kafka" />
    <PackageReference Include="Microsoft.Extensions.Hosting.Abstractions" />
    <PackageReference Include="Microsoft.Extensions.Options" />
    <PackageReference Include="Microsoft.Extensions.Logging.Abstractions" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\Recorra.Contracts\Recorra.Contracts.csproj" />
  </ItemGroup>

</Project>
```

`building-blocks/src/Recorra.BuildingBlocks.Infrastructure/Recorra.BuildingBlocks.Infrastructure.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="Microsoft.EntityFrameworkCore.Relational" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\Recorra.BuildingBlocks.Application\Recorra.BuildingBlocks.Application.csproj" />
    <ProjectReference Include="..\Recorra.BuildingBlocks.Messaging\Recorra.BuildingBlocks.Messaging.csproj" />
  </ItemGroup>

</Project>
```

`services/subscriptions/tests/Recorra.Subscriptions.IntegrationTests/Recorra.Subscriptions.IntegrationTests.csproj`: acrescente o `Testcontainers.Kafka`:

```xml
  <ItemGroup>
    <PackageReference Include="Testcontainers.PostgreSql" />
    <PackageReference Include="Testcontainers.Kafka" />
  </ItemGroup>
```

### 5.1.3 Criando os tópicos

Tópicos são infraestrutura **declarada**, não criada por acidente (lembra do `KAFKA_AUTO_CREATE_TOPICS_ENABLE: "false"` da Parte 0?).

Crie `deploy/docker/kafka/create-topics.sh`:

```bash
#!/bin/bash
# Cria os tópicos do Recorra. Idempotente: pode rodar quantas vezes quiser.
set -e

BOOTSTRAP="kafka:29092"
TOPICS="/opt/kafka/bin/kafka-topics.sh"

create_topic() {
  local name=$1 partitions=$2 config=$3
  echo "Criando $name ($partitions partições)"
  $TOPICS --bootstrap-server "$BOOTSTRAP" --create --if-not-exists \
    --topic "$name" --partitions "$partitions" --replication-factor 1 \
    ${config:+--config "$config"}
}

# Publicados pelo Subscriptions
create_topic subscriptions.subscription.v1 6
create_topic subscriptions.customer.v1 6

# Publicado pelo Billing (Parte 6), consumido pelo Subscriptions
create_topic billing.invoice.v1 6

# Retentativa e DLQ do consumidor de faturas do Subscriptions
create_topic subscriptions.billing-invoices.retry 6
create_topic subscriptions.billing-invoices.dlq 1 retention.ms=1209600000   # 14 dias

$TOPICS --bootstrap-server "$BOOTSTRAP" --list
```

> ⚠️ **Fim de linha no Windows.** Um `.sh` salvo com `CRLF` (padrão do Windows) quebra no Linux com `$'\r': command not found`. Crie um arquivo `.gitattributes` na raiz do repositório com a linha `*.sh text eol=lf`. No Visual Studio, confira no canto inferior direito do editor se o arquivo está em **LF**; se estiver em CRLF, clique e troque.

No `deploy/docker/docker-compose.infra.yml`, acrescente o serviço que roda o script depois que o Kafka estiver saudável:

```yaml
  kafka-init:
    image: apache/kafka:3.9.0
    container_name: recorra-kafka-init
    depends_on:
      kafka:
        condition: service_healthy
    volumes:
      - ./kafka/create-topics.sh:/create-topics.sh:ro
    entrypoint: ["/bin/bash", "/create-topics.sh"]
    restart: "no"
```

```bash
docker compose -f deploy/docker/docker-compose.infra.yml up -d
docker logs recorra-kafka-init
```

Os 5 tópicos devem aparecer na listagem e no Kafka UI (http://localhost:8085).

> **Nomenclatura dos tópicos:** `<serviço-dono>.<agregado>.<versão>`. O dono é quem **publica**. Os tópicos de retry e DLQ pertencem ao **consumidor** (`subscriptions.billing-invoices.retry`): cada consumidor tem os seus, para que a falha de um não interfira nos outros.

---

## 5.2 Contratos de integração

### 5.2.1 A interface base

Crie `building-blocks/src/Recorra.Contracts/IIntegrationEvent.cs`:

```csharp
namespace Recorra.Contracts;

/// <summary>
/// Evento publicado para outros serviços. É CONTRATO: mudanças incompatíveis exigem nova versão (V2).
/// </summary>
public interface IIntegrationEvent
{
    /// <summary>Id único; os consumidores o usam para deduplicar (Inbox).</summary>
    Guid EventId { get; }

    DateTimeOffset OccurredAt { get; }

    Guid TenantId { get; }
}
```

### 5.2.2 Eventos do Subscriptions

Crie `building-blocks/src/Recorra.Contracts/Subscriptions/SubscriptionEventsV1.cs`:

```csharp
namespace Recorra.Contracts.Subscriptions;

public static class SubscriptionTopics
{
    public const string Subscription = "subscriptions.subscription.v1";
    public const string Customer = "subscriptions.customer.v1";
}

public sealed record SubscriptionCreatedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid SubscriptionId,
    Guid CustomerId,
    Guid PlanId,
    decimal PriceAmount,
    string PriceCurrency,
    string Cycle,
    string Status,
    DateOnly BillingAnchor,
    DateOnly? TrialEndsOn) : IIntegrationEvent;

public sealed record SubscriptionActivatedV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId) : IIntegrationEvent;

public sealed record SubscriptionPaymentRegisteredV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId, int PeriodIndex) : IIntegrationEvent;

public sealed record SubscriptionPastDueV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId, int PeriodIndex) : IIntegrationEvent;

public sealed record SubscriptionSuspendedV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId) : IIntegrationEvent;

public sealed record SubscriptionReactivatedV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId, string PreviousStatus) : IIntegrationEvent;

public sealed record SubscriptionCanceledV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId, string Reason) : IIntegrationEvent;

public sealed record PaymentReceivedAfterCancellationV1(
    Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid SubscriptionId, int PeriodIndex) : IIntegrationEvent;
```

Crie `building-blocks/src/Recorra.Contracts/Subscriptions/CustomerEventsV1.cs`:

```csharp
namespace Recorra.Contracts.Subscriptions;

/// <summary>
/// LGPD (minimização): leva só o necessário para notificar o pagador.
/// O documento (CPF/CNPJ) NÃO sai do serviço.
/// </summary>
public sealed record CustomerRegisteredV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid CustomerId,
    string Name,
    string Email) : IIntegrationEvent;
```

### 5.2.3 Eventos do Billing (que vamos consumir)

O Billing só nasce na Parte 6, mas o **contrato** pode existir antes: é exatamente assim que times diferentes trabalham em paralelo, combinando o contrato primeiro.

Crie `building-blocks/src/Recorra.Contracts/Billing/InvoiceEventsV1.cs`:

```csharp
namespace Recorra.Contracts.Billing;

public static class BillingTopics
{
    public const string Invoice = "billing.invoice.v1";
}

public sealed record InvoicePaidV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    int PeriodIndex,
    decimal Amount,
    string Currency) : IIntegrationEvent;

public sealed record InvoiceOverdueV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    int PeriodIndex) : IIntegrationEvent;
```

### 5.2.4 Regras de evolução de contrato

| Mudança | Compatível? | O que fazer |
|---|---|---|
| Acrescentar campo **opcional** (anulável) | ✅ | Consumidores antigos ignoram o campo novo (*tolerant reader*) |
| Acrescentar campo **obrigatório** | ❌ | Consumidores que leem a versão antiga não terão o valor |
| Renomear ou remover campo | ❌ | Criar `...V2`, publicar **as duas** versões durante a migração, depois descontinuar a V1 |
| Mudar o tipo de um campo | ❌ | Idem |
| Renomear o record | ❌ | O **nome do tipo** é o identificador do evento no cabeçalho `event-type` |

> **Schema Registry:** em empresas grandes, contratos ficam em um *Schema Registry* (Avro ou Protobuf), que **rejeita** publicações incompatíveis. Aqui, o projeto `Recorra.Contracts` com records + estas regras cumpre o papel. Em entrevista, saber que o registry existe e por que ele é útil já é um diferencial.

---

## 5.3 Do evento de domínio ao Outbox

### 5.3.1 Abstrações na Application

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/IntegrationEvents/IntegrationEventAbstractions.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.Contracts;

namespace Recorra.BuildingBlocks.Application.IntegrationEvents;

/// <summary>Um evento de integração e para onde ele vai.</summary>
public sealed record OutgoingIntegrationEvent(string Topic, string Key, IIntegrationEvent Event);

/// <summary>
/// Fronteira entre o modelo interno e o contrato público: decide QUAIS eventos de
/// domínio saem do serviço e COMO eles aparecem lá fora.
/// </summary>
public interface IIntegrationEventMapper
{
    IEnumerable<OutgoingIntegrationEvent> Map(IAggregateRoot aggregate, IDomainEvent domainEvent);
}

/// <summary>Reage a um evento de integração vindo de outro serviço.</summary>
public interface IIntegrationEventHandler<TEvent>
    where TEvent : IIntegrationEvent
{
    Task<Result> Handle(TEvent integrationEvent, CancellationToken cancellationToken);
}
```

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/IntegrationEvents/IntegrationEventInvoker.cs`:

```csharp
using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Contracts;

namespace Recorra.BuildingBlocks.Application.IntegrationEvents;

/// <summary>
/// Chama o IIntegrationEventHandler&lt;T&gt; certo para um evento cujo tipo só é conhecido
/// em tempo de execução. Mesma técnica do Mediator (Parte 2): reflection uma vez, cache depois.
/// </summary>
public static class IntegrationEventInvoker
{
    private static readonly MethodInfo TypedInvokeMethod = typeof(IntegrationEventInvoker)
        .GetMethod(nameof(InvokeTypedAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly ConcurrentDictionary<Type, Func<IServiceProvider, IIntegrationEvent, CancellationToken, Task<Result>>>
        Invokers = new();

    public static Type HandlerTypeFor(Type eventType) =>
        typeof(IIntegrationEventHandler<>).MakeGenericType(eventType);

    public static Task<Result> InvokeAsync(
        IServiceProvider serviceProvider, IIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var invoker = Invokers.GetOrAdd(
            integrationEvent.GetType(),
            static eventType => TypedInvokeMethod
                .MakeGenericMethod(eventType)
                .CreateDelegate<Func<IServiceProvider, IIntegrationEvent, CancellationToken, Task<Result>>>());

        return invoker(serviceProvider, integrationEvent, cancellationToken);
    }

    private static Task<Result> InvokeTypedAsync<TEvent>(
        IServiceProvider serviceProvider, IIntegrationEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        var handler = serviceProvider.GetService<IIntegrationEventHandler<TEvent>>();

        return handler is null
            ? Task.FromResult(Result.Success())
            : handler.Handle((TEvent)integrationEvent, cancellationToken);
    }
}
```

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/IntegrationEvents/IntegrationEventServiceCollectionExtensions.cs`:

```csharp
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Recorra.BuildingBlocks.Application.IntegrationEvents;

public static class IntegrationEventServiceCollectionExtensions
{
    /// <summary>Registra todos os IIntegrationEventHandler&lt;T&gt; do assembly (mesma técnica do AddMediator).</summary>
    public static IServiceCollection AddIntegrationEventHandlers(this IServiceCollection services, Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var handlers = assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false })
            .SelectMany(type => type.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IIntegrationEventHandler<>))
                .Select(i => (Interface: i, Implementation: type)));

        foreach (var (handlerInterface, implementation) in handlers)
            services.AddScoped(handlerInterface, implementation);

        return services;
    }
}
```

### 5.3.2 Serialização e registro de tipos (Messaging)

Crie `building-blocks/src/Recorra.BuildingBlocks.Messaging/Serialization/IntegrationEventSerializer.cs`:

```csharp
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using Recorra.Contracts;

namespace Recorra.BuildingBlocks.Messaging.Serialization;

public static class IntegrationEventSerializer
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>O nome do tipo é o identificador do evento no cabeçalho 'event-type'.</summary>
    public static string GetEventTypeName(Type eventType) => eventType.Name;

    public static string Serialize(IIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType(), Options);
    }

    public static IIntegrationEvent Deserialize(ReadOnlySpan<byte> utf8Json, Type eventType) =>
        (IIntegrationEvent)(JsonSerializer.Deserialize(utf8Json, eventType, Options)
            ?? throw new JsonException("O payload do evento está vazio."));
}

/// <summary>Traduz o nome do cabeçalho 'event-type' para o tipo .NET do contrato.</summary>
public sealed class IntegrationEventTypeRegistry
{
    private readonly Dictionary<string, Type> _types;

    public IntegrationEventTypeRegistry(params Assembly[] assemblies)
    {
        _types = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false }
                && typeof(IIntegrationEvent).IsAssignableFrom(type))
            .ToDictionary(IntegrationEventSerializer.GetEventTypeName, StringComparer.Ordinal);
    }

    public bool TryResolve(string eventTypeName, [NotNullWhen(true)] out Type? eventType) =>
        _types.TryGetValue(eventTypeName, out eventType);
}
```

### 5.3.3 A tabela de Outbox (Infrastructure)

Crie `building-blocks/src/Recorra.BuildingBlocks.Infrastructure/Outbox/OutboxMessage.cs`:

```csharp
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Messaging.Serialization;

namespace Recorra.BuildingBlocks.Infrastructure.Outbox;

/// <summary>Um evento de integração esperando para ser publicado no Kafka.</summary>
public sealed class OutboxMessage
{
    /// <summary>O próprio EventId: publicar duas vezes gera a mesma mensagem, e o consumidor deduplica.</summary>
    public required Guid Id { get; init; }

    public required string Topic { get; init; }

    public required string MessageKey { get; init; }

    public required string EventType { get; init; }

    public required Guid TenantId { get; init; }

    /// <summary>JSON do evento (jsonb: legível com um SELECT no psql).</summary>
    public required string Payload { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }

    public static OutboxMessage From(OutgoingIntegrationEvent outgoing)
    {
        ArgumentNullException.ThrowIfNull(outgoing);

        return new OutboxMessage
        {
            Id = outgoing.Event.EventId,
            Topic = outgoing.Topic,
            MessageKey = outgoing.Key,
            EventType = IntegrationEventSerializer.GetEventTypeName(outgoing.Event.GetType()),
            TenantId = outgoing.Event.TenantId,
            Payload = IntegrationEventSerializer.Serialize(outgoing.Event),
            OccurredAt = outgoing.Event.OccurredAt,
        };
    }
}
```

Crie `building-blocks/src/Recorra.BuildingBlocks.Infrastructure/Inbox/InboxMessage.cs`:

```csharp
namespace Recorra.BuildingBlocks.Infrastructure.Inbox;

/// <summary>Registro de que um consumidor JÁ processou um evento.</summary>
public sealed class InboxMessage
{
    public required string Consumer { get; init; }

    public required Guid EventId { get; init; }

    public required string EventType { get; init; }

    public required DateTimeOffset ReceivedAt { get; init; }
}
```

Crie `building-blocks/src/Recorra.BuildingBlocks.Infrastructure/MessagingModelBuilderExtensions.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Infrastructure.Inbox;
using Recorra.BuildingBlocks.Infrastructure.Outbox;

namespace Recorra.BuildingBlocks.Infrastructure;

public static class MessagingModelBuilderExtensions
{
    /// <summary>
    /// Schema fixo em todos os serviços: o SQL do Outbox/Inbox pode ser constante.
    /// Nomes de colunas explícitos: não dependem da convenção de nomes de cada DbContext.
    /// </summary>
    public const string Schema = "messaging";

    public static ModelBuilder ApplyMessagingTables(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<OutboxMessage>(outbox =>
        {
            outbox.ToTable("outbox_messages", Schema);
            outbox.HasKey(message => message.Id);

            outbox.Property(message => message.Id).HasColumnName("id").ValueGeneratedNever();
            outbox.Property(message => message.Topic).HasColumnName("topic").HasMaxLength(200);
            outbox.Property(message => message.MessageKey).HasColumnName("message_key").HasMaxLength(200);
            outbox.Property(message => message.EventType).HasColumnName("event_type").HasMaxLength(200);
            outbox.Property(message => message.TenantId).HasColumnName("tenant_id");
            outbox.Property(message => message.Payload).HasColumnName("payload").HasColumnType("jsonb");
            outbox.Property(message => message.OccurredAt).HasColumnName("occurred_at");
            outbox.Property(message => message.ProcessedAt).HasColumnName("processed_at");
            outbox.Property(message => message.Attempts).HasColumnName("attempts");
            outbox.Property(message => message.LastError).HasColumnName("last_error").HasMaxLength(2000);

            // Índice parcial: só as pendentes, que são as que o publisher procura.
            outbox.HasIndex(message => message.OccurredAt)
                .HasDatabaseName("ix_outbox_messages_pending")
                .HasFilter("processed_at IS NULL");
        });

        modelBuilder.Entity<InboxMessage>(inbox =>
        {
            inbox.ToTable("inbox_messages", Schema);
            inbox.HasKey(message => new { message.Consumer, message.EventId });

            inbox.Property(message => message.Consumer).HasColumnName("consumer").HasMaxLength(200);
            inbox.Property(message => message.EventId).HasColumnName("event_id");
            inbox.Property(message => message.EventType).HasColumnName("event_type").HasMaxLength(200);
            inbox.Property(message => message.ReceivedAt).HasColumnName("received_at");
        });

        return modelBuilder;
    }
}
```

> **Índice parcial (`WHERE processed_at IS NULL`):** a tabela de outbox cresce para sempre, mas quase todas as linhas já foram publicadas. O índice parcial contém **só as pendentes**: continua minúsculo e rápido mesmo com milhões de linhas processadas.

### 5.3.4 Enfileirando os eventos no commit

Crie `building-blocks/src/Recorra.BuildingBlocks.Infrastructure/Outbox/OutboxDbContextExtensions.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Domain.SeedWork;

namespace Recorra.BuildingBlocks.Infrastructure.Outbox;

public static class OutboxDbContextExtensions
{
    /// <summary>
    /// Transforma os eventos de domínio dos agregados rastreados em linhas de Outbox,
    /// no MESMO DbContext: o próximo SaveChanges grava tudo junto, em uma transação.
    /// Devolve os agregados, para que os eventos sejam limpos só depois do commit.
    /// </summary>
    public static IReadOnlyList<IAggregateRoot> StageDomainEventsInOutbox(
        this DbContext dbContext, IIntegrationEventMapper mapper)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(mapper);

        var aggregates = dbContext.ChangeTracker
            .Entries<IAggregateRoot>()
            .Select(entry => entry.Entity)
            .Where(aggregate => aggregate.DomainEvents.Count > 0)
            .ToList();

        var outbox = dbContext.Set<OutboxMessage>();

        foreach (var aggregate in aggregates)
            foreach (var domainEvent in aggregate.DomainEvents)
                foreach (var outgoing in mapper.Map(aggregate, domainEvent))
                    outbox.Add(OutboxMessage.From(outgoing));

        return aggregates;
    }
}
```

> **É aqui que o `IAggregateRoot` não genérico da Parte 1 se paga:** `ChangeTracker.Entries<IAggregateRoot>()` encontra planos, clientes e assinaturas sem saber o tipo de Id de cada um.

### 5.3.5 Atualizando o Subscriptions

No `SubscriptionsDbContext.OnModelCreating`, acrescente a última linha (e o `using Recorra.BuildingBlocks.Infrastructure;`):

```csharp
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SubscriptionsDbContext).Assembly);
        modelBuilder.ApplyMessagingTables();
    }
```

Substitua o `UnitOfWork.cs` do Subscriptions:

```csharp
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Infrastructure.Outbox;

namespace Recorra.Subscriptions.Infra.Data.Persistence;

internal sealed class UnitOfWork(SubscriptionsDbContext dbContext, IIntegrationEventMapper integrationEventMapper)
    : IUnitOfWork
{
    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        // Transactional Outbox: os eventos viram linhas na MESMA transação do SaveChanges.
        var aggregates = dbContext.StageDomainEventsInOutbox(integrationEventMapper);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new ConcurrencyConflictException(
                "O registro foi alterado por outra operação. Recarregue e tente novamente.", exception);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres)
        {
            throw new UniqueConstraintViolationException(postgres.ConstraintName, exception);
        }

        // Só depois do commit: se a gravação falhasse, os eventos não poderiam ter "acontecido".
        foreach (var aggregate in aggregates)
            aggregate.ClearDomainEvents();
    }
}
```

### 5.3.6 O mapeador do Subscriptions

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/IntegrationEvents/SubscriptionsIntegrationEventMapper.cs`:

```csharp
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.Contracts.Subscriptions;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Customers.Events;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Domain.Subscriptions.Events;

namespace Recorra.Subscriptions.Application.IntegrationEvents;

/// <summary>
/// Published Language do Subscriptions: quais fatos saem do serviço e em que formato.
/// O EventId do evento de domínio é preservado, o que permite rastrear e deduplicar.
/// </summary>
public sealed class SubscriptionsIntegrationEventMapper : IIntegrationEventMapper
{
    public IEnumerable<OutgoingIntegrationEvent> Map(IAggregateRoot aggregate, IDomainEvent domainEvent) =>
        (aggregate, domainEvent) switch
        {
            (Subscription s, SubscriptionCreated e) => [Publish(s, new SubscriptionCreatedV1(
                e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value, e.CustomerId.Value, e.PlanId.Value,
                e.Price.Amount, e.Price.Currency, e.Cycle.ToString(), e.Status.ToString(),
                e.BillingAnchor, e.TrialEndsOn))],

            (Subscription s, SubscriptionActivated e) =>
                [Publish(s, new SubscriptionActivatedV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value))],

            (Subscription s, SubscriptionPaymentRegistered e) =>
                [Publish(s, new SubscriptionPaymentRegisteredV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value, e.PeriodIndex))],

            (Subscription s, SubscriptionPastDue e) =>
                [Publish(s, new SubscriptionPastDueV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value, e.PeriodIndex))],

            (Subscription s, SubscriptionSuspended e) =>
                [Publish(s, new SubscriptionSuspendedV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value))],

            (Subscription s, SubscriptionReactivated e) =>
                [Publish(s, new SubscriptionReactivatedV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value, e.PreviousStatus.ToString()))],

            (Subscription s, SubscriptionCanceled e) =>
                [Publish(s, new SubscriptionCanceledV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value, e.Reason))],

            (Subscription s, PaymentReceivedAfterCancellation e) =>
                [Publish(s, new PaymentReceivedAfterCancellationV1(e.EventId, e.OccurredAt, s.TenantId.Value, s.Id.Value, e.PeriodIndex))],

            (Customer c, CustomerRegistered e) => [new OutgoingIntegrationEvent(
                SubscriptionTopics.Customer,
                c.Id.ToString(),
                new CustomerRegisteredV1(e.EventId, e.OccurredAt, c.TenantId.Value, c.Id.Value, e.Name, e.Email.Value))],

            // Eventos internos (PlanCreated, PlanPriceChanged, CustomerContactUpdated...) não saem do serviço.
            _ => [],
        };

    /// <summary>Chave = Id da assinatura: todos os eventos dela na mesma partição, em ordem.</summary>
    private static OutgoingIntegrationEvent Publish(Subscription subscription, Contracts.IIntegrationEvent integrationEvent) =>
        new(SubscriptionTopics.Subscription, subscription.Id.ToString(), integrationEvent);
}
```

> **`(aggregate, domainEvent) switch { (Subscription s, SubscriptionCreated e) => ... }`:** *pattern matching* em tupla. Cada braço testa os **dois** tipos ao mesmo tempo e já declara as variáveis tipadas. O `_ => []` final é a decisão explícita de "o resto não sai".

> **Por que o mapeador recebe o agregado?** Alguns eventos de domínio não carregam o `TenantId` (`SubscriptionCanceled` só tem o Id da assinatura). O agregado tem. Isso evita "engordar" os eventos de domínio só por causa de uma necessidade da integração.

No `DependencyInjection.cs` da Application, registre o mapeador e os handlers de integração (e os `using` correspondentes: `Recorra.BuildingBlocks.Application.IntegrationEvents` e `Recorra.Subscriptions.Application.IntegrationEvents`):

```csharp
        services.AddSingleton<IIntegrationEventMapper, SubscriptionsIntegrationEventMapper>();
        services.AddIntegrationEventHandlers(assembly);
```

### 5.3.7 Atualizando os testes da Parte 3

O `UnitOfWork` agora recebe o mapeador. No `DatabaseTestBase` dos testes de integração, acrescente:

```csharp
    /// <summary>O mesmo mapeador da aplicação: os testes também gravam o Outbox.</summary>
    protected static readonly IIntegrationEventMapper Mapper = new SubscriptionsIntegrationEventMapper();
```

(com `using Recorra.BuildingBlocks.Application.IntegrationEvents;` e `using Recorra.Subscriptions.Application.IntegrationEvents;`), e troque, em `RepositoryTests` e `UnitOfWorkTests`, **todas** as ocorrências de `new UnitOfWork(contexto)` por `new UnitOfWork(contexto, Mapper)`. No Visual Studio: **Editar → Localizar e Substituir → Substituir nos Arquivos** (`Ctrl+Shift+H`), procurando `new UnitOfWork(` no projeto de testes de integração, e ajuste cada uma.

### 5.3.8 Migration

```bash
dotnet ef migrations add AddMessagingOutboxInbox \
  --project services/subscriptions/src/Recorra.Subscriptions.Infra.Data \
  --output-dir Persistence/Migrations

dotnet ef database update --project services/subscriptions/src/Recorra.Subscriptions.Infra.Data
```

Revise: `EnsureSchema("messaging")`, tabelas `outbox_messages` (com `payload jsonb` e o índice parcial `ix_outbox_messages_pending`) e `inbox_messages` com chave `(consumer, event_id)`.

### 5.3.9 🔴🟢 Testes do mapeador

Crie `services/subscriptions/tests/Recorra.Subscriptions.UnitTests/UseCases/IntegrationEvents/IntegrationEventMapperTests.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Contracts.Subscriptions;
using Recorra.Subscriptions.Application.IntegrationEvents;
using Recorra.Subscriptions.Domain.Plans.Events;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.UseCases.IntegrationEvents;

public class IntegrationEventMapperTests
{
    private readonly SubscriptionsIntegrationEventMapper _mapper = new();

    [Fact(DisplayName = nameof(SubscriptionCreated_ShouldMapToV1WithPrimitivesAndSameEventId))]
    [Trait("Application", "IntegrationEvents")]
    public void SubscriptionCreated_ShouldMapToV1WithPrimitivesAndSameEventId()
    {
        var plan = new PlanBuilder().WithPrice(Money.Of(149.90m)).Build();
        var customer = new CustomerBuilder().ForTenant(plan.TenantId).Build();
        var subscription = Subscription.Create(customer, plan, new DateOnly(2026, 11, 10), TestClock.Now);
        var domainEvent = subscription.DomainEvents.Single();

        var outgoing = _mapper.Map(subscription, domainEvent).Single();

        outgoing.Topic.ShouldBe(SubscriptionTopics.Subscription);
        outgoing.Key.ShouldBe(subscription.Id.ToString());
        var contract = outgoing.Event.ShouldBeOfType<SubscriptionCreatedV1>();
        contract.EventId.ShouldBe(domainEvent.EventId);
        contract.TenantId.ShouldBe(plan.TenantId.Value);
        contract.PriceAmount.ShouldBe(149.90m);
        contract.Cycle.ShouldBe("Monthly");
        contract.Status.ShouldBe("Active");
        contract.BillingAnchor.ShouldBe(new DateOnly(2026, 11, 10));
    }

    [Fact(DisplayName = nameof(SubscriptionCanceled_ShouldTakeTenantFromAggregate))]
    [Trait("Application", "IntegrationEvents")]
    public void SubscriptionCanceled_ShouldTakeTenantFromAggregate()
    {
        var subscription = new SubscriptionBuilder().Build();
        subscription.Cancel("Cliente pediu", TestClock.Now);

        var contract = _mapper.Map(subscription, subscription.DomainEvents.Single()).Single().Event
            .ShouldBeOfType<SubscriptionCanceledV1>();

        contract.TenantId.ShouldBe(subscription.TenantId.Value);
        contract.Reason.ShouldBe("Cliente pediu");
    }

    [Fact(DisplayName = nameof(InternalEvents_ShouldNotLeaveTheService))]
    [Trait("Application", "IntegrationEvents")]
    public void InternalEvents_ShouldNotLeaveTheService()
    {
        var plan = Domain.Plans.Plan.Create(TenantId.New(), "Plano", Money.Of(10m), Domain.Plans.BillingCycle.Monthly, 0, TestClock.Now);

        var outgoing = _mapper.Map(plan, plan.DomainEvents.OfType<PlanCreated>().Single());

        outgoing.ShouldBeEmpty();
    }
}
```

> **`Domain.Plans.Plan.Create(...)`:** dentro do namespace `Recorra.Subscriptions.UnitTests...`, o nome `Domain` resolve para `Recorra.Subscriptions.Domain` subindo os namespaces. Usamos o caminho para não precisar de mais dois `using` só neste teste.

Rode: verde.

```bash
git add .
git commit -m "feat(messaging): contratos de integracao e transactional outbox"
```

---

## 5.4 Publicando: Kafka Producer e Outbox Publisher

### 5.4.1 Configuração e cabeçalhos

Crie `building-blocks/src/Recorra.BuildingBlocks.Messaging/KafkaOptions.cs`:

```csharp
namespace Recorra.BuildingBlocks.Messaging;

public sealed class KafkaOptions
{
    public const string SectionName = "Kafka";

    public string BootstrapServers { get; set; } = "localhost:9092";

    public string ClientId { get; set; } = "recorra";
}
```

Crie `building-blocks/src/Recorra.BuildingBlocks.Messaging/MessageHeaders.cs`:

```csharp
using System.Text;
using Confluent.Kafka;

namespace Recorra.BuildingBlocks.Messaging;

/// <summary>Metadados que viajam fora do payload: permitem rotear e deduplicar sem desserializar.</summary>
public static class MessageHeaders
{
    public const string EventId = "event-id";
    public const string EventType = "event-type";
    public const string TenantId = "tenant-id";
    public const string OccurredAt = "occurred-at";

    // Retentativas
    public const string RetryAttempt = "retry-attempt";
    public const string RetryNotBefore = "retry-not-before";
    public const string OriginalTopic = "original-topic";
    public const string Error = "error";

    public static string? GetString(this Headers? headers, string key) =>
        headers is not null && headers.TryGetLastBytes(key, out var bytes)
            ? Encoding.UTF8.GetString(bytes)
            : null;
}
```

### 5.4.2 O produtor

Crie `building-blocks/src/Recorra.BuildingBlocks.Messaging/KafkaProducer.cs`:

```csharp
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Options;

namespace Recorra.BuildingBlocks.Messaging;

public interface IKafkaProducer
{
    Task ProduceAsync(
        string topic,
        string key,
        byte[] value,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken);
}

internal sealed class KafkaProducer : IKafkaProducer, IDisposable
{
    private readonly IProducer<string, byte[]> _producer;

    public KafkaProducer(IOptions<KafkaOptions> options)
    {
        var config = new ProducerConfig
        {
            BootstrapServers = options.Value.BootstrapServers,
            ClientId = options.Value.ClientId,

            // Durabilidade: só confirma quando TODAS as réplicas em sincronia gravaram.
            Acks = Acks.All,

            // Idempotência do produtor: retentativas internas do cliente não duplicam
            // mensagens nem trocam a ordem dentro da partição.
            EnableIdempotence = true,

            // Agrupa mensagens por até 5 ms: mais vazão, latência quase igual.
            LingerMs = 5,
        };

        _producer = new ProducerBuilder<string, byte[]>(config).Build();
    }

    public async Task ProduceAsync(
        string topic,
        string key,
        byte[] value,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        var kafkaHeaders = new Headers();
        foreach (var (name, headerValue) in headers)
            kafkaHeaders.Add(name, Encoding.UTF8.GetBytes(headerValue));

        // Aguarda a confirmação do broker (delivery report); lança ProduceException se falhar.
        await _producer.ProduceAsync(
            topic,
            new Message<string, byte[]> { Key = key, Value = value, Headers = kafkaHeaders },
            cancellationToken);
    }

    public void Dispose()
    {
        // Entrega o que ainda estiver no buffer antes de encerrar.
        _producer.Flush(TimeSpan.FromSeconds(10));
        _producer.Dispose();
    }
}
```

> **Um único produtor por processo (singleton).** O `IProducer` é thread-safe e mantém conexões e buffers caros. Criar um por mensagem é um erro clássico de performance, que a Parte 13 deixaria visível.

### 5.4.3 O publicador do Outbox

Crie `building-blocks/src/Recorra.BuildingBlocks.Infrastructure/Outbox/OutboxPublisher.cs`:

```csharp
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Recorra.BuildingBlocks.Messaging;

namespace Recorra.BuildingBlocks.Infrastructure.Outbox;

public sealed class OutboxOptions
{
    public int BatchSize { get; set; } = 100;

    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Lê o Outbox e publica no Kafka. Várias réplicas podem rodar ao mesmo tempo:
/// o FOR UPDATE SKIP LOCKED faz cada uma pegar um lote diferente.
/// </summary>
public sealed class OutboxPublisher<TDbContext>(
    IServiceScopeFactory scopeFactory,
    IKafkaProducer producer,
    TimeProvider timeProvider,
    IOptions<OutboxOptions> options,
    ILogger<OutboxPublisher<TDbContext>> logger) : BackgroundService
    where TDbContext : DbContext
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var published = 0;
            try
            {
                published = await PublishPendingAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Falha ao processar o Outbox");
            }

            // Lote cheio: provavelmente há mais pendentes, então segue sem esperar.
            if (published < options.Value.BatchSize)
                await Task.Delay(options.Value.PollingInterval, timeProvider, stoppingToken);
        }
    }

    /// <summary>Publica um lote. Público para os testes de integração chamarem diretamente.</summary>
    public async Task<int> PublishPendingAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TDbContext>();

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        var batch = await dbContext.Set<OutboxMessage>()
            .FromSql($"""
                SELECT * FROM messaging.outbox_messages
                 WHERE processed_at IS NULL
                 ORDER BY occurred_at, id
                 LIMIT {options.Value.BatchSize}
                   FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);

        var published = 0;

        foreach (var message in batch)
        {
            try
            {
                await producer.ProduceAsync(
                    message.Topic,
                    message.MessageKey,
                    Encoding.UTF8.GetBytes(message.Payload),
                    new Dictionary<string, string>
                    {
                        [MessageHeaders.EventId] = message.Id.ToString(),
                        [MessageHeaders.EventType] = message.EventType,
                        [MessageHeaders.TenantId] = message.TenantId.ToString(),
                        [MessageHeaders.OccurredAt] = message.OccurredAt.ToString("O", CultureInfo.InvariantCulture),
                    },
                    cancellationToken);

                message.ProcessedAt = timeProvider.GetUtcNow();
                published++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                message.Attempts++;
                message.LastError = exception.Message.Length > 2000 ? exception.Message[..2000] : exception.Message;
                logger.LogWarning(exception, "Falha ao publicar a mensagem {MessageId} do Outbox", message.Id);

                // Para o lote: as próximas podem ser do mesmo agregado, e publicá-las
                // agora quebraria a ordem. Na próxima rodada, tenta de novo a partir desta.
                break;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return published;
    }
}
```

**O que acontece em cada falha:**

| Cenário | Resultado |
|---|---|
| Kafka fora do ar | A mensagem fica pendente, com `attempts` e `last_error`; tentamos de novo no próximo ciclo |
| Publicou, mas o processo caiu antes do `CommitAsync` | A linha continua pendente e é **publicada de novo**: *at-least-once*. O consumidor deduplica pelo `event-id` |
| Duas réplicas da API rodando o publisher | `FOR UPDATE SKIP LOCKED`: a segunda pula as linhas travadas pela primeira e pega outras |

> **`FOR UPDATE SKIP LOCKED`, a joia do Postgres para filas.** `FOR UPDATE` trava as linhas lidas até o fim da transação; `SKIP LOCKED` faz outras transações **pularem** as travadas em vez de esperar. Resultado: várias réplicas consomem a mesma tabela como uma fila, sem colisão e sem espera. Vamos usar de novo no job de faturamento (Parte 6).

> ⚠️ **Ordem × várias réplicas.** Com duas réplicas, a réplica A pode pegar o evento 1 de uma assinatura e a B, o evento 2 da mesma assinatura, e a B publicar primeiro. Dentro de **uma** réplica a ordem é preservada. As opções para ordem estrita com várias réplicas são: um único publicador ativo (eleição de líder), ou particionar o outbox pela chave. Aqui aceitamos o risco, porque os **consumidores são tolerantes à ordem** (a idempotência por período da Parte 1 e o "ignorar transição inválida" cobrem isso). Saber apontar esse trade-off é exatamente o tipo de profundidade que entrevistas de sênior procuram.

> **`FromSql($"...")` é parametrizado**, igual ao `ExecuteSqlInterpolated` da Parte 4: o `{options.Value.BatchSize}` vira `@p0`.

---

## 5.5 Consumindo: Inbox, retentativas e DLQ

### 5.5.1 A estratégia de retentativa

Nem toda falha é igual:

| Tipo | Exemplos | Repetir resolve? | Destino |
|---|---|---|---|
| **Transitória** | Banco indisponível, timeout, **conflito de concorrência** | Sim, daqui a pouco | Retentativa |
| **Permanente** | JSON inválido, assinatura inexistente, regra de negócio violada | Não, nunca | **DLQ** |

E as retentativas acontecem em **camadas**:

```
billing.invoice.v1 ──► consumidor principal
                         │ falha transitória: 3 tentativas em memória (200 ms, 400 ms)
                         │ ainda falhando ──► subscriptions.billing-invoices.retry (attempt=1, depois de 10 s)
                         │ falha permanente ──► subscriptions.billing-invoices.dlq
                         ▼
          consumidor de retry (grupo separado)
                         │ espera até "retry-not-before"
                         │ falha de novo ──► .retry (attempt=2, 30 s) ──► .retry (attempt=3, 2 min)
                         │ esgotou ──► subscriptions.billing-invoices.dlq
```

> **Por que um tópico de retry, e não só esperar em memória?** Se o consumidor principal ficasse esperando 2 minutos por **uma** mensagem, **toda a partição** pararia atrás dela (*head-of-line blocking*): as faturas pagas de outros clientes ficariam paradas. Movendo a mensagem problemática para o tópico de retry, o fluxo principal segue. Isso se chama **retentativa não bloqueante**.

> **E a ordem?** Uma mensagem que vai para o retry "fura a fila" ao contrário: mensagens posteriores do mesmo agregado podem ser processadas antes dela. De novo, nossos handlers são tolerantes (o `RegisterPayment` guarda o **maior** período pago; o `MarkPastDue` ignora períodos já pagos). Se um domínio não for tolerante, a alternativa é pausar a chave inteira, o que é bem mais complexo.

### 5.5.2 Contratos do consumidor

Crie `building-blocks/src/Recorra.BuildingBlocks.Messaging/Consuming/ConsumerContracts.cs`:

```csharp
using Confluent.Kafka;

namespace Recorra.BuildingBlocks.Messaging.Consuming;

public enum ProcessingStatus
{
    Success,
    RetryableFailure,
    PermanentFailure,
}

public sealed record ProcessingResult(ProcessingStatus Status, string? Error = null)
{
    public static readonly ProcessingResult Succeeded = new(ProcessingStatus.Success);

    public static ProcessingResult Retryable(string error) => new(ProcessingStatus.RetryableFailure, error);

    public static ProcessingResult Permanent(string error) => new(ProcessingStatus.PermanentFailure, error);
}

/// <summary>Processa UMA mensagem e diz se deu certo, se vale tentar de novo, ou se nunca vai dar.</summary>
public interface IMessageProcessor
{
    Task<ProcessingResult> ProcessAsync(
        Message<string, byte[]> message, string consumerName, CancellationToken cancellationToken);
}

/// <summary>Um consumidor lógico: o que ele lê e para onde manda o que falhar.</summary>
public sealed record ConsumerRegistration(
    string Name,
    IReadOnlyList<string> Topics,
    string RetryTopic,
    string DeadLetterTopic,
    IReadOnlyList<TimeSpan> RetryDelays)
{
    public string GroupId => Name;

    public string RetryGroupId => $"{Name}.retry";
}

public enum ConsumerMode
{
    Main,
    Retry,
}
```

### 5.5.3 O worker do consumidor

Crie `building-blocks/src/Recorra.BuildingBlocks.Messaging/Consuming/KafkaConsumerWorker.cs`:

```csharp
using System.Globalization;
using Confluent.Kafka;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Recorra.BuildingBlocks.Messaging.Consuming;

/// <summary>
/// Loop de consumo com commit manual (at-least-once), retentativas em memória,
/// encaminhamento para tópico de retry e para a DLQ.
/// </summary>
public sealed class KafkaConsumerWorker(
    ConsumerRegistration registration,
    ConsumerMode mode,
    IMessageProcessor processor,
    IKafkaProducer producer,
    IOptions<KafkaOptions> options,
    TimeProvider timeProvider,
    ILogger<KafkaConsumerWorker> logger) : BackgroundService
{
    private const int InMemoryAttempts = 3;

    // O Consume() do Confluent é BLOQUEANTE: rodar em outra thread evita travar a
    // inicialização da aplicação inteira esperando a primeira mensagem.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Run(() => ConsumeLoopAsync(stoppingToken), stoppingToken);

    private async Task ConsumeLoopAsync(CancellationToken cancellationToken)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = options.Value.BootstrapServers,
            ClientId = $"{options.Value.ClientId}-{registration.Name}-{mode}",
            GroupId = mode == ConsumerMode.Main ? registration.GroupId : registration.RetryGroupId,
            AutoOffsetReset = AutoOffsetReset.Earliest,

            // Commit manual, SÓ depois de processar: at-least-once.
            EnableAutoCommit = false,
        };

        IEnumerable<string> topics = mode == ConsumerMode.Main
            ? registration.Topics
            : new[] { registration.RetryTopic };

        using var consumer = new ConsumerBuilder<string, byte[]>(config).Build();
        consumer.Subscribe(topics);

        logger.LogInformation("Consumidor {Consumer} ({Mode}) iniciado em {Topics}",
            registration.Name, mode, string.Join(", ", topics));

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ConsumeResult<string, byte[]> result;
                try
                {
                    result = consumer.Consume(cancellationToken);
                }
                catch (ConsumeException exception)
                {
                    logger.LogWarning(exception, "Erro ao consumir em {Consumer}", registration.Name);
                    continue;
                }

                if (mode == ConsumerMode.Retry)
                    await WaitUntilDueAsync(result.Message, cancellationToken);

                await HandleAsync(result, cancellationToken);

                // Confirma o offset só depois que a mensagem foi processada OU encaminhada.
                consumer.Commit(result);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Encerramento normal da aplicação.
        }
        finally
        {
            // Sai do grupo de forma limpa: as partições são redistribuídas na hora,
            // sem esperar o timeout de sessão.
            consumer.Close();
        }
    }

    private async Task HandleAsync(ConsumeResult<string, byte[]> result, CancellationToken cancellationToken)
    {
        var outcome = ProcessingResult.Succeeded;

        // Camada 1: retentativas rápidas em memória, para falhas que passam em milissegundos.
        for (var attempt = 1; attempt <= InMemoryAttempts; attempt++)
        {
            outcome = await processor.ProcessAsync(result.Message, registration.Name, cancellationToken);

            if (outcome.Status != ProcessingStatus.RetryableFailure)
                break;

            if (attempt < InMemoryAttempts)
                await Task.Delay(TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt - 1)), timeProvider, cancellationToken);
        }

        switch (outcome.Status)
        {
            case ProcessingStatus.Success:
                return;

            case ProcessingStatus.PermanentFailure:
                await ForwardAsync(registration.DeadLetterTopic, result, retryAttempt: null, outcome.Error, cancellationToken);
                return;

            case ProcessingStatus.RetryableFailure:
                // Camada 2: tópico de retry, com atraso crescente. Camada 3: DLQ.
                var nextAttempt = ReadRetryAttempt(result.Message) + 1;
                var destination = nextAttempt <= registration.RetryDelays.Count
                    ? registration.RetryTopic
                    : registration.DeadLetterTopic;
                var attemptHeader = destination == registration.RetryTopic ? nextAttempt : (int?)null;

                await ForwardAsync(destination, result, attemptHeader, outcome.Error, cancellationToken);
                return;

            default:
                throw new InvalidOperationException($"Status desconhecido: {outcome.Status}.");
        }
    }

    private async Task ForwardAsync(
        string topic,
        ConsumeResult<string, byte[]> result,
        int? retryAttempt,
        string? error,
        CancellationToken cancellationToken)
    {
        // Preserva os cabeçalhos originais (event-id, event-type...) e acrescenta os de controle.
        var headers = result.Message.Headers?
            .GroupBy(header => header.Key)
            .ToDictionary(group => group.Key, group => System.Text.Encoding.UTF8.GetString(group.Last().GetValueBytes()))
            ?? new Dictionary<string, string>();

        headers[MessageHeaders.OriginalTopic] = result.Message.Headers.GetString(MessageHeaders.OriginalTopic) ?? result.Topic;
        headers[MessageHeaders.Error] = error ?? "desconhecido";

        if (retryAttempt is { } attempt)
        {
            var notBefore = timeProvider.GetUtcNow() + registration.RetryDelays[attempt - 1];
            headers[MessageHeaders.RetryAttempt] = attempt.ToString(CultureInfo.InvariantCulture);
            headers[MessageHeaders.RetryNotBefore] = notBefore.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        }

        await producer.ProduceAsync(topic, result.Message.Key, result.Message.Value, headers, cancellationToken);

        logger.LogWarning(
            "Mensagem {EventId} encaminhada para {Topic} (tentativa {Attempt}): {Error}",
            result.Message.Headers.GetString(MessageHeaders.EventId), topic, retryAttempt, error);
    }

    private async Task WaitUntilDueAsync(Message<string, byte[]> message, CancellationToken cancellationToken)
    {
        var notBeforeText = message.Headers.GetString(MessageHeaders.RetryNotBefore);
        if (!long.TryParse(notBeforeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var notBeforeMs))
            return;

        var wait = DateTimeOffset.FromUnixTimeMilliseconds(notBeforeMs) - timeProvider.GetUtcNow();
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait, timeProvider, cancellationToken);
    }

    private static int ReadRetryAttempt(Message<string, byte[]> message) =>
        int.TryParse(message.Headers.GetString(MessageHeaders.RetryAttempt), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var attempt)
            ? attempt
            : 0;
}
```

> **Esperar no consumidor de retry não bloqueia o fluxo principal?** Não, porque são **dois workers**, com **grupos e tópicos diferentes**. O de retry pode ficar parado esperando 2 minutos; o principal continua a todo vapor.

> **Commit a cada mensagem** é simples e seguro, mas faz uma ida ao broker por mensagem. Em alto volume, a otimização é guardar o offset (`StoreOffset`) e confirmar em lote a cada N mensagens ou X ms. Na Parte 13, o teste de carga vai mostrar se precisamos disso.

Crie `building-blocks/src/Recorra.BuildingBlocks.Messaging/MessagingServiceCollectionExtensions.cs`:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Recorra.BuildingBlocks.Messaging.Serialization;
using Recorra.Contracts;

namespace Recorra.BuildingBlocks.Messaging;

public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddKafkaMessaging(this IServiceCollection services, Action<KafkaOptions> configure)
    {
        services.Configure(configure);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IKafkaProducer, KafkaProducer>();
        services.TryAddSingleton(new IntegrationEventTypeRegistry(typeof(IIntegrationEvent).Assembly));
        return services;
    }
}
```

### 5.5.4 O processador com Inbox

Este é o componente que dá a garantia "aplicado exatamente uma vez" em cima da entrega *at-least-once*.

```
BEGIN
  INSERT INTO messaging.inbox_messages (consumer, event_id) ... ON CONFLICT DO NOTHING
     └── 0 linhas? → já processado → ROLLBACK → sucesso (descarta a duplicata)
  handler → ISender → caso de uso → UnitOfWork.SaveChanges   (participa da MESMA transação)
     └── inclusive as linhas de Outbox geradas pelo caso de uso
COMMIT   ← inbox + efeito + novos eventos: tudo ou nada
```

Crie `building-blocks/src/Recorra.BuildingBlocks.Infrastructure/Inbox/InboxMessageProcessor.cs`:

```csharp
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Messaging;
using Recorra.BuildingBlocks.Messaging.Consuming;
using Recorra.BuildingBlocks.Messaging.Serialization;
using Recorra.Contracts;

namespace Recorra.BuildingBlocks.Infrastructure.Inbox;

public sealed class InboxMessageProcessor<TDbContext>(
    IServiceScopeFactory scopeFactory,
    IntegrationEventTypeRegistry typeRegistry,
    TimeProvider timeProvider,
    ILogger<InboxMessageProcessor<TDbContext>> logger) : IMessageProcessor
    where TDbContext : DbContext
{
    /// <summary>Código do PersistenceConflictBehavior (Parte 3): conflito de concorrência é transitório.</summary>
    private const string ConcurrencyConflictCode = "concurrency_conflict";

    public async Task<ProcessingResult> ProcessAsync(
        Message<string, byte[]> message, string consumerName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var eventIdText = message.Headers.GetString(MessageHeaders.EventId);
        var eventTypeName = message.Headers.GetString(MessageHeaders.EventType);

        if (!Guid.TryParse(eventIdText, out var eventId) || string.IsNullOrWhiteSpace(eventTypeName))
            return ProcessingResult.Permanent("Mensagem sem os cabeçalhos event-id/event-type.");

        // Tolerant reader: um tópico pode ter tipos de evento que este serviço não conhece. Ignora.
        if (!typeRegistry.TryResolve(eventTypeName, out var eventType))
            return ProcessingResult.Succeeded;

        await using var scope = scopeFactory.CreateAsyncScope();

        // Conhece o tipo, mas não tem handler para ele: também ignora.
        if (scope.ServiceProvider.GetService(IntegrationEventInvoker.HandlerTypeFor(eventType)) is null)
            return ProcessingResult.Succeeded;

        IIntegrationEvent integrationEvent;
        try
        {
            integrationEvent = IntegrationEventSerializer.Deserialize(message.Value, eventType);
        }
        catch (JsonException exception)
        {
            return ProcessingResult.Permanent($"Payload inválido: {exception.Message}");
        }

        var dbContext = scope.ServiceProvider.GetRequiredService<TDbContext>();

        try
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

            var inserted = await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO messaging.inbox_messages (consumer, event_id, event_type, received_at)
                VALUES ({consumerName}, {eventId}, {eventTypeName}, {timeProvider.GetUtcNow()})
                ON CONFLICT (consumer, event_id) DO NOTHING
                """, cancellationToken);

            if (inserted == 0)
            {
                logger.LogInformation("Evento {EventId} já processado por {Consumer}; ignorado", eventId, consumerName);
                return ProcessingResult.Succeeded;   // o 'await using' desfaz a transação
            }

            var result = await IntegrationEventInvoker.InvokeAsync(scope.ServiceProvider, integrationEvent, cancellationToken);

            if (result.IsFailure)
            {
                // Sem commit: a linha do inbox também é desfeita, e o evento poderá ser reprocessado (da DLQ, por exemplo).
                return result.Error.Code == ConcurrencyConflictCode
                    ? ProcessingResult.Retryable(result.Error.Message)
                    : ProcessingResult.Permanent($"{result.Error.Code}: {result.Error.Message}");
            }

            await transaction.CommitAsync(cancellationToken);
            return ProcessingResult.Succeeded;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Banco fora, timeout de rede... qualquer exceção é tratada como transitória.
            logger.LogWarning(exception, "Falha transitória ao processar {EventId}", eventId);
            return ProcessingResult.Retryable(exception.Message);
        }
    }
}
```

> **Por que a transação explícita funciona com o `UnitOfWork`?** O handler roda no **mesmo scope**, logo usa o **mesmo `DbContext`**. Quando um `DbContext` tem uma transação aberta (`BeginTransactionAsync`), o `SaveChanges` do `UnitOfWork` grava **dentro** dela, sem confirmar. Só o `CommitAsync` deste processador confirma tudo: a linha do inbox, a alteração na assinatura e as linhas de outbox que o caso de uso gerou.

> **Inbox × idempotência do domínio:** o Inbox descarta a **mesma mensagem** (mesmo `event-id`). A idempotência do domínio (Parte 1) protege contra o **mesmo fato** com ids diferentes, por exemplo quando o Billing reprocessa uma fatura e publica um evento novo para um pagamento já registrado. As duas camadas se complementam.

Crie `building-blocks/src/Recorra.BuildingBlocks.Infrastructure/MessagingInfrastructureExtensions.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Recorra.BuildingBlocks.Infrastructure.Inbox;
using Recorra.BuildingBlocks.Infrastructure.Outbox;
using Recorra.BuildingBlocks.Messaging.Consuming;

namespace Recorra.BuildingBlocks.Infrastructure;

public static class MessagingInfrastructureExtensions
{
    public static IServiceCollection AddOutboxPublisher<TDbContext>(
        this IServiceCollection services, Action<OutboxOptions>? configure = null)
        where TDbContext : DbContext
    {
        services.Configure(configure ?? (_ => { }));
        services.AddHostedService<OutboxPublisher<TDbContext>>();
        return services;
    }

    /// <summary>Registra DOIS workers por consumidor: o principal e o de retry.</summary>
    public static IServiceCollection AddInboxConsumer<TDbContext>(
        this IServiceCollection services, ConsumerRegistration registration)
        where TDbContext : DbContext
    {
        services.TryAddSingleton<IMessageProcessor, InboxMessageProcessor<TDbContext>>();

        // AddHostedService<T> não registra duas instâncias do mesmo tipo; por isso a fábrica.
        services.AddSingleton<IHostedService>(provider =>
            ActivatorUtilities.CreateInstance<KafkaConsumerWorker>(provider, registration, ConsumerMode.Main));
        services.AddSingleton<IHostedService>(provider =>
            ActivatorUtilities.CreateInstance<KafkaConsumerWorker>(provider, registration, ConsumerMode.Retry));

        return services;
    }
}
```

O `BuildingBlocks.Infrastructure` precisa do pacote de *hosting* para enxergar `IHostedService` e `AddHostedService`. Acrescente ao `.csproj` dele:

```xml
    <PackageReference Include="Microsoft.Extensions.Hosting.Abstractions" />
```

---

## 5.6 O Subscriptions reagindo ao Billing

### 5.6.1 Dois casos de uso novos

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Subscriptions/RegisterPayment/RegisterSubscriptionPaymentCommand.cs`:

```csharp
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.RegisterPayment;

public sealed record RegisterSubscriptionPaymentCommand(
    TenantId TenantId,
    SubscriptionId SubscriptionId,
    int PeriodIndex) : ICommand;

public sealed class RegisterSubscriptionPaymentCommandValidator : AbstractValidator<RegisterSubscriptionPaymentCommand>
{
    public RegisterSubscriptionPaymentCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.SubscriptionId).NotEmpty();
        RuleFor(command => command.PeriodIndex).GreaterThanOrEqualTo(0);
    }
}

public sealed class RegisterSubscriptionPaymentCommandHandler(
    ISubscriptionRepository subscriptionRepository,
    TimeProvider timeProvider) : ICommandHandler<RegisterSubscriptionPaymentCommand>
{
    public async Task<Result> Handle(RegisterSubscriptionPaymentCommand command, CancellationToken cancellationToken)
    {
        var subscription = await subscriptionRepository.GetByIdAsync(
            command.TenantId, command.SubscriptionId, cancellationToken);

        if (subscription is null)
            return SubscriptionErrors.NotFound(command.SubscriptionId);

        // Idempotente e tolerante à ordem (Parte 1).
        subscription.RegisterPayment(command.PeriodIndex, timeProvider.GetUtcNow());

        return Result.Success();
    }
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Subscriptions/MarkPastDue/MarkSubscriptionPastDueCommand.cs`:

```csharp
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.MarkPastDue;

public sealed record MarkSubscriptionPastDueCommand(
    TenantId TenantId,
    SubscriptionId SubscriptionId,
    int PeriodIndex) : ICommand;

public sealed class MarkSubscriptionPastDueCommandValidator : AbstractValidator<MarkSubscriptionPastDueCommand>
{
    public MarkSubscriptionPastDueCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.SubscriptionId).NotEmpty();
        RuleFor(command => command.PeriodIndex).GreaterThanOrEqualTo(0);
    }
}

public sealed class MarkSubscriptionPastDueCommandHandler(
    ISubscriptionRepository subscriptionRepository,
    TimeProvider timeProvider) : ICommandHandler<MarkSubscriptionPastDueCommand>
{
    public async Task<Result> Handle(MarkSubscriptionPastDueCommand command, CancellationToken cancellationToken)
    {
        var subscription = await subscriptionRepository.GetByIdAsync(
            command.TenantId, command.SubscriptionId, cancellationToken);

        if (subscription is null)
            return SubscriptionErrors.NotFound(command.SubscriptionId);

        // Ignora vencimento de período já pago (corrida tratada no domínio, Parte 1).
        subscription.MarkPastDue(command.PeriodIndex, timeProvider.GetUtcNow());

        return Result.Success();
    }
}
```

> **Por que o handler de integração não chama o domínio direto, e sim um comando?** Para reaproveitar **todo** o pipeline: validação, log, conversão de `DomainException`, tradução de conflitos e o Unit of Work com Outbox. Um evento recebido é só **mais uma porta de entrada** para o caso de uso, igual ao HTTP.

### 5.6.2 Os handlers de integração

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/IntegrationEvents/Handlers/InvoiceEventHandlers.cs`:

```csharp
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Contracts.Billing;
using Recorra.Subscriptions.Application.Subscriptions.MarkPastDue;
using Recorra.Subscriptions.Application.Subscriptions.RegisterPayment;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.IntegrationEvents.Handlers;

/// <summary>Fatura paga no Billing → pagamento do período registrado na assinatura.</summary>
public sealed class InvoicePaidV1Handler(ISender sender) : IIntegrationEventHandler<InvoicePaidV1>
{
    public Task<Result> Handle(InvoicePaidV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new RegisterSubscriptionPaymentCommand(
                new TenantId(integrationEvent.TenantId),
                new SubscriptionId(integrationEvent.SubscriptionId),
                integrationEvent.PeriodIndex),
            cancellationToken);
    }
}

/// <summary>Fatura vencida no Billing → assinatura inadimplente.</summary>
public sealed class InvoiceOverdueV1Handler(ISender sender) : IIntegrationEventHandler<InvoiceOverdueV1>
{
    public Task<Result> Handle(InvoiceOverdueV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new MarkSubscriptionPastDueCommand(
                new TenantId(integrationEvent.TenantId),
                new SubscriptionId(integrationEvent.SubscriptionId),
                integrationEvent.PeriodIndex),
            cancellationToken);
    }
}
```

> **O tenant vem do evento.** Em uma requisição HTTP, ele vem da identidade de quem chama; em um evento, de quem **publicou**, que é outro serviço nosso, autenticado no Kafka (Parte 11). Mesmo assim, o repositório só encontra a assinatura **daquele** tenant: um evento com tenant errado vira `NotFound` e vai para a DLQ, sem tocar dados de outro merchant.

### 5.6.3 Registro no Infra.Messaging

`services/subscriptions/src/Recorra.Subscriptions.Infra.Messaging/Recorra.Subscriptions.Infra.Messaging.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <ProjectReference Include="..\Recorra.Subscriptions.Application\Recorra.Subscriptions.Application.csproj" />
    <ProjectReference Include="..\Recorra.Subscriptions.Infra.Data\Recorra.Subscriptions.Infra.Data.csproj" />
  </ItemGroup>

</Project>
```

Apague o `Class1.cs` e crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Messaging/DependencyInjection.cs`:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Recorra.BuildingBlocks.Infrastructure;
using Recorra.BuildingBlocks.Messaging;
using Recorra.BuildingBlocks.Messaging.Consuming;
using Recorra.Contracts.Billing;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Messaging;

public static class SubscriptionsConsumers
{
    public static readonly ConsumerRegistration BillingInvoices = new(
        Name: "subscriptions.billing-invoices",
        Topics: [BillingTopics.Invoice],
        RetryTopic: "subscriptions.billing-invoices.retry",
        DeadLetterTopic: "subscriptions.billing-invoices.dlq",
        RetryDelays: [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)]);
}

public static class DependencyInjection
{
    public static IServiceCollection AddSubscriptionsMessaging(
        this IServiceCollection services, Action<KafkaOptions> configureKafka)
    {
        services.AddKafkaMessaging(configureKafka);
        services.AddOutboxPublisher<SubscriptionsDbContext>();
        services.AddInboxConsumer<SubscriptionsDbContext>(SubscriptionsConsumers.BillingInvoices);
        return services;
    }
}
```

### 5.6.4 Ligando na API

No `Program.cs`, logo após o `AddSubscriptionsInfrastructure`, acrescente (com o `using Recorra.Subscriptions.Infra.Messaging;`):

```csharp
// Mensageria pode ser desligada (testes E2E da Parte 4 não têm Kafka).
if (builder.Configuration.GetValue("Messaging:Enabled", defaultValue: true))
{
    builder.Services.AddSubscriptionsMessaging(kafka =>
        builder.Configuration.GetSection(KafkaOptions.SectionName).Bind(kafka));
}
```

(e `using Recorra.BuildingBlocks.Messaging;` para o `KafkaOptions`).

No `appsettings.Development.json`:

```json
  "Kafka": {
    "BootstrapServers": "localhost:9092",
    "ClientId": "subscriptions-api"
  },
```

E na `RecorraApiFactory` dos testes E2E (Parte 4), desligue a mensageria no `ConfigureWebHost`:

```csharp
        builder.UseSetting("Messaging:Enabled", "false");
```

> O Outbox continua sendo **gravado** nos testes E2E (o `UnitOfWork` sempre grava); só o publicador e os consumidores não sobem. Isso é ótimo: as linhas pendentes no outbox são a prova de que os eventos teriam saído.

> **Workers dentro do processo da API?** Por enquanto, sim: menos peças para rodar. Mas eles disputam CPU com as requisições HTTP, e escalam junto com elas. Na Parte 6, o Billing terá um projeto **Worker** separado; na Parte 14, veremos como o Kubernetes escala API e workers de forma independente.

### 5.6.5 Teste de composição

O `ApplicationCompositionTests` (Parte 2) agora resolve também os handlers de integração e o mapeador. Rode `dotnet test`: deve continuar verde, porque eles só dependem de `ISender`, que já está registrado. Se ficar vermelho, a mensagem de erro dirá qual dependência falta.

---

## 5.7 Testes de integração da mensageria

Crie `services/subscriptions/tests/Recorra.Subscriptions.IntegrationTests/Messaging/MessagingTests.cs`:

```csharp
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
    private readonly KafkaContainer _kafka = new KafkaBuilder().Build();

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
```

> **O container do Kafka é criado por classe** (`IAsyncLifetime` na própria classe de teste), enquanto o Postgres continua compartilhado pela coleção. O Kafka do Testcontainers cria tópicos automaticamente na primeira publicação, então não precisamos do script aqui.

> **Os testes do Inbox chamam o processador diretamente**, com uma `Message` montada à mão. Não há Kafka no caminho, e isso é proposital: o comportamento que importa (deduplicar, classificar falhas, transação única) está no processador, e testá-lo sem a rede deixa o teste rápido e determinístico. O teste do Outbox, ao contrário, precisa do Kafka de verdade, porque o que ele verifica é justamente a publicação.

Rode (com o Docker aberto):

```bash
dotnet test services/subscriptions/tests/Recorra.Subscriptions.IntegrationTests
```

Na primeira vez, o Testcontainers baixa a imagem do Kafka (alguns minutos). Depois, os 17 testes de integração passam.

```bash
git add .
git commit -m "feat(messaging): kafka producer, outbox publisher, inbox, retry topic e DLQ"
```

---

## 5.8 Verificação manual com o Kafka UI

Com a infraestrutura de pé e a API rodando (`dotnet run --project services/subscriptions/src/Recorra.Subscriptions.Api --launch-profile http`):

**1. Eventos saindo (Outbox → Kafka)**

1. Pelo arquivo `.http`, crie um plano, um cliente e uma assinatura.
2. Em até 1 segundo, abra o Kafka UI (http://localhost:8085) → **Topics** → `subscriptions.subscription.v1` → **Messages**. Lá está o `SubscriptionCreatedV1`, com a **chave** igual ao Id da assinatura e os **cabeçalhos** `event-id`, `event-type` e `tenant-id`.
3. No Postgres, a linha do outbox está marcada:
   ```bash
   docker exec -it recorra-postgres psql -U recorra -d recorra_subscriptions \
     -c "SELECT event_type, processed_at FROM messaging.outbox_messages ORDER BY occurred_at DESC LIMIT 5;"
   ```

**2. Eventos entrando (Kafka → Inbox → caso de uso)**

No Kafka UI → tópico `billing.invoice.v1` → **Produce Message**:

- **Key:** o Id da assinatura
- **Headers:**
  ```json
  { "event-id": "0192f8a0-1111-7000-8000-000000000001", "event-type": "InvoicePaidV1" }
  ```
- **Value** (troque os Ids pelo seu tenant e pela sua assinatura):
  ```json
  {
    "eventId": "0192f8a0-1111-7000-8000-000000000001",
    "occurredAt": "2026-11-02T12:00:00Z",
    "tenantId": "0192f8a0-0000-7000-8000-000000000001",
    "invoiceId": "0192f8a0-2222-7000-8000-000000000001",
    "subscriptionId": "<id da assinatura>",
    "periodIndex": 0,
    "amount": 149.90,
    "currency": "BRL"
  }
  ```

Consulte a assinatura pela API: `lastPaidPeriodIndex` passou a `0`. E em `subscriptions.subscription.v1` apareceu um `SubscriptionPaymentRegisteredV1`, gerado **pelo consumo**.

**3. Idempotência:** produza **a mesma mensagem** de novo (mesmo `event-id`). No log da API aparece "já processado; ignorado", e nenhum evento novo sai.

**4. DLQ:** produza uma mensagem com `subscriptionId` inexistente. Ela aparece em `subscriptions.billing-invoices.dlq` com o cabeçalho `error: subscription_not_found: ...`.

**5. Retry:** pare o Postgres (`docker stop recorra-postgres`) e produza um evento válido. No log, veja as 3 tentativas em memória e o encaminhamento para `subscriptions.billing-invoices.retry`. Suba o Postgres de novo (`docker start recorra-postgres`): depois de ~10 segundos, o consumidor de retry processa a mensagem com sucesso.

> **E o que se faz com a DLQ?** Mensagens na DLQ **exigem um humano** (ou uma automação deliberada): investigar o `error`, corrigir a causa (um bug, um dado) e **reprocessar**, publicando de novo no tópico original. Uma DLQ que ninguém olha é só uma lixeira com nome bonito: na Parte 12, ela ganha um **alerta** quando recebe mensagens.

---

## ✅ Checklist da Parte 5

- [ ] `Recorra.Contracts` (sem dependências), `BuildingBlocks.Messaging` e `BuildingBlocks.Infrastructure`
- [ ] Tópicos criados pelo `kafka-init` (script com fim de linha LF)
- [ ] Contratos V1 com primitivos; sei as regras de evolução
- [ ] Mapeador: só os eventos certos saem, com o mesmo `EventId`
- [ ] `UnitOfWork` grava o Outbox na mesma transação e limpa os eventos só depois do commit
- [ ] `OutboxPublisher` com `FOR UPDATE SKIP LOCKED`, e sei explicar o trade-off de ordem com várias réplicas
- [ ] Produtor idempotente com `Acks.All`
- [ ] Consumidor com commit manual, retentativa em memória, *retry topic* e DLQ
- [ ] Inbox + caso de uso + Outbox na mesma transação
- [ ] `RegisterSubscriptionPayment` e `MarkSubscriptionPastDue` acionados por eventos
- [ ] Mensageria desligável (`Messaging:Enabled`) e E2E atualizado
- [ ] Testes de integração com Postgres + Kafka verdes
- [ ] Verificação manual: outbox, inbox, duplicata, DLQ e retry no Kafka UI

---

## 🎤 Perguntas de entrevista desta parte

**1. "Como você garante que um evento é publicado se, e somente se, o dado foi gravado?"**
> Com o Transactional Outbox. O evento vira uma linha em uma tabela do próprio banco do serviço, gravada no mesmo `SaveChanges` da mudança de estado: ou os dois existem, ou nenhum. Um publicador lê as pendentes com `FOR UPDATE SKIP LOCKED`, publica no Kafka e marca como processada. Se cair entre publicar e marcar, publica de novo; por isso a entrega é at-least-once e o consumidor precisa deduplicar.

**2. "Exactly-once existe?"**
> Dentro do Kafka, com transações, existe para o fluxo ler-de-um-tópico e escrever-em-outro. Mas, quando o efeito é em um banco externo, a resposta prática é at-least-once com consumidor idempotente. Eu faço isso com um Inbox: inserir o `event-id` processado na mesma transação do efeito, com `ON CONFLICT DO NOTHING`. Se a linha já existia, é duplicata e descarto.

**3. "Como você garante a ordem dos eventos?"**
> O Kafka só garante ordem dentro de uma partição. Uso o Id do agregado como chave, então todos os eventos de uma assinatura vão para a mesma partição. Mas a ordem pode quebrar em outros pontos: várias réplicas do publicador do outbox ou uma mensagem que vai para o tópico de retry. Por isso desenho os consumidores para serem tolerantes à ordem, por exemplo guardando o maior período pago e ignorando vencimentos de períodos já quitados.

**4. "Qual a diferença entre evento de domínio e evento de integração?"**
> O de domínio é interno, usa os tipos do domínio e pode mudar com refatorações. O de integração é um contrato público, com tipos primitivos e versionado. Um mapeador decide quais eventos de domínio saem do serviço e em que formato. Isso evita que uma refatoração interna quebre outros serviços.

**5. "Como você trata mensagens que falham?"**
> Classifico a falha. Transitória (banco fora, conflito de concorrência): tento de novo em memória algumas vezes; se persistir, mando para um tópico de retry com atraso crescente, processado por outro consumidor, para não bloquear a partição principal. Permanente (payload inválido, recurso inexistente, regra de negócio): vai direto para a DLQ, com o erro no cabeçalho. A DLQ tem alerta e um processo de reprocessamento.

**6. "Como você evolui o contrato de um evento sem quebrar consumidores?"**
> Mudanças aditivas e opcionais são compatíveis, porque os consumidores ignoram campos que não conhecem. Mudanças que quebram contrato (renomear, remover, mudar tipo) criam uma nova versão: publico a V1 e a V2 em paralelo até todos os consumidores migrarem. Em escala, um Schema Registry com Avro ou Protobuf valida a compatibilidade automaticamente na publicação.

**7. "Para que serve o `SKIP LOCKED`?"**
> Para usar uma tabela como fila com vários workers: `FOR UPDATE` trava as linhas lidas e `SKIP LOCKED` faz os outros workers pularem as travadas, em vez de esperar. Cada réplica pega um lote diferente, sem colisão e sem bloqueio. Uso no publicador do outbox e vou usar no job de faturamento.

**8. "Por que o consumidor confirma o offset manualmente?"**
> Para garantir at-least-once: o commit só acontece depois que a mensagem foi processada ou encaminhada para retry/DLQ. Com auto-commit, o offset pode ser confirmado antes do processamento terminar, e uma queda no meio perderia a mensagem.

---

**Próxima parte → Parte 6: Billing, o coração do produto.** Nasce o segundo serviço: agregados `Invoice` e `DunningProcess`, o **job de faturamento** que gera milhares de faturas no dia 1 (com `SKIP LOCKED`, lotes e checkpoints), **idempotência por ciclo** com chave natural e *unique constraint*, **semáforos** (`SemaphoreSlim` e lock distribuído no Redis), a **saga** da régua de cobrança e a publicação do `InvoicePaidV1` que o Subscriptions já sabe consumir.
