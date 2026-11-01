# Parte 3 — Infraestrutura de Dados: EF Core + PostgreSQL

> **Objetivo da parte:** implementar as portas definidas na Parte 2 (repositórios, consultas e Unit of Work) com **Entity Framework Core** sobre **PostgreSQL**, sem deixar o banco "vazar" para o domínio.
>
> **Ao final você terá:**
> - o `SubscriptionsDbContext` com mapeamento de **IDs fortemente tipados**, **Value Objects** (`Money` como *complex type*, `Document` e `Email` com *value converters*) e enums como texto;
> - **concorrência otimista** com a coluna de sistema `xmin` do Postgres;
> - **índice único** `(tenant_id, document)` e tradução dos erros do banco para `Conflict`;
> - repositórios (lado de escrita) e consultas com projeção `AsNoTracking` (lado de leitura);
> - **migrations** versionadas;
> - **testes de integração com Testcontainers**: um Postgres de verdade, criado e destruído a cada execução.

> 🔧 **Compatibilidade:** versões **9.0.x** do EF Core e do provedor Npgsql (para .NET 9). No .NET 10, use as versões **10.0.x** dos mesmos pacotes.

> 🐳 **Pré-requisito:** o **Docker Desktop precisa estar rodando** para os testes de integração (o Testcontainers cria containers) e para aplicar as migrations no banco local da Parte 0.

---

## 3.0 O que muda e o que não muda

```
Domain          ← NÃO conhece EF Core (o teste de arquitetura garante)
Application     ← NÃO conhece EF Core; só as portas (IPlanRepository, IPlanQueries, IUnitOfWork)
Infra.Data      ← implementa as portas com EF Core + Npgsql   ← ESTA PARTE
```

Haverá **um único ajuste no domínio**: construtores sem parâmetros para o EF Core (seção 3.2). É a única concessão que o domínio faz ao ORM, e ela é privada: nenhum código de negócio consegue usá-la.

### Decisões desta parte

| Decisão | Escolha | Alternativa descartada |
|---|---|---|
| ORM | EF Core | Dapper: ótimo para leitura, mas não rastreia mudanças nos agregados |
| Nomes no banco | `snake_case` (`tenant_id`) | PascalCase entre aspas (`"TenantId"`), desconfortável no SQL do dia a dia |
| Schema | Um por serviço (`subscriptions`) | `public`: mistura objetos se um dia os bancos forem unificados |
| Enums | Texto (`'Active'`) | Inteiro: menor, mas ilegível em consultas e frágil se a ordem do enum mudar |
| Concorrência | Otimista com `xmin` | Pessimista (`SELECT ... FOR UPDATE`): reservada para o job de faturamento (Parte 6) |
| Testes | Testcontainers com Postgres real | Provider *InMemory* do EF: não tem constraints nem transações; testes passam e produção quebra |

---

## 3.1 Pacotes e projetos

### 3.1.1 Versões no `Directory.Packages.props`

**Primeiro, atualize** as três versões `Microsoft.Extensions.*` que a Parte 2 deixou em `9.0.0`:

```xml
    <PackageVersion Include="Microsoft.Extensions.DependencyInjection" Version="9.0.4" />
    <PackageVersion Include="Microsoft.Extensions.DependencyInjection.Abstractions" Version="9.0.4" />
    <PackageVersion Include="Microsoft.Extensions.Logging.Abstractions" Version="9.0.4" />
```

> ⚠️ **Por que isso é necessário?** O EF Core 9.0.4 depende das bibliotecas `Microsoft.Extensions.*` na versão **9.0.4**. Como ativamos o `CentralPackageTransitivePinningEnabled` na Parte 0, a versão do `Directory.Packages.props` vale também para as dependências **transitivas**. Se ela ficasse em `9.0.0`, o NuGet teria que fazer um *downgrade* abaixo do mínimo exigido pelo EF, e a restauração falharia com **NU1109** (*Detected package downgrade*). É o preço do controle central de versões: quando uma biblioteca nova sobe o mínimo, você sobe junto, conscientemente.

Depois, acrescente o grupo da infraestrutura:

```xml
  <ItemGroup Label="Infraestrutura de dados">
    <!-- Fixa o EF Core em TODOS os projetos (inclusive em quem o recebe de forma transitiva). -->
    <PackageVersion Include="Microsoft.EntityFrameworkCore" Version="9.0.4" />
    <PackageVersion Include="Microsoft.EntityFrameworkCore.Relational" Version="9.0.4" />
    <PackageVersion Include="Npgsql.EntityFrameworkCore.PostgreSQL" Version="9.0.4" />
    <PackageVersion Include="EFCore.NamingConventions" Version="9.0.0" />
    <PackageVersion Include="Microsoft.EntityFrameworkCore.Design" Version="9.0.4" />
    <PackageVersion Include="Testcontainers.PostgreSql" Version="4.1.0" />
  </ItemGroup>
```

> ⚠️ **Por que fixar `Microsoft.EntityFrameworkCore` se nenhum projeto o referencia diretamente?** O provedor Npgsql 9.0.4 exige o EF Core **a partir da 9.0.1**; o `Design` 9.0.4 traz o EF Core **9.0.4**. Como o `Design` tem `PrivateAssets=all`, a dependência dele **não chega** aos projetos que referenciam a Infra. Resultado: a Infra compila contra o EF 9.0.4, mas o projeto de testes de integração resolve o mínimo do Npgsql (9.0.1) e falha com **CS1705** (*usa uma versão mais recente do que o assembly referenciado*), precedido de avisos **MSB3277**. Com as duas linhas acima e o *transitive pinning*, todo o repositório usa a mesma versão.

### 3.1.2 `Recorra.Subscriptions.Infra.Data.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="Npgsql.EntityFrameworkCore.PostgreSQL" />
    <PackageReference Include="EFCore.NamingConventions" />
    <PackageReference Include="Microsoft.EntityFrameworkCore.Design">
      <PrivateAssets>all</PrivateAssets>
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
    </PackageReference>
  </ItemGroup>

  <ItemGroup>
    <!-- Repositórios e consultas são internal; só os testes de integração os enxergam. -->
    <InternalsVisibleTo Include="Recorra.Subscriptions.IntegrationTests" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\Recorra.Subscriptions.Application\Recorra.Subscriptions.Application.csproj" />
  </ItemGroup>

</Project>
```

> **`PrivateAssets=all` no `Design`:** o pacote só é usado pela ferramenta de migrations em tempo de desenvolvimento. Assim ele não "vaza" para a API, que referencia este projeto.

> **`InternalsVisibleTo`:** as classes concretas (`PlanRepository`, `UnitOfWork`...) serão `internal`. Ninguém fora da Infra deve instanciá-las diretamente: a API recebe as **interfaces** pela injeção de dependência. Os testes de integração são a exceção, e o `InternalsVisibleTo` libera o acesso só para eles.

### 3.1.3 `Recorra.Subscriptions.IntegrationTests.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="Testcontainers.PostgreSql" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\src\Recorra.Subscriptions.Application\Recorra.Subscriptions.Application.csproj" />
    <ProjectReference Include="..\..\src\Recorra.Subscriptions.Infra.Data\Recorra.Subscriptions.Infra.Data.csproj" />
  </ItemGroup>

</Project>
```

> 🛡️ **Se a restauração acusar NU1902/NU1903** (*package has a known vulnerability*) em algum pacote **transitivo**, isso é a auditoria de segurança do NuGet funcionando, e o `TreatWarningsAsErrors` a transforma em erro. A correção certa não é desligar o aviso: descubra o pacote com `dotnet list package --vulnerable --include-transitive` e acrescente ao `Directory.Packages.props` um `PackageVersion` com a versão corrigida. O *transitive pinning* faz essa versão valer em todo o repositório.

### 3.1.4 Ferramenta `dotnet-ef` (local ao repositório)

Na raiz do repositório:

```bash
dotnet new tool-manifest
dotnet tool install dotnet-ef --version 9.0.4
```

Isso cria `.config/dotnet-tools.json`. **Faça commit desse arquivo.** Qualquer pessoa (ou o CI) que clonar o repositório roda `dotnet tool restore` e tem **a mesma versão** da ferramenta, sem instalar nada globalmente.

```bash
dotnet ef --version   # deve mostrar 9.0.4
```

---

## 3.2 Ajuste no domínio: construtores para o EF Core

Ao ler uma linha do banco, o EF Core precisa **criar** o objeto antes de preencher as propriedades. Ele tenta usar um construtor cujos parâmetros correspondam às colunas. Os construtores privados dos nossos agregados recebem um `Money`, que será um *complex type* (3.3.3), e o EF não consegue passá-lo pelo construtor. Então vamos oferecer um **construtor vazio e privado**, usado apenas pelo ORM.

### 3.2.1 SeedWork

No `Entity.cs`, acrescente logo abaixo do construtor existente:

```csharp
    /// <summary>Usado apenas por ORMs: o Id é preenchido a partir do banco.</summary>
    protected Entity()
    {
    }
```

No `AggregateRoot.cs`, acrescente:

```csharp
    /// <summary>Usado apenas por ORMs.</summary>
    protected AggregateRoot()
    {
    }
```

### 3.2.2 Agregados

No `Plan.cs`, acrescente acima do construtor existente:

```csharp
#pragma warning disable CS8618 // Usado apenas pelo EF Core, que preenche as propriedades a partir do banco.
    private Plan()
    {
    }
#pragma warning restore CS8618
```

Faça o mesmo em `Customer.cs` (`private Customer()`) e `Subscription.cs` (`private Subscription()`).

> **Por que o `#pragma`?** Com `Nullable` ativado, um construtor que não inicializa `Name` (um `string` não anulável) gera o aviso CS8618, que vira erro com `TreatWarningsAsErrors`. Aqui sabemos que o EF preenche tudo logo em seguida. O `#pragma` desliga o aviso **só nessas três linhas** e documenta o motivo. É melhor do que inicializar com `= null!`, que engana o compilador no arquivo inteiro.

> **Isso não fere o DDD?** O construtor é `private`: nenhum código de negócio consegue criar um `Plan` vazio. Ele só existe para o ORM, que o acessa por reflection. É a concessão mínima e explícita ao framework.

Rode `dotnet test`: os testes das Partes 1 e 2 continuam verdes.

---

## 3.3 O `DbContext` e o mapeamento

### 3.3.1 Estrutura do projeto

```
Recorra.Subscriptions.Infra.Data/
├── DependencyInjection.cs
├── Persistence/
│   ├── SubscriptionsDbContext.cs
│   ├── SubscriptionsDbContextOptions.cs
│   ├── SubscriptionsDbContextFactory.cs      (design time: migrations)
│   ├── UnitOfWork.cs
│   ├── Converters/                           (IDs e DateTimeOffset)
│   ├── Configurations/                       (um arquivo por agregado)
│   └── Migrations/                           (gerado pelo dotnet ef)
├── Repositories/                             (lado de escrita)
└── Queries/                                  (lado de leitura)
```

Apague o `Class1.cs` do projeto.

### 3.3.2 Conversores

Um **value converter** ensina o EF a transformar um tipo do domínio em um tipo que o banco entende, e vice-versa.

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Persistence/Converters/IdConverters.cs`:

```csharp
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Converters;

// Cada Id fortemente tipado vira um uuid no banco, e volta a ser o tipo do domínio na leitura.

internal sealed class TenantIdConverter()
    : ValueConverter<TenantId, Guid>(id => id.Value, value => new TenantId(value))
{
}

internal sealed class PlanIdConverter()
    : ValueConverter<PlanId, Guid>(id => id.Value, value => new PlanId(value))
{
}

internal sealed class CustomerIdConverter()
    : ValueConverter<CustomerId, Guid>(id => id.Value, value => new CustomerId(value))
{
}

internal sealed class SubscriptionIdConverter()
    : ValueConverter<SubscriptionId, Guid>(id => id.Value, value => new SubscriptionId(value))
{
}
```

> **Sintaxe:** `class X() : Base(args) { }` é um *primary constructor* (C# 12) sem parâmetros que repassa as duas lambdas ao construtor da classe base. A classe não precisa de corpo: toda a lógica está nas lambdas. A primeira lambda converte **para o banco**; a segunda, **do banco**.

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Persistence/Converters/UtcDateTimeOffsetConverter.cs`:

```csharp
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Converters;

/// <summary>
/// O Npgsql só aceita gravar DateTimeOffset em 'timestamptz' com offset zero (UTC).
/// Este conversor normaliza qualquer offset antes de gravar.
/// </summary>
internal sealed class UtcDateTimeOffsetConverter()
    : ValueConverter<DateTimeOffset, DateTimeOffset>(value => value.ToUniversalTime(), value => value)
{
}
```

> ⚠️ **Um erro clássico do Npgsql:** `Cannot write DateTime with Kind=Local / DateTimeOffset with Offset=-03:00:00 to PostgreSQL type 'timestamp with time zone', only offset 0 (UTC) is supported.` O Postgres guarda `timestamptz` sempre em UTC, e o Npgsql (desde a versão 6) se recusa a converter de forma implícita para não esconder bugs de fuso. Em produção nossos horários já vêm em UTC (`TimeProvider.GetUtcNow()`), mas os **testes de domínio** usam `-03:00` (`TestClock`). O conversor deixa a infraestrutura robusta para qualquer offset. Na leitura, o valor volta em UTC; como `DateTimeOffset` compara **instantes**, `12:00-03:00` é igual a `15:00Z`.

### 3.3.3 Configuração de `Plan`

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Persistence/Configurations/PlanConfiguration.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Configurations;

internal sealed class PlanConfiguration : IEntityTypeConfiguration<Plan>
{
    public void Configure(EntityTypeBuilder<Plan> builder)
    {
        builder.ToTable("plans");

        builder.HasKey(plan => plan.Id);
        builder.Property(plan => plan.Id).ValueGeneratedNever();

        builder.Property(plan => plan.TenantId).IsRequired();
        builder.Property(plan => plan.Name).HasMaxLength(Plan.NameMaxLength).IsRequired();

        builder.ComplexProperty(plan => plan.Price, price =>
        {
            price.Property(money => money.Amount).HasPrecision(12, 2);
            price.Property(money => money.Currency).HasMaxLength(3).IsFixedLength();
        });

        builder.Property(plan => plan.Cycle).HasConversion<string>().HasMaxLength(20);
        builder.Property(plan => plan.TrialDays);
        builder.Property(plan => plan.IsActive);
        builder.Property(plan => plan.CreatedAt);

        builder.ConfigureConcurrencyToken();
        builder.Ignore(plan => plan.DomainEvents);

        builder.HasIndex(plan => plan.TenantId);
    }
}
```

**Linha por linha, o que importa:**

| Configuração | Por quê |
|---|---|
| `ValueGeneratedNever()` | O Id é gerado **pelo domínio** (UUID v7), não pelo banco |
| `Property(...)` em **todas** as propriedades | Por convenção, o EF só mapeia propriedades com `get` **e** `set`. As nossas têm só `get` (imutáveis); declarando explicitamente, o EF passa a usar o *backing field* gerado pelo compilador |
| `ComplexProperty(Price)` | **Complex type** (EF Core 8+): o `Money` vira duas colunas na própria tabela (`price_amount`, `price_currency`), sem tabela nem Id próprios. É exatamente a semântica de um Value Object |
| `HasPrecision(12, 2)` | `numeric(12,2)`: até 9.999.999.999,99, sempre com 2 casas, e nunca ponto flutuante |
| `HasConversion<string>()` | Grava `'Monthly'` em vez de `1` |
| `Ignore(DomainEvents)` | Eventos de domínio não são colunas. Sem isso, o EF tenta mapear a coleção como um relacionamento e falha |
| `HasIndex(TenantId)` | **Toda** consulta filtra por tenant; sem índice, cada uma vira uma varredura da tabela inteira |

> **Complex type × Owned type:** antes do EF Core 8, Value Objects eram mapeados com `OwnsOne`. *Owned types* são, por dentro, **entidades** com uma chave escondida, e isso traz efeitos colaterais (não podem ser compartilhados entre duas propriedades, aparecem no rastreamento de mudanças como entidades). *Complex types* foram criados justamente para Value Objects: não têm identidade, e são comparados por valor.

### 3.3.4 Token de concorrência (`xmin`)

Todo agregado terá o mesmo token de concorrência. Para não repetir, crie uma extensão.

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Persistence/Configurations/ConcurrencyTokenExtensions.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Configurations;

internal static class ConcurrencyTokenExtensions
{
    public const string PropertyName = "Version";

    /// <summary>
    /// Concorrência otimista com a coluna de sistema 'xmin' do PostgreSQL: o id da transação
    /// que gravou a linha por último. Não é uma coluna nossa; o Postgres a mantém sozinho.
    /// </summary>
    public static void ConfigureConcurrencyToken<TEntity>(this EntityTypeBuilder<TEntity> builder)
        where TEntity : class
    {
        builder.Property<uint>(PropertyName)
            .HasColumnName("xmin")
            .HasColumnType("xid")
            .IsRowVersion();
    }
}
```

**Como funciona a concorrência otimista:**

```
Requisição A                                Requisição B
SELECT ..., xmin FROM subscriptions         SELECT ..., xmin FROM subscriptions
   → status = Active, xmin = 900               → status = Active, xmin = 900
cancela a assinatura                        marca como inadimplente
UPDATE subscriptions SET status='Canceled'
  WHERE id = @id AND xmin = 900  → 1 linha ✅  (xmin agora é 901)
                                            UPDATE subscriptions SET status='PastDue'
                                              WHERE id = @id AND xmin = 900  → 0 linhas ❌
                                            EF lança DbUpdateConcurrencyException
```

Sem o token, a requisição B **sobrescreveria** silenciosamente o cancelamento, e a assinatura cancelada voltaria a cobrar o cliente. Isso se chama **lost update** (atualização perdida).

> **Por que `xmin` e não uma coluna `version` nossa?** O Postgres já atualiza o `xmin` a cada `UPDATE`, de graça e de forma atômica. Uma coluna própria exigiria incrementá-la a cada gravação. A propriedade `Version` é uma **shadow property**: existe no modelo do EF, mas não no domínio, que continua sem saber nada de banco.

> O Npgsql reconhece `xmin` como coluna de sistema: ela pode aparecer no código C# da migration (com `rowVersion: true`), mas o Npgsql a **ignora ao gerar o SQL**, e ela nunca é criada por nós.

### 3.3.5 Configuração de `Customer`

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Persistence/Configurations/CustomerConfiguration.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Configurations;

internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public const string UniqueDocumentIndex = "ux_customers_tenant_document";

    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable("customers");

        builder.HasKey(customer => customer.Id);
        builder.Property(customer => customer.Id).ValueGeneratedNever();

        builder.Property(customer => customer.TenantId).IsRequired();
        builder.Property(customer => customer.Name).HasMaxLength(Customer.NameMaxLength).IsRequired();

        // Value Objects de uma única coluna: value converter.
        builder.Property(customer => customer.Document)
            .HasConversion(document => document.Value, value => Document.Parse(value))
            .HasMaxLength(14)
            .IsRequired();

        builder.Property(customer => customer.Email)
            .HasConversion(email => email.Value, value => Email.Parse(value))
            .HasMaxLength(Email.MaxLength)
            .IsRequired();

        builder.Property(customer => customer.CreatedAt);

        builder.ConfigureConcurrencyToken();
        builder.Ignore(customer => customer.DomainEvents);

        // A garantia definitiva contra CPF/CNPJ duplicado no mesmo tenant (seção 2.9).
        builder.HasIndex(customer => new { customer.TenantId, customer.Document })
            .IsUnique()
            .HasDatabaseName(UniqueDocumentIndex);
    }
}
```

> **Complex type ou converter?** `Money` tem **dois** valores (quantia e moeda), então vira duas colunas com `ComplexProperty`. `Document` e `Email` têm **um** valor cada; um converter para `string` é mais simples. O `Document.Parse` na leitura também revalida o dado vindo do banco, e o tipo (CPF/CNPJ) é deduzido do tamanho, então não precisa de coluna própria.

### 3.3.6 Configuração de `Subscription`

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Persistence/Configurations/SubscriptionConfiguration.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Configurations;

internal sealed class SubscriptionConfiguration : IEntityTypeConfiguration<Subscription>
{
    public void Configure(EntityTypeBuilder<Subscription> builder)
    {
        builder.ToTable("subscriptions");

        builder.HasKey(subscription => subscription.Id);
        builder.Property(subscription => subscription.Id).ValueGeneratedNever();

        builder.Property(subscription => subscription.TenantId).IsRequired();
        builder.Property(subscription => subscription.CustomerId).IsRequired();
        builder.Property(subscription => subscription.PlanId).IsRequired();

        builder.ComplexProperty(subscription => subscription.Price, price =>
        {
            price.Property(money => money.Amount).HasPrecision(12, 2);
            price.Property(money => money.Currency).HasMaxLength(3).IsFixedLength();
        });

        builder.Property(subscription => subscription.Cycle).HasConversion<string>().HasMaxLength(20);
        builder.Property(subscription => subscription.Status).HasConversion<string>().HasMaxLength(20);

        builder.Property(subscription => subscription.StartDate);
        builder.Property(subscription => subscription.TrialEndsOn);
        builder.Property(subscription => subscription.BillingAnchor);
        builder.Property(subscription => subscription.LastPaidPeriodIndex);
        builder.Property(subscription => subscription.CancellationReason)
            .HasMaxLength(Subscription.CancellationReasonMaxLength);
        builder.Property(subscription => subscription.CanceledAt);
        builder.Property(subscription => subscription.CreatedAt);

        builder.ConfigureConcurrencyToken();
        builder.Ignore(subscription => subscription.DomainEvents);

        // Chaves estrangeiras: dentro do MESMO bounded context, a integridade é do banco.
        // Entre serviços diferentes, nunca (cada um tem seu banco).
        builder.HasOne<Customer>()
            .WithMany()
            .HasForeignKey(subscription => subscription.CustomerId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Plan>()
            .WithMany()
            .HasForeignKey(subscription => subscription.PlanId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(subscription => new { subscription.TenantId, subscription.Status });
    }
}
```

> **`HasOne<Customer>().WithMany()` sem propriedades de navegação:** o agregado `Subscription` guarda só o `CustomerId` (Parte 1: agregados se referenciam por Id). O EF cria a chave estrangeira no banco sem exigir que o domínio tenha uma propriedade `Customer`.

> **`DateOnly`** vira `date` no Postgres, nativamente. Nada a configurar.

> **Índice `(tenant_id, status)`:** atende exatamente a listagem filtrada por status da seção 2.10.4. Índices devem nascer das **consultas reais**, não de palpite.

### 3.3.7 O `DbContext`

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Persistence/SubscriptionsDbContext.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Persistence.Converters;

namespace Recorra.Subscriptions.Infra.Data.Persistence;

public sealed class SubscriptionsDbContext(DbContextOptions<SubscriptionsDbContext> options)
    : DbContext(options)
{
    public const string Schema = "subscriptions";

    public DbSet<Plan> Plans => Set<Plan>();

    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Subscription> Subscriptions => Set<Subscription>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SubscriptionsDbContext).Assembly);
    }

    /// <summary>
    /// Convenções globais: valem para TODA propriedade daquele tipo, em qualquer entidade.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<TenantId>().HaveConversion<TenantIdConverter>();
        configurationBuilder.Properties<PlanId>().HaveConversion<PlanIdConverter>();
        configurationBuilder.Properties<CustomerId>().HaveConversion<CustomerIdConverter>();
        configurationBuilder.Properties<SubscriptionId>().HaveConversion<SubscriptionIdConverter>();

        // Também se aplica a DateTimeOffset? (o EF trata o tipo anulável junto).
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
    }
}
```

> **`ConfigureConventions` × configurar em cada entidade:** o `TenantId` aparece nas três tabelas e o `DateTimeOffset` em várias colunas. Declarando o conversor **uma vez por tipo**, ninguém esquece de configurar uma coluna nova. É o mesmo princípio dos `Directory.Build.props`: regra central em vez de repetição.

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Persistence/SubscriptionsDbContextOptions.cs`:

```csharp
using Microsoft.EntityFrameworkCore;

namespace Recorra.Subscriptions.Infra.Data.Persistence;

/// <summary>
/// Configuração única do provedor, compartilhada pela API, pelas migrations e pelos testes.
/// Se cada um configurasse por conta própria, o snake_case de um lado e não do outro
/// geraria tabelas que "não existem".
/// </summary>
public static class SubscriptionsDbContextOptions
{
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder builder, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        return builder
            .UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsHistoryTable("__ef_migrations_history", SubscriptionsDbContext.Schema))
            .UseSnakeCaseNamingConvention();
    }
}
```

### 3.3.8 Fábrica de design time (para as migrations)

A ferramenta `dotnet ef` precisa criar o `DbContext` **sem rodar a API**. Ela procura uma implementação de `IDesignTimeDbContextFactory` no projeto.

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Persistence/SubscriptionsDbContextFactory.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Recorra.Subscriptions.Infra.Data.Persistence;

/// <summary>Usada apenas pelo 'dotnet ef' (migrations), nunca em tempo de execução.</summary>
public sealed class SubscriptionsDbContextFactory : IDesignTimeDbContextFactory<SubscriptionsDbContext>
{
    private const string EnvironmentVariable = "RECORRA_SUBSCRIPTIONS_DB";

    // Apenas para desenvolvimento local (docker-compose da Parte 0).
    private const string LocalDevelopmentConnection =
        "Host=localhost;Port=5432;Database=recorra_subscriptions;Username=recorra;Password=recorra";

    public SubscriptionsDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(EnvironmentVariable)
            ?? LocalDevelopmentConnection;

        var builder = new DbContextOptionsBuilder<SubscriptionsDbContext>();
        SubscriptionsDbContextOptions.Configure(builder, connectionString);

        return new SubscriptionsDbContext(builder.Options);
    }
}
```

> Para gerar uma migration, o banco **não** é acessado; a string de conexão só é usada no `database update`. Em outros ambientes, defina a variável `RECORRA_SUBSCRIPTIONS_DB`.

---

## 3.4 Unit of Work e tradução de erros do banco

### 3.4.1 Exceções de persistência (na Application)

A Application não pode conhecer o `DbUpdateConcurrencyException` (é do EF) nem o `PostgresException` (é do Npgsql). A Infra vai **traduzir** esses erros para exceções definidas na Application, e um novo behavior as converte em `Result`.

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Abstractions/PersistenceExceptions.cs`:

```csharp
namespace Recorra.BuildingBlocks.Application.Abstractions;

/// <summary>O registro foi alterado por outra operação entre a leitura e a gravação.</summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>Uma restrição de unicidade do banco foi violada.</summary>
public sealed class UniqueConstraintViolationException : Exception
{
    public UniqueConstraintViolationException(string? constraintName, Exception? innerException = null)
        : base("Já existe um registro com estes dados.", innerException)
    {
        ConstraintName = constraintName;
    }

    public string? ConstraintName { get; }
}
```

### 3.4.2 `PersistenceConflictBehavior`

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Behaviors/PersistenceConflictBehavior.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Behaviors;

/// <summary>
/// Converte conflitos detectados no commit (concorrência otimista e unicidade)
/// em Result do tipo Conflict (HTTP 409).
/// </summary>
public sealed class PersistenceConflictBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public async Task<TResponse> Handle(
        TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        try
        {
            return await next();
        }
        catch (ConcurrencyConflictException exception)
        {
            return TResponse.Failure(Error.Conflict("concurrency_conflict", exception.Message));
        }
        catch (UniqueConstraintViolationException exception)
        {
            return TResponse.Failure(Error.Conflict("unique_constraint_violation", exception.Message));
        }
    }
}
```

Ele precisa ficar **imediatamente por fora** do `UnitOfWorkBehavior`, porque é no commit que essas exceções nascem. No `DependencyInjection.cs` da Application (seção 2.11.1), atualize a cadeia de behaviors:

```csharp
        services
            .AddPipelineBehavior(typeof(LoggingBehavior<,>))
            .AddPipelineBehavior(typeof(DomainExceptionBehavior<,>))
            .AddPipelineBehavior(typeof(ValidationBehavior<,>))
            .AddPipelineBehavior(typeof(PersistenceConflictBehavior<,>))
            .AddPipelineBehavior(typeof(UnitOfWorkBehavior<,>));
```

#### 🔴🟢 Teste do behavior

No `MediatorTestDoubles.cs` (Parte 2), acrescente:

```csharp
internal sealed class ConflictingUnitOfWork : IUnitOfWork
{
    public Task CommitAsync(CancellationToken cancellationToken) =>
        throw new ConcurrencyConflictException("Alterado por outra operação.");
}
```

No `MediatorTests.cs`, acrescente:

```csharp
    [Fact(DisplayName = nameof(PersistenceConflict_OnCommit_ShouldBecomeConflictError))]
    [Trait("BuildingBlocks", "Mediator")]
    public async Task PersistenceConflict_OnCommit_ShouldBecomeConflictError()
    {
        using var provider = BuildProvider(services =>
        {
            // O último registro vence: substitui o FakeUnitOfWork.
            services.AddSingleton<IUnitOfWork, ConflictingUnitOfWork>();
            services
                .AddPipelineBehavior(typeof(PersistenceConflictBehavior<,>))
                .AddPipelineBehavior(typeof(UnitOfWorkBehavior<,>));
        });
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var result = await sender.Send(new DeleteThingCommand());

        result.Error!.Type.ShouldBe(ErrorType.Conflict);
        result.Error.Code.ShouldBe("concurrency_conflict");
    }
```

### 3.4.3 `UnitOfWork`

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Persistence/UnitOfWork.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Recorra.BuildingBlocks.Application.Abstractions;

namespace Recorra.Subscriptions.Infra.Data.Persistence;

internal sealed class UnitOfWork(SubscriptionsDbContext dbContext) : IUnitOfWork
{
    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Na Parte 5, os eventos de domínio serão gravados no Outbox AQUI,
            // na mesma transação deste SaveChanges.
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
    }
}
```

> **A ordem dos `catch` importa:** `DbUpdateConcurrencyException` **herda** de `DbUpdateException`. Se o `catch (DbUpdateException)` viesse primeiro, ele capturaria também os conflitos de concorrência (o compilador, aliás, recusa essa ordem com o erro CS0160).

> **`when (... is PostgresException { SqlState: ... } postgres)`:** um *exception filter* com *property pattern*. Só entra no `catch` se o erro interno for do Postgres **e** o código for `23505` (violação de unicidade). Qualquer outro `DbUpdateException` (chave estrangeira, coluna nula...) continua subindo como erro 500, porque é bug, e não conflito esperado.

> **Um único `SaveChanges` = uma única transação.** Tudo o que o caso de uso alterou é gravado ou nada é. Por isso o commit fica no behavior, uma vez por comando, e nunca dentro dos repositórios.

---

## 3.5 Repositórios (lado de escrita)

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Repositories/PlanRepository.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Repositories;

internal sealed class PlanRepository(SubscriptionsDbContext dbContext) : IPlanRepository
{
    public Task AddAsync(Plan plan, CancellationToken cancellationToken)
    {
        dbContext.Plans.Add(plan);
        return Task.CompletedTask;
    }

    public Task<Plan?> GetByIdAsync(TenantId tenantId, PlanId planId, CancellationToken cancellationToken) =>
        dbContext.Plans.FirstOrDefaultAsync(
            plan => plan.TenantId == tenantId && plan.Id == planId, cancellationToken);
}
```

> **`Add` e não `AddAsync`?** O `AddAsync` do EF só faz sentido com geradores de valor que acessam o banco (como sequências *hi-lo*). Nossos Ids vêm do domínio, então o `Add` síncrono basta: ele só marca o objeto como "a inserir"; nada vai ao banco até o commit. A interface continua assíncrona porque outra implementação (um banco de documentos, por exemplo) poderia precisar.

> **Comparar `plan.Id == planId` com IDs fortemente tipados funciona na consulta?** Sim: o EF aplica o conversor ao parâmetro e gera `WHERE p.id = @planId` com um `uuid`. O domínio continua tipado, e o SQL continua simples e indexável.

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Repositories/CustomerRepository.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Repositories;

internal sealed class CustomerRepository(SubscriptionsDbContext dbContext) : ICustomerRepository
{
    public Task AddAsync(Customer customer, CancellationToken cancellationToken)
    {
        dbContext.Customers.Add(customer);
        return Task.CompletedTask;
    }

    public Task<Customer?> GetByIdAsync(TenantId tenantId, CustomerId customerId, CancellationToken cancellationToken) =>
        dbContext.Customers.FirstOrDefaultAsync(
            customer => customer.TenantId == tenantId && customer.Id == customerId, cancellationToken);

    public Task<bool> ExistsWithDocumentAsync(TenantId tenantId, Document document, CancellationToken cancellationToken) =>
        dbContext.Customers.AnyAsync(
            customer => customer.TenantId == tenantId && customer.Document == document, cancellationToken);
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Repositories/SubscriptionRepository.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Repositories;

internal sealed class SubscriptionRepository(SubscriptionsDbContext dbContext) : ISubscriptionRepository
{
    public Task AddAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        dbContext.Subscriptions.Add(subscription);
        return Task.CompletedTask;
    }

    public Task<Subscription?> GetByIdAsync(
        TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken) =>
        dbContext.Subscriptions.FirstOrDefaultAsync(
            subscription => subscription.TenantId == tenantId && subscription.Id == subscriptionId,
            cancellationToken);
}
```

> **Repositórios carregam com rastreamento** (sem `AsNoTracking`). É de propósito: os comandos alteram o agregado carregado, e o EF precisa rastreá-lo para gerar o `UPDATE` no commit.

---

## 3.6 Consultas (lado de leitura)

Aqui o CQRS aparece de verdade. As consultas:
- usam `AsNoTracking()`: nada é rastreado, porque nada será alterado (menos memória, menos CPU);
- **projetam direto para o DTO** com `Select`: o SQL busca só as colunas necessárias, e o agregado nunca é montado;
- podem **juntar tabelas** de agregados diferentes, coisa que um repositório (um por agregado) nunca faria.

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Queries/PlanQueries.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Queries;

internal sealed class PlanQueries(SubscriptionsDbContext dbContext) : IPlanQueries
{
    public Task<PlanResponse?> GetByIdAsync(TenantId tenantId, PlanId planId, CancellationToken cancellationToken) =>
        dbContext.Plans
            .AsNoTracking()
            .Where(plan => plan.TenantId == tenantId && plan.Id == planId)
            .Select(plan => new PlanResponse(
                plan.Id.Value,
                plan.Name,
                plan.Price.Amount,
                plan.Price.Currency,
                plan.Cycle,
                plan.TrialDays,
                plan.IsActive,
                plan.CreatedAt))
            .FirstOrDefaultAsync(cancellationToken);
}
```

> **E o `plan.Id.Value`?** O EF não sabe traduzir `.Value` para SQL (é um membro do nosso tipo convertido). Mas no `Select` **final** de uma consulta, o EF pode avaliar no cliente: ele busca a coluna `id`, monta o `PlanId` com o conversor e só então lê `.Value` em memória. Isso só é permitido na projeção final; em um `Where`, a mesma expressão daria erro de tradução.

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Queries/SubscriptionQueries.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Subscriptions;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Queries;

internal sealed class SubscriptionQueries(SubscriptionsDbContext dbContext) : ISubscriptionQueries
{
    public Task<SubscriptionResponse?> GetByIdAsync(
        TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken) =>
        dbContext.Subscriptions
            .AsNoTracking()
            .Where(subscription => subscription.TenantId == tenantId && subscription.Id == subscriptionId)
            .Select(subscription => new SubscriptionResponse(
                subscription.Id.Value,
                subscription.CustomerId.Value,
                subscription.PlanId.Value,
                subscription.Status,
                subscription.Price.Amount,
                subscription.Price.Currency,
                subscription.Cycle,
                subscription.StartDate,
                subscription.TrialEndsOn,
                subscription.BillingAnchor,
                subscription.LastPaidPeriodIndex,
                subscription.CanceledAt,
                subscription.CreatedAt))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<PagedResult<SubscriptionSummary>> ListAsync(
        TenantId tenantId, SubscriptionStatus? status, PageRequest page, CancellationToken cancellationToken)
    {
        var subscriptions = dbContext.Subscriptions
            .AsNoTracking()
            .Where(subscription => subscription.TenantId == tenantId);

        // Filtro opcional montado em código: o SQL só tem a condição quando ela existe.
        if (status is not null)
            subscriptions = subscriptions.Where(subscription => subscription.Status == status.Value);

        var totalItems = await subscriptions.LongCountAsync(cancellationToken);

        var items = await (
                from subscription in subscriptions
                join customer in dbContext.Customers on subscription.CustomerId equals customer.Id
                join plan in dbContext.Plans on subscription.PlanId equals plan.Id
                orderby subscription.CreatedAt descending, subscription.Id
                select new SubscriptionSummary(
                    subscription.Id.Value,
                    customer.Id.Value,
                    customer.Name,
                    plan.Id.Value,
                    plan.Name,
                    subscription.Status,
                    subscription.Price.Amount,
                    subscription.Price.Currency,
                    subscription.CreatedAt))
            .Skip(page.Skip)
            .Take(page.PageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<SubscriptionSummary>(items, page.Page, page.PageSize, totalItems);
    }
}
```

**O SQL gerado** (simplificado) mostra o ganho do lado de leitura: uma única ida ao banco, só com as colunas da tela.

```sql
SELECT s.id, c.id, c.name, p.id, p.name, s.status, s.price_amount, s.price_currency, s.created_at
FROM subscriptions.subscriptions AS s
INNER JOIN subscriptions.customers AS c ON s.customer_id = c.id
INNER JOIN subscriptions.plans AS p ON s.plan_id = p.id
WHERE s.tenant_id = @tenantId AND s.status = @status
ORDER BY s.created_at DESC, s.id
LIMIT @take OFFSET @skip
```

> **Por que ordenar também por `Id`?** Paginação **precisa** de uma ordenação total. Se duas assinaturas tiverem o mesmo `created_at`, o banco pode devolvê-las em ordens diferentes a cada consulta, e uma linha pode aparecer em duas páginas ou em nenhuma. O `Id` desempata.

> 💡 **Para ver o SQL de verdade**, chame `.ToQueryString()` em uma consulta (antes do `ToListAsync`) durante a depuração, ou ative o log do EF na Parte 4.

> **`OFFSET` em tabelas grandes:** para pular 100.000 linhas, o banco precisa ler 100.000 linhas. Para listagens enormes existe a paginação por **cursor** (*keyset*: `WHERE (created_at, id) < (@ultimoCreatedAt, @ultimoId)`). Para o painel de um merchant, `OFFSET` com `PageSize` limitado a 100 é suficiente. Na Parte 13, o teste de carga vai mostrar onde está o limite.

---

## 3.7 Injeção de dependência da Infra

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/DependencyInjection.cs`:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Application.Subscriptions;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Persistence;
using Recorra.Subscriptions.Infra.Data.Queries;
using Recorra.Subscriptions.Infra.Data.Repositories;

namespace Recorra.Subscriptions.Infra.Data;

public static class DependencyInjection
{
    public static IServiceCollection AddSubscriptionsInfrastructure(
        this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<SubscriptionsDbContext>(options =>
            SubscriptionsDbContextOptions.Configure(options, connectionString));

        // Escrita
        services.AddScoped<IPlanRepository, PlanRepository>();
        services.AddScoped<ICustomerRepository, CustomerRepository>();
        services.AddScoped<ISubscriptionRepository, SubscriptionRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        // Leitura
        services.AddScoped<IPlanQueries, PlanQueries>();
        services.AddScoped<ISubscriptionQueries, SubscriptionQueries>();

        return services;
    }
}
```

> **Tudo *scoped*, e todos recebem o mesmo `DbContext` dentro de uma requisição.** É isso que faz o Unit of Work funcionar: o repositório adiciona o plano **no** `DbContext` da requisição, e o `UnitOfWork` chama `SaveChanges` **no mesmo** `DbContext`. Se o `UnitOfWork` recebesse outra instância, o commit não gravaria nada.

Rode `dotnet build`.

---

## 3.8 Migrations

### 3.8.1 Gerando a primeira migration

Na raiz do repositório:

```bash
dotnet ef migrations add InitialCreate \
  --project services/subscriptions/src/Recorra.Subscriptions.Infra.Data \
  --output-dir Persistence/Migrations
```

> No PowerShell, use crase (`` ` ``) no lugar da `\`, ou escreva tudo em uma linha.

**Pelo Visual Studio (Console do Gerenciador de Pacotes):** os comandos `Add-Migration` e `Update-Database` exigem o pacote `Microsoft.EntityFrameworkCore.Tools`. Prefira o `dotnet ef` no terminal integrado (**Exibir → Terminal**): é o mesmo comando que o CI usará, sem pacote extra.

São gerados três arquivos em `Persistence/Migrations/`:

| Arquivo | Conteúdo |
|---|---|
| `2026..._InitialCreate.cs` | Métodos `Up()` (aplicar) e `Down()` (desfazer) |
| `2026..._InitialCreate.Designer.cs` | Foto do modelo naquela migration |
| `SubscriptionsDbContextModelSnapshot.cs` | Foto do modelo **atual**; é comparada com o código na próxima migration |

### 3.8.2 Revise a migration (sempre)

Abra o `..._InitialCreate.cs` e confira. Migration é código que **altera produção**; nunca faça commit sem ler. Você deve encontrar:

- [ ] `EnsureSchema(name: "subscriptions")`
- [ ] tabelas `plans`, `customers` e `subscriptions` com colunas em `snake_case` (`tenant_id`, `price_amount`, `billing_anchor`...)
- [ ] `price_amount` como `numeric(12,2)` e `price_currency` como `character(3)`
- [ ] `status` e `cycle` como `character varying(20)`
- [ ] **nenhuma** coluna `version`; se aparecer uma coluna `xmin` do tipo `xid` com `rowVersion: true`, está correto: o Npgsql não a cria no SQL, porque ela já existe em toda tabela do Postgres
- [ ] índice único `ux_customers_tenant_document` em `(tenant_id, document)`
- [ ] chaves estrangeiras de `subscriptions` para `customers` e `plans`, com `ReferentialAction.Restrict`
- [ ] índice `(tenant_id, status)` em `subscriptions`

Se algo estiver diferente, **não edite a migration à mão**: corrija a configuração, apague a pasta `Migrations` e gere de novo (enquanto ela ainda não foi aplicada em nenhum ambiente compartilhado).

### 3.8.3 Aplicando no banco local

Com a infraestrutura da Parte 0 rodando (`docker compose -f deploy/docker/docker-compose.infra.yml up -d`):

```bash
dotnet ef database update --project services/subscriptions/src/Recorra.Subscriptions.Infra.Data
```

Confira no Postgres:

```bash
docker exec -it recorra-postgres psql -U recorra -d recorra_subscriptions -c "\dt subscriptions.*"
```

```
                 List of relations
    Schema     |          Name           | Type  |  Owner
---------------+-------------------------+-------+---------
 subscriptions | __ef_migrations_history | table | recorra
 subscriptions | customers               | table | recorra
 subscriptions | plans                   | table | recorra
 subscriptions | subscriptions           | table | recorra
```

E a estrutura de uma tabela:

```bash
docker exec -it recorra-postgres psql -U recorra -d recorra_subscriptions -c "\d subscriptions.subscriptions"
```

> ⚠️ **Migrations em produção: nunca no `Program.cs` da API.** Chamar `Database.Migrate()` na inicialização é tentador, mas com 3 réplicas da API subindo ao mesmo tempo, as três tentam migrar juntas; e a API passaria a precisar de permissão de alterar o schema. Na Parte 15, o CI vai gerar um **script SQL idempotente** (`dotnet ef migrations script --idempotent`) e aplicá-lo em um passo separado, **antes** do deploy.

```bash
git add .
git commit -m "feat(subscriptions): infraestrutura de dados com EF Core, Postgres e migration inicial"
```

---

## 3.9 Testes de integração com Testcontainers

### 3.9.1 Por que um banco de verdade?

| Abordagem | Problema |
|---|---|
| Provider **InMemory** do EF | Não tem índice único, chave estrangeira, transação nem `xmin`. **Todos** os testes desta seção passariam com ele, inclusive os que deveriam falhar |
| **SQLite** em memória | Outro dialeto de SQL: sem `numeric(12,2)` real, sem schemas, sem `xmin` |
| Banco compartilhado de desenvolvimento | Testes dependem do estado do banco e interferem uns nos outros |
| **Testcontainers** ✅ | Sobe um container Postgres **idêntico ao de produção**, só para a execução dos testes, e o destrói no fim |

### 3.9.2 Fixture do Postgres

A *collection fixture* do xUnit cria **um** container para todas as classes de teste da coleção (subir um Postgres leva alguns segundos; um por teste seria lento demais).

Crie `services/subscriptions/tests/Recorra.Subscriptions.IntegrationTests/Infrastructure/PostgresFixture.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.Subscriptions.Infra.Data.Persistence;
using Testcontainers.PostgreSql;

namespace Recorra.Subscriptions.IntegrationTests.Infrastructure;

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:17")
        .WithDatabase("recorra_subscriptions_tests")
        .WithUsername("recorra")
        .WithPassword("recorra")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        // Aplica as MESMAS migrations que vão para produção: testa também as migrations.
        await using var dbContext = CreateDbContext();
        await dbContext.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public SubscriptionsDbContext CreateDbContext()
    {
        var builder = new DbContextOptionsBuilder<SubscriptionsDbContext>();
        SubscriptionsDbContextOptions.Configure(builder, ConnectionString);
        return new SubscriptionsDbContext(builder.Options);
    }
}

[CollectionDefinition(nameof(PostgresCollection))]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
}
```

> **`postgres:17`, a mesma imagem do `docker-compose`.** Testar com uma versão diferente da usada em produção é pedir para encontrar diferenças só depois do deploy.

### 3.9.3 Dados de teste e isolamento por tenant

Os testes compartilham o mesmo banco. Como evitar que um interfira no outro sem limpar tabelas entre eles? **Cada teste usa um `TenantId` novo.** Como toda consulta filtra por tenant, os dados de um teste são invisíveis para os outros. É o mesmo isolamento que protege os merchants em produção, usado a favor dos testes.

Crie `services/subscriptions/tests/Recorra.Subscriptions.IntegrationTests/Infrastructure/TestData.cs`:

```csharp
using Bogus;
using Bogus.Extensions.Brazil;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.IntegrationTests.Infrastructure;

internal static class TestData
{
    /// <summary>Offset -03:00 de propósito: exercita o conversor para UTC.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 1, 9, 0, 0, TimeSpan.FromHours(-3));

    public static Plan NewPlan(TenantId tenantId, int trialDays = 0, string name = "Plano Ouro") =>
        Plan.Create(tenantId, name, Money.Of(99.90m), BillingCycle.Monthly, trialDays, Now);

    public static Customer NewCustomer(TenantId tenantId, string? document = null, string? name = null)
    {
        var faker = new Faker("pt_BR");

        return Customer.Register(
            tenantId,
            name ?? faker.Person.FullName,
            Document.Parse(document ?? faker.Person.Cpf()),
            Email.Parse(faker.Internet.Email(provider: "exemplo.com")),
            Now);
    }
}
```

Crie `services/subscriptions/tests/Recorra.Subscriptions.IntegrationTests/Infrastructure/DatabaseTestBase.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.IntegrationTests.Infrastructure;

public abstract class DatabaseTestBase(PostgresFixture fixture)
{
    /// <summary>Um tenant novo por teste: isolamento sem limpar tabelas.</summary>
    protected TenantId Tenant { get; } = TenantId.New();

    protected SubscriptionsDbContext NewDbContext() => fixture.CreateDbContext();

    /// <summary>Grava entidades em um DbContext próprio, como se fosse outra requisição.</summary>
    protected async Task SeedAsync(params object[] entities)
    {
        await using var dbContext = NewDbContext();
        dbContext.AddRange(entities);
        await dbContext.SaveChangesAsync();
    }
}
```

> **Regra de ouro dos testes de persistência:** gravar em um `DbContext` e **ler em outro**. Se gravar e ler no mesmo, o EF devolve o objeto que já está na memória (o *change tracker*), e o teste nunca verifica de fato o que foi para o banco.

### 3.9.4 Testes dos repositórios

Crie `services/subscriptions/tests/Recorra.Subscriptions.IntegrationTests/Persistence/RepositoryTests.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Persistence;
using Recorra.Subscriptions.Infra.Data.Repositories;
using Recorra.Subscriptions.IntegrationTests.Infrastructure;

namespace Recorra.Subscriptions.IntegrationTests.Persistence;

[Collection(nameof(PostgresCollection))]
public class RepositoryTests(PostgresFixture fixture) : DatabaseTestBase(fixture)
{
    [Fact(DisplayName = nameof(Plan_AddAndCommit_ShouldRoundTripAllFields))]
    [Trait("Integration", "Repository")]
    public async Task Plan_AddAndCommit_ShouldRoundTripAllFields()
    {
        var plan = TestData.NewPlan(Tenant, trialDays: 7);

        await using (var writeContext = NewDbContext())
        {
            await new PlanRepository(writeContext).AddAsync(plan, CancellationToken.None);
            await new UnitOfWork(writeContext).CommitAsync(CancellationToken.None);
        }

        await using var readContext = NewDbContext();
        var loaded = await new PlanRepository(readContext).GetByIdAsync(Tenant, plan.Id, CancellationToken.None);

        loaded.ShouldNotBeNull();
        loaded.Id.ShouldBe(plan.Id);
        loaded.TenantId.ShouldBe(Tenant);
        loaded.Name.ShouldBe(plan.Name);
        loaded.Price.ShouldBe(plan.Price);
        loaded.Cycle.ShouldBe(plan.Cycle);
        loaded.TrialDays.ShouldBe(7);
        loaded.IsActive.ShouldBeTrue();
        loaded.CreatedAt.ShouldBe(plan.CreatedAt);   // gravado em UTC, mesmo instante
        loaded.DomainEvents.ShouldBeEmpty();          // carregar não é criar: nenhum PlanCreated
    }

    [Fact(DisplayName = nameof(Plan_GetWithAnotherTenant_ShouldReturnNull))]
    [Trait("Integration", "Repository")]
    public async Task Plan_GetWithAnotherTenant_ShouldReturnNull()
    {
        var plan = TestData.NewPlan(Tenant);
        await SeedAsync(plan);

        await using var dbContext = NewDbContext();
        var loaded = await new PlanRepository(dbContext).GetByIdAsync(TenantId.New(), plan.Id, CancellationToken.None);

        loaded.ShouldBeNull();
    }

    [Fact(DisplayName = nameof(Plan_ChangeTracking_ShouldPersistDeactivation))]
    [Trait("Integration", "Repository")]
    public async Task Plan_ChangeTracking_ShouldPersistDeactivation()
    {
        var plan = TestData.NewPlan(Tenant);
        await SeedAsync(plan);

        await using (var dbContext = NewDbContext())
        {
            var loaded = await new PlanRepository(dbContext).GetByIdAsync(Tenant, plan.Id, CancellationToken.None);
            loaded!.Deactivate(TestData.Now);
            await new UnitOfWork(dbContext).CommitAsync(CancellationToken.None);   // sem "Update" explícito
        }

        await using var readContext = NewDbContext();
        var reloaded = await new PlanRepository(readContext).GetByIdAsync(Tenant, plan.Id, CancellationToken.None);
        reloaded!.IsActive.ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(Customer_ExistsWithDocument_ShouldRespectTenant))]
    [Trait("Integration", "Repository")]
    public async Task Customer_ExistsWithDocument_ShouldRespectTenant()
    {
        var customer = TestData.NewCustomer(Tenant, document: "12.ABC.345/01DE-35");
        await SeedAsync(customer);

        await using var dbContext = NewDbContext();
        var repository = new CustomerRepository(dbContext);
        var document = Document.Parse("12ABC34501DE35");

        (await repository.ExistsWithDocumentAsync(Tenant, document, CancellationToken.None)).ShouldBeTrue();
        (await repository.ExistsWithDocumentAsync(TenantId.New(), document, CancellationToken.None)).ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(Subscription_RoundTrip_ShouldKeepDatesStatusAndPrice))]
    [Trait("Integration", "Repository")]
    public async Task Subscription_RoundTrip_ShouldKeepDatesStatusAndPrice()
    {
        var plan = TestData.NewPlan(Tenant, trialDays: 14);
        var customer = TestData.NewCustomer(Tenant);
        var subscription = Subscription.Create(customer, plan, new DateOnly(2026, 1, 31), TestData.Now);
        subscription.Cancel("Cliente pediu", TestData.Now);
        await SeedAsync(plan, customer, subscription);

        await using var dbContext = NewDbContext();
        var loaded = await new SubscriptionRepository(dbContext)
            .GetByIdAsync(Tenant, subscription.Id, CancellationToken.None);

        loaded.ShouldNotBeNull();
        loaded.Status.ShouldBe(SubscriptionStatus.Canceled);
        loaded.StartDate.ShouldBe(new DateOnly(2026, 1, 31));
        loaded.TrialEndsOn.ShouldBe(new DateOnly(2026, 2, 14));
        loaded.BillingAnchor.ShouldBe(new DateOnly(2026, 2, 14));
        loaded.Price.ShouldBe(plan.Price);
        loaded.CancellationReason.ShouldBe("Cliente pediu");
        loaded.CanceledAt.ShouldBe(TestData.Now);
        loaded.LastPaidPeriodIndex.ShouldBe(Subscription.NoPeriodPaid);
    }
}
```

> **`await using (var ...) { }` com bloco:** garante que o `DbContext` de escrita é descartado **antes** da leitura. Sem o bloco, os dois estariam vivos ao mesmo tempo, o que não quebra nada aqui, mas deixa a intenção ("isto é outra requisição") menos clara.

### 3.9.5 Testes de concorrência e unicidade

Crie `services/subscriptions/tests/Recorra.Subscriptions.IntegrationTests/Persistence/UnitOfWorkTests.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Persistence;
using Recorra.Subscriptions.Infra.Data.Persistence.Configurations;
using Recorra.Subscriptions.Infra.Data.Repositories;
using Recorra.Subscriptions.IntegrationTests.Infrastructure;

namespace Recorra.Subscriptions.IntegrationTests.Persistence;

[Collection(nameof(PostgresCollection))]
public class UnitOfWorkTests(PostgresFixture fixture) : DatabaseTestBase(fixture)
{
    private const string SameDocument = "529.982.247-25";

    [Fact(DisplayName = nameof(DuplicateDocument_SameTenant_ShouldThrowUniqueViolation))]
    [Trait("Integration", "UnitOfWork")]
    public async Task DuplicateDocument_SameTenant_ShouldThrowUniqueViolation()
    {
        await SeedAsync(TestData.NewCustomer(Tenant, document: SameDocument));

        await using var dbContext = NewDbContext();
        await new CustomerRepository(dbContext).AddAsync(
            TestData.NewCustomer(Tenant, document: SameDocument), CancellationToken.None);

        var exception = await Should.ThrowAsync<UniqueConstraintViolationException>(
            () => new UnitOfWork(dbContext).CommitAsync(CancellationToken.None));

        exception.ConstraintName.ShouldBe(CustomerConfiguration.UniqueDocumentIndex);
    }

    [Fact(DisplayName = nameof(DuplicateDocument_DifferentTenants_ShouldBeAllowed))]
    [Trait("Integration", "UnitOfWork")]
    public async Task DuplicateDocument_DifferentTenants_ShouldBeAllowed()
    {
        await SeedAsync(TestData.NewCustomer(Tenant, document: SameDocument));

        await using var dbContext = NewDbContext();
        await new CustomerRepository(dbContext).AddAsync(
            TestData.NewCustomer(TenantId.New(), document: SameDocument), CancellationToken.None);

        await Should.NotThrowAsync(() => new UnitOfWork(dbContext).CommitAsync(CancellationToken.None));
    }

    [Fact(DisplayName = nameof(ConcurrentUpdates_ShouldDetectLostUpdate))]
    [Trait("Integration", "UnitOfWork")]
    public async Task ConcurrentUpdates_ShouldDetectLostUpdate()
    {
        var plan = TestData.NewPlan(Tenant);
        var customer = TestData.NewCustomer(Tenant);
        var subscription = Subscription.Create(customer, plan, new DateOnly(2026, 11, 1), TestData.Now);
        await SeedAsync(plan, customer, subscription);

        // Duas "requisições" carregam a MESMA versão da assinatura.
        await using var firstContext = NewDbContext();
        await using var secondContext = NewDbContext();
        var first = await new SubscriptionRepository(firstContext).GetByIdAsync(Tenant, subscription.Id, CancellationToken.None);
        var second = await new SubscriptionRepository(secondContext).GetByIdAsync(Tenant, subscription.Id, CancellationToken.None);

        // A primeira cancela e grava.
        first!.Cancel("Cliente pediu", TestData.Now);
        await new UnitOfWork(firstContext).CommitAsync(CancellationToken.None);

        // A segunda, com a versão antiga em mãos, tenta marcar como inadimplente.
        second!.MarkPastDue(0, TestData.Now);

        await Should.ThrowAsync<ConcurrencyConflictException>(
            () => new UnitOfWork(secondContext).CommitAsync(CancellationToken.None));

        // E o cancelamento sobreviveu.
        await using var readContext = NewDbContext();
        var final = await new SubscriptionRepository(readContext).GetByIdAsync(Tenant, subscription.Id, CancellationToken.None);
        final!.Status.ShouldBe(SubscriptionStatus.Canceled);
    }
}
```

> **Este é o teste mais valioso da parte.** Ele reproduz uma corrida real (o usuário cancela pela tela no exato momento em que o job de cobrança marca a inadimplência) e prova que o banco a detecta. Sem o `xmin`, ele falharia: a segunda gravação apagaria o cancelamento. Experimente: comente a linha `builder.ConfigureConcurrencyToken();` da `SubscriptionConfiguration`, gere a migration de novo e rode o teste. Depois desfaça.

> **E na prática, o que acontece com a requisição que perdeu?** Ela recebe `409 Conflict` (`concurrency_conflict`) pelo `PersistenceConflictBehavior`. Quem chamou recarrega a assinatura, vê que ela já está cancelada, e decide. Na Parte 5, quando o chamador for um consumidor do Kafka, a estratégia será **tentar de novo**: recarregar e reaplicar, e aí o domínio (`MarkPastDue` em uma cancelada não faz nada) resolve sozinho.

### 3.9.6 Testes das consultas

Crie `services/subscriptions/tests/Recorra.Subscriptions.IntegrationTests/Persistence/QueryTests.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Queries;
using Recorra.Subscriptions.IntegrationTests.Infrastructure;

namespace Recorra.Subscriptions.IntegrationTests.Persistence;

[Collection(nameof(PostgresCollection))]
public class QueryTests(PostgresFixture fixture) : DatabaseTestBase(fixture)
{
    [Fact(DisplayName = nameof(PlanQueries_GetById_ShouldProjectResponse))]
    [Trait("Integration", "Queries")]
    public async Task PlanQueries_GetById_ShouldProjectResponse()
    {
        var plan = TestData.NewPlan(Tenant, trialDays: 3, name: "Plano Prata");
        await SeedAsync(plan);

        await using var dbContext = NewDbContext();
        var response = await new PlanQueries(dbContext).GetByIdAsync(Tenant, plan.Id, CancellationToken.None);

        response.ShouldNotBeNull();
        response.Id.ShouldBe(plan.Id.Value);
        response.Name.ShouldBe("Plano Prata");
        response.Price.ShouldBe(99.90m);
        response.Currency.ShouldBe("BRL");
        response.TrialDays.ShouldBe(3);
    }

    [Fact(DisplayName = nameof(SubscriptionQueries_List_ShouldJoinFilterAndPaginate))]
    [Trait("Integration", "Queries")]
    public async Task SubscriptionQueries_List_ShouldJoinFilterAndPaginate()
    {
        var plan = TestData.NewPlan(Tenant, name: "Plano Bronze");
        var customers = Enumerable.Range(1, 3)
            .Select(i => TestData.NewCustomer(Tenant, name: $"Cliente {i}"))
            .ToList();

        // 3 assinaturas: 2 inadimplentes e 1 ativa, criadas em instantes diferentes.
        var subscriptions = customers
            .Select((customer, i) => Subscription.Create(customer, plan, new DateOnly(2026, 11, 1), TestData.Now.AddMinutes(i)))
            .ToList();
        subscriptions[0].MarkPastDue(0, TestData.Now);
        subscriptions[2].MarkPastDue(0, TestData.Now);

        await SeedAsync([plan, .. customers, .. subscriptions]);

        await using var dbContext = NewDbContext();
        var queries = new SubscriptionQueries(dbContext);

        var firstPage = await queries.ListAsync(
            Tenant, SubscriptionStatus.PastDue, new PageRequest(1, 1), CancellationToken.None);
        var secondPage = await queries.ListAsync(
            Tenant, SubscriptionStatus.PastDue, new PageRequest(2, 1), CancellationToken.None);

        firstPage.TotalItems.ShouldBe(2);
        firstPage.TotalPages.ShouldBe(2);

        // Mais recente primeiro: a assinatura 2 (criada em Now+2min), depois a 0.
        firstPage.Items.Single().CustomerName.ShouldBe("Cliente 3");
        secondPage.Items.Single().CustomerName.ShouldBe("Cliente 1");
        firstPage.Items.Single().PlanName.ShouldBe("Plano Bronze");
    }

    [Fact(DisplayName = nameof(SubscriptionQueries_List_ShouldNotLeakOtherTenants))]
    [Trait("Integration", "Queries")]
    public async Task SubscriptionQueries_List_ShouldNotLeakOtherTenants()
    {
        var otherTenant = TenantId.New();
        var plan = TestData.NewPlan(otherTenant);
        var customer = TestData.NewCustomer(otherTenant);
        await SeedAsync(plan, customer, Subscription.Create(customer, plan, new DateOnly(2026, 11, 1), TestData.Now));

        await using var dbContext = NewDbContext();
        var page = await new SubscriptionQueries(dbContext)
            .ListAsync(Tenant, null, new PageRequest(1, 20), CancellationToken.None);

        page.TotalItems.ShouldBe(0);
        page.Items.ShouldBeEmpty();
    }
}
```

> **`[plan, .. customers, .. subscriptions]`:** *collection expression* com *spread* (`..`), do C# 12. Monta um único array com o plano, os clientes e as assinaturas, que vira o `params object[]` do `SeedAsync`.

### 3.9.7 Rodando

Com o Docker Desktop aberto:

```bash
dotnet test services/subscriptions/tests/Recorra.Subscriptions.IntegrationTests
```

Na primeira execução, o Testcontainers baixa as imagens `postgres:17` e `testcontainers/ryuk` (um pequeno container que garante a limpeza, mesmo se o processo de teste morrer). As execuções seguintes levam poucos segundos.

```
Passed!  - Failed: 0, Passed: 11, Skipped: 0, Total: 11 - Recorra.Subscriptions.IntegrationTests.dll
```

> **Se der erro de Docker** (`Docker is either not running or misconfigured`): abra o Docker Desktop e espere o ícone ficar verde. No Windows, confirme que o backend é o **WSL 2**.

> **Unitários × integração no dia a dia:** `dotnet test --filter "Integration!=Repository&Integration!=UnitOfWork&Integration!=Queries"` fica verboso. Na Parte 15, o CI separa os dois grupos por **projeto**: os unitários rodam em todo commit (segundos); os de integração, em paralelo, em outro passo.

Por fim, rode **todos** os testes da solução:

```bash
dotnet test
```

```bash
git add .
git commit -m "test(subscriptions): testes de integracao com Testcontainers"
```

---

## ✅ Checklist da Parte 3

- [ ] Pacotes do EF Core, Npgsql, NamingConventions e Testcontainers no `Directory.Packages.props`
- [ ] `dotnet-ef` como ferramenta local (`.config/dotnet-tools.json` no commit)
- [ ] Construtores privados para o EF nos três agregados (com `#pragma` explicado)
- [ ] Conversores para os IDs e para `DateTimeOffset` em UTC, aplicados por convenção
- [ ] `Money` como *complex type*; `Document` e `Email` com converters
- [ ] Token de concorrência `xmin` em todos os agregados
- [ ] Índice único `(tenant_id, document)` e tradução de `23505` para `Conflict`
- [ ] `PersistenceConflictBehavior` registrado logo antes do `UnitOfWorkBehavior`
- [ ] Repositórios rastreados; consultas com `AsNoTracking` e projeção
- [ ] Migration revisada item por item e aplicada no banco local
- [ ] 11 testes de integração verdes, incluindo o de *lost update*

---

## 🎤 Perguntas de entrevista desta parte

**1. "Concorrência otimista ou pessimista? Quando usar cada uma?"**
> Otimista quando conflitos são raros: não trava nada, e só na gravação verifica se a linha mudou desde a leitura (no Postgres, pela coluna `xmin`). Se mudou, a gravação falha e a aplicação decide (409 para o usuário ou nova tentativa). Pessimista (`SELECT ... FOR UPDATE`) quando conflitos são frequentes ou a operação é cara de repetir: trava a linha durante a transação. No projeto, uso otimista nos agregados e vou usar pessimista com `SKIP LOCKED` no job de faturamento, onde vários workers disputam as mesmas linhas.

**2. "O que é um *lost update* e como você o evita?"**
> Duas transações leem a mesma versão de um registro, e a segunda a gravar sobrescreve a primeira sem saber. No projeto: o cliente cancela e, ao mesmo tempo, o job marca a assinatura como inadimplente; sem proteção, o cancelamento some. Evito com um token de concorrência: o `UPDATE` inclui `WHERE xmin = @versaoLida`; se nenhuma linha for afetada, o EF lança uma exceção de concorrência. Tenho um teste de integração que reproduz exatamente esse cenário.

**3. "Por que não usar o provider InMemory do EF nos testes?"**
> Porque ele não é um banco relacional: não tem constraints, chaves estrangeiras, transações nem o comportamento de concorrência. Os testes de unicidade e de concorrência passariam com ele mesmo sem índice e sem token. Uso Testcontainers com a mesma imagem do Postgres de produção, aplicando as migrations reais; isso testa também as migrations.

**4. "Qual a diferença entre *complex type* e *owned type* no EF Core?"**
> Owned types são entidades com chave oculta, ligadas ao dono; complex types (EF Core 8+) não têm identidade e são comparados por valor, que é a semântica de um Value Object. Uso complex type para o `Money` (duas colunas na tabela da entidade) e value converters para Value Objects de um único valor, como `Document` e `Email`.

**5. "Como você mapeia IDs fortemente tipados?"**
> Com value converters registrados por convenção no `ConfigureConventions`: uma linha por tipo de Id e vale para toda propriedade daquele tipo, em qualquer entidade. O EF aplica o conversor também aos parâmetros das consultas, então `p.Id == planId` vira `WHERE id = @uuid`, que usa o índice normalmente.

**6. "Como você aplica migrations em produção?"**
> Não no startup da aplicação: com várias réplicas, todas tentariam migrar ao mesmo tempo, e a aplicação precisaria de permissão para alterar o schema. Gero um script SQL idempotente no CI e aplico em um passo separado, antes do deploy, com um usuário de banco próprio para isso. As migrations precisam ser compatíveis com a versão anterior da aplicação (expandir, migrar dados, depois contrair), porque durante o deploy as duas versões rodam juntas.

**7. "O que o `AsNoTracking` faz e quando usar?"**
> Desliga o change tracker: o EF não guarda uma cópia dos objetos para detectar alterações. Em consultas que só leem, isso reduz memória e CPU. Nas minhas consultas uso `AsNoTracking` e, além disso, projeto direto para o DTO com `Select`, buscando só as colunas necessárias. Nos repositórios, que carregam agregados para alterar, o rastreamento é necessário.

**8. "Unicidade: validar na aplicação ou no banco?"**
> Nos dois, com papéis diferentes. A verificação na aplicação dá uma mensagem clara no caso comum. Mas ela tem uma condição de corrida (check-then-act); a garantia vem do índice único no banco. O Unit of Work traduz o erro `23505` do Postgres para uma exceção da Application, que o pipeline converte no mesmo `409 Conflict`.

---

**Próxima parte → Parte 4: API.** Vamos expor os casos de uso via HTTP com ASP.NET Core: controllers enxutos que só montam o comando e chamam o `ISender`, tradução de `Result` para status HTTP com **ProblemDetails** (RFC 9457), JSON com enums como texto, versionamento, middleware de **`Idempotency-Key`** (o padrão da Stripe) e testes **End-to-End** com `WebApplicationFactory` e o Postgres do Testcontainers.
