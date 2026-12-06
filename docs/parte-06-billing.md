# Parte 6 — Billing: o coração do produto

> **Objetivo da parte:** construir o serviço que transforma assinaturas em **dinheiro a receber**. Ele gera as faturas de cada ciclo, detecta as vencidas, conduz a **régua de cobrança** e avisa o resto do sistema por eventos. Tudo isso sem cobrar duas vezes, com várias réplicas trabalhando em paralelo.
>
> **Ao final você terá:**
> - o segundo microsserviço, com **Worker** separado da API;
> - os agregados `BillingSchedule`, `Invoice` e `DunningProcess`, escritos com TDD;
> - o **job de faturamento**, com lotes, `FOR UPDATE SKIP LOCKED`, *checkpoint* natural e paralelismo controlado por `SemaphoreSlim`;
> - **idempotência por ciclo**: a chave natural `(subscription_id, period_index)` com *unique constraint*;
> - um **lock distribuído com lease** no Redis, e o critério para saber quando ele é necessário;
> - a **saga da régua de cobrança** (process manager), com a discussão orquestração × coreografia;
> - o Subscriptions recebendo os eventos reais do Billing, com dois ajustes que a integração revelou;
> - testes de concorrência com Postgres e Redis de verdade.

> 🔧 **Compatibilidade:** mesmas versões das partes anteriores (.NET 9, EF Core 9.0.4, `Confluent.Kafka` 2.6.1), mais `StackExchange.Redis` 2.8.16 e `Microsoft.Extensions.Hosting` 9.0.4. No .NET 10, use as versões 10.0.x dos `Microsoft.Extensions.*`.

> ⏱️ **Esta é a parte mais longa da apostila.** Faça em sessões: 6.1 e 6.2 numa, 6.3 e 6.4 na seguinte, e o restante depois. Cada seção termina compilando.

---

## 6.0 Conceitos antes do código

### 6.0.1 O que o Billing faz (e o que ele não faz)

| O Billing **é dono** de | O Billing **não** faz |
|---|---|
| **Quando** cobrar (agenda de cada assinatura) | Decidir o preço ou o status da assinatura (Subscriptions) |
| **Quanto** cobrar em cada período (a fatura) | Falar com o banco ou gerar o Pix (Payments, Parte 7) |
| **O que fazer** quando a fatura vence (régua de cobrança) | Avisar o pagador por e-mail (Notifications, Parte 9) |

A fronteira mais importante: **fatura não é pagamento.** A fatura é a **obrigação** ("o cliente deve R$ 149,90 referentes a dezembro, vencendo no dia 1"). O pagamento é uma **tentativa de liquidar** essa obrigação, e uma fatura pode ter várias tentativas. É por isso que Billing e Payments são serviços diferentes.

### 6.0.2 O modelo de tempo

O Billing trabalha com três datas por período:

```
         emissão             vencimento = início do período       fim do período
   ─────────●───────────────────────●──────────────────────────────────●──────
            │◄── antecedência ─────►│
            │   (lead days: 5)      │
     a fatura é criada        o cliente precisa ter pago
```

- **Cobrança antecipada (*prepaid*):** a fatura do período vence no **primeiro dia** do período. É o modelo de assinaturas de serviço (você paga a academia antes de usar o mês).
- **Antecedência (*lead days*):** a fatura é emitida alguns dias antes do vencimento. No Pix Automático, isso é exigência: segundo o [FAQ do Banco Central para participantes](https://cdn-www.bcb.gov.br/content/estabilidadefinanceira/pix/pix-automatico-FAQ-participantes.pdf), as instruções de pagamento devem ser enviadas **entre 10 e 2 dias antes** da data de liquidação. Usaremos 5 dias como padrão e validaremos a faixa de 2 a 10 no domínio.
- **Retentativas:** depois do vencimento, o mesmo FAQ prevê novas tentativas **nos 7 dias seguintes**, desde que a autorização do pagador permita. A nossa régua padrão vai respeitar essa janela.

> ⚠️ **Regras regulatórias mudam.** Os números acima valem para a versão do regulamento citada. Em um produto real, eles ficam em configuração, nunca espalhados pelo código, e alguém do time acompanha as atualizações do Banco Central.

### 6.0.3 Os três agregados

```
BillingSchedule  (1 por assinatura)        Invoice  (1 por período)              DunningProcess (1 por fatura vencida)
─────────────────────────────────          ───────────────────────────           ────────────────────────────────────
"quando é a próxima fatura?"               "quanto se deve e se foi pago"        "o que fazer com quem não pagou"
next_period_index, next_invoice_on         Open → Paid / Overdue / Void          D+1 retenta, D+3 retenta, D+5 retenta,
Active / Paused / Ended                    Overdue → Uncollectible               D+7 desiste
```

- **`BillingSchedule`** é a **réplica local** dos dados da assinatura que o Billing precisa (preço, ciclo, âncora), alimentada pelos eventos do Subscriptions. O Billing **nunca** consulta o banco nem a API do Subscriptions para faturar.
- **`Invoice`** é a fatura de um período.
- **`DunningProcess`** é a régua de cobrança de uma fatura vencida: um *process manager* com estado e prazos (seção 6.7).

> **Por que uma réplica local, e não uma chamada HTTP ao Subscriptions na hora de faturar?** No dia 1, o job processa centenas de milhares de assinaturas. Uma chamada por assinatura acoplaria a disponibilidade do Billing à do Subscriptions (se ele cair, ninguém fatura) e criaria um pico artificial de carga nele. Com a réplica, cada serviço continua funcionando sozinho. O custo é a **consistência eventual**: uma mudança de preço leva alguns milissegundos para chegar ao Billing. Para cobrança mensal, isso é irrelevante.

### 6.0.4 Decisões desta parte

| Decisão | Escolha | Alternativa descartada | Por quê |
|---|---|---|---|
| Disparo do faturamento | **Varredura contínua** (*polling*) da agenda: "o que vence até hoje?" | Um *cron* único às 00h que fatura tudo | A varredura se recupera sozinha de quedas e espalha a carga; o cron concentra tudo num minuto e precisa de lógica de "recomeçar de onde parou" |
| Distribuição do trabalho entre réplicas | `FOR UPDATE SKIP LOCKED` (fila no Postgres) | Partições fixas por *hash* (`hash(id) % N`) | Divisão dinâmica: réplica rápida pega mais trabalho; não há partição "quente" nem reconfiguração ao escalar |
| *Checkpoint* | O próprio estado da agenda (`next_period_index`), gravado na mesma transação da fatura | Tabela de "execuções" com o último Id processado (estilo Spring Batch) | Cada lote confirmado **é** o checkpoint; não existe estado de execução para corromper |
| Proteção contra fatura duplicada | *Unique constraint* `(subscription_id, period_index)` + verificação prévia | Confiar só no código | O banco é a última linha de defesa; o código evita bater nela no caminho normal |
| Régua de cobrança | **Orquestração** (process manager no Billing) | Coreografia (cada serviço reage sozinho) | A régua é uma política de negócio com estado e prazos; precisa de um dono (seção 6.7) |
| Lock distribuído | Redis com *lease* só onde ele economiza trabalho | Lock em tudo | A **correção** já é garantida pelo banco; o lock é otimização (seção 6.6) |
| Processo dos jobs | Projeto **Worker** separado da API | Jobs dentro da API (como na Parte 5) | API e jobs escalam por motivos diferentes: requisições × volume de faturas |

---

## 6.1 Preparação

### 6.1.1 Novos projetos

Na raiz do repositório:

```bash
# Building block de API (seção 6.1.3)
dotnet new classlib -n Recorra.BuildingBlocks.Api -o building-blocks/src/Recorra.BuildingBlocks.Api

# Billing: src
dotnet new classlib -n Recorra.Billing.Domain          -o services/billing/src/Recorra.Billing.Domain
dotnet new classlib -n Recorra.Billing.Application     -o services/billing/src/Recorra.Billing.Application
dotnet new classlib -n Recorra.Billing.Infra.Data      -o services/billing/src/Recorra.Billing.Infra.Data
dotnet new classlib -n Recorra.Billing.Infra.Messaging -o services/billing/src/Recorra.Billing.Infra.Messaging
dotnet new webapi   -n Recorra.Billing.Api             -o services/billing/src/Recorra.Billing.Api --use-controllers
dotnet new worker   -n Recorra.Billing.Worker          -o services/billing/src/Recorra.Billing.Worker

# Billing: tests
dotnet new xunit -n Recorra.Billing.UnitTests        -o services/billing/tests/Recorra.Billing.UnitTests
dotnet new xunit -n Recorra.Billing.IntegrationTests -o services/billing/tests/Recorra.Billing.IntegrationTests

# Solução
dotnet sln add --solution-folder building-blocks/src building-blocks/src/Recorra.BuildingBlocks.Api
dotnet sln add --solution-folder services/billing/src services/billing/src/*/*.csproj
dotnet sln add --solution-folder services/billing/tests services/billing/tests/*/*.csproj
```

> **Pelo Visual Studio:** crie as pastas de solução `services/billing/src` e `services/billing/tests` e adicione os projetos como na seção 0.5.8, sempre conferindo o campo **Local** (`...\recorra\services\billing\src`). O template **Serviço de Trabalho** (*Worker Service*) cria o `Recorra.Billing.Worker`. No PowerShell, o curinga `*/*.csproj` do `dotnet sln add` não é expandido: liste os arquivos um a um ou use a IDE.

> ⚠️ **`error NU1504` (PackageReference duplicado) ao criar os projetos de teste é esperado.** O template `xunit` traz `Microsoft.NET.Test.Sdk`, `xunit`, `xunit.runner.visualstudio` e `coverlet.collector` **com versão**, e o `Directory.Build.props` (Parte 0) já os acrescenta a todo projeto de teste. O projeto é criado mesmo assim; só a restauração falha. Ela volta a funcionar quando você substituir o `.csproj` pelo da seção 6.1.2.

> 💻 **No PowerShell**, troque os dois últimos `dotnet sln add` (o curinga não é expandido) por:
>
> ```powershell
> Get-ChildItem services/billing/src -Recurse -Filter *.csproj | ForEach-Object { dotnet sln add --solution-folder services/billing/src $_.FullName }
> Get-ChildItem services/billing/tests -Recurse -Filter *.csproj | ForEach-Object { dotnet sln add --solution-folder services/billing/tests $_.FullName }
> ```

**Limpeza dos templates** (igual à Parte 0): apague os `Class1.cs`, `UnitTest1.cs`, o `WeatherForecast.cs`, o `Controllers/WeatherForecastController.cs` e o `Worker.cs` do projeto Worker. Tire as versões dos `PackageReference` dos `.csproj` gerados (CPM).

**Referências:**

```bash
# Building blocks
dotnet add building-blocks/src/Recorra.BuildingBlocks.Api reference building-blocks/src/Recorra.BuildingBlocks.Application

# Billing: a regra da dependência (Parte 0)
dotnet add services/billing/src/Recorra.Billing.Domain          reference building-blocks/src/Recorra.BuildingBlocks.Domain
dotnet add services/billing/src/Recorra.Billing.Application     reference services/billing/src/Recorra.Billing.Domain building-blocks/src/Recorra.BuildingBlocks.Application
dotnet add services/billing/src/Recorra.Billing.Infra.Data      reference services/billing/src/Recorra.Billing.Application building-blocks/src/Recorra.BuildingBlocks.Infrastructure
dotnet add services/billing/src/Recorra.Billing.Infra.Messaging reference services/billing/src/Recorra.Billing.Infra.Data
dotnet add services/billing/src/Recorra.Billing.Api             reference services/billing/src/Recorra.Billing.Infra.Data building-blocks/src/Recorra.BuildingBlocks.Api
dotnet add services/billing/src/Recorra.Billing.Worker          reference services/billing/src/Recorra.Billing.Infra.Messaging

# Testes
dotnet add services/billing/tests/Recorra.Billing.UnitTests        reference services/billing/src/Recorra.Billing.Application
dotnet add services/billing/tests/Recorra.Billing.IntegrationTests reference services/billing/src/Recorra.Billing.Worker
```

```
                    Billing.Domain ──► BuildingBlocks.Domain
                          ▲
                   Billing.Application ──► BuildingBlocks.Application
                          ▲
                   Billing.Infra.Data ──► BuildingBlocks.Infrastructure
                    ▲              ▲
     Billing.Infra.Messaging    Billing.Api ──► BuildingBlocks.Api
                    ▲
             Billing.Worker
```

> **A API não referencia o `Infra.Messaging`.** Ela grava eventos no Outbox (isso é do `Infra.Data`), mas quem **publica** e **consome** Kafka é o Worker. A API do Billing nem precisa saber que o Kafka existe.

Crie os marcadores de assembly, como na Parte 0: `services/billing/src/Recorra.Billing.Domain/AssemblyReference.cs` e `services/billing/src/Recorra.Billing.Application/AssemblyReference.cs`, com os namespaces `Recorra.Billing.Domain` e `Recorra.Billing.Application`.

### 6.1.2 Pacotes

No `Directory.Packages.props`, acrescente:

```xml
  <ItemGroup Label="Billing">
    <PackageVersion Include="Microsoft.Extensions.Hosting" Version="9.0.4" />
    <PackageVersion Include="StackExchange.Redis" Version="2.8.16" />
    <PackageVersion Include="Testcontainers.Redis" Version="4.1.0" />
  </ItemGroup>
```

`building-blocks/src/Recorra.BuildingBlocks.Infrastructure/Recorra.BuildingBlocks.Infrastructure.csproj`: o building block passa a ter o Unit of Work genérico (que conhece os erros do Npgsql) e o lock do Redis:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="Microsoft.EntityFrameworkCore.Relational" />
    <PackageReference Include="Npgsql.EntityFrameworkCore.PostgreSQL" />
    <PackageReference Include="Microsoft.Extensions.Hosting.Abstractions" />
    <PackageReference Include="StackExchange.Redis" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\Recorra.BuildingBlocks.Application\Recorra.BuildingBlocks.Application.csproj" />
    <ProjectReference Include="..\Recorra.BuildingBlocks.Messaging\Recorra.BuildingBlocks.Messaging.csproj" />
  </ItemGroup>

</Project>
```

> **Um building block que conhece o Postgres?** Sim, de propósito. O ADR 0003 escolheu o PostgreSQL para todos os serviços. Abstrair o banco "para o caso de um dia trocar" custaria caro hoje para um benefício improvável. Se um serviço futuro usar outro banco, ele simplesmente não usa esta peça.

`services/billing/src/Recorra.Billing.Application/Recorra.Billing.Application.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <ProjectReference Include="..\Recorra.Billing.Domain\Recorra.Billing.Domain.csproj" />
    <ProjectReference Include="..\..\..\..\building-blocks\src\Recorra.BuildingBlocks.Application\Recorra.BuildingBlocks.Application.csproj" />
  </ItemGroup>

</Project>
```

`services/billing/src/Recorra.Billing.Infra.Data/Recorra.Billing.Infra.Data.csproj`:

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
    <InternalsVisibleTo Include="Recorra.Billing.IntegrationTests" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\Recorra.Billing.Application\Recorra.Billing.Application.csproj" />
    <ProjectReference Include="..\..\..\..\building-blocks\src\Recorra.BuildingBlocks.Infrastructure\Recorra.BuildingBlocks.Infrastructure.csproj" />
  </ItemGroup>

</Project>
```

`services/billing/src/Recorra.Billing.Worker/Recorra.Billing.Worker.csproj` (mantenha o `UserSecretsId` que o template gerou):

```xml
<Project Sdk="Microsoft.NET.Sdk.Worker">

  <PropertyGroup>
    <UserSecretsId>(o valor gerado pelo template)</UserSecretsId>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.Extensions.Hosting" />
  </ItemGroup>

  <ItemGroup>
    <InternalsVisibleTo Include="Recorra.Billing.IntegrationTests" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\Recorra.Billing.Infra.Messaging\Recorra.Billing.Infra.Messaging.csproj" />
  </ItemGroup>

</Project>
```

`services/billing/tests/Recorra.Billing.UnitTests/Recorra.Billing.UnitTests.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="NetArchTest.Rules" />
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" />
    <PackageReference Include="Microsoft.Extensions.TimeProvider.Testing" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\src\Recorra.Billing.Domain\Recorra.Billing.Domain.csproj" />
    <ProjectReference Include="..\..\src\Recorra.Billing.Application\Recorra.Billing.Application.csproj" />
  </ItemGroup>

</Project>
```

`services/billing/tests/Recorra.Billing.IntegrationTests/Recorra.Billing.IntegrationTests.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="Testcontainers.PostgreSql" />
    <PackageReference Include="Testcontainers.Redis" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\src\Recorra.Billing.Worker\Recorra.Billing.Worker.csproj" />
  </ItemGroup>

</Project>
```

Rode `dotnet build`. Deve compilar (os projetos ainda estão vazios).

### 6.1.3 Refatoração: um building block para as APIs

O Billing também terá uma API, e ela precisa exatamente das mesmas peças que escrevemos na Parte 4: `ApiControllerBase`, ProblemDetails, tratamento global de exceções e identificação do tenant. Copiar esses arquivos criaria duas versões que vão divergir com o tempo (e ainda virão Payments, Accounts...). Hora de extrair.

> **Quando extrair código compartilhado?** A regra prática é a **"regra de três"**: na primeira vez, escreva; na segunda, tolere a duplicação; na terceira, extraia. Aqui extraímos na segunda porque **sabemos** que a terceira, a quarta e a quinta vêm aí (o sumário já as lista). Extrair cedo demais, sem saber o formato dos próximos usos, gera abstrações erradas; extrair tarde demais gera cinco cópias.

`building-blocks/src/Recorra.BuildingBlocks.Api/Recorra.BuildingBlocks.Api.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <!-- Biblioteca de classes que usa tipos do ASP.NET Core (ControllerBase, HttpContext...). -->
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\Recorra.BuildingBlocks.Application\Recorra.BuildingBlocks.Application.csproj" />
  </ItemGroup>

</Project>
```

> **`FrameworkReference`** é como uma biblioteca comum (`Microsoft.NET.Sdk`) ganha acesso ao ASP.NET Core sem virar um projeto web. Não há pacote NuGet a instalar: o ASP.NET Core já vem com o SDK.

Agora **mova** cinco arquivos da API do Subscriptions para o novo projeto. Os tipos ficam `public` (antes eram `internal`), porque serão usados por outros assemblies, e os namespaces mudam. Como os arquivos de uma biblioteca comum não têm os *usings* implícitos de projetos web, eles ganham alguns `using` a mais.

`building-blocks/src/Recorra.BuildingBlocks.Api/Controllers/ApiControllerBase.cs`:

```csharp
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Api.Controllers;

[ApiController]
public abstract class ApiControllerBase : ControllerBase
{
    /// <summary>Sucesso com valor: o chamador decide a resposta (200, 201...).</summary>
    protected IActionResult ToActionResult<TValue>(Result<TValue> result, Func<TValue, IActionResult> onSuccess)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(onSuccess);

        return result.IsSuccess ? onSuccess(result.Value) : ErrorResult(result.Error);
    }

    /// <summary>Sucesso sem valor: 204 No Content.</summary>
    protected IActionResult ToActionResult(Result result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.IsSuccess ? NoContent() : ErrorResult(result.Error);
    }

    protected ObjectResult ErrorResult(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);

        var statusCode = error.Type switch
        {
            ErrorType.Validation => StatusCodes.Status400BadRequest,
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            ErrorType.BusinessRule => StatusCodes.Status422UnprocessableEntity,
            _ => StatusCodes.Status500InternalServerError,
        };

        ProblemDetails problem;

        if (error.Type == ErrorType.Validation)
        {
            var modelState = new ModelStateDictionary();
            foreach (var (field, messages) in error.ValidationErrors)
            {
                var jsonField = JsonNamingPolicy.CamelCase.ConvertName(field);
                foreach (var message in messages)
                    modelState.AddModelError(jsonField, message);
            }

            problem = ProblemDetailsFactory.CreateValidationProblemDetails(
                HttpContext, modelState, statusCode, title: error.Message);
        }
        else
        {
            problem = ProblemDetailsFactory.CreateProblemDetails(
                HttpContext, statusCode, title: TitleFor(error.Type), detail: error.Message);
        }

        problem.Extensions["code"] = error.Code;

        var result = new ObjectResult(problem) { StatusCode = statusCode };
        result.ContentTypes.Add("application/problem+json");
        return result;
    }

    private static string TitleFor(ErrorType type) => type switch
    {
        ErrorType.NotFound => "Recurso não encontrado",
        ErrorType.Conflict => "Conflito com o estado atual",
        ErrorType.BusinessRule => "Regra de negócio violada",
        _ => "Erro",
    };
}
```

`building-blocks/src/Recorra.BuildingBlocks.Api/ErrorHandling/InvalidModelStateFactory.cs`:

```csharp
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Recorra.BuildingBlocks.Api.ErrorHandling;

public static class InvalidModelStateFactory
{
    /// <summary>JSON malformado ou tipo inválido: 400 com o mesmo formato dos demais erros.</summary>
    public static IActionResult Create(ActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var factory = context.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>();

        var problem = factory.CreateValidationProblemDetails(
            context.HttpContext,
            context.ModelState,
            StatusCodes.Status400BadRequest,
            title: "A requisição está malformada.");

        problem.Extensions["code"] = "invalid_request";

        var result = new BadRequestObjectResult(problem);
        result.ContentTypes.Add("application/problem+json");
        return result;
    }
}
```

`building-blocks/src/Recorra.BuildingBlocks.Api/ErrorHandling/GlobalExceptionHandler.cs`:

```csharp
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Recorra.BuildingBlocks.Api.ErrorHandling;

/// <summary>
/// Última linha de defesa: loga tudo e devolve um 500 genérico, sem detalhes internos.
/// </summary>
public sealed class GlobalExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    /// <summary>Convenção (nginx) para "o cliente desistiu da requisição".</summary>
    private const int ClientClosedRequest = 499;

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogInformation("Requisição cancelada pelo cliente: {Method} {Path}",
                httpContext.Request.Method, httpContext.Request.Path);
            httpContext.Response.StatusCode = ClientClosedRequest;
            return true;
        }

        logger.LogError(exception, "Erro não tratado em {Method} {Path}",
            httpContext.Request.Method, httpContext.Request.Path);

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "Erro interno",
                Detail = "Ocorreu um erro inesperado. Informe o traceId ao suporte.",
                Extensions = { ["code"] = "internal_error" },
            },
        });
    }
}
```

`building-blocks/src/Recorra.BuildingBlocks.Api/Tenancy/CurrentTenant.cs` (junta os dois arquivos de tenancy da Parte 4):

```csharp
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
```

E um arquivo novo, que junta a configuração HTTP que as duas APIs repetiriam. `building-blocks/src/Recorra.BuildingBlocks.Api/ApiServiceCollectionExtensions.cs`:

```csharp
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
```

> **E os controllers, quem encontra?** O `AddControllers` procura controllers no **assembly de entrada** (a API que chamou o método), e não nesta biblioteca. A `ApiControllerBase` é abstrata, então não é registrada como controller; só as classes concretas de cada API são.

**Ajustes no Subscriptions:**

```bash
dotnet add services/subscriptions/src/Recorra.Subscriptions.Api reference building-blocks/src/Recorra.BuildingBlocks.Api
```

1. **Apague** `Controllers/ApiControllerBase.cs`, a pasta `ErrorHandling/` e a pasta `Tenancy/` do `Recorra.Subscriptions.Api`.
2. Troque os `using` nos arquivos abaixo (no Visual Studio, `Ctrl+Shift+H` → **Substituir nos Arquivos**):

| Arquivo | Remova | Acrescente |
|---|---|---|
| `PlansController`, `CustomersController`, `SubscriptionsController` | `using Recorra.Subscriptions.Api.Tenancy;` | `using Recorra.BuildingBlocks.Api.Controllers;` e `using Recorra.BuildingBlocks.Api.Tenancy;` |
| `Idempotency/IdempotencyMiddleware.cs` | `using Recorra.Subscriptions.Api.Tenancy;` | `using Recorra.BuildingBlocks.Api.Tenancy;` |
| `RecorraApiFactory.cs` (testes E2E) | `using Recorra.Subscriptions.Api.Tenancy;` | `using Recorra.BuildingBlocks.Api.Tenancy;` |
| `Program.cs` | `using Recorra.Subscriptions.Api.ErrorHandling;` e `using Recorra.Subscriptions.Api.Tenancy;` | `using Recorra.BuildingBlocks.Api;` e `using Recorra.BuildingBlocks.Api.Tenancy;` |

3. No `Program.cs` do Subscriptions, **substitua** o bloco que vai de `builder.Services.AddTenancy();` até `builder.Services.AddExceptionHandler<GlobalExceptionHandler>();` por uma linha:

```csharp
builder.Services.AddRecorraApi();
```

(o `AddOpenApi()` e os health checks continuam como estavam). O `using System.Text.Json.Serialization;` do topo pode sair.

4. A linha `<InternalsVisibleTo Include="Recorra.Subscriptions.EndToEndTests" />` que a Parte 4 acrescentou ao `.csproj` da API pode ficar: ela ainda serve se você tiver outros tipos `internal` usados pelos testes.

Rode `dotnet build` e `dotnet test`. **Tudo verde, sem nenhuma mudança de comportamento:** é isso que define uma refatoração, e os testes E2E da Parte 4 são a prova.

### 6.1.4 Peças de persistência compartilhadas

Três peças do `Infra.Data` do Subscriptions também serão iguais no Billing: o conversor de `TenantId`, o conversor de UTC e o token de concorrência `xmin`. E o `UnitOfWork` muda só no tipo do `DbContext`. Vamos colocá-los no `BuildingBlocks.Infrastructure`.

`building-blocks/src/Recorra.BuildingBlocks.Infrastructure/Persistence/CommonConverters.cs`:

```csharp
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.BuildingBlocks.Infrastructure.Persistence;

public sealed class TenantIdConverter()
    : ValueConverter<TenantId, Guid>(id => id.Value, value => new TenantId(value))
{
}

/// <summary>O Npgsql só grava DateTimeOffset em 'timestamptz' com offset zero: normaliza para UTC.</summary>
public sealed class UtcDateTimeOffsetConverter()
    : ValueConverter<DateTimeOffset, DateTimeOffset>(value => value.ToUniversalTime(), value => value)
{
}
```

`building-blocks/src/Recorra.BuildingBlocks.Infrastructure/Persistence/PersistenceExtensions.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Recorra.BuildingBlocks.Infrastructure.Persistence;

public static class PersistenceExtensions
{
    public const string ConcurrencyTokenProperty = "Version";

    /// <summary>Concorrência otimista com a coluna de sistema 'xmin' do PostgreSQL (Parte 3).</summary>
    public static void ConfigureConcurrencyToken<TEntity>(this EntityTypeBuilder<TEntity> builder)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Property<uint>(ConcurrencyTokenProperty)
            .HasColumnName("xmin")
            .HasColumnType("xid")
            .IsRowVersion();
    }

    /// <summary>
    /// Garante que há uma transação aberta. Consultas com FOR UPDATE só seguram os locks
    /// até o fim da transação: fora de uma, o lock é solto no mesmo instante e não protege nada.
    /// </summary>
    public static void EnsureInTransaction(this DbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        if (dbContext.Database.CurrentTransaction is null)
            throw new InvalidOperationException(
                "Esta operação reserva linhas com FOR UPDATE e precisa rodar dentro de uma transação explícita.");
    }
}
```

`building-blocks/src/Recorra.BuildingBlocks.Infrastructure/Persistence/EfUnitOfWork.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Infrastructure.Outbox;

namespace Recorra.BuildingBlocks.Infrastructure.Persistence;

/// <summary>
/// O UnitOfWork da Parte 5, genérico no DbContext: Outbox na mesma transação
/// e tradução dos erros do banco para as exceções da Application.
/// </summary>
public sealed class EfUnitOfWork<TDbContext>(TDbContext dbContext, IIntegrationEventMapper integrationEventMapper)
    : IUnitOfWork
    where TDbContext : DbContext
{
    public async Task CommitAsync(CancellationToken cancellationToken)
    {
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

        foreach (var aggregate in aggregates)
            aggregate.ClearDomainEvents();
    }
}
```

> 🧹 **Refatoração opcional no Subscriptions:** ele pode passar a usar estas peças (apagando `TenantIdConverter`, `UtcDateTimeOffsetConverter`, `ConcurrencyTokenExtensions` e o próprio `UnitOfWork`, e registrando `EfUnitOfWork<SubscriptionsDbContext>`). Não é obrigatório agora; se fizer, faça num commit separado e rode os testes de integração.

### 6.1.5 Rodando comandos numa transação explícita

O job de faturamento vai reservar linhas com `FOR UPDATE SKIP LOCKED`. Esses locks duram **até o fim da transação**. Mas o `SaveChanges` sozinho abre e fecha a própria transação, e a consulta que reservou as linhas roda **antes** dele, fora de qualquer transação: o lock seria solto no mesmo instante. Precisamos de uma transação explícita **envolvendo o comando inteiro**, exatamente como o `InboxMessageProcessor` da Parte 5 já fazia.

`building-blocks/src/Recorra.BuildingBlocks.Infrastructure/Persistence/TransactionalCommandRunner.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Infrastructure.Persistence;

/// <summary>
/// Executa um comando num scope novo, dentro de uma transação explícita:
/// a reserva de linhas (FOR UPDATE), o caso de uso e o Outbox são confirmados juntos.
/// </summary>
public sealed class TransactionalCommandRunner<TDbContext>(IServiceScopeFactory scopeFactory)
    where TDbContext : DbContext
{
    public async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken)
        where TResponse : Result, IResultFactory<TResponse>
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        var response = await sender.Send(request, cancellationToken);

        // Falha (Result) ou exceção: sem commit. O 'await using' desfaz a transação e solta os locks.
        if (response.IsSuccess)
            await transaction.CommitAsync(cancellationToken);

        return response;
    }
}
```

> **Por que um scope novo a cada chamada?** O `DbContext` não é thread-safe e acumula entidades rastreadas. Um job que processa milhares de lotes com o mesmo `DbContext` teria o *change tracker* crescendo sem parar (memória e lentidão) e não poderia rodar lotes em paralelo. Um scope por lote = um `DbContext` limpo por lote.

### 6.1.6 Um ajuste no consumidor (Parte 5): conflito é transitório

Na Parte 4, definimos **409 Conflict** como "conflita com o estado atual, e repetir mais tarde pode dar certo". O `InboxMessageProcessor` da Parte 5 só tratava como transitório **um** código de conflito (`concurrency_conflict`). O Billing vai precisar de outro: um evento de cancelamento que chega **antes** do evento de criação da assinatura (isso acontece quando a criação foi para o tópico de retry). Nesse caso, a resposta certa é "ainda não dá, tente de novo daqui a pouco", e não a DLQ.

No `InboxMessageProcessor.cs`, troque o bloco do `if (result.IsFailure)`:

```csharp
            if (result.IsFailure)
            {
                // Conflito = "o estado atual não permite agora": vale tentar de novo mais tarde.
                // O resto (validação, não encontrado, regra de negócio) nunca vai mudar sozinho.
                return result.Error.Type == ErrorType.Conflict
                    ? ProcessingResult.Retryable(result.Error.Message)
                    : ProcessingResult.Permanent($"{result.Error.Code}: {result.Error.Message}");
            }
```

Apague a constante `ConcurrencyConflictCode`, que deixou de ser usada, e acrescente `using Recorra.BuildingBlocks.Application.Results;` no topo.

> **E a violação de unicidade, que também é `Conflict`?** Ela vai passar pelas retentativas e terminar na DLQ, o mesmo destino de antes, só que alguns segundos depois. É um preço pequeno por uma regra simples e coerente com o significado HTTP do 409.

### 6.1.7 Contratos novos

O Billing publica mais fatos do que os dois que o Subscriptions já consumia. **Substitua** o conteúdo de `building-blocks/src/Recorra.Contracts/Billing/InvoiceEventsV1.cs`:

```csharp
namespace Recorra.Contracts.Billing;

public static class BillingTopics
{
    public const string Invoice = "billing.invoice.v1";
}

/// <summary>Fatura emitida: o Payments (Parte 7) cria a cobrança; o Notifications avisa o pagador.</summary>
public sealed record InvoiceIssuedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    Guid CustomerId,
    int PeriodIndex,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateOnly DueDate,
    decimal Amount,
    string Currency) : IIntegrationEvent;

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

public sealed record InvoiceVoidedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    int PeriodIndex,
    string Reason) : IIntegrationEvent;

/// <summary>A régua de cobrança desistiu: o Subscriptions suspende a assinatura.</summary>
public sealed record InvoiceUncollectibleV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    int PeriodIndex) : IIntegrationEvent;

/// <summary>Pedido da régua para o Payments tentar cobrar de novo (Parte 7).</summary>
public sealed record InvoiceChargeRetryRequestedV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    int Attempt) : IIntegrationEvent;

/// <summary>Dinheiro recebido que não deveria ter sido: fatura anulada ou paga em duplicidade.</summary>
public sealed record InvoiceRefundRequiredV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid InvoiceId,
    Guid SubscriptionId,
    string PaymentReference,
    string Reason) : IIntegrationEvent;
```

> **Mudança compatível?** Sim: só **acrescentamos** tipos novos ao tópico. Os dois eventos que o Subscriptions já consumia não mudaram. E o Subscriptions ignora os tipos que não conhece (*tolerant reader*, Parte 5).

> **Por que `InvoiceChargeRetryRequestedV1` é um evento, se ele soa como um comando?** Ele é um **fato** do ponto de vista do Billing ("a régua decidiu que é hora de tentar de novo"), publicado no tópico do próprio Billing. O Payments decide o que fazer com ele. Se fosse um comando de verdade, ele iria para um tópico **do Payments** (`payments.commands`), com o Payments como dono do contrato. Essa distinção (quem é dono do tópico, quem é dono do contrato) aparece em entrevistas sobre EDA.

### 6.1.8 Tópicos do consumidor do Billing

O Billing vai consumir `subscriptions.subscription.v1`. Como na Parte 5, o consumidor tem os próprios tópicos de retry e DLQ. No `deploy/docker/kafka/create-topics.sh`, acrescente antes do `--list` final:

```bash
# Retentativa e DLQ do consumidor de assinaturas do Billing
create_topic billing.subscription-events.retry 6
create_topic billing.subscription-events.dlq 1 retention.ms=1209600000   # 14 dias
```

Rode o script de novo (ele é idempotente):

```bash
docker start -a recorra-kafka-init
```

---
## 6.2 Domínio com TDD

### 6.2.1 Estrutura

```
Recorra.Billing.Domain/
├── AssemblyReference.cs
├── Common/      ExternalIds.cs, BillingCycle.cs, BillingPeriod.cs
├── Schedules/   BillingSchedule.cs, BillingScheduleStatus.cs, IBillingScheduleRepository.cs
├── Invoices/    InvoiceId.cs, InvoiceStatus.cs, Invoice.cs, IssuedPeriod.cs,
│                InvalidInvoiceTransitionException.cs, IInvoiceRepository.cs, Events/
└── Dunning/     DunningProcessId.cs, DunningPolicy.cs, DunningProcess.cs, IDunningProcessRepository.cs, Events/

Recorra.Billing.UnitTests/
├── TestClock.cs
├── Architecture/  Common/  Schedules/  Invoices/  Dunning/  UseCases/
```

> Lembrete da Parte 1: as pastas de teste **não** têm um nível `Domain/` nem `Application/`, para não criar os namespaces `Recorra.Billing.UnitTests.Domain` e `...Application`, que confundiriam o `typeof(Domain.AssemblyReference)` do teste de arquitetura.

### 6.2.2 Tipos comuns: Ids de fora e o período de cobrança

Crie `services/billing/src/Recorra.Billing.Domain/Common/ExternalIds.cs`:

```csharp
namespace Recorra.Billing.Domain.Common;

// Ids que pertencem a OUTRO bounded context (Subscriptions). O Billing nunca os cria:
// por isso não há New(). Eles só chegam pelos eventos.

/// <summary>Assinatura no Subscriptions. No Billing, também identifica a agenda (1 para 1).</summary>
public readonly record struct SubscriptionId(Guid Value)
{
    public override string ToString() => Value.ToString();
}

public readonly record struct CustomerId(Guid Value)
{
    public override string ToString() => Value.ToString();
}
```

> **Mesmo nome, outro tipo.** Existe um `SubscriptionId` no domínio do Subscriptions e outro aqui. Eles **não** são compartilhados: cada contexto tem seu modelo, e o único acordo entre os dois é o contrato (`Guid` no evento). Compartilhar o tipo criaria uma dependência de código entre serviços, exatamente o que o Context Map da Parte 0 proíbe.

O cálculo de períodos é **o mesmo** do Subscriptions (a âncora, o problema do dia 31). Crie `services/billing/src/Recorra.Billing.Domain/Common/BillingCycle.cs` e `services/billing/src/Recorra.Billing.Domain/Common/BillingPeriod.cs` **copiando** o código das seções 1.3.3 e 1.3.4, trocando apenas o namespace para `Recorra.Billing.Domain.Common` (e removendo o `using Recorra.Subscriptions.Domain.Plans;`, que deixa de existir).

Faça o mesmo com os testes: copie o `BillingPeriodTests.cs` do Subscriptions para `services/billing/tests/Recorra.Billing.UnitTests/Common/BillingPeriodTests.cs`, com o namespace `Recorra.Billing.UnitTests.Common` e os `using` trocados por `using Recorra.Billing.Domain.Common;`.

> 🤔 **Copiar código não é pecado?** Aqui é uma **duplicação deliberada**, e vale saber defender em entrevista:
>
> | Opção | Problema |
> |---|---|
> | Pôr `BillingPeriod` no Shared Kernel | O ADR 0007 só admite `TenantId` e `Money`; ampliar o kernel acopla todos os serviços a cada mudança dele |
> | O Billing chamar o Subscriptions para saber as datas | Acoplamento de disponibilidade no meio do job do dia 1 |
> | **Cada contexto com sua cópia** ✅ | Pode divergir |
>
> O risco de divergência é real: se os dois calcularem o período 2 de forma diferente, o `PeriodIndex` da fatura não bate com o da assinatura. A proteção é a **mesma tabela de casos de teste** nos dois serviços: ela funciona como um contrato executável. Se um dia alguém mudar a regra em um lado só, o teste copiado do outro lado denuncia.

### 6.2.3 `BillingSchedule` — a agenda de faturamento

**Regras:**
- uma agenda por assinatura, identificada pelo próprio `SubscriptionId` (a chave natural é a identidade);
- a fatura do período *n* é emitida `LeadDays` dias antes do início do período (2 a 10 dias, regra do Pix Automático);
- só agendas **ativas** geram faturas;
- `Advance` passa para o próximo período **sem escorregar** a data (usa a âncora, como o `BillingPeriod`);
- ao retomar uma agenda pausada, **não se cobram retroativamente** os períodos que terminaram enquanto ela estava pausada;
- encerrada é final: pausar ou retomar uma agenda encerrada não faz nada (eventos fora de ordem não podem "ressuscitá-la").

#### 🔴 Red

Crie `services/billing/tests/Recorra.Billing.UnitTests/TestClock.cs`:

```csharp
using System.Globalization;

namespace Recorra.Billing.UnitTests;

internal static class TestClock
{
    public static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    public static DateOnly Date(string value) =>
        DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}
```

Crie `services/billing/tests/Recorra.Billing.UnitTests/Schedules/BillingScheduleTests.cs`:

```csharp
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Schedules;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using static Recorra.Billing.UnitTests.TestClock;

namespace Recorra.Billing.UnitTests.Schedules;

public class BillingScheduleTests
{
    [Fact(DisplayName = nameof(Create_ShouldStartAtFirstPeriod_InvoicingBeforeTheAnchor))]
    [Trait("Domain", "BillingSchedule")]
    public void Create_ShouldStartAtFirstPeriod_InvoicingBeforeTheAnchor()
    {
        var schedule = NewSchedule(anchor: "2026-12-01", leadDays: 5);

        schedule.Status.ShouldBe(BillingScheduleStatus.Active);
        schedule.NextPeriodIndex.ShouldBe(0);
        schedule.NextInvoiceOn.ShouldBe(Date("2026-11-26"));
        schedule.NextPeriod().Start.ShouldBe(Date("2026-12-01"));
    }

    [Theory(DisplayName = nameof(Create_WithLeadDaysOutsidePixWindow_ShouldThrow))]
    [Trait("Domain", "BillingSchedule")]
    [InlineData(1)]
    [InlineData(11)]
    public void Create_WithLeadDaysOutsidePixWindow_ShouldThrow(int leadDays)
    {
        Should.Throw<DomainException>(() => NewSchedule(leadDays: leadDays));
    }

    [Theory(DisplayName = nameof(IsDue_ShouldCompareWithTheInvoiceDate))]
    [Trait("Domain", "BillingSchedule")]
    [InlineData("2026-11-25", false)]
    [InlineData("2026-11-26", true)]
    [InlineData("2026-12-15", true)]
    public void IsDue_ShouldCompareWithTheInvoiceDate(string today, bool expected)
    {
        var schedule = NewSchedule(anchor: "2026-12-01", leadDays: 5);

        schedule.IsDue(Date(today)).ShouldBe(expected);
    }

    [Fact(DisplayName = nameof(IsDue_WhenPaused_ShouldBeFalse))]
    [Trait("Domain", "BillingSchedule")]
    public void IsDue_WhenPaused_ShouldBeFalse()
    {
        var schedule = NewSchedule(anchor: "2026-12-01");
        schedule.Pause();

        schedule.IsDue(Date("2026-12-15")).ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(Advance_ShouldMoveToNextPeriod_WithoutDrift))]
    [Trait("Domain", "BillingSchedule")]
    public void Advance_ShouldMoveToNextPeriod_WithoutDrift()
    {
        // O problema do dia 31 (Parte 1), agora do lado do Billing.
        var schedule = NewSchedule(anchor: "2026-01-31", leadDays: 5);

        schedule.Advance();
        schedule.NextPeriodIndex.ShouldBe(1);
        schedule.NextInvoiceOn.ShouldBe(Date("2026-02-23"));   // 28/02 - 5

        schedule.Advance();
        schedule.NextPeriodIndex.ShouldBe(2);
        schedule.NextInvoiceOn.ShouldBe(Date("2026-03-26"));   // 31/03 - 5: voltou ao dia 31
    }

    [Fact(DisplayName = nameof(Advance_WhenNotActive_ShouldThrow))]
    [Trait("Domain", "BillingSchedule")]
    public void Advance_WhenNotActive_ShouldThrow()
    {
        var schedule = NewSchedule();
        schedule.Pause();

        Should.Throw<DomainException>(schedule.Advance);
    }

    [Fact(DisplayName = nameof(Resume_ShouldSkipPeriodsThatEndedWhilePaused))]
    [Trait("Domain", "BillingSchedule")]
    public void Resume_ShouldSkipPeriodsThatEndedWhilePaused()
    {
        var schedule = NewSchedule(anchor: "2026-01-01", leadDays: 5);
        schedule.Pause();

        // Retoma em 15/04: janeiro, fevereiro e março terminaram; abril está em curso.
        schedule.Resume(Date("2026-04-15"));

        schedule.Status.ShouldBe(BillingScheduleStatus.Active);
        schedule.NextPeriodIndex.ShouldBe(3);
        schedule.NextInvoiceOn.ShouldBe(Date("2026-03-27"));   // 01/04 - 5: já vencida, sai no próximo ciclo do job
    }

    [Fact(DisplayName = nameof(PauseOrResume_WhenEnded_ShouldStayEnded))]
    [Trait("Domain", "BillingSchedule")]
    public void PauseOrResume_WhenEnded_ShouldStayEnded()
    {
        var schedule = NewSchedule();
        schedule.End();

        schedule.Pause();
        schedule.Resume(Date("2026-12-15"));
        schedule.End();

        schedule.Status.ShouldBe(BillingScheduleStatus.Ended);
    }

    private static BillingSchedule NewSchedule(
        string anchor = "2026-12-01", BillingCycle cycle = BillingCycle.Monthly, int leadDays = 5) =>
        BillingSchedule.Create(
            new SubscriptionId(Guid.CreateVersion7()),
            TenantId.New(),
            new CustomerId(Guid.CreateVersion7()),
            Money.Of(149.90m),
            cycle,
            Date(anchor),
            leadDays,
            Now);
}
```

> **`using static Recorra.Billing.UnitTests.TestClock;`** importa os membros estáticos da classe: dá para escrever `Date("2026-12-01")` e `Now` sem o prefixo `TestClock.`. Nos testes, cheios de datas, isso deixa a intenção mais visível.

#### 🟢 Green

Crie `services/billing/src/Recorra.Billing.Domain/Schedules/BillingScheduleStatus.cs`:

```csharp
namespace Recorra.Billing.Domain.Schedules;

public enum BillingScheduleStatus
{
    Active = 1,
    Paused = 2,
    Ended = 3,
}
```

Crie `services/billing/src/Recorra.Billing.Domain/Schedules/BillingSchedule.cs`:

```csharp
using Recorra.Billing.Domain.Common;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Domain.Validation;

namespace Recorra.Billing.Domain.Schedules;

/// <summary>
/// Réplica local da assinatura com o que o Billing precisa para faturar, e o "ponteiro"
/// do próximo período. A identidade é o próprio SubscriptionId: uma agenda por assinatura.
/// </summary>
public sealed class BillingSchedule : AggregateRoot<SubscriptionId>
{
    /// <summary>Faixa de antecedência do Pix Automático (FAQ do BCB): de 2 a 10 dias antes.</summary>
    public const int MinLeadDays = 2;
    public const int MaxLeadDays = 10;

    private BillingSchedule(
        SubscriptionId subscriptionId,
        TenantId tenantId,
        CustomerId customerId,
        Money price,
        BillingCycle cycle,
        DateOnly billingAnchor,
        int leadDays,
        DateTimeOffset createdAt)
        : base(subscriptionId)
    {
        TenantId = tenantId;
        CustomerId = customerId;
        Price = price;
        Cycle = cycle;
        BillingAnchor = billingAnchor;
        LeadDays = leadDays;
        Status = BillingScheduleStatus.Active;
        NextPeriodIndex = 0;
        NextInvoiceOn = InvoiceDateFor(0);
        CreatedAt = createdAt;
    }

#pragma warning disable CS8618 // Usado apenas pelo EF Core.
    private BillingSchedule()
    {
    }
#pragma warning restore CS8618

    public TenantId TenantId { get; }

    public CustomerId CustomerId { get; }

    /// <summary>Preço congelado da assinatura (o mesmo que o Subscriptions congelou).</summary>
    public Money Price { get; }

    public BillingCycle Cycle { get; }

    public DateOnly BillingAnchor { get; }

    public int LeadDays { get; }

    public BillingScheduleStatus Status { get; private set; }

    /// <summary>Próximo período a faturar. É o checkpoint do job: avança na mesma transação da fatura.</summary>
    public int NextPeriodIndex { get; private set; }

    /// <summary>Data a partir da qual a fatura do próximo período pode ser emitida.</summary>
    public DateOnly NextInvoiceOn { get; private set; }

    public DateTimeOffset CreatedAt { get; }

    public static BillingSchedule Create(
        SubscriptionId subscriptionId,
        TenantId tenantId,
        CustomerId customerId,
        Money price,
        BillingCycle cycle,
        DateOnly billingAnchor,
        int leadDays,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(price);
        Guard.NotDefault(subscriptionId, "Assinatura");
        Guard.NotDefault(tenantId, "Tenant");
        Guard.NotDefault(customerId, "Cliente");
        Guard.EnumDefined(cycle, "Ciclo de cobrança");
        Guard.InRange(leadDays, MinLeadDays, MaxLeadDays, "Antecedência da fatura (dias)");

        return new BillingSchedule(subscriptionId, tenantId, customerId, price, cycle, billingAnchor, leadDays, now);
    }

    public BillingPeriod PeriodAt(int index) => BillingPeriod.For(BillingAnchor, Cycle, index);

    public BillingPeriod NextPeriod() => PeriodAt(NextPeriodIndex);

    public bool IsDue(DateOnly today) => Status == BillingScheduleStatus.Active && NextInvoiceOn <= today;

    /// <summary>A fatura do período atual existe: aponta para o próximo.</summary>
    public void Advance()
    {
        if (Status != BillingScheduleStatus.Active)
            throw new DomainException("Só uma agenda ativa avança para o próximo período.");

        NextPeriodIndex++;
        NextInvoiceOn = InvoiceDateFor(NextPeriodIndex);
    }

    public void Pause()
    {
        if (Status == BillingScheduleStatus.Active)
            Status = BillingScheduleStatus.Paused;
    }

    public void Resume(DateOnly today)
    {
        // Ativa: nada a fazer. Encerrada: é final, mesmo que o evento chegue fora de ordem.
        if (Status != BillingScheduleStatus.Paused)
            return;

        Status = BillingScheduleStatus.Active;

        // Sem cobrança retroativa dos períodos que terminaram durante a pausa.
        while (PeriodAt(NextPeriodIndex).End < today)
            NextPeriodIndex++;

        NextInvoiceOn = InvoiceDateFor(NextPeriodIndex);
    }

    public void End() => Status = BillingScheduleStatus.Ended;

    private DateOnly InvoiceDateFor(int periodIndex) => PeriodAt(periodIndex).Start.AddDays(-LeadDays);
}
```

Rode os testes: **verde**.

> **`NextPeriod()` é método, e não propriedade.** O EF Core ignora propriedades calculadas sem `set`, mas um método deixa explícito que aquilo é um **cálculo**, e não um dado guardado. Quem lê a classe não precisa se perguntar se existe uma coluna `next_period`.

> **A agenda não registra eventos de domínio.** Ela é contabilidade interna do Billing: nenhum outro serviço precisa saber que o ponteiro andou. O fato relevante para o mundo é a **fatura emitida**, e quem registra esse evento é a `Invoice`.

### 6.2.4 `Invoice` — a fatura

**A máquina de estados:**

```mermaid
stateDiagram-v2
    [*] --> Open: Issue
    Open --> Paid: MarkPaid
    Open --> Overdue: MarkOverdue (depois do vencimento)
    Open --> Void: Void
    Overdue --> Paid: MarkPaid
    Overdue --> Void: Void
    Overdue --> Uncollectible: MarkUncollectible (régua desistiu)
    Uncollectible --> Paid: MarkPaid (recuperação tardia)
    Paid --> [*]
    Void --> [*]
```

**Regras que valem ouro em entrevista:**

1. **O mesmo pagamento duas vezes** (mesma referência): não faz nada. É o webhook duplicado do banco.
2. **Outro pagamento numa fatura já paga** (referência diferente): continua paga, mas registra `DuplicatePaymentReceived`. O cliente pagou duas vezes, e o dinheiro precisa voltar.
3. **Pagamento numa fatura anulada:** continua anulada e registra `PaymentReceivedForVoidedInvoice`. É a mesma regra do Subscriptions: **dinheiro recebido nunca é ignorado em silêncio.**
4. **Fatura paga não pode ser anulada.** Para devolver dinheiro existe o estorno, uma operação explícita (Parte 7).
5. **Incobrável não é o fim:** se o cliente pagar depois de a régua desistir, a fatura vira paga (e a assinatura é reativada pelo Subscriptions).

#### 🔴 Red

Crie `services/billing/tests/Recorra.Billing.UnitTests/Invoices/InvoiceBuilder.cs`:

```csharp
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using static Recorra.Billing.UnitTests.TestClock;

namespace Recorra.Billing.UnitTests.Invoices;

internal sealed class InvoiceBuilder
{
    public const string FirstPayment = "E2E-0001";

    private InvoiceStatus _status = InvoiceStatus.Open;
    private DateOnly _anchor = Date("2026-12-01");

    public InvoiceBuilder InStatus(InvoiceStatus status)
    {
        _status = status;
        return this;
    }

    public InvoiceBuilder WithAnchor(DateOnly anchor)
    {
        _anchor = anchor;
        return this;
    }

    public Invoice Build()
    {
        var invoice = Invoice.Issue(
            TenantId.New(),
            new SubscriptionId(Guid.CreateVersion7()),
            new CustomerId(Guid.CreateVersion7()),
            BillingPeriod.For(_anchor, BillingCycle.Monthly, 0),
            Money.Of(149.90m),
            Now);

        // Leva ao estado pedido só com métodos de negócio (mesma técnica do SubscriptionBuilder).
        var dayAfterDue = invoice.DueDate.AddDays(1);
        switch (_status)
        {
            case InvoiceStatus.Open:
                break;
            case InvoiceStatus.Overdue:
                invoice.MarkOverdue(dayAfterDue, Now);
                break;
            case InvoiceStatus.Paid:
                invoice.MarkPaid(FirstPayment, Now);
                break;
            case InvoiceStatus.Void:
                invoice.Void("Anulada pelo builder de testes", Now);
                break;
            case InvoiceStatus.Uncollectible:
                invoice.MarkOverdue(dayAfterDue, Now);
                invoice.MarkUncollectible(Now);
                break;
            default:
                throw new InvalidOperationException($"Status não suportado pelo builder: {_status}.");
        }

        invoice.ClearDomainEvents();
        return invoice;
    }
}
```

Crie `services/billing/tests/Recorra.Billing.UnitTests/Invoices/InvoiceTests.cs`:

```csharp
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Invoices.Events;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using static Recorra.Billing.UnitTests.TestClock;

namespace Recorra.Billing.UnitTests.Invoices;

public class InvoiceTests
{
    // ---------- Issue ----------

    [Fact(DisplayName = nameof(Issue_ShouldCreateOpenInvoiceDueAtPeriodStart))]
    [Trait("Domain", "Invoice")]
    public void Issue_ShouldCreateOpenInvoiceDueAtPeriodStart()
    {
        var period = BillingPeriod.For(Date("2026-12-01"), BillingCycle.Monthly, 2);

        var invoice = Invoice.Issue(
            TenantId.New(), new SubscriptionId(Guid.CreateVersion7()), new CustomerId(Guid.CreateVersion7()),
            period, Money.Of(149.90m), Now);

        invoice.Status.ShouldBe(InvoiceStatus.Open);
        invoice.PeriodIndex.ShouldBe(2);
        invoice.PeriodStart.ShouldBe(Date("2027-02-01"));
        invoice.PeriodEnd.ShouldBe(Date("2027-02-28"));
        invoice.DueDate.ShouldBe(Date("2027-02-01"));
        invoice.Total.ShouldBe(Money.Of(149.90m));
        invoice.DomainEvents.Single().ShouldBeOfType<InvoiceIssued>().PeriodIndex.ShouldBe(2);
    }

    // ---------- MarkPaid ----------

    [Theory(DisplayName = nameof(MarkPaid_FromPayableStatus_ShouldPay))]
    [Trait("Domain", "Invoice")]
    [InlineData(InvoiceStatus.Open)]
    [InlineData(InvoiceStatus.Overdue)]
    [InlineData(InvoiceStatus.Uncollectible)]
    public void MarkPaid_FromPayableStatus_ShouldPay(InvoiceStatus status)
    {
        var invoice = new InvoiceBuilder().InStatus(status).Build();

        invoice.MarkPaid("E2E-0002", Now);

        invoice.Status.ShouldBe(InvoiceStatus.Paid);
        invoice.PaymentReference.ShouldBe("E2E-0002");
        invoice.PaidAt.ShouldBe(Now);
        invoice.DomainEvents.Single().ShouldBeOfType<InvoicePaid>();
    }

    [Fact(DisplayName = nameof(MarkPaid_SameReferenceTwice_ShouldBeIdempotent))]
    [Trait("Domain", "Invoice")]
    public void MarkPaid_SameReferenceTwice_ShouldBeIdempotent()
    {
        // O webhook duplicado do banco.
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Paid).Build();

        invoice.MarkPaid(InvoiceBuilder.FirstPayment, Now);

        invoice.Status.ShouldBe(InvoiceStatus.Paid);
        invoice.DomainEvents.ShouldBeEmpty();
    }

    [Fact(DisplayName = nameof(MarkPaid_DifferentReferenceWhenPaid_ShouldFlagDuplicatePayment))]
    [Trait("Domain", "Invoice")]
    public void MarkPaid_DifferentReferenceWhenPaid_ShouldFlagDuplicatePayment()
    {
        // O cliente pagou duas vezes: o segundo dinheiro precisa voltar.
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Paid).Build();

        invoice.MarkPaid("E2E-0002", Now);

        invoice.Status.ShouldBe(InvoiceStatus.Paid);
        invoice.PaymentReference.ShouldBe(InvoiceBuilder.FirstPayment);
        invoice.DomainEvents.Single().ShouldBeOfType<DuplicatePaymentReceived>().PaymentReference.ShouldBe("E2E-0002");
    }

    [Fact(DisplayName = nameof(MarkPaid_WhenVoid_ShouldStayVoidAndFlagRefund))]
    [Trait("Domain", "Invoice")]
    public void MarkPaid_WhenVoid_ShouldStayVoidAndFlagRefund()
    {
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Void).Build();

        invoice.MarkPaid("E2E-0002", Now);

        invoice.Status.ShouldBe(InvoiceStatus.Void);
        invoice.DomainEvents.Single().ShouldBeOfType<PaymentReceivedForVoidedInvoice>();
    }

    [Theory(DisplayName = nameof(MarkPaid_WithoutReference_ShouldThrow))]
    [Trait("Domain", "Invoice")]
    [InlineData("")]
    [InlineData("   ")]
    public void MarkPaid_WithoutReference_ShouldThrow(string reference)
    {
        var invoice = new InvoiceBuilder().Build();

        Should.Throw<DomainException>(() => invoice.MarkPaid(reference, Now));
        invoice.Status.ShouldBe(InvoiceStatus.Open);
    }

    // ---------- MarkOverdue ----------

    [Fact(DisplayName = nameof(MarkOverdue_AfterDueDate_ShouldMoveToOverdue))]
    [Trait("Domain", "Invoice")]
    public void MarkOverdue_AfterDueDate_ShouldMoveToOverdue()
    {
        var invoice = new InvoiceBuilder().Build();

        invoice.MarkOverdue(invoice.DueDate.AddDays(1), Now);

        invoice.Status.ShouldBe(InvoiceStatus.Overdue);
        invoice.DomainEvents.Single().ShouldBeOfType<InvoiceOverdue>();
    }

    [Fact(DisplayName = nameof(MarkOverdue_OnDueDate_ShouldThrow))]
    [Trait("Domain", "Invoice")]
    public void MarkOverdue_OnDueDate_ShouldThrow()
    {
        // No dia do vencimento o cliente ainda pode pagar: só vence no dia seguinte.
        var invoice = new InvoiceBuilder().Build();

        Should.Throw<DomainException>(() => invoice.MarkOverdue(invoice.DueDate, Now));
    }

    [Theory(DisplayName = nameof(MarkOverdue_WhenNotOpen_ShouldBeNoOp))]
    [Trait("Domain", "Invoice")]
    [InlineData(InvoiceStatus.Overdue)]
    [InlineData(InvoiceStatus.Paid)]
    [InlineData(InvoiceStatus.Void)]
    [InlineData(InvoiceStatus.Uncollectible)]
    public void MarkOverdue_WhenNotOpen_ShouldBeNoOp(InvoiceStatus status)
    {
        // Corrida pagamento × vencimento: se o pagamento chegou primeiro, não há o que vencer.
        var invoice = new InvoiceBuilder().InStatus(status).Build();

        invoice.MarkOverdue(invoice.DueDate.AddDays(10), Now);

        invoice.Status.ShouldBe(status);
        invoice.DomainEvents.ShouldBeEmpty();
    }

    // ---------- Void ----------

    [Theory(DisplayName = nameof(Void_FromOpenOrOverdue_ShouldVoid))]
    [Trait("Domain", "Invoice")]
    [InlineData(InvoiceStatus.Open)]
    [InlineData(InvoiceStatus.Overdue)]
    public void Void_FromOpenOrOverdue_ShouldVoid(InvoiceStatus status)
    {
        var invoice = new InvoiceBuilder().InStatus(status).Build();

        invoice.Void("Assinatura cancelada", Now);

        invoice.Status.ShouldBe(InvoiceStatus.Void);
        invoice.VoidReason.ShouldBe("Assinatura cancelada");
        invoice.DomainEvents.Single().ShouldBeOfType<InvoiceVoided>();
    }

    [Theory(DisplayName = nameof(Void_WhenPaidOrUncollectible_ShouldThrow))]
    [Trait("Domain", "Invoice")]
    [InlineData(InvoiceStatus.Paid)]
    [InlineData(InvoiceStatus.Uncollectible)]
    public void Void_WhenPaidOrUncollectible_ShouldThrow(InvoiceStatus status)
    {
        var invoice = new InvoiceBuilder().InStatus(status).Build();

        Should.Throw<InvalidInvoiceTransitionException>(() => invoice.Void("Teste", Now));
        invoice.Status.ShouldBe(status);
    }

    [Fact(DisplayName = nameof(Void_Twice_ShouldBeIdempotent))]
    [Trait("Domain", "Invoice")]
    public void Void_Twice_ShouldBeIdempotent()
    {
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Void).Build();

        invoice.Void("De novo", Now);

        invoice.DomainEvents.ShouldBeEmpty();
    }

    // ---------- MarkUncollectible ----------

    [Fact(DisplayName = nameof(MarkUncollectible_FromOverdue_ShouldGiveUp))]
    [Trait("Domain", "Invoice")]
    public void MarkUncollectible_FromOverdue_ShouldGiveUp()
    {
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Overdue).Build();

        invoice.MarkUncollectible(Now);

        invoice.Status.ShouldBe(InvoiceStatus.Uncollectible);
        invoice.DomainEvents.Single().ShouldBeOfType<InvoiceMarkedUncollectible>();
    }

    [Fact(DisplayName = nameof(MarkUncollectible_FromOpen_ShouldThrow))]
    [Trait("Domain", "Invoice")]
    public void MarkUncollectible_FromOpen_ShouldThrow()
    {
        var invoice = new InvoiceBuilder().Build();

        Should.Throw<InvalidInvoiceTransitionException>(() => invoice.MarkUncollectible(Now));
    }
}
```

#### 🟢 Green

Crie `services/billing/src/Recorra.Billing.Domain/Invoices/InvoiceId.cs`:

```csharp
namespace Recorra.Billing.Domain.Invoices;

public readonly record struct InvoiceId(Guid Value)
{
    public static InvoiceId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
```

Crie `services/billing/src/Recorra.Billing.Domain/Invoices/InvoiceStatus.cs`:

```csharp
namespace Recorra.Billing.Domain.Invoices;

public enum InvoiceStatus
{
    /// <summary>Emitida, aguardando pagamento.</summary>
    Open = 1,

    /// <summary>Passou do vencimento sem pagamento; a régua de cobrança está em andamento.</summary>
    Overdue = 2,

    Paid = 3,

    /// <summary>Anulada (por exemplo, a assinatura foi cancelada antes do vencimento).</summary>
    Void = 4,

    /// <summary>A régua desistiu. Ainda pode ser paga depois.</summary>
    Uncollectible = 5,
}
```

Crie `services/billing/src/Recorra.Billing.Domain/Invoices/InvalidInvoiceTransitionException.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.Billing.Domain.Invoices;

public sealed class InvalidInvoiceTransitionException(InvoiceStatus from, InvoiceStatus to)
    : DomainException($"Não é possível mudar uma fatura de {from} para {to}.")
{
    public InvoiceStatus From { get; } = from;

    public InvoiceStatus To { get; } = to;
}
```

Crie `services/billing/src/Recorra.Billing.Domain/Invoices/Events/InvoiceEvents.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.SeedWork;

namespace Recorra.Billing.Domain.Invoices.Events;

public sealed record InvoiceIssued(InvoiceId InvoiceId, int PeriodIndex, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record InvoicePaid(InvoiceId InvoiceId, int PeriodIndex, string PaymentReference, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record InvoiceOverdue(InvoiceId InvoiceId, int PeriodIndex, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record InvoiceVoided(InvoiceId InvoiceId, int PeriodIndex, string Reason, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

public sealed record InvoiceMarkedUncollectible(InvoiceId InvoiceId, int PeriodIndex, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

/// <summary>Dinheiro recebido para uma fatura anulada: exige estorno.</summary>
public sealed record PaymentReceivedForVoidedInvoice(InvoiceId InvoiceId, string PaymentReference, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);

/// <summary>Segundo pagamento, com outra referência, de uma fatura já paga: exige estorno.</summary>
public sealed record DuplicatePaymentReceived(InvoiceId InvoiceId, string PaymentReference, DateTimeOffset OccurredAt)
    : DomainEvent(OccurredAt);
```

Crie `services/billing/src/Recorra.Billing.Domain/Invoices/Invoice.cs`:

```csharp
using System.Globalization;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices.Events;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Domain.Validation;

namespace Recorra.Billing.Domain.Invoices;

public sealed class Invoice : AggregateRoot<InvoiceId>
{
    public const int PaymentReferenceMaxLength = 100;
    public const int VoidReasonMaxLength = 500;

    private static readonly Dictionary<InvoiceStatus, InvoiceStatus[]> AllowedTransitions = new()
    {
        [InvoiceStatus.Open] = [InvoiceStatus.Overdue, InvoiceStatus.Paid, InvoiceStatus.Void],
        [InvoiceStatus.Overdue] = [InvoiceStatus.Paid, InvoiceStatus.Void, InvoiceStatus.Uncollectible],
        [InvoiceStatus.Uncollectible] = [InvoiceStatus.Paid],
        [InvoiceStatus.Paid] = [],
        [InvoiceStatus.Void] = [],
    };

    private Invoice(
        InvoiceId id,
        TenantId tenantId,
        SubscriptionId subscriptionId,
        CustomerId customerId,
        BillingPeriod period,
        Money total,
        DateTimeOffset issuedAt)
        : base(id)
    {
        TenantId = tenantId;
        SubscriptionId = subscriptionId;
        CustomerId = customerId;
        PeriodIndex = period.Index;
        PeriodStart = period.Start;
        PeriodEnd = period.End;
        DueDate = period.Start;
        Total = total;
        Status = InvoiceStatus.Open;
        IssuedAt = issuedAt;
    }

#pragma warning disable CS8618 // Usado apenas pelo EF Core.
    private Invoice()
    {
    }
#pragma warning restore CS8618

    public TenantId TenantId { get; }

    public SubscriptionId SubscriptionId { get; }

    public CustomerId CustomerId { get; }

    /// <summary>Junto com SubscriptionId, forma a chave natural: uma fatura por período.</summary>
    public int PeriodIndex { get; }

    public DateOnly PeriodStart { get; }

    public DateOnly PeriodEnd { get; }

    /// <summary>Cobrança antecipada: vence no primeiro dia do período.</summary>
    public DateOnly DueDate { get; }

    public Money Total { get; }

    public InvoiceStatus Status { get; private set; }

    public DateTimeOffset IssuedAt { get; }

    public DateTimeOffset? PaidAt { get; private set; }

    public string? PaymentReference { get; private set; }

    public string? VoidReason { get; private set; }

    public static Invoice Issue(
        TenantId tenantId,
        SubscriptionId subscriptionId,
        CustomerId customerId,
        BillingPeriod period,
        Money total,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(total);
        Guard.NotDefault(tenantId, "Tenant");
        Guard.NotDefault(subscriptionId, "Assinatura");
        Guard.NotDefault(customerId, "Cliente");

        var invoice = new Invoice(InvoiceId.New(), tenantId, subscriptionId, customerId, period, total, now);
        invoice.Raise(new InvoiceIssued(invoice.Id, invoice.PeriodIndex, now));
        return invoice;
    }

    public void MarkPaid(string paymentReference, DateTimeOffset paidAt)
    {
        var reference = Guard.Length(
            Guard.NotNullOrWhiteSpace(paymentReference, "Referência do pagamento"),
            1,
            PaymentReferenceMaxLength,
            "Referência do pagamento");

        if (Status == InvoiceStatus.Paid)
        {
            // Mesma referência: é o mesmo pagamento chegando de novo. Outra: pagaram duas vezes.
            if (reference != PaymentReference)
                Raise(new DuplicatePaymentReceived(Id, reference, paidAt));
            return;
        }

        if (Status == InvoiceStatus.Void)
        {
            Raise(new PaymentReceivedForVoidedInvoice(Id, reference, paidAt));
            return;
        }

        TransitionTo(InvoiceStatus.Paid);
        PaidAt = paidAt;
        PaymentReference = reference;
        Raise(new InvoicePaid(Id, PeriodIndex, reference, paidAt));
    }

    public void MarkOverdue(DateOnly today, DateTimeOffset now)
    {
        // Paga, anulada ou já vencida: não há o que vencer (inclusive a corrida com o pagamento).
        if (Status != InvoiceStatus.Open)
            return;

        if (today <= DueDate)
            throw new DomainException(
                $"A fatura vence em {DueDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} e ainda pode ser paga.");

        TransitionTo(InvoiceStatus.Overdue);
        Raise(new InvoiceOverdue(Id, PeriodIndex, now));
    }

    public void Void(string reason, DateTimeOffset now)
    {
        if (Status == InvoiceStatus.Void)
            return;

        // Valida ANTES de alterar o estado.
        var validReason = Guard.Length(
            Guard.NotNullOrWhiteSpace(reason, "Motivo da anulação"), 1, VoidReasonMaxLength, "Motivo da anulação");

        TransitionTo(InvoiceStatus.Void);
        VoidReason = validReason;
        Raise(new InvoiceVoided(Id, PeriodIndex, validReason, now));
    }

    public void MarkUncollectible(DateTimeOffset now)
    {
        if (Status == InvoiceStatus.Uncollectible)
            return;

        TransitionTo(InvoiceStatus.Uncollectible);
        Raise(new InvoiceMarkedUncollectible(Id, PeriodIndex, now));
    }

    private void TransitionTo(InvoiceStatus next)
    {
        if (!AllowedTransitions[Status].Contains(next))
            throw new InvalidInvoiceTransitionException(Status, next);

        Status = next;
    }
}
```

Rode: **verde**.

> **A mesma estrutura da `Subscription`** (tabela de transições, `TransitionTo`, idempotência no topo de cada método) não é coincidência. Quando todo agregado com estado segue o mesmo desenho, quem chega ao projeto aprende uma vez e lê todos. Consistência é uma característica de arquitetura.

> **A chave natural `(SubscriptionId, PeriodIndex)`** é o que torna a fatura idempotente por ciclo. Ela não é a chave primária (o Id é um UUID v7, como em todo o projeto), mas vai ganhar um índice **único** no banco (seção 6.4). Duas faturas para o mesmo período da mesma assinatura são **impossíveis**, não importa quantos jobs rodem.

Crie `services/billing/src/Recorra.Billing.Domain/Invoices/IssuedPeriod.cs`:

```csharp
using Recorra.Billing.Domain.Common;

namespace Recorra.Billing.Domain.Invoices;

/// <summary>A chave natural de uma fatura: um período de uma assinatura.</summary>
public readonly record struct IssuedPeriod(SubscriptionId SubscriptionId, int PeriodIndex);
```

### 6.2.5 `DunningPolicy` e `DunningProcess` — a régua de cobrança

A régua de cobrança (*dunning*, em inglês) é o roteiro do que fazer quando o cliente não paga. A **política** é a regra ("retentar em D+1, D+3 e D+5; desistir em D+7"); o **processo** é a execução dessa regra para **uma** fatura, com estado ("já fiz duas retentativas; a próxima ação é em 06/12").

**Regras da política:**
- pelo menos um passo, em ordem estritamente crescente de dias, a partir de D+1;
- termina com **exatamente um** passo de desistência, que é o último;
- retentativas só até D+7 (janela do Pix Automático).

**Regras do processo:**
- executa **um passo por vez**, só quando a data do passo chegou;
- se a fatura for paga, o processo é **resolvido** e para (nenhuma retentativa a mais);
- desistir é final.

#### 🔴 Red

Crie `services/billing/tests/Recorra.Billing.UnitTests/Dunning/DunningPolicyTests.cs`:

```csharp
using Recorra.Billing.Domain.Dunning;
using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.Billing.UnitTests.Dunning;

public class DunningPolicyTests
{
    private static readonly DunningStep Retry1 = new(1, DunningAction.RetryCharge);
    private static readonly DunningStep Retry3 = new(3, DunningAction.RetryCharge);
    private static readonly DunningStep GiveUp7 = new(7, DunningAction.GiveUp);

    [Fact(DisplayName = nameof(Default_ShouldRetryInsidePixWindowAndGiveUpLast))]
    [Trait("Domain", "Dunning")]
    public void Default_ShouldRetryInsidePixWindowAndGiveUpLast()
    {
        var steps = DunningPolicy.Default.Steps;

        steps.Select(step => step.DaysAfterDue).ShouldBe(new[] { 1, 3, 5, 7 });
        steps[^1].Action.ShouldBe(DunningAction.GiveUp);
        steps.SkipLast(1).ShouldAllBe(step => step.Action == DunningAction.RetryCharge);
    }

    [Fact(DisplayName = nameof(Create_Valid_ShouldKeepSteps))]
    [Trait("Domain", "Dunning")]
    public void Create_Valid_ShouldKeepSteps()
    {
        var policy = new DunningPolicy([Retry1, Retry3, GiveUp7]);

        policy.Steps.Count.ShouldBe(3);
    }

    [Fact(DisplayName = nameof(Create_Empty_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void Create_Empty_ShouldThrow() =>
        Should.Throw<DomainException>(() => new DunningPolicy([]));

    [Fact(DisplayName = nameof(Create_NotAscending_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void Create_NotAscending_ShouldThrow() =>
        Should.Throw<DomainException>(() => new DunningPolicy([Retry3, Retry1, GiveUp7]));

    [Fact(DisplayName = nameof(Create_WithoutGiveUpAtTheEnd_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void Create_WithoutGiveUpAtTheEnd_ShouldThrow() =>
        Should.Throw<DomainException>(() => new DunningPolicy([Retry1, Retry3]));

    [Fact(DisplayName = nameof(Create_GiveUpBeforeTheEnd_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void Create_GiveUpBeforeTheEnd_ShouldThrow() =>
        Should.Throw<DomainException>(() => new DunningPolicy([Retry1, new DunningStep(2, DunningAction.GiveUp), GiveUp7]));

    [Fact(DisplayName = nameof(Create_RetryAfterPixWindow_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void Create_RetryAfterPixWindow_ShouldThrow() =>
        Should.Throw<DomainException>(() =>
            new DunningPolicy([Retry1, new DunningStep(8, DunningAction.RetryCharge), new DunningStep(10, DunningAction.GiveUp)]));

    [Fact(DisplayName = nameof(Create_StepOnDueDate_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void Create_StepOnDueDate_ShouldThrow() =>
        Should.Throw<DomainException>(() => new DunningPolicy([new DunningStep(0, DunningAction.RetryCharge), GiveUp7]));
}
```

> **`ShouldBe(new[] { 1, 3, 5, 7 })` e não `ShouldBe([1, 3, 5, 7])`:** o Shouldly tem várias sobrecargas de `ShouldBe`, e uma expressão de coleção (`[...]`) não tem tipo próprio, o que pode deixar o compilador sem saber qual escolher. Com `new[] { ... }` o tipo fica explícito, e a comparação é feita elemento a elemento, na ordem.

Crie `services/billing/tests/Recorra.Billing.UnitTests/Dunning/DunningProcessTests.cs`:

```csharp
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Dunning.Events;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using static Recorra.Billing.UnitTests.TestClock;

namespace Recorra.Billing.UnitTests.Dunning;

public class DunningProcessTests
{
    private static readonly DateOnly DueDate = Date("2026-12-01");

    [Fact(DisplayName = nameof(Start_ShouldScheduleFirstStep))]
    [Trait("Domain", "Dunning")]
    public void Start_ShouldScheduleFirstStep()
    {
        var process = NewProcess();

        process.Status.ShouldBe(DunningStatus.Running);
        process.NextActionOn.ShouldBe(Date("2026-12-02"));
        process.IsDue(Date("2026-12-01")).ShouldBeFalse();
        process.IsDue(Date("2026-12-02")).ShouldBeTrue();
    }

    [Fact(DisplayName = nameof(ExecuteNextStep_Retry_ShouldRequestRetryAndScheduleNext))]
    [Trait("Domain", "Dunning")]
    public void ExecuteNextStep_Retry_ShouldRequestRetryAndScheduleNext()
    {
        var process = NewProcess();

        var action = process.ExecuteNextStep(DunningPolicy.Default, Date("2026-12-02"), Now);

        action.ShouldBe(DunningAction.RetryCharge);
        process.RetryAttempts.ShouldBe(1);
        process.NextActionOn.ShouldBe(Date("2026-12-04"));
        process.DomainEvents.Single().ShouldBeOfType<DunningRetryRequested>().Attempt.ShouldBe(1);
    }

    [Fact(DisplayName = nameof(ExecuteNextStep_ThroughWholePolicy_ShouldExhaust))]
    [Trait("Domain", "Dunning")]
    public void ExecuteNextStep_ThroughWholePolicy_ShouldExhaust()
    {
        var process = NewProcess();

        process.ExecuteNextStep(DunningPolicy.Default, Date("2026-12-02"), Now);
        process.ExecuteNextStep(DunningPolicy.Default, Date("2026-12-04"), Now);
        process.ExecuteNextStep(DunningPolicy.Default, Date("2026-12-06"), Now);
        var last = process.ExecuteNextStep(DunningPolicy.Default, Date("2026-12-08"), Now);

        last.ShouldBe(DunningAction.GiveUp);
        process.Status.ShouldBe(DunningStatus.Exhausted);
        process.RetryAttempts.ShouldBe(3);
        process.NextActionOn.ShouldBeNull();
        process.FinishedAt.ShouldBe(Now);
        process.DomainEvents.OfType<DunningRetryRequested>().Count().ShouldBe(3);
        process.DomainEvents.Last().ShouldBeOfType<DunningExhausted>();
    }

    [Fact(DisplayName = nameof(ExecuteNextStep_AfterDowntime_ShouldRunOneStepPerCall))]
    [Trait("Domain", "Dunning")]
    public void ExecuteNextStep_AfterDowntime_ShouldRunOneStepPerCall()
    {
        // O worker ficou fora do ar até 10/12: todos os passos estão atrasados.
        var process = NewProcess();
        var today = Date("2026-12-10");

        process.ExecuteNextStep(DunningPolicy.Default, today, Now);

        process.RetryAttempts.ShouldBe(1);
        process.IsDue(today).ShouldBeTrue();   // o próximo também já venceu: sai na próxima chamada
    }

    [Fact(DisplayName = nameof(ExecuteNextStep_BeforeActionDate_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void ExecuteNextStep_BeforeActionDate_ShouldThrow()
    {
        var process = NewProcess();

        Should.Throw<DomainException>(() => process.ExecuteNextStep(DunningPolicy.Default, Date("2026-12-01"), Now));
    }

    [Fact(DisplayName = nameof(Resolve_WhenRunning_ShouldStopTheProcess))]
    [Trait("Domain", "Dunning")]
    public void Resolve_WhenRunning_ShouldStopTheProcess()
    {
        var process = NewProcess();

        process.Resolve(Now);

        process.Status.ShouldBe(DunningStatus.Recovered);
        process.IsDue(Date("2026-12-31")).ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(Resolve_WhenExhausted_ShouldStayExhausted))]
    [Trait("Domain", "Dunning")]
    public void Resolve_WhenExhausted_ShouldStayExhausted()
    {
        var process = NewProcess();
        foreach (var day in new[] { "2026-12-02", "2026-12-04", "2026-12-06", "2026-12-08" })
            process.ExecuteNextStep(DunningPolicy.Default, Date(day), Now);

        process.Resolve(Now);

        process.Status.ShouldBe(DunningStatus.Exhausted);
    }

    private static DunningProcess NewProcess() =>
        DunningProcess.Start(
            TenantId.New(),
            InvoiceId.New(),
            new SubscriptionId(Guid.CreateVersion7()),
            DueDate,
            DunningPolicy.Default,
            Now);
}
```

#### 🟢 Green

Crie `services/billing/src/Recorra.Billing.Domain/Dunning/DunningPolicy.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.Validation;

namespace Recorra.Billing.Domain.Dunning;

public enum DunningAction
{
    RetryCharge = 1,
    GiveUp = 2,
}

public sealed record DunningStep(int DaysAfterDue, DunningAction Action);

/// <summary>A régua de cobrança: o que fazer, e quando, depois do vencimento.</summary>
public sealed class DunningPolicy
{
    /// <summary>Retentativas do Pix Automático só nos 7 dias seguintes ao vencimento (FAQ do BCB).</summary>
    public const int MaxRetryDaysAfterDue = 7;

    public static readonly DunningPolicy Default = new(
    [
        new DunningStep(1, DunningAction.RetryCharge),
        new DunningStep(3, DunningAction.RetryCharge),
        new DunningStep(5, DunningAction.RetryCharge),
        new DunningStep(7, DunningAction.GiveUp),
    ]);

    public DunningPolicy(IReadOnlyList<DunningStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        if (steps.Count == 0)
            throw new DomainException("A régua de cobrança precisa de pelo menos um passo.");

        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            Guard.EnumDefined(step.Action, "Ação da régua");

            if (step.DaysAfterDue < 1)
                throw new DomainException("Os passos da régua começam, no mínimo, 1 dia depois do vencimento.");

            if (i > 0 && step.DaysAfterDue <= steps[i - 1].DaysAfterDue)
                throw new DomainException("Os passos da régua devem estar em ordem crescente de dias.");

            if (step.Action == DunningAction.RetryCharge && step.DaysAfterDue > MaxRetryDaysAfterDue)
                throw new DomainException(
                    $"Retentativas só são permitidas até {MaxRetryDaysAfterDue} dias depois do vencimento.");

            var isLast = i == steps.Count - 1;
            if ((step.Action == DunningAction.GiveUp) != isLast)
                throw new DomainException("A régua deve terminar com um único passo de desistência, que é o último.");
        }

        Steps = [.. steps];
    }

    public IReadOnlyList<DunningStep> Steps { get; }

    public DateOnly DateOf(int stepIndex, DateOnly dueDate) => dueDate.AddDays(Steps[stepIndex].DaysAfterDue);
}
```

> **`Steps = [.. steps];`** copia a lista recebida. Sem a cópia, quem criou a política poderia alterar a lista original depois (se ela fosse um `List<T>`) e burlar todas as validações. É a mesma ideia do construtor privado dos Value Objects: depois de criado, o objeto não muda.

Crie `services/billing/src/Recorra.Billing.Domain/Dunning/DunningProcessId.cs`:

```csharp
namespace Recorra.Billing.Domain.Dunning;

public readonly record struct DunningProcessId(Guid Value)
{
    public static DunningProcessId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
```

Crie `services/billing/src/Recorra.Billing.Domain/Dunning/Events/DunningEvents.cs`:

```csharp
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Domain.SeedWork;

namespace Recorra.Billing.Domain.Dunning.Events;

public sealed record DunningRetryRequested(
    DunningProcessId ProcessId, InvoiceId InvoiceId, int Attempt, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record DunningExhausted(
    DunningProcessId ProcessId, InvoiceId InvoiceId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);
```

Crie `services/billing/src/Recorra.Billing.Domain/Dunning/DunningProcess.cs`:

```csharp
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Dunning.Events;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Domain.Validation;

namespace Recorra.Billing.Domain.Dunning;

public enum DunningStatus
{
    Running = 1,

    /// <summary>A fatura foi paga durante a régua.</summary>
    Recovered = 2,

    /// <summary>A régua chegou ao fim sem pagamento.</summary>
    Exhausted = 3,

    Canceled = 4,
}

/// <summary>
/// Process manager da régua de cobrança de UMA fatura vencida: guarda em que passo está
/// e quando é a próxima ação. Quem decide o roteiro é a DunningPolicy.
/// </summary>
public sealed class DunningProcess : AggregateRoot<DunningProcessId>
{
    private DunningProcess(
        DunningProcessId id,
        TenantId tenantId,
        InvoiceId invoiceId,
        SubscriptionId subscriptionId,
        DateOnly invoiceDueDate,
        DateOnly firstActionOn,
        DateTimeOffset startedAt)
        : base(id)
    {
        TenantId = tenantId;
        InvoiceId = invoiceId;
        SubscriptionId = subscriptionId;
        InvoiceDueDate = invoiceDueDate;
        Status = DunningStatus.Running;
        NextStepIndex = 0;
        NextActionOn = firstActionOn;
        StartedAt = startedAt;
    }

    /// <summary>Usado apenas pelo EF Core.</summary>
    private DunningProcess()
    {
    }

    public TenantId TenantId { get; }

    public InvoiceId InvoiceId { get; }

    public SubscriptionId SubscriptionId { get; }

    public DateOnly InvoiceDueDate { get; }

    public DunningStatus Status { get; private set; }

    public int NextStepIndex { get; private set; }

    /// <summary>Data da próxima ação; nula quando o processo terminou.</summary>
    public DateOnly? NextActionOn { get; private set; }

    public int RetryAttempts { get; private set; }

    public DateTimeOffset StartedAt { get; }

    public DateTimeOffset? FinishedAt { get; private set; }

    public static DunningProcess Start(
        TenantId tenantId,
        InvoiceId invoiceId,
        SubscriptionId subscriptionId,
        DateOnly invoiceDueDate,
        DunningPolicy policy,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        Guard.NotDefault(tenantId, "Tenant");
        Guard.NotDefault(invoiceId, "Fatura");
        Guard.NotDefault(subscriptionId, "Assinatura");

        return new DunningProcess(
            DunningProcessId.New(), tenantId, invoiceId, subscriptionId, invoiceDueDate,
            policy.DateOf(0, invoiceDueDate), now);
    }

    public bool IsDue(DateOnly today) => Status == DunningStatus.Running && NextActionOn <= today;

    /// <summary>Executa UM passo. Se vários estiverem atrasados, cada chamada executa o próximo.</summary>
    public DunningAction ExecuteNextStep(DunningPolicy policy, DateOnly today, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (!IsDue(today))
            throw new DomainException("Não há passo da régua pendente para esta data.");

        if (NextStepIndex >= policy.Steps.Count)
            throw new DomainException("A régua de cobrança mudou e não tem mais o passo esperado.");

        var step = policy.Steps[NextStepIndex];
        NextStepIndex++;

        if (step.Action == DunningAction.RetryCharge)
        {
            RetryAttempts++;

            // Existe um próximo passo: a política garante que a desistência é o último.
            NextActionOn = policy.DateOf(NextStepIndex, InvoiceDueDate);
            Raise(new DunningRetryRequested(Id, InvoiceId, RetryAttempts, now));
        }
        else
        {
            Finish(DunningStatus.Exhausted, now);
            Raise(new DunningExhausted(Id, InvoiceId, now));
        }

        return step.Action;
    }

    /// <summary>A fatura foi paga: a régua para.</summary>
    public void Resolve(DateTimeOffset now)
    {
        if (Status == DunningStatus.Running)
            Finish(DunningStatus.Recovered, now);
    }

    public void Cancel(DateTimeOffset now)
    {
        if (Status == DunningStatus.Running)
            Finish(DunningStatus.Canceled, now);
    }

    private void Finish(DunningStatus status, DateTimeOffset now)
    {
        Status = status;
        NextActionOn = null;
        FinishedAt = now;
    }
}
```

Rode: **verde**.

> **`NextActionOn <= today` com um `DateOnly?`:** comparações com um valor anulável são *lifted*: se `NextActionOn` for `null`, o resultado é `false`. É exatamente o que queremos (processo terminado nunca está pendente), sem um `if` a mais.

> **A política não é gravada no processo.** O processo guarda só o **índice** do próximo passo. Isso é simples, mas tem uma consequência: se a régua mudar (de 4 para 3 passos) com processos em andamento, o índice pode apontar para um passo que não existe mais, e o domínio recusa com uma exceção clara. Em produção, mudanças de régua seriam **versionadas** (o processo guardaria a versão da política com que começou). Fica como evolução, e como resposta pronta se o entrevistador perguntar "e se a regra mudar no meio?".

### 6.2.6 Portas (repositórios)

Os repositórios seguem as regras da Parte 2, com uma novidade: os métodos `Claim...`, que **reservam** registros para um job.

Crie `services/billing/src/Recorra.Billing.Domain/Schedules/IBillingScheduleRepository.cs`:

```csharp
using Recorra.Billing.Domain.Common;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Domain.Schedules;

public interface IBillingScheduleRepository
{
    Task AddAsync(BillingSchedule schedule, CancellationToken cancellationToken);

    Task<BillingSchedule?> GetAsync(TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(SubscriptionId subscriptionId, CancellationToken cancellationToken);

    /// <summary>
    /// Reserva até <paramref name="limit"/> agendas ativas com fatura a emitir até <paramref name="today"/>,
    /// pulando as que outro worker já reservou. Exige uma transação aberta: a reserva dura até o commit.
    /// </summary>
    Task<IReadOnlyList<BillingSchedule>> ClaimDueAsync(DateOnly today, int limit, CancellationToken cancellationToken);
}
```

Crie `services/billing/src/Recorra.Billing.Domain/Invoices/IInvoiceRepository.cs`:

```csharp
using Recorra.Billing.Domain.Common;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Domain.Invoices;

public interface IInvoiceRepository
{
    Task AddAsync(Invoice invoice, CancellationToken cancellationToken);

    Task<Invoice?> GetByIdAsync(TenantId tenantId, InvoiceId invoiceId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Invoice>> ListOpenBySubscriptionAsync(
        TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken);

    /// <summary>Quais períodos destas assinaturas já têm fatura (uma consulta para o lote inteiro).</summary>
    Task<IReadOnlySet<IssuedPeriod>> GetIssuedPeriodsAsync(
        IReadOnlyCollection<SubscriptionId> subscriptionIds, CancellationToken cancellationToken);

    /// <summary>Reserva faturas em aberto com vencimento anterior a <paramref name="today"/>. Exige transação.</summary>
    Task<IReadOnlyList<Invoice>> ClaimOverdueAsync(DateOnly today, int limit, CancellationToken cancellationToken);
}
```

Crie `services/billing/src/Recorra.Billing.Domain/Dunning/IDunningProcessRepository.cs`:

```csharp
using Recorra.Billing.Domain.Invoices;

namespace Recorra.Billing.Domain.Dunning;

public interface IDunningProcessRepository
{
    Task AddAsync(DunningProcess process, CancellationToken cancellationToken);

    Task<DunningProcess?> GetByInvoiceAsync(InvoiceId invoiceId, CancellationToken cancellationToken);

    /// <summary>Reserva processos em andamento com ação vencida até <paramref name="today"/>. Exige transação.</summary>
    Task<IReadOnlyList<DunningProcess>> ClaimDueAsync(DateOnly today, int limit, CancellationToken cancellationToken);
}
```

> **"Reservar" numa interface de domínio não vaza infraestrutura?** Um pouco, e conscientemente. O domínio não sabe **como** a reserva é feita (`FOR UPDATE SKIP LOCKED`, uma fila, um lock), mas sabe que ela existe, porque o comportamento do job depende dela: "duas réplicas não processam a mesma agenda". Esconder isso tornaria o contrato mentiroso. A documentação do método diz o que o chamador precisa garantir (a transação), e a implementação **verifica** isso em tempo de execução (`EnsureInTransaction`).

> **`ExistsAsync` e `GetByInvoiceAsync` sem `TenantId`?** A regra "toda busca exige o tenant" da Parte 2 protege as consultas que **um merchant** dispara. Estas são usadas por processos do próprio sistema (o consumidor de eventos e a régua), a partir de Ids que vieram de dentro, nunca de um cliente da API.

### 6.2.7 Teste de arquitetura

Crie `services/billing/tests/Recorra.Billing.UnitTests/Architecture/LayerDependencyTests.cs` com o mesmo conteúdo do teste do Subscriptions (seção 0.5.9), trocando três coisas: o namespace do arquivo para `Recorra.Billing.UnitTests.Architecture` e as constantes para:

```csharp
    private const string ApplicationNamespace = "Recorra.Billing.Application";
    private const string InfraNamespace = "Recorra.Billing.Infra";
    private const string ApiNamespace = "Recorra.Billing.Api";
```

Acrescente um quarto teste, que só faz sentido agora que existem dois serviços:

```csharp
    [Fact(DisplayName = nameof(Billing_ShouldNotDependOnOtherServices))]
    [Trait("Architecture", "Services")]
    public void Billing_ShouldNotDependOnOtherServices()
    {
        // Serviços conversam por contratos (Recorra.Contracts), nunca por código uns dos outros.
        var result = Types
            .InAssemblies([typeof(Domain.AssemblyReference).Assembly, typeof(Application.AssemblyReference).Assembly])
            .ShouldNot()
            .HaveDependencyOnAny("Recorra.Subscriptions", "Recorra.Payments", "Recorra.Accounts")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(FormatFailures(result));
    }
```

Rode `dotnet test`: todos os testes do domínio do Billing, e os de arquitetura, verdes.

```bash
git add .
git commit -m "feat(billing): dominio com BillingSchedule, Invoice e DunningProcess"
```

---
## 6.3 Application: casos de uso do Billing

### 6.3.1 Estrutura

```
Recorra.Billing.Application/
├── AssemblyReference.cs
├── BillingPolicies.cs
├── DependencyInjection.cs
├── IntegrationEvents/   BillingIntegrationEventMapper.cs, Handlers/SubscriptionEventHandlers.cs
├── Schedules/           ScheduleErrors.cs, CreateBillingSchedule/, ScheduleLifecycle/
├── Invoices/            InvoiceErrors.cs, InvoiceResponse.cs, IInvoiceQueries.cs,
│                        IssueDueInvoices/, MarkOverdueInvoices/, PayInvoice/, GetInvoice/, ListInvoices/
└── Dunning/             AdvanceDunning/
```

| Caso de uso | Disparado por | O que faz |
|---|---|---|
| `CreateBillingSchedule` | `SubscriptionCreatedV1` | Cria a agenda (idempotente) |
| `Pause` / `Resume` / `EndBillingSchedule` | `SubscriptionSuspendedV1` / `ReactivatedV1` / `CanceledV1` | Pausa, retoma ou encerra a agenda; no encerramento, anula faturas em aberto |
| `IssueDueInvoices` | Job (seção 6.5) | Reserva um lote de agendas vencidas, emite as faturas, avança as agendas |
| `MarkOverdueInvoices` | Job (seção 6.7) | Reserva faturas vencidas, marca como vencidas, inicia a régua |
| `AdvanceDunning` | Job (seção 6.7) | Executa o próximo passo das réguas pendentes |
| `PayInvoice` | API (baixa manual) e, na Parte 7, o Payments | Registra o pagamento e encerra a régua |
| `GetInvoice` / `ListInvoices` | API | Lado de leitura |

> **Comandos e handlers no mesmo arquivo.** No Subscriptions, separamos comando e handler em arquivos diferentes; aqui, para a apostila não ficar ainda maior, cada arquivo traz o comando, o validador e o handler (o mesmo formato dos casos de uso da Parte 5). Se preferir, separe: o compilador não se importa, e a pasta por caso de uso continua sendo a unidade de organização.

### 6.3.2 Políticas e erros

Crie `services/billing/src/Recorra.Billing.Application/BillingPolicies.cs`:

```csharp
using Recorra.Billing.Domain.Dunning;

namespace Recorra.Billing.Application;

/// <summary>
/// Regras de negócio configuráveis do faturamento. Hoje, uma para a plataforma toda;
/// no futuro, uma por merchant (lida do Accounts).
/// </summary>
public sealed record BillingPolicies(int InvoiceLeadDays, DunningPolicy Dunning)
{
    public static BillingPolicies Default { get; } = new(InvoiceLeadDays: 5, Dunning: DunningPolicy.Default);
}
```

Crie `services/billing/src/Recorra.Billing.Application/Schedules/ScheduleErrors.cs`:

```csharp
using Recorra.Billing.Domain.Common;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Billing.Application.Schedules;

public static class ScheduleErrors
{
    /// <summary>
    /// Um evento de ciclo de vida chegou antes do de criação (que pode estar no tópico de retry).
    /// Conflict = transitório: o consumidor tenta de novo mais tarde (seção 6.1.6).
    /// </summary>
    public static Error NotReady(SubscriptionId subscriptionId) =>
        Error.Conflict(
            "billing_schedule_not_ready",
            $"A agenda da assinatura {subscriptionId} ainda não existe; o evento de criação pode estar atrasado.");
}
```

Crie `services/billing/src/Recorra.Billing.Application/Invoices/InvoiceErrors.cs`:

```csharp
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Billing.Application.Invoices;

public static class InvoiceErrors
{
    public static Error NotFound(InvoiceId invoiceId) =>
        Error.NotFound("invoice_not_found", $"Fatura {invoiceId} não encontrada.");
}
```

### 6.3.3 Agenda: criar, pausar, retomar e encerrar

Crie `services/billing/src/Recorra.Billing.Application/Schedules/CreateBillingSchedule/CreateBillingScheduleCommand.cs`:

```csharp
using FluentValidation;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Schedules;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Application.Schedules.CreateBillingSchedule;

/// <summary>Dados primitivos, como chegam no contrato: a conversão para o domínio acontece aqui.</summary>
public sealed record CreateBillingScheduleCommand(
    TenantId TenantId,
    SubscriptionId SubscriptionId,
    CustomerId CustomerId,
    decimal PriceAmount,
    string PriceCurrency,
    string Cycle,
    DateOnly BillingAnchor) : ICommand;

public sealed class CreateBillingScheduleCommandValidator : AbstractValidator<CreateBillingScheduleCommand>
{
    public CreateBillingScheduleCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.SubscriptionId).NotEmpty();
        RuleFor(command => command.CustomerId).NotEmpty();
        RuleFor(command => command.PriceAmount).GreaterThanOrEqualTo(0);
        RuleFor(command => command.PriceCurrency).NotEmpty().Length(3);
        RuleFor(command => command.Cycle)
            .Must(BeAKnownCycle)
            .WithMessage("Ciclo de cobrança desconhecido: '{PropertyValue}'.");
    }

    private static bool BeAKnownCycle(string cycle) =>
        Enum.TryParse<BillingCycle>(cycle, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed);
}

public sealed class CreateBillingScheduleCommandHandler(
    IBillingScheduleRepository scheduleRepository,
    BillingPolicies policies,
    TimeProvider timeProvider) : ICommandHandler<CreateBillingScheduleCommand>
{
    public async Task<Result> Handle(CreateBillingScheduleCommand command, CancellationToken cancellationToken)
    {
        // Idempotente: o Inbox já descarta a mesma mensagem, mas o mesmo FATO pode chegar
        // com outro event-id (alguém reprocessando a DLQ na mão, por exemplo).
        if (await scheduleRepository.ExistsAsync(command.SubscriptionId, cancellationToken))
            return Result.Success();

        var schedule = BillingSchedule.Create(
            command.SubscriptionId,
            command.TenantId,
            command.CustomerId,
            Money.Of(command.PriceAmount, command.PriceCurrency),
            Enum.Parse<BillingCycle>(command.Cycle),
            command.BillingAnchor,
            policies.InvoiceLeadDays,
            timeProvider.GetUtcNow());

        await scheduleRepository.AddAsync(schedule, cancellationToken);
        return Result.Success();
    }
}
```

> **`Enum.TryParse` + `Enum.IsDefined`:** o `TryParse` aceita números em texto (`"2"` vira `(BillingCycle)2`, que não existe). A segunda verificação fecha essa porta. Um evento com ciclo desconhecido falha na **validação**, vira falha permanente e vai para a DLQ, que é o lugar certo para um contrato violado.

Crie `services/billing/src/Recorra.Billing.Application/Schedules/ScheduleLifecycle/ScheduleLifecycleCommands.cs`:

```csharp
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Schedules;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Application.Time;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Application.Schedules.ScheduleLifecycle;

public sealed record PauseBillingScheduleCommand(TenantId TenantId, SubscriptionId SubscriptionId) : ICommand;

public sealed record ResumeBillingScheduleCommand(TenantId TenantId, SubscriptionId SubscriptionId) : ICommand;

public sealed record EndBillingScheduleCommand(TenantId TenantId, SubscriptionId SubscriptionId) : ICommand;

public sealed class PauseBillingScheduleCommandHandler(IBillingScheduleRepository scheduleRepository)
    : ICommandHandler<PauseBillingScheduleCommand>
{
    public async Task<Result> Handle(PauseBillingScheduleCommand command, CancellationToken cancellationToken)
    {
        var schedule = await scheduleRepository.GetAsync(command.TenantId, command.SubscriptionId, cancellationToken);
        if (schedule is null)
            return ScheduleErrors.NotReady(command.SubscriptionId);

        schedule.Pause();
        return Result.Success();
    }
}

public sealed class ResumeBillingScheduleCommandHandler(
    IBillingScheduleRepository scheduleRepository,
    TimeProvider timeProvider) : ICommandHandler<ResumeBillingScheduleCommand>
{
    public async Task<Result> Handle(ResumeBillingScheduleCommand command, CancellationToken cancellationToken)
    {
        var schedule = await scheduleRepository.GetAsync(command.TenantId, command.SubscriptionId, cancellationToken);
        if (schedule is null)
            return ScheduleErrors.NotReady(command.SubscriptionId);

        schedule.Resume(timeProvider.GetBusinessToday());
        return Result.Success();
    }
}

public sealed class EndBillingScheduleCommandHandler(
    IBillingScheduleRepository scheduleRepository,
    IInvoiceRepository invoiceRepository,
    TimeProvider timeProvider) : ICommandHandler<EndBillingScheduleCommand>
{
    public const string VoidReason = "Assinatura cancelada antes do vencimento";

    public async Task<Result> Handle(EndBillingScheduleCommand command, CancellationToken cancellationToken)
    {
        var schedule = await scheduleRepository.GetAsync(command.TenantId, command.SubscriptionId, cancellationToken);
        if (schedule is null)
            return ScheduleErrors.NotReady(command.SubscriptionId);

        schedule.End();

        // Faturas ainda não vencidas deixam de fazer sentido. As VENCIDAS continuam:
        // são dívida real, e a régua segue com elas.
        var now = timeProvider.GetUtcNow();
        var openInvoices = await invoiceRepository.ListOpenBySubscriptionAsync(
            command.TenantId, command.SubscriptionId, cancellationToken);

        foreach (var invoice in openInvoices)
            invoice.Void(VoidReason, now);

        return Result.Success();
    }
}
```

> **Dois agregados no mesmo comando.** A regra clássica do DDD é "uma transação, um agregado". O `EndBillingSchedule` altera a agenda **e** faturas. Fizemos isso de forma consciente: os dois agregados moram no **mesmo serviço e no mesmo banco**, e a operação é rara. A alternativa purista (a agenda registra um evento interno, e outro handler anula as faturas numa segunda transação) traria consistência eventual **dentro** do serviço, mais código e mais estados intermediários para testar. A regra existe para evitar contenção e transações gigantes; quando nenhuma das duas acontece, quebrá-la é pragmatismo, e saber **explicar** isso vale mais do que segui-la cegamente.

### 6.3.4 O caso de uso do job: emitir as faturas vencidas

O coração do Billing. Um lote:

```
BEGIN                                          ← aberto pelo TransactionalCommandRunner (6.1.5)
  SELECT ... FROM billing_schedules
   WHERE status = 'Active' AND next_invoice_on <= hoje
   LIMIT 100 FOR UPDATE SKIP LOCKED            ← reserva 100 agendas que ninguém mais está processando
  SELECT subscription_id, period_index FROM invoices WHERE subscription_id = ANY(...)
                                               ← uma consulta para o lote: que períodos já têm fatura?
  para cada agenda:
     se o período ainda não tem fatura → INSERT invoice + INSERT outbox (InvoiceIssuedV1)
     UPDATE agenda: next_period_index + 1      ← o checkpoint
COMMIT                                         ← tudo ou nada; os locks são soltos
```

Crie `services/billing/src/Recorra.Billing.Application/Invoices/IssueDueInvoices/IssueDueInvoicesCommand.cs`:

```csharp
using FluentValidation;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Schedules;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Billing.Application.Invoices.IssueDueInvoices;

/// <summary>Processa UM lote. Devolve quantas agendas foram processadas (0 = não há mais trabalho).</summary>
public sealed record IssueDueInvoicesCommand(DateOnly BusinessDate, int BatchSize) : ICommand<int>;

public sealed class IssueDueInvoicesCommandValidator : AbstractValidator<IssueDueInvoicesCommand>
{
    public const int MaxBatchSize = 1000;

    public IssueDueInvoicesCommandValidator() =>
        RuleFor(command => command.BatchSize).InclusiveBetween(1, MaxBatchSize);
}

public sealed class IssueDueInvoicesCommandHandler(
    IBillingScheduleRepository scheduleRepository,
    IInvoiceRepository invoiceRepository,
    TimeProvider timeProvider) : ICommandHandler<IssueDueInvoicesCommand, int>
{
    public async Task<Result<int>> Handle(IssueDueInvoicesCommand command, CancellationToken cancellationToken)
    {
        var schedules = await scheduleRepository.ClaimDueAsync(command.BusinessDate, command.BatchSize, cancellationToken);
        if (schedules.Count == 0)
            return 0;

        // Defesa em profundidade: no caminho normal, nenhum destes períodos tem fatura
        // (a agenda avança na mesma transação). Se tiver (correção manual, bug), só avançamos.
        var alreadyIssued = await invoiceRepository.GetIssuedPeriodsAsync(
            schedules.Select(schedule => schedule.Id).ToList(), cancellationToken);

        var now = timeProvider.GetUtcNow();

        foreach (var schedule in schedules)
        {
            var period = schedule.NextPeriod();

            if (!alreadyIssued.Contains(new IssuedPeriod(schedule.Id, period.Index)))
            {
                var invoice = Invoice.Issue(
                    schedule.TenantId, schedule.Id, schedule.CustomerId, period, schedule.Price, now);

                await invoiceRepository.AddAsync(invoice, cancellationToken);
            }

            schedule.Advance();
        }

        // Agendas processadas, e não faturas emitidas: o laço do job para quando isto for 0.
        return schedules.Count;
    }
}
```

**Por que cada decisão:**

| Decisão | Motivo |
|---|---|
| **Um período por agenda por lote** | Uma agenda atrasada vários meses (o worker ficou fora do ar) continua vencida depois do lote e é reservada de novo no próximo. O código fica simples, e o atraso se resolve sozinho |
| Verificação prévia **em lote** (`GetIssuedPeriodsAsync`) | Uma consulta para 100 agendas, em vez de 100 consultas |
| O *unique constraint* continua lá | Se dois processos furarem a reserva (um bug, uma correção manual no banco), o segundo commit falha em vez de gerar a fatura duplicada |
| O **retorno** é o número de agendas reservadas | Se todas as agendas do lote já tivessem fatura, "faturas emitidas" seria 0 e o job pararia achando que acabou o trabalho |

### 6.3.5 Vencimento e régua de cobrança

Crie `services/billing/src/Recorra.Billing.Application/Invoices/MarkOverdueInvoices/MarkOverdueInvoicesCommand.cs`:

```csharp
using FluentValidation;
using Recorra.Billing.Application.Invoices.IssueDueInvoices;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Billing.Application.Invoices.MarkOverdueInvoices;

public sealed record MarkOverdueInvoicesCommand(DateOnly BusinessDate, int BatchSize) : ICommand<int>;

public sealed class MarkOverdueInvoicesCommandValidator : AbstractValidator<MarkOverdueInvoicesCommand>
{
    public MarkOverdueInvoicesCommandValidator() =>
        RuleFor(command => command.BatchSize).InclusiveBetween(1, IssueDueInvoicesCommandValidator.MaxBatchSize);
}

public sealed class MarkOverdueInvoicesCommandHandler(
    IInvoiceRepository invoiceRepository,
    IDunningProcessRepository dunningRepository,
    BillingPolicies policies,
    TimeProvider timeProvider) : ICommandHandler<MarkOverdueInvoicesCommand, int>
{
    public async Task<Result<int>> Handle(MarkOverdueInvoicesCommand command, CancellationToken cancellationToken)
    {
        var invoices = await invoiceRepository.ClaimOverdueAsync(command.BusinessDate, command.BatchSize, cancellationToken);
        var now = timeProvider.GetUtcNow();

        foreach (var invoice in invoices)
        {
            invoice.MarkOverdue(command.BusinessDate, now);

            // A saga começa aqui: um processo de régua por fatura vencida (índice único no banco).
            var process = DunningProcess.Start(
                invoice.TenantId, invoice.Id, invoice.SubscriptionId, invoice.DueDate, policies.Dunning, now);

            await dunningRepository.AddAsync(process, cancellationToken);
        }

        return invoices.Count;
    }
}
```

Crie `services/billing/src/Recorra.Billing.Application/Dunning/AdvanceDunning/AdvanceDunningCommand.cs`:

```csharp
using FluentValidation;
using Recorra.Billing.Application.Invoices.IssueDueInvoices;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Billing.Application.Dunning.AdvanceDunning;

public sealed record AdvanceDunningCommand(DateOnly BusinessDate, int BatchSize) : ICommand<int>;

public sealed class AdvanceDunningCommandValidator : AbstractValidator<AdvanceDunningCommand>
{
    public AdvanceDunningCommandValidator() =>
        RuleFor(command => command.BatchSize).InclusiveBetween(1, IssueDueInvoicesCommandValidator.MaxBatchSize);
}

public sealed class AdvanceDunningCommandHandler(
    IDunningProcessRepository dunningRepository,
    IInvoiceRepository invoiceRepository,
    BillingPolicies policies,
    TimeProvider timeProvider) : ICommandHandler<AdvanceDunningCommand, int>
{
    public async Task<Result<int>> Handle(AdvanceDunningCommand command, CancellationToken cancellationToken)
    {
        var processes = await dunningRepository.ClaimDueAsync(command.BusinessDate, command.BatchSize, cancellationToken);
        var now = timeProvider.GetUtcNow();

        foreach (var process in processes)
        {
            // RetryCharge: o evento DunningRetryRequested vai pelo Outbox até o Payments.
            var action = process.ExecuteNextStep(policies.Dunning, command.BusinessDate, now);

            if (action == DunningAction.GiveUp)
            {
                var invoice = await invoiceRepository.GetByIdAsync(process.TenantId, process.InvoiceId, cancellationToken)
                    ?? throw new InvalidOperationException($"A régua {process.Id} aponta para a fatura {process.InvoiceId}, que não existe.");

                invoice.MarkUncollectible(now);
            }
        }

        return processes.Count;
    }
}
```

> **Por que `throw` e não `Result`?** Uma régua apontando para uma fatura inexistente não é um erro "esperado" de negócio (como "fatura não encontrada" numa consulta da API): é um **bug** ou dado corrompido, já que existe chave estrangeira entre as tabelas. Exceção é para o que não deveria acontecer; `Result` é para o que pode acontecer.

### 6.3.6 Pagamento (baixa)

Crie `services/billing/src/Recorra.Billing.Application/Invoices/PayInvoice/PayInvoiceCommand.cs`:

```csharp
using FluentValidation;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Application.Invoices.PayInvoice;

/// <param name="PaymentReference">
/// Identificador do pagamento no meio de pagamento (no Pix, o EndToEndId). É a chave de idempotência
/// natural: a mesma referência duas vezes é o mesmo pagamento.
/// </param>
public sealed record PayInvoiceCommand(TenantId TenantId, InvoiceId InvoiceId, string PaymentReference) : ICommand;

public sealed class PayInvoiceCommandValidator : AbstractValidator<PayInvoiceCommand>
{
    public PayInvoiceCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.InvoiceId).NotEmpty();
        RuleFor(command => command.PaymentReference).NotEmpty().MaximumLength(Invoice.PaymentReferenceMaxLength);
    }
}

public sealed class PayInvoiceCommandHandler(
    IInvoiceRepository invoiceRepository,
    IDunningProcessRepository dunningRepository,
    TimeProvider timeProvider) : ICommandHandler<PayInvoiceCommand>
{
    public async Task<Result> Handle(PayInvoiceCommand command, CancellationToken cancellationToken)
    {
        var invoice = await invoiceRepository.GetByIdAsync(command.TenantId, command.InvoiceId, cancellationToken);
        if (invoice is null)
            return InvoiceErrors.NotFound(command.InvoiceId);

        var now = timeProvider.GetUtcNow();
        invoice.MarkPaid(command.PaymentReference, now);

        // Pago durante a régua: ela para. Sem isto, o cliente receberia uma retentativa de cobrança já paga.
        if (invoice.Status == InvoiceStatus.Paid)
        {
            var process = await dunningRepository.GetByInvoiceAsync(invoice.Id, cancellationToken);
            process?.Resolve(now);
        }

        return Result.Success();
    }
}
```

> **E se a régua desistir no mesmo instante em que o pagamento chega?** Os dois comandos alteram a mesma fatura. Um deles grava primeiro; o outro falha no `xmin` (concorrência otimista, Parte 3) e é repetido. Na repetição, o domínio decide: se o pagamento perdeu a corrida, ele encontra a fatura `Uncollectible`, e incobrável pode ser paga. Se a régua perdeu, ela encontra a fatura paga e o processo `Recovered`. **Nos dois casos o estado final é "paga"**, e é isso que a seção 6.10 vai provar com um teste.

### 6.3.7 Lado de leitura

Crie `services/billing/src/Recorra.Billing.Application/Invoices/InvoiceResponse.cs`:

```csharp
using Recorra.Billing.Domain.Invoices;

namespace Recorra.Billing.Application.Invoices;

public sealed record InvoiceResponse(
    Guid Id,
    Guid SubscriptionId,
    Guid CustomerId,
    int PeriodIndex,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateOnly DueDate,
    decimal Amount,
    string Currency,
    InvoiceStatus Status,
    DateTimeOffset IssuedAt,
    DateTimeOffset? PaidAt,
    string? PaymentReference);
```

Crie `services/billing/src/Recorra.Billing.Application/Invoices/IInvoiceQueries.cs`:

```csharp
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Application.Invoices;

public interface IInvoiceQueries
{
    Task<InvoiceResponse?> GetByIdAsync(TenantId tenantId, InvoiceId invoiceId, CancellationToken cancellationToken);

    Task<PagedResult<InvoiceResponse>> ListBySubscriptionAsync(
        TenantId tenantId, SubscriptionId subscriptionId, PageRequest page, CancellationToken cancellationToken);
}
```

Crie `services/billing/src/Recorra.Billing.Application/Invoices/GetInvoice/GetInvoiceQuery.cs`:

```csharp
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Application.Invoices.GetInvoice;

public sealed record GetInvoiceQuery(TenantId TenantId, InvoiceId InvoiceId) : IQuery<InvoiceResponse>;

public sealed class GetInvoiceQueryHandler(IInvoiceQueries invoiceQueries) : IQueryHandler<GetInvoiceQuery, InvoiceResponse>
{
    public async Task<Result<InvoiceResponse>> Handle(GetInvoiceQuery query, CancellationToken cancellationToken)
    {
        var invoice = await invoiceQueries.GetByIdAsync(query.TenantId, query.InvoiceId, cancellationToken);
        if (invoice is null)
            return InvoiceErrors.NotFound(query.InvoiceId);

        return invoice;
    }
}
```

Crie `services/billing/src/Recorra.Billing.Application/Invoices/ListInvoices/ListInvoicesQuery.cs`:

```csharp
using FluentValidation;
using Recorra.Billing.Domain.Common;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Application.Invoices.ListInvoices;

public sealed record ListInvoicesQuery(TenantId TenantId, SubscriptionId SubscriptionId, int Page, int PageSize)
    : IQuery<PagedResult<InvoiceResponse>>;

public sealed class ListInvoicesQueryValidator : AbstractValidator<ListInvoicesQuery>
{
    public ListInvoicesQueryValidator()
    {
        RuleFor(query => query.SubscriptionId).NotEmpty();
        RuleFor(query => query.Page).GreaterThanOrEqualTo(1);
        RuleFor(query => query.PageSize).InclusiveBetween(1, PageRequest.MaxPageSize);
    }
}

public sealed class ListInvoicesQueryHandler(IInvoiceQueries invoiceQueries)
    : IQueryHandler<ListInvoicesQuery, PagedResult<InvoiceResponse>>
{
    public async Task<Result<PagedResult<InvoiceResponse>>> Handle(ListInvoicesQuery query, CancellationToken cancellationToken) =>
        await invoiceQueries.ListBySubscriptionAsync(
            query.TenantId, query.SubscriptionId, new PageRequest(query.Page, query.PageSize), cancellationToken);
}
```

### 6.3.8 O mapeador de eventos de integração

Crie `services/billing/src/Recorra.Billing.Application/IntegrationEvents/BillingIntegrationEventMapper.cs`:

```csharp
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Dunning.Events;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Invoices.Events;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.Contracts;
using Recorra.Contracts.Billing;

namespace Recorra.Billing.Application.IntegrationEvents;

/// <summary>
/// Published Language do Billing. Chave = Id da ASSINATURA: todos os eventos de faturas
/// de uma assinatura caem na mesma partição, na ordem, e o Subscriptions os consome assim.
/// </summary>
public sealed class BillingIntegrationEventMapper : IIntegrationEventMapper
{
    public const string RefundReasonVoided = "invoice_voided";
    public const string RefundReasonDuplicate = "duplicate_payment";

    public IEnumerable<OutgoingIntegrationEvent> Map(IAggregateRoot aggregate, IDomainEvent domainEvent) =>
        (aggregate, domainEvent) switch
        {
            (Invoice i, InvoiceIssued e) => [Publish(i, new InvoiceIssuedV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value, i.CustomerId.Value,
                i.PeriodIndex, i.PeriodStart, i.PeriodEnd, i.DueDate, i.Total.Amount, i.Total.Currency))],

            (Invoice i, InvoicePaid e) => [Publish(i, new InvoicePaidV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value,
                i.PeriodIndex, i.Total.Amount, i.Total.Currency))],

            (Invoice i, InvoiceOverdue e) => [Publish(i, new InvoiceOverdueV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value, i.PeriodIndex))],

            (Invoice i, InvoiceVoided e) => [Publish(i, new InvoiceVoidedV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value, i.PeriodIndex, e.Reason))],

            (Invoice i, InvoiceMarkedUncollectible e) => [Publish(i, new InvoiceUncollectibleV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value, i.PeriodIndex))],

            (Invoice i, PaymentReceivedForVoidedInvoice e) => [Publish(i, new InvoiceRefundRequiredV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value,
                e.PaymentReference, RefundReasonVoided))],

            (Invoice i, DuplicatePaymentReceived e) => [Publish(i, new InvoiceRefundRequiredV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value,
                e.PaymentReference, RefundReasonDuplicate))],

            (DunningProcess d, DunningRetryRequested e) => [new OutgoingIntegrationEvent(
                BillingTopics.Invoice,
                d.SubscriptionId.ToString(),
                new InvoiceChargeRetryRequestedV1(
                    e.EventId, e.OccurredAt, d.TenantId.Value, d.InvoiceId.Value, d.SubscriptionId.Value, e.Attempt))],

            // DunningExhausted não sai: o fato público é a fatura incobrável, publicado pela Invoice.
            _ => [],
        };

    private static OutgoingIntegrationEvent Publish(Invoice invoice, IIntegrationEvent integrationEvent) =>
        new(BillingTopics.Invoice, invoice.SubscriptionId.ToString(), integrationEvent);
}
```

> **Eventos de domínio "magros", mapeador lendo o agregado.** O `InvoiceIssued` carrega só o Id e o período; o `InvoiceIssuedV1` tem doze campos. O mapeador completa com o estado do agregado **no momento do commit**. Isso é seguro aqui porque cada comando gera, no máximo, um evento por fatura. Se um mesmo comando pudesse emitir e pagar a fatura, o `InvoiceIssuedV1` sairia com o status já alterado. Quando isso puder acontecer, o evento de domínio precisa carregar os dados do momento em que ocorreu.

### 6.3.9 Reagindo ao Subscriptions

Crie `services/billing/src/Recorra.Billing.Application/IntegrationEvents/Handlers/SubscriptionEventHandlers.cs`:

```csharp
using Recorra.Billing.Application.Schedules.CreateBillingSchedule;
using Recorra.Billing.Application.Schedules.ScheduleLifecycle;
using Recorra.Billing.Domain.Common;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Contracts.Subscriptions;

namespace Recorra.Billing.Application.IntegrationEvents.Handlers;

public sealed class SubscriptionCreatedV1Handler(ISender sender) : IIntegrationEventHandler<SubscriptionCreatedV1>
{
    public Task<Result> Handle(SubscriptionCreatedV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new CreateBillingScheduleCommand(
                new TenantId(integrationEvent.TenantId),
                new SubscriptionId(integrationEvent.SubscriptionId),
                new CustomerId(integrationEvent.CustomerId),
                integrationEvent.PriceAmount,
                integrationEvent.PriceCurrency,
                integrationEvent.Cycle,
                integrationEvent.BillingAnchor),
            cancellationToken);
    }
}

/// <summary>Suspensa por inadimplência: para de emitir faturas novas.</summary>
public sealed class SubscriptionSuspendedV1Handler(ISender sender) : IIntegrationEventHandler<SubscriptionSuspendedV1>
{
    public Task<Result> Handle(SubscriptionSuspendedV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new PauseBillingScheduleCommand(
                new TenantId(integrationEvent.TenantId), new SubscriptionId(integrationEvent.SubscriptionId)),
            cancellationToken);
    }
}

public sealed class SubscriptionReactivatedV1Handler(ISender sender) : IIntegrationEventHandler<SubscriptionReactivatedV1>
{
    public Task<Result> Handle(SubscriptionReactivatedV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new ResumeBillingScheduleCommand(
                new TenantId(integrationEvent.TenantId), new SubscriptionId(integrationEvent.SubscriptionId)),
            cancellationToken);
    }
}

public sealed class SubscriptionCanceledV1Handler(ISender sender) : IIntegrationEventHandler<SubscriptionCanceledV1>
{
    public Task<Result> Handle(SubscriptionCanceledV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new EndBillingScheduleCommand(
                new TenantId(integrationEvent.TenantId), new SubscriptionId(integrationEvent.SubscriptionId)),
            cancellationToken);
    }
}
```

> **E os outros eventos do tópico** (`SubscriptionActivatedV1`, `SubscriptionPaymentRegisteredV1`, `SubscriptionPastDueV1`...)? O Billing não tem handler para eles, e o `InboxMessageProcessor` simplesmente os ignora (Parte 5). Cada consumidor escolhe os fatos que lhe interessam no mesmo tópico.

### 6.3.10 Registro

Crie `services/billing/src/Recorra.Billing.Application/DependencyInjection.cs`:

```csharp
using System.Globalization;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Recorra.Billing.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Application.Behaviors;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Application.Messaging;

namespace Recorra.Billing.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddBillingApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(BillingPolicies.Default);

        services.AddMediator(assembly);

        services
            .AddPipelineBehavior(typeof(LoggingBehavior<,>))
            .AddPipelineBehavior(typeof(DomainExceptionBehavior<,>))
            .AddPipelineBehavior(typeof(ValidationBehavior<,>))
            .AddPipelineBehavior(typeof(PersistenceConflictBehavior<,>))
            .AddPipelineBehavior(typeof(UnitOfWorkBehavior<,>));

        services.AddValidatorsFromAssembly(assembly, ServiceLifetime.Scoped);
        ValidatorOptions.Global.LanguageManager.Culture = new CultureInfo("pt-BR");

        services.AddSingleton<IIntegrationEventMapper, BillingIntegrationEventMapper>();
        services.AddIntegrationEventHandlers(assembly);

        return services;
    }
}
```

> **`TryAddSingleton(BillingPolicies.Default)`:** o `TryAdd` deixa a composição (Worker, testes) registrar outras políticas **antes**, por exemplo uma régua mais curta para um teste. É o mesmo truque do `TimeProvider`.

### 6.3.11 🔴🟢 Testes dos casos de uso

Crie `services/billing/tests/Recorra.Billing.UnitTests/UseCases/BillingUseCaseTests.cs`:

```csharp
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Recorra.Billing.Application;
using Recorra.Billing.Application.Dunning.AdvanceDunning;
using Recorra.Billing.Application.IntegrationEvents;
using Recorra.Billing.Application.Invoices.IssueDueInvoices;
using Recorra.Billing.Application.Invoices.PayInvoice;
using Recorra.Billing.Application.Schedules.CreateBillingSchedule;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Schedules;
using Recorra.Billing.UnitTests.Invoices;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Contracts.Billing;
using static Recorra.Billing.UnitTests.TestClock;

namespace Recorra.Billing.UnitTests.UseCases;

public class BillingUseCaseTests
{
    private static readonly DateOnly Today = Date("2026-11-26");

    private readonly IBillingScheduleRepository _schedules = Substitute.For<IBillingScheduleRepository>();
    private readonly IInvoiceRepository _invoices = Substitute.For<IInvoiceRepository>();
    private readonly IDunningProcessRepository _dunning = Substitute.For<IDunningProcessRepository>();
    private readonly FakeTimeProvider _time = new(Now);

    // ---------- IssueDueInvoices ----------

    [Fact(DisplayName = nameof(IssueDueInvoices_ShouldIssueAndAdvanceEachClaimedSchedule))]
    [Trait("Application", "Billing")]
    public async Task IssueDueInvoices_ShouldIssueAndAdvanceEachClaimedSchedule()
    {
        var first = NewSchedule();
        var second = NewSchedule();
        _schedules.ClaimDueAsync(Today, 100, Arg.Any<CancellationToken>()).Returns(new[] { first, second });
        _invoices.GetIssuedPeriodsAsync(Arg.Any<IReadOnlyCollection<SubscriptionId>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<IssuedPeriod>());

        var result = await NewIssueHandler().Handle(new IssueDueInvoicesCommand(Today, 100), CancellationToken.None);

        result.Value.ShouldBe(2);
        await _invoices.Received(2).AddAsync(Arg.Is<Invoice>(i => i.PeriodIndex == 0), Arg.Any<CancellationToken>());
        first.NextPeriodIndex.ShouldBe(1);
        second.NextPeriodIndex.ShouldBe(1);
    }

    [Fact(DisplayName = nameof(IssueDueInvoices_WhenPeriodAlreadyIssued_ShouldOnlyAdvance))]
    [Trait("Application", "Billing")]
    public async Task IssueDueInvoices_WhenPeriodAlreadyIssued_ShouldOnlyAdvance()
    {
        var schedule = NewSchedule();
        _schedules.ClaimDueAsync(Today, 100, Arg.Any<CancellationToken>()).Returns(new[] { schedule });
        _invoices.GetIssuedPeriodsAsync(Arg.Any<IReadOnlyCollection<SubscriptionId>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<IssuedPeriod> { new(schedule.Id, 0) });

        var result = await NewIssueHandler().Handle(new IssueDueInvoicesCommand(Today, 100), CancellationToken.None);

        result.Value.ShouldBe(1);   // processou a agenda...
        await _invoices.DidNotReceive().AddAsync(Arg.Any<Invoice>(), Arg.Any<CancellationToken>());   // ...sem duplicar
        schedule.NextPeriodIndex.ShouldBe(1);
    }

    [Fact(DisplayName = nameof(IssueDueInvoices_WhenNothingIsDue_ShouldReturnZero))]
    [Trait("Application", "Billing")]
    public async Task IssueDueInvoices_WhenNothingIsDue_ShouldReturnZero()
    {
        _schedules.ClaimDueAsync(Today, 100, Arg.Any<CancellationToken>()).Returns(Array.Empty<BillingSchedule>());

        var result = await NewIssueHandler().Handle(new IssueDueInvoicesCommand(Today, 100), CancellationToken.None);

        result.Value.ShouldBe(0);
    }

    // ---------- CreateBillingSchedule ----------

    [Fact(DisplayName = nameof(CreateBillingSchedule_WhenAlreadyExists_ShouldDoNothing))]
    [Trait("Application", "Billing")]
    public async Task CreateBillingSchedule_WhenAlreadyExists_ShouldDoNothing()
    {
        var command = new CreateBillingScheduleCommand(
            TenantId.New(), new SubscriptionId(Guid.CreateVersion7()), new CustomerId(Guid.CreateVersion7()),
            149.90m, "BRL", "Monthly", Date("2026-12-01"));
        _schedules.ExistsAsync(command.SubscriptionId, Arg.Any<CancellationToken>()).Returns(true);

        var handler = new CreateBillingScheduleCommandHandler(_schedules, BillingPolicies.Default, _time);
        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _schedules.DidNotReceive().AddAsync(Arg.Any<BillingSchedule>(), Arg.Any<CancellationToken>());
    }

    [Theory(DisplayName = nameof(CreateBillingScheduleValidator_UnknownCycle_ShouldFail))]
    [Trait("Application", "Billing")]
    [InlineData("Weekly")]
    [InlineData("2")]
    [InlineData("monthly")]
    public void CreateBillingScheduleValidator_UnknownCycle_ShouldFail(string cycle)
    {
        var command = new CreateBillingScheduleCommand(
            TenantId.New(), new SubscriptionId(Guid.CreateVersion7()), new CustomerId(Guid.CreateVersion7()),
            149.90m, "BRL", cycle, Date("2026-12-01"));

        var result = new CreateBillingScheduleCommandValidator().Validate(command);

        result.IsValid.ShouldBeFalse();
    }

    // ---------- PayInvoice ----------

    [Fact(DisplayName = nameof(PayInvoice_DuringDunning_ShouldPayAndStopTheProcess))]
    [Trait("Application", "Billing")]
    public async Task PayInvoice_DuringDunning_ShouldPayAndStopTheProcess()
    {
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Overdue).Build();
        var process = DunningProcess.Start(
            invoice.TenantId, invoice.Id, invoice.SubscriptionId, invoice.DueDate, DunningPolicy.Default, Now);
        _invoices.GetByIdAsync(invoice.TenantId, invoice.Id, Arg.Any<CancellationToken>()).Returns(invoice);
        _dunning.GetByInvoiceAsync(invoice.Id, Arg.Any<CancellationToken>()).Returns(process);

        var handler = new PayInvoiceCommandHandler(_invoices, _dunning, _time);
        var result = await handler.Handle(new PayInvoiceCommand(invoice.TenantId, invoice.Id, "E2E-9"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        invoice.Status.ShouldBe(InvoiceStatus.Paid);
        process.Status.ShouldBe(DunningStatus.Recovered);
    }

    // ---------- AdvanceDunning ----------

    [Fact(DisplayName = nameof(AdvanceDunning_OnLastStep_ShouldMarkInvoiceUncollectible))]
    [Trait("Application", "Billing")]
    public async Task AdvanceDunning_OnLastStep_ShouldMarkInvoiceUncollectible()
    {
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Overdue).Build();
        var process = DunningProcess.Start(
            invoice.TenantId, invoice.Id, invoice.SubscriptionId, invoice.DueDate, DunningPolicy.Default, Now);
        foreach (var day in new[] { "2026-12-02", "2026-12-04", "2026-12-06" })
            process.ExecuteNextStep(DunningPolicy.Default, Date(day), Now);

        var giveUpDay = Date("2026-12-08");
        _dunning.ClaimDueAsync(giveUpDay, 50, Arg.Any<CancellationToken>()).Returns(new[] { process });
        _invoices.GetByIdAsync(invoice.TenantId, invoice.Id, Arg.Any<CancellationToken>()).Returns(invoice);

        var handler = new AdvanceDunningCommandHandler(_dunning, _invoices, BillingPolicies.Default, _time);
        var result = await handler.Handle(new AdvanceDunningCommand(giveUpDay, 50), CancellationToken.None);

        result.Value.ShouldBe(1);
        process.Status.ShouldBe(DunningStatus.Exhausted);
        invoice.Status.ShouldBe(InvoiceStatus.Uncollectible);
    }

    // ---------- Mapeador ----------

    [Fact(DisplayName = nameof(Mapper_InvoicePaid_ShouldPublishOnInvoiceTopicKeyedBySubscription))]
    [Trait("Application", "Billing")]
    public void Mapper_InvoicePaid_ShouldPublishOnInvoiceTopicKeyedBySubscription()
    {
        var invoice = new InvoiceBuilder().Build();
        invoice.MarkPaid("E2E-1", Now);
        var domainEvent = invoice.DomainEvents.Single();

        var outgoing = new BillingIntegrationEventMapper().Map(invoice, domainEvent).Single();

        outgoing.Topic.ShouldBe(BillingTopics.Invoice);
        outgoing.Key.ShouldBe(invoice.SubscriptionId.ToString());
        var contract = outgoing.Event.ShouldBeOfType<InvoicePaidV1>();
        contract.EventId.ShouldBe(domainEvent.EventId);
        contract.PeriodIndex.ShouldBe(0);
        contract.Amount.ShouldBe(149.90m);
    }

    private IssueDueInvoicesCommandHandler NewIssueHandler() => new(_schedules, _invoices, _time);

    private static BillingSchedule NewSchedule() =>
        BillingSchedule.Create(
            new SubscriptionId(Guid.CreateVersion7()),
            TenantId.New(),
            new CustomerId(Guid.CreateVersion7()),
            Money.Of(149.90m),
            BillingCycle.Monthly,
            Date("2026-12-01"),
            leadDays: 5,
            Now);
}
```

Rode `dotnet test`: verde.

> **O que estes testes não provam:** que dois workers não emitem a mesma fatura. Com repositórios falsos, não existe concorrência de verdade, nem `SKIP LOCKED`, nem *unique constraint*. Essa garantia só pode ser testada contra um Postgres real, e é o que faremos na seção 6.10. Teste de unidade prova a **lógica**; teste de integração prova o **comportamento sob concorrência**.

```bash
git add .
git commit -m "feat(billing): casos de uso de agenda, faturamento, regua e pagamento"
```

---
## 6.4 Infraestrutura de dados

### 6.4.1 Estrutura

```
Recorra.Billing.Infra.Data/
├── DependencyInjection.cs
├── Persistence/
│   ├── BillingDbContext.cs, BillingDbContextOptions.cs, BillingDbContextFactory.cs
│   ├── Converters/BillingIdConverters.cs
│   ├── Configurations/   BillingScheduleConfiguration, InvoiceConfiguration, DunningProcessConfiguration
│   └── Migrations/
├── Repositories/         BillingScheduleRepository, InvoiceRepository, DunningProcessRepository
└── Queries/              InvoiceQueries
```

Apague o `Class1.cs`.

### 6.4.2 Conversores e `DbContext`

Crie `services/billing/src/Recorra.Billing.Infra.Data/Persistence/Converters/BillingIdConverters.cs`:

```csharp
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;

namespace Recorra.Billing.Infra.Data.Persistence.Converters;

internal sealed class SubscriptionIdConverter()
    : ValueConverter<SubscriptionId, Guid>(id => id.Value, value => new SubscriptionId(value))
{
}

internal sealed class CustomerIdConverter()
    : ValueConverter<CustomerId, Guid>(id => id.Value, value => new CustomerId(value))
{
}

internal sealed class InvoiceIdConverter()
    : ValueConverter<InvoiceId, Guid>(id => id.Value, value => new InvoiceId(value))
{
}

internal sealed class DunningProcessIdConverter()
    : ValueConverter<DunningProcessId, Guid>(id => id.Value, value => new DunningProcessId(value))
{
}
```

Crie `services/billing/src/Recorra.Billing.Infra.Data/Persistence/BillingDbContext.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Schedules;
using Recorra.Billing.Infra.Data.Persistence.Converters;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Infrastructure;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Persistence;

public sealed class BillingDbContext(DbContextOptions<BillingDbContext> options) : DbContext(options)
{
    public const string Schema = "billing";

    public DbSet<BillingSchedule> Schedules => Set<BillingSchedule>();

    public DbSet<Invoice> Invoices => Set<Invoice>();

    public DbSet<DunningProcess> DunningProcesses => Set<DunningProcess>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(BillingDbContext).Assembly);
        modelBuilder.ApplyMessagingTables();
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<TenantId>().HaveConversion<TenantIdConverter>();
        configurationBuilder.Properties<SubscriptionId>().HaveConversion<SubscriptionIdConverter>();
        configurationBuilder.Properties<CustomerId>().HaveConversion<CustomerIdConverter>();
        configurationBuilder.Properties<InvoiceId>().HaveConversion<InvoiceIdConverter>();
        configurationBuilder.Properties<DunningProcessId>().HaveConversion<DunningProcessIdConverter>();
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
    }
}
```

Crie `services/billing/src/Recorra.Billing.Infra.Data/Persistence/BillingDbContextOptions.cs`:

```csharp
using Microsoft.EntityFrameworkCore;

namespace Recorra.Billing.Infra.Data.Persistence;

public static class BillingDbContextOptions
{
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder builder, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        return builder
            .UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsHistoryTable("__ef_migrations_history", BillingDbContext.Schema))
            .UseSnakeCaseNamingConvention();
    }
}
```

Crie `services/billing/src/Recorra.Billing.Infra.Data/Persistence/BillingDbContextFactory.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Recorra.Billing.Infra.Data.Persistence;

/// <summary>Usada apenas pelo 'dotnet ef' (migrations).</summary>
public sealed class BillingDbContextFactory : IDesignTimeDbContextFactory<BillingDbContext>
{
    private const string EnvironmentVariable = "RECORRA_BILLING_DB";

    private const string LocalDevelopmentConnection =
        "Host=localhost;Port=5432;Database=recorra_billing;Username=recorra;Password=recorra";

    public BillingDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(EnvironmentVariable) ?? LocalDevelopmentConnection;

        var builder = new DbContextOptionsBuilder<BillingDbContext>();
        BillingDbContextOptions.Configure(builder, connectionString);

        return new BillingDbContext(builder.Options);
    }
}
```

### 6.4.3 Mapeamentos e os índices que o job usa

Crie `services/billing/src/Recorra.Billing.Infra.Data/Persistence/Configurations/BillingScheduleConfiguration.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Billing.Domain.Schedules;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Persistence.Configurations;

internal sealed class BillingScheduleConfiguration : IEntityTypeConfiguration<BillingSchedule>
{
    public void Configure(EntityTypeBuilder<BillingSchedule> builder)
    {
        builder.ToTable("billing_schedules");

        // A identidade da agenda é o Id da assinatura: a coluna diz isso.
        builder.HasKey(schedule => schedule.Id);
        builder.Property(schedule => schedule.Id).HasColumnName("subscription_id").ValueGeneratedNever();

        builder.Property(schedule => schedule.TenantId).IsRequired();
        builder.Property(schedule => schedule.CustomerId).IsRequired();

        builder.ComplexProperty(schedule => schedule.Price, price =>
        {
            price.Property(money => money.Amount).HasPrecision(12, 2);
            price.Property(money => money.Currency).HasMaxLength(3).IsFixedLength();
        });

        builder.Property(schedule => schedule.Cycle).HasConversion<string>().HasMaxLength(20);
        builder.Property(schedule => schedule.BillingAnchor);
        builder.Property(schedule => schedule.LeadDays);
        builder.Property(schedule => schedule.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(schedule => schedule.NextPeriodIndex);
        builder.Property(schedule => schedule.NextInvoiceOn);
        builder.Property(schedule => schedule.CreatedAt);

        builder.ConfigureConcurrencyToken();
        builder.Ignore(schedule => schedule.DomainEvents);

        // O índice do job: só as agendas ativas, na ordem em que vencem.
        builder.HasIndex(schedule => schedule.NextInvoiceOn)
            .HasDatabaseName("ix_billing_schedules_due")
            .HasFilter("status = 'Active'");
    }
}
```

Crie `services/billing/src/Recorra.Billing.Infra.Data/Persistence/Configurations/InvoiceConfiguration.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Persistence.Configurations;

internal sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    /// <summary>A garantia definitiva da idempotência por ciclo.</summary>
    public const string UniquePeriodIndex = "ux_invoices_subscription_period";

    public void Configure(EntityTypeBuilder<Invoice> builder)
    {
        builder.ToTable("invoices");

        builder.HasKey(invoice => invoice.Id);
        builder.Property(invoice => invoice.Id).ValueGeneratedNever();

        builder.Property(invoice => invoice.TenantId).IsRequired();
        builder.Property(invoice => invoice.SubscriptionId).IsRequired();
        builder.Property(invoice => invoice.CustomerId).IsRequired();
        builder.Property(invoice => invoice.PeriodIndex);
        builder.Property(invoice => invoice.PeriodStart);
        builder.Property(invoice => invoice.PeriodEnd);
        builder.Property(invoice => invoice.DueDate);

        builder.ComplexProperty(invoice => invoice.Total, total =>
        {
            total.Property(money => money.Amount).HasPrecision(12, 2);
            total.Property(money => money.Currency).HasMaxLength(3).IsFixedLength();
        });

        builder.Property(invoice => invoice.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(invoice => invoice.IssuedAt);
        builder.Property(invoice => invoice.PaidAt);
        builder.Property(invoice => invoice.PaymentReference).HasMaxLength(Invoice.PaymentReferenceMaxLength);
        builder.Property(invoice => invoice.VoidReason).HasMaxLength(Invoice.VoidReasonMaxLength);

        builder.ConfigureConcurrencyToken();
        builder.Ignore(invoice => invoice.DomainEvents);

        builder.HasIndex(invoice => new { invoice.SubscriptionId, invoice.PeriodIndex })
            .IsUnique()
            .HasDatabaseName(UniquePeriodIndex);

        // O índice da varredura de vencidas: só as em aberto.
        builder.HasIndex(invoice => invoice.DueDate)
            .HasDatabaseName("ix_invoices_open_due")
            .HasFilter("status = 'Open'");

        builder.HasIndex(invoice => new { invoice.TenantId, invoice.SubscriptionId });
    }
}
```

Crie `services/billing/src/Recorra.Billing.Infra.Data/Persistence/Configurations/DunningProcessConfiguration.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Persistence.Configurations;

internal sealed class DunningProcessConfiguration : IEntityTypeConfiguration<DunningProcess>
{
    public void Configure(EntityTypeBuilder<DunningProcess> builder)
    {
        builder.ToTable("dunning_processes");

        builder.HasKey(process => process.Id);
        builder.Property(process => process.Id).ValueGeneratedNever();

        builder.Property(process => process.TenantId).IsRequired();
        builder.Property(process => process.InvoiceId).IsRequired();
        builder.Property(process => process.SubscriptionId).IsRequired();
        builder.Property(process => process.InvoiceDueDate);
        builder.Property(process => process.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(process => process.NextStepIndex);
        builder.Property(process => process.NextActionOn);
        builder.Property(process => process.RetryAttempts);
        builder.Property(process => process.StartedAt);
        builder.Property(process => process.FinishedAt);

        builder.ConfigureConcurrencyToken();
        builder.Ignore(process => process.DomainEvents);

        // No máximo uma régua por fatura, mesmo que a varredura de vencidas rode duas vezes.
        builder.HasIndex(process => process.InvoiceId)
            .IsUnique()
            .HasDatabaseName("ux_dunning_processes_invoice");

        builder.HasIndex(process => process.NextActionOn)
            .HasDatabaseName("ix_dunning_processes_due")
            .HasFilter("status = 'Running'");

        builder.HasOne<Invoice>()
            .WithMany()
            .HasForeignKey(process => process.InvoiceId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
```

> **Índices parciais (`HasFilter`) de novo**, agora com outro motivo. Na Parte 5, o índice parcial do Outbox ficava pequeno porque quase tudo já estava processado. Aqui é igual: com o tempo, 95% das faturas estão pagas e 95% das réguas terminaram. A varredura do job lê **só** o índice das faturas em aberto e das réguas em andamento, que continua minúsculo mesmo com milhões de linhas históricas. Índice certo é o que acompanha a **consulta**, e não a tabela.

### 6.4.4 Repositórios: reservando trabalho com `SKIP LOCKED`

Crie `services/billing/src/Recorra.Billing.Infra.Data/Repositories/BillingScheduleRepository.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Schedules;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Repositories;

internal sealed class BillingScheduleRepository(BillingDbContext dbContext) : IBillingScheduleRepository
{
    public Task AddAsync(BillingSchedule schedule, CancellationToken cancellationToken)
    {
        dbContext.Schedules.Add(schedule);
        return Task.CompletedTask;
    }

    public Task<BillingSchedule?> GetAsync(TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken) =>
        dbContext.Schedules.FirstOrDefaultAsync(
            schedule => schedule.TenantId == tenantId && schedule.Id == subscriptionId, cancellationToken);

    public Task<bool> ExistsAsync(SubscriptionId subscriptionId, CancellationToken cancellationToken) =>
        dbContext.Schedules.AnyAsync(schedule => schedule.Id == subscriptionId, cancellationToken);

    public async Task<IReadOnlyList<BillingSchedule>> ClaimDueAsync(DateOnly today, int limit, CancellationToken cancellationToken)
    {
        dbContext.EnsureInTransaction();

        return await dbContext.Schedules
            .FromSql($"""
                SELECT *, xmin FROM billing.billing_schedules
                 WHERE status = 'Active' AND next_invoice_on <= {today}
                 ORDER BY next_invoice_on, subscription_id
                 LIMIT {limit}
                   FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
    }
}
```

**Três detalhes que fazem esta consulta funcionar:**

| Detalhe | Sem ele... |
|---|---|
| `SELECT *, xmin` | O `xmin` é uma coluna **de sistema**: o `*` não a inclui. O EF espera a coluna do token de concorrência e falharia com *"The required column 'xmin' was not present"* |
| `EnsureInTransaction()` | Fora de uma transação, o `FOR UPDATE` trava e solta as linhas no mesmo instante. Dois workers reservariam as **mesmas** agendas, sem nenhum erro aparente. A verificação transforma um bug silencioso numa exceção clara |
| `ORDER BY next_invoice_on, subscription_id` | Atrasadas primeiro, e uma ordem total. Também casa com o índice parcial `ix_billing_schedules_due` |

> **E o `SKIP LOCKED` pula linhas "para sempre"?** Não. Ele pula linhas travadas **naquele instante**. Se o worker que as travou cair, a transação dele é desfeita pelo Postgres, os locks somem e a próxima varredura reserva as mesmas agendas. Nenhum trabalho fica perdido, e nenhum "lease" precisa expirar: o banco já faz a limpeza.

Crie `services/billing/src/Recorra.Billing.Infra.Data/Repositories/InvoiceRepository.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Repositories;

internal sealed class InvoiceRepository(BillingDbContext dbContext) : IInvoiceRepository
{
    public Task AddAsync(Invoice invoice, CancellationToken cancellationToken)
    {
        dbContext.Invoices.Add(invoice);
        return Task.CompletedTask;
    }

    public Task<Invoice?> GetByIdAsync(TenantId tenantId, InvoiceId invoiceId, CancellationToken cancellationToken) =>
        dbContext.Invoices.FirstOrDefaultAsync(
            invoice => invoice.TenantId == tenantId && invoice.Id == invoiceId, cancellationToken);

    public async Task<IReadOnlyList<Invoice>> ListOpenBySubscriptionAsync(
        TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken) =>
        await dbContext.Invoices
            .Where(invoice => invoice.TenantId == tenantId
                && invoice.SubscriptionId == subscriptionId
                && invoice.Status == InvoiceStatus.Open)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlySet<IssuedPeriod>> GetIssuedPeriodsAsync(
        IReadOnlyCollection<SubscriptionId> subscriptionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscriptionIds);

        var ids = subscriptionIds.Select(id => id.Value).Distinct().ToArray();
        if (ids.Length == 0)
            return new HashSet<IssuedPeriod>();

        // Um array de Guid vira um parâmetro uuid[]: "= ANY(@p0)" busca o lote inteiro numa ida ao banco.
        var rows = await dbContext.Invoices
            .FromSql($"SELECT *, xmin FROM billing.invoices WHERE subscription_id = ANY({ids})")
            .AsNoTracking()
            .Select(invoice => new { invoice.SubscriptionId, invoice.PeriodIndex })
            .ToListAsync(cancellationToken);

        return rows.Select(row => new IssuedPeriod(row.SubscriptionId, row.PeriodIndex)).ToHashSet();
    }

    public async Task<IReadOnlyList<Invoice>> ClaimOverdueAsync(DateOnly today, int limit, CancellationToken cancellationToken)
    {
        dbContext.EnsureInTransaction();

        return await dbContext.Invoices
            .FromSql($"""
                SELECT *, xmin FROM billing.invoices
                 WHERE status = 'Open' AND due_date < {today}
                 ORDER BY due_date, id
                 LIMIT {limit}
                   FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
    }
}
```

> **Por que SQL na mão em `GetIssuedPeriodsAsync`, e não `ids.Contains(invoice.SubscriptionId)` em LINQ?** Com IDs fortemente tipados, a tradução de `Contains` sobre uma lista de valores convertidos depende da versão do EF e do provedor, e falhas aparecem só em tempo de execução. O `FromSql` com `ANY` é explícito, previsível e usa o índice único `(subscription_id, period_index)`. Repare que o `Select` depois do `FromSql` continua funcionando: o EF usa o SQL como subconsulta e busca só as duas colunas.

Crie `services/billing/src/Recorra.Billing.Infra.Data/Repositories/DunningProcessRepository.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Repositories;

internal sealed class DunningProcessRepository(BillingDbContext dbContext) : IDunningProcessRepository
{
    public Task AddAsync(DunningProcess process, CancellationToken cancellationToken)
    {
        dbContext.DunningProcesses.Add(process);
        return Task.CompletedTask;
    }

    public Task<DunningProcess?> GetByInvoiceAsync(InvoiceId invoiceId, CancellationToken cancellationToken) =>
        dbContext.DunningProcesses.FirstOrDefaultAsync(process => process.InvoiceId == invoiceId, cancellationToken);

    public async Task<IReadOnlyList<DunningProcess>> ClaimDueAsync(DateOnly today, int limit, CancellationToken cancellationToken)
    {
        dbContext.EnsureInTransaction();

        return await dbContext.DunningProcesses
            .FromSql($"""
                SELECT *, xmin FROM billing.dunning_processes
                 WHERE status = 'Running' AND next_action_on <= {today}
                 ORDER BY next_action_on, id
                 LIMIT {limit}
                   FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
    }
}
```

### 6.4.5 Consultas

Crie `services/billing/src/Recorra.Billing.Infra.Data/Queries/InvoiceQueries.cs`:

```csharp
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Recorra.Billing.Application.Invoices;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Infra.Data.Queries;

internal sealed class InvoiceQueries(BillingDbContext dbContext) : IInvoiceQueries
{
    /// <summary>Uma projeção, duas consultas: escrita uma vez como expressão.</summary>
    private static readonly Expression<Func<Invoice, InvoiceResponse>> ToResponse = invoice => new InvoiceResponse(
        invoice.Id.Value,
        invoice.SubscriptionId.Value,
        invoice.CustomerId.Value,
        invoice.PeriodIndex,
        invoice.PeriodStart,
        invoice.PeriodEnd,
        invoice.DueDate,
        invoice.Total.Amount,
        invoice.Total.Currency,
        invoice.Status,
        invoice.IssuedAt,
        invoice.PaidAt,
        invoice.PaymentReference);

    public Task<InvoiceResponse?> GetByIdAsync(TenantId tenantId, InvoiceId invoiceId, CancellationToken cancellationToken) =>
        dbContext.Invoices
            .AsNoTracking()
            .Where(invoice => invoice.TenantId == tenantId && invoice.Id == invoiceId)
            .Select(ToResponse)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<PagedResult<InvoiceResponse>> ListBySubscriptionAsync(
        TenantId tenantId, SubscriptionId subscriptionId, PageRequest page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);

        var invoices = dbContext.Invoices
            .AsNoTracking()
            .Where(invoice => invoice.TenantId == tenantId && invoice.SubscriptionId == subscriptionId);

        var totalItems = await invoices.LongCountAsync(cancellationToken);

        var items = await invoices
            .OrderByDescending(invoice => invoice.PeriodIndex)
            .Skip(page.Skip)
            .Take(page.PageSize)
            .Select(ToResponse)
            .ToListAsync(cancellationToken);

        return new PagedResult<InvoiceResponse>(items, page.Page, page.PageSize, totalItems);
    }
}
```

> **`Expression<Func<...>>` e não `Func<...>`:** com `Expression`, o EF **lê** a projeção e gera um SQL que busca só as colunas usadas. Com um `Func` comum, ele não conseguiria olhar dentro do método: buscaria a entidade inteira e projetaria em memória.

### 6.4.6 Injeção de dependência

Crie `services/billing/src/Recorra.Billing.Infra.Data/DependencyInjection.cs`:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Recorra.Billing.Application.Invoices;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Schedules;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.Billing.Infra.Data.Queries;
using Recorra.Billing.Infra.Data.Repositories;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data;

public static class DependencyInjection
{
    public static IServiceCollection AddBillingInfrastructure(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<BillingDbContext>(options => BillingDbContextOptions.Configure(options, connectionString));

        // Escrita
        services.AddScoped<IBillingScheduleRepository, BillingScheduleRepository>();
        services.AddScoped<IInvoiceRepository, InvoiceRepository>();
        services.AddScoped<IDunningProcessRepository, DunningProcessRepository>();
        services.AddScoped<IUnitOfWork, EfUnitOfWork<BillingDbContext>>();

        // Leitura
        services.AddScoped<IInvoiceQueries, InvoiceQueries>();

        // Jobs: comandos em transação explícita (seção 6.1.5)
        services.AddSingleton<TransactionalCommandRunner<BillingDbContext>>();

        return services;
    }
}
```

### 6.4.7 Migration

O banco `recorra_billing` já existe desde a Parte 0 (`init.sql`).

```bash
dotnet ef migrations add InitialBilling \
  --project services/billing/src/Recorra.Billing.Infra.Data \
  --output-dir Persistence/Migrations

dotnet ef database update --project services/billing/src/Recorra.Billing.Infra.Data
```

**Revise a migration** antes de aplicar. Procure:

- [ ] `EnsureSchema("billing")` e `EnsureSchema("messaging")`;
- [ ] `billing_schedules` com chave `subscription_id` e as colunas `price_amount`/`price_currency`;
- [ ] `invoices` com `total_amount numeric(12,2)` e o índice **único** `ux_invoices_subscription_period`;
- [ ] os três índices **parciais** com `filter:` (`status = 'Active'`, `'Open'`, `'Running'`);
- [ ] `dunning_processes` com a FK para `invoices` e o índice único por fatura;
- [ ] `outbox_messages` e `inbox_messages` no schema `messaging`.

> 💡 Se o `dotnet ef` reclamar que não encontra o `DbContext`, confira se a `BillingDbContextFactory` é `public` e se o projeto compila sozinho (`dotnet build services/billing/src/Recorra.Billing.Infra.Data`).

```bash
git add .
git commit -m "feat(billing): persistencia com reserva de trabalho via SKIP LOCKED"
```

---
## 6.5 O job de faturamento

### 6.5.1 Como o trabalho se divide

O dia 1 tem centenas de milhares de agendas vencendo juntas. O trabalho se divide em **dois níveis**:

```
                  billing_schedules (vencidas)
     ┌──────────────┬──────────────┬──────────────┬─────────
     │  lote 1      │  lote 2      │  lote 3      │  ...
     └──────┬───────┴──────┬───────┴──────┬───────┴─────────
            │              │              │
   ┌────────▼─────────┐ ┌──▼──────────────▼─┐
   │ Pod A (Worker)   │ │ Pod B (Worker)    │   ← ENTRE processos: SKIP LOCKED (cada lote é de um só)
   │ ┌──┐┌──┐┌──┐┌──┐ │ │ ┌──┐┌──┐┌──┐┌──┐  │
   │ │L1││L4││L5││L8│ │ │ │L2││L3││L6││L7│  │   ← DENTRO do processo: até N lotes em paralelo (SemaphoreSlim)
   │ └──┘└──┘└──┘└──┘ │ │ └──┘└──┘└──┘└──┘  │
   └──────────────────┘ └───────────────────┘
```

**Por que não particionar por *hash*?** Uma alternativa clássica é dar a cada pod uma fatia fixa (`hash(subscription_id) % 4 = k`). Compare:

| Estratégia | Como divide | Problemas |
|---|---|---|
| **`SKIP LOCKED`** ✅ | Dinamicamente: quem está livre pega o próximo lote | Exige transação aberta durante o lote (seção 6.1.5) |
| Partição fixa por *hash* | Cada pod tem a sua fatia | Pod lento ou morto deixa a fatia parada; escalar de 4 para 6 pods exige redistribuir as fatias (*rebalance*) |
| Um "despachante" publica cada agenda no Kafka; consumidores faturam | Pelas partições do Kafka | Dois sistemas para manter coerentes (agenda e mensagem); milhões de mensagens só para "lembrar" de faturar. Faz sentido quando o processamento de cada item é caro e longo |

O `SKIP LOCKED` dá o comportamento de **work stealing** (roubo de trabalho) de graça: um pod rápido simplesmente processa mais lotes. E escalar é só subir mais pods, sem configuração.

### 6.5.2 Paralelismo dentro do processo: `SemaphoreSlim`

Dentro de um pod, queremos rodar alguns lotes ao mesmo tempo, porque cada lote passa a maior parte do tempo **esperando o banco**. Mas não **todos** de uma vez:

```csharp
// ❌ O erro clássico: dispara tudo e espera.
await Task.WhenAll(Enumerable.Range(0, 1000).Select(_ => IssueBatchAsync()));
```

Mil lotes simultâneos = mil conexões pedidas ao pool do Npgsql (o padrão é **100** por processo). Os 900 restantes ficam esperando conexão até estourar o *timeout*, e o Postgres, com `max_connections` também na casa de 100, recusa conexões de **outros** serviços. Concorrência sem limite não é desempenho: é um ataque de negação de serviço contra o próprio banco.

A ferramenta para "no máximo N ao mesmo tempo" com código assíncrono é o **`SemaphoreSlim`**:

| Primitiva | Funciona com `await`? | Para quê |
|---|---|---|
| `lock (obj) { }` | ❌ Não compila com `await` dentro (CS1996) | Proteger um trecho síncrono e curto |
| `Mutex`, `Semaphore` | ❌ Bloqueiam a thread | Sincronização **entre processos** na mesma máquina |
| **`SemaphoreSlim`** ✅ | ✅ `await WaitAsync()` | Limitar concorrência **assíncrona** dentro de um processo; com `(1, 1)`, vira um *lock* assíncrono |

Vamos escrever um utilitário reutilizável: "rode lotes, no máximo N ao mesmo tempo, até um lote voltar vazio".

#### 🔴 Red

Crie `building-blocks/tests/Recorra.BuildingBlocks.UnitTests/Concurrency/ParallelDrainTests.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Concurrency;

namespace Recorra.BuildingBlocks.UnitTests.Concurrency;

public class ParallelDrainTests
{
    [Fact(DisplayName = nameof(RunAsync_ShouldProcessEverythingWithinTheParallelismLimit))]
    [Trait("BuildingBlocks", "Concurrency")]
    public async Task RunAsync_ShouldProcessEverythingWithinTheParallelismLimit()
    {
        var remaining = 40;
        var current = 0;
        var observedMax = 0;

        var total = await ParallelDrain.RunAsync(async cancellationToken =>
        {
            if (Interlocked.Decrement(ref remaining) < 0)
                return 0;   // fila vazia

            var now = Interlocked.Increment(ref current);
            InterlockedMax(ref observedMax, now);
            await Task.Delay(10, cancellationToken);   // "falando com o banco"
            Interlocked.Decrement(ref current);
            return 1;
        }, maxParallelism: 4, CancellationToken.None);

        total.ShouldBe(40);
        observedMax.ShouldBeLessThanOrEqualTo(4);
        observedMax.ShouldBeGreaterThan(1);   // houve paralelismo de verdade
    }

    [Fact(DisplayName = nameof(RunAsync_WithNoWork_ShouldReturnZero))]
    [Trait("BuildingBlocks", "Concurrency")]
    public async Task RunAsync_WithNoWork_ShouldReturnZero()
    {
        var total = await ParallelDrain.RunAsync(_ => Task.FromResult(0), maxParallelism: 4, CancellationToken.None);

        total.ShouldBe(0);
    }

    [Fact(DisplayName = nameof(RunAsync_WhenABatchFails_ShouldStopAndPropagate))]
    [Trait("BuildingBlocks", "Concurrency")]
    public async Task RunAsync_WhenABatchFails_ShouldStopAndPropagate()
    {
        var calls = 0;

        await Should.ThrowAsync<InvalidOperationException>(() => ParallelDrain.RunAsync(async cancellationToken =>
        {
            if (Interlocked.Increment(ref calls) == 3)
                throw new InvalidOperationException("Banco fora do ar");

            await Task.Delay(5, cancellationToken);
            return 1;
        }, maxParallelism: 2, CancellationToken.None));

        calls.ShouldBeLessThan(10);   // parou logo depois da falha, sem esvaziar uma fila "infinita"
    }

    [Fact(DisplayName = nameof(RunAsync_InvalidParallelism_ShouldThrow))]
    [Trait("BuildingBlocks", "Concurrency")]
    public async Task RunAsync_InvalidParallelism_ShouldThrow()
    {
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() =>
            ParallelDrain.RunAsync(_ => Task.FromResult(0), maxParallelism: 0, CancellationToken.None));
    }

    /// <summary>"max = Math.Max(max, value)" atômico: o laço de compare-and-swap clássico.</summary>
    private static void InterlockedMax(ref int target, int value)
    {
        int snapshot;
        do
        {
            snapshot = Volatile.Read(ref target);
            if (value <= snapshot)
                return;
        }
        while (Interlocked.CompareExchange(ref target, value, snapshot) != snapshot);
    }
}
```

> **O `InterlockedMax` é uma pergunta de entrevista em miniatura.** `observedMax = Math.Max(observedMax, now)` em várias threads perde atualizações: duas leem 3, uma escreve 4, a outra escreve 3 por cima. O `CompareExchange` só grava se o valor ainda for o que foi lido (*compare-and-swap*); se outra thread mudou no meio, o laço tenta de novo. É assim que estruturas *lock-free* funcionam.

#### 🟢 Green

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Concurrency/ParallelDrain.cs`:

```csharp
namespace Recorra.BuildingBlocks.Application.Concurrency;

public static class ParallelDrain
{
    /// <summary>
    /// Executa <paramref name="batch"/> repetidamente, com no máximo <paramref name="maxParallelism"/>
    /// execuções simultâneas, até um lote devolver 0 (não há mais trabalho) ou falhar.
    /// Devolve a soma do que os lotes processaram.
    /// </summary>
    public static async Task<int> RunAsync(
        Func<CancellationToken, Task<int>> batch, int maxParallelism, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxParallelism, 1);

        using var gate = new SemaphoreSlim(maxParallelism, maxParallelism);
        var inFlight = new List<Task>();
        var total = 0;
        var drained = 0;   // 0 = pode haver trabalho; 1 = um lote voltou vazio ou falhou

        try
        {
            while (Volatile.Read(ref drained) == 0)
            {
                // Espera uma vaga: com 'maxParallelism' lotes rodando, fica parado aqui.
                await gate.WaitAsync(cancellationToken);

                if (Volatile.Read(ref drained) == 1)
                {
                    gate.Release();
                    break;
                }

                inFlight.Add(RunBatchAsync());

                // Esquece os que terminaram bem. Os que falharam ficam, para a exceção não se perder.
                inFlight.RemoveAll(task => task.IsCompletedSuccessfully);
            }
        }
        finally
        {
            // Nunca sai (nem por cancelamento) com lotes em voo: eles ainda vão chamar
            // gate.Release(), e o 'using' vai descartar o semáforo. Espera todos, sem lançar aqui.
            await Task.WhenAll(inFlight).ContinueWith(
                static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        // Propaga a falha de um lote, se houve.
        await Task.WhenAll(inFlight);
        return total;

        async Task RunBatchAsync()
        {
            try
            {
                var processed = await batch(cancellationToken);
                Interlocked.Add(ref total, processed);

                if (processed == 0)
                    Interlocked.Exchange(ref drained, 1);
            }
            catch
            {
                Interlocked.Exchange(ref drained, 1);
                throw;
            }
            finally
            {
                gate.Release();
            }
        }
    }
}
```

Rode os testes: **verde**.

**Os cuidados que este código tem, um por um:**

| Linha | Por quê |
|---|---|
| `gate.Release()` no `finally` | Se um lote lançar exceção e não devolver a vaga, o semáforo "vaza": com 4 falhas, o laço espera para sempre |
| `Interlocked.Add` / `Exchange` | Vários lotes terminam ao mesmo tempo em threads diferentes; `total += processed` perderia somas |
| `Volatile.Read(ref drained)` | Garante que o laço enxerga a escrita feita por outra thread, em vez de um valor antigo guardado em registrador |
| Checar `drained` **depois** do `WaitAsync` | Enquanto esperava a vaga, outro lote pode ter descoberto que a fila acabou |
| `RemoveAll(IsCompletedSuccessfully)` | Mantém a lista pequena num dia 1 com milhares de lotes, sem descartar tarefas que falharam |
| `finally` com `ContinueWith` | Esperar os lotes em voo **antes** de descartar o semáforo: um `Release()` num semáforo descartado lança `ObjectDisposedException` |

> **Existe algo pronto?** Para uma lista **conhecida** de itens, sim: `Parallel.ForEachAsync(itens, new ParallelOptions { MaxDegreeOfParallelism = 4 }, ...)` faz o controle de concorrência por você. O nosso caso é diferente: não sabemos quantos lotes existem, e a condição de parada ("um lote voltou vazio") só aparece durante a execução. Por isso o semáforo explícito. Saber **quando** usar a ferramenta pronta e quando descer um nível é o que o entrevistador quer ouvir.

### 6.5.3 O job

Crie `services/billing/src/Recorra.Billing.Worker/Jobs/BillingJobsOptions.cs`:

```csharp
namespace Recorra.Billing.Worker.Jobs;

public sealed class BillingJobsOptions
{
    public const string SectionName = "BillingJobs";

    /// <summary>Agendas por lote (= por transação).</summary>
    public int BatchSize { get; set; } = 200;

    /// <summary>Lotes simultâneos por processo. Cada um usa uma conexão do pool.</summary>
    public int IssuingParallelism { get; set; } = 4;

    public TimeSpan IssuingInterval { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan DunningInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Validade do lock da régua no Redis (seção 6.6).</summary>
    public TimeSpan DunningLease { get; set; } = TimeSpan.FromMinutes(2);
}
```

Crie `services/billing/src/Recorra.Billing.Worker/Jobs/InvoiceIssuingJob.cs`:

```csharp
using Microsoft.Extensions.Options;
using Recorra.Billing.Application.Invoices.IssueDueInvoices;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Application.Concurrency;
using Recorra.BuildingBlocks.Application.Time;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Worker.Jobs;

/// <summary>
/// Varre as agendas vencidas e emite as faturas. Roda em TODAS as réplicas:
/// o SKIP LOCKED divide o trabalho entre elas, sem coordenação.
/// </summary>
internal sealed class InvoiceIssuingJob(
    TransactionalCommandRunner<BillingDbContext> runner,
    TimeProvider timeProvider,
    IOptions<BillingJobsOptions> options,
    ILogger<InvoiceIssuingJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processed = await RunOnceAsync(stoppingToken);
                if (processed > 0)
                    logger.LogInformation("Faturamento: {Processed} agendas processadas", processed);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // O lote que falhou foi desfeito por inteiro (transação). Tenta de novo no próximo ciclo.
                logger.LogError(exception, "Falha no job de faturamento");
            }

            await Task.Delay(options.Value.IssuingInterval, timeProvider, stoppingToken);
        }
    }

    /// <summary>Esvazia a fila de hoje. Interno para os testes de integração chamarem.</summary>
    internal Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        // A data de negócio é fixada no início da rodada: um lote que cruze a meia-noite
        // não muda de critério no meio do caminho.
        var businessDate = timeProvider.GetBusinessToday();

        return ParallelDrain.RunAsync(
            token => IssueBatchAsync(businessDate, token),
            options.Value.IssuingParallelism,
            cancellationToken);
    }

    private async Task<int> IssueBatchAsync(DateOnly businessDate, CancellationToken cancellationToken)
    {
        var result = await runner.SendAsync(
            new IssueDueInvoicesCommand(businessDate, options.Value.BatchSize), cancellationToken);

        if (result.IsFailure)
        {
            // Ex.: conflito de concorrência (alguém alterou uma agenda do lote ao mesmo tempo).
            // O lote foi desfeito; devolver 0 encerra esta rodada, e a próxima tenta de novo.
            logger.LogWarning("Lote de faturamento recusado: {Code} {Message}", result.Error.Code, result.Error.Message);
            return 0;
        }

        return result.Value;
    }
}
```

> **Onde está o *checkpoint*?** Em lugar nenhum, e esse é o ponto. Cada lote confirmado já gravou, na mesma transação, as faturas **e** o avanço das agendas. Se o pod cair no meio do lote 37, os lotes 1 a 36 estão confirmados e o 37 foi desfeito pelo banco. A próxima varredura (deste ou de outro pod) começa exatamente onde parou, porque "onde parou" é o próprio estado das agendas. Frameworks de batch (Spring Batch, por exemplo) mantêm uma tabela de execução com o último item processado; aqui, o domínio **é** o checkpoint, e não há estado paralelo que possa ficar inconsistente.

> **Quantos lotes e de que tamanho?** Lote grande = menos transações, porém mais tempo segurando locks e mais trabalho perdido se falhar. Lote pequeno = o contrário. 200 agendas por lote e 4 lotes por pod são pontos de partida, não verdades: na Parte 13, o teste de carga do dia 1 vai medir o efeito de cada parâmetro. Uma regra que não muda: `IssuingParallelism × número de pods` precisa caber, com folga, no `max_connections` do Postgres (ou no PgBouncer, Parte 14).

---

## 6.6 Lock distribuído com lease no Redis

### 6.6.1 Precisamos de um lock?

A pergunta certa antes de qualquer lock distribuído é: **o que acontece se dois processos fizerem isso ao mesmo tempo?**

| Trabalho | Se dois pods rodarem juntos... | Precisa de lock? |
|---|---|---|
| Emitir faturas | Cada um reserva lotes diferentes (`SKIP LOCKED`) | **Não**: rodar em todos os pods é o objetivo |
| Varrer vencidas e avançar réguas | Também seguro (`SKIP LOCKED`, `xmin`, índice único por fatura) | **Não para correção.** Mas é uma varredura leve, a cada minuto, e 10 pods fariam 10 varreduras inúteis |

Martin Kleppmann separa os locks distribuídos em duas categorias, e esta distinção vale ouro em entrevista:

- **Lock para eficiência:** evita trabalho duplicado. Se falhar (dois processos achando que têm o lock), o custo é **trabalho repetido**. Um Redis simples basta.
- **Lock para correção:** evita dano. Se falhar, o resultado é **dado corrompido** (duas cobranças, por exemplo). Aqui, um lock com *timeout* **nunca** é suficiente sozinho: um processo pode pausar (GC, rede) depois de pegar o lock, o lock expira, outro processo entra, e os dois escrevem. A correção precisa vir de algo que o **destino da escrita** verifica: uma *unique constraint*, um token de concorrência (`xmin`) ou um **fencing token** (um número crescente que o armazenamento rejeita se for menor que o último visto).

**No Recorra, todo lock distribuído é de eficiência.** A correção já está no banco. Por isso um lock simples no Redis é a escolha certa, e sabemos exatamente o que acontece se ele falhar: nada de grave.

### 6.6.2 O algoritmo

```
Adquirir:  SET recorra:lock:billing:dunning-job <token-aleatório> NX PX 120000
           └── NX: só grava se a chave NÃO existir; PX: expira sozinha em 120 s (o lease)

Renovar:   se GET(chave) == meu token → PEXPIRE(chave, 120000)      ┐ scripts Lua:
Liberar:   se GET(chave) == meu token → DEL(chave)                  ┘ atômicos no Redis
```

| Detalhe | Sem ele... |
|---|---|
| **Expiração (lease)** | Se o processo dono morrer, o lock fica preso para sempre |
| **Token aleatório por aquisição** | O processo A demora, o lock expira, B adquire; A termina e dá `DEL`: apaga o lock **de B** |
| **Liberação com script Lua** | `GET` e `DEL` em dois comandos: entre um e outro, o lock pode expirar e ser de outro. O script roda atomicamente no Redis |

> **E o Redlock?** É o algoritmo do criador do Redis para locks em **vários** nós Redis independentes, tolerando a queda de alguns. Ele resolve a disponibilidade do lock, mas não o problema da pausa do processo (o artigo de Kleppmann, *"How to do distributed locking"*, é a crítica clássica). Para locks de eficiência, um Redis único é suficiente; para correção, nem o Redlock dispensa o fencing.

### 6.6.3 Implementação

Crie `building-blocks/src/Recorra.BuildingBlocks.Infrastructure/Locking/RedisDistributedLock.cs`:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Recorra.BuildingBlocks.Infrastructure.Locking;

/// <summary>Lock distribuído com expiração. Use para EFICIÊNCIA; a correção vem do banco.</summary>
public interface IDistributedLock
{
    /// <summary>Tenta adquirir sem esperar. Devolve null se outro processo já tem o lock.</summary>
    Task<IDistributedLease?> TryAcquireAsync(string resource, TimeSpan duration, CancellationToken cancellationToken);
}

/// <summary>Posse temporária do lock. Liberada no Dispose.</summary>
public interface IDistributedLease : IAsyncDisposable
{
    string Resource { get; }

    /// <summary>Estende a validade. Devolve false se o lock já expirou e foi perdido.</summary>
    Task<bool> RenewAsync(TimeSpan duration, CancellationToken cancellationToken);
}

public sealed class RedisDistributedLock(IConnectionMultiplexer redis, ILogger<RedisDistributedLock> logger)
    : IDistributedLock
{
    private const string KeyPrefix = "recorra:lock:";

    private const string RenewScript = """
        if redis.call('get', KEYS[1]) == ARGV[1] then
          return redis.call('pexpire', KEYS[1], ARGV[2])
        end
        return 0
        """;

    private const string ReleaseScript = """
        if redis.call('get', KEYS[1]) == ARGV[1] then
          return redis.call('del', KEYS[1])
        end
        return 0
        """;

    public async Task<IDistributedLease?> TryAcquireAsync(
        string resource, TimeSpan duration, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        cancellationToken.ThrowIfCancellationRequested();

        var database = redis.GetDatabase();
        var key = new RedisKey(KeyPrefix + resource);
        var token = Guid.NewGuid().ToString("N");

        // SET key token NX PX duration: atômico; só um processo consegue.
        var acquired = await database.StringSetAsync(key, token, duration, When.NotExists);

        return acquired ? new RedisLease(database, key, resource, token, logger) : null;
    }

    private sealed class RedisLease(IDatabase database, RedisKey key, string resource, string token, ILogger logger)
        : IDistributedLease
    {
        public string Resource => resource;

        public async Task<bool> RenewAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = await database.ScriptEvaluateAsync(
                RenewScript, new RedisKey[] { key }, new RedisValue[] { token, (long)duration.TotalMilliseconds });

            return (long)result == 1;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await database.ScriptEvaluateAsync(ReleaseScript, new RedisKey[] { key }, new RedisValue[] { token });
            }
            catch (RedisException exception)
            {
                // Sem problema: o lock expira sozinho. Liberar antes é só cortesia.
                logger.LogWarning(exception, "Não foi possível liberar o lock {Resource}; ele vai expirar", resource);
            }
        }
    }
}

public static class DistributedLockServiceCollectionExtensions
{
    public static IServiceCollection AddRedisDistributedLock(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var configuration = ConfigurationOptions.Parse(connectionString);

        // Não derruba a aplicação na inicialização se o Redis ainda não estiver de pé:
        // a conexão é refeita em segundo plano.
        configuration.AbortOnConnectFail = false;

        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(configuration));
        services.AddSingleton<IDistributedLock, RedisDistributedLock>();
        return services;
    }
}
```

> **`IConnectionMultiplexer` é singleton**, pelo mesmo motivo do produtor do Kafka: ele mantém as conexões e é thread-safe. Criar um por operação é o erro de desempenho número 1 com Redis em .NET.

> **`new RedisValue[] { token, (long)... }`:** os scripts Lua recebem as chaves (`KEYS`) e os argumentos (`ARGV`) em arrays separados. Cada elemento é convertido implicitamente (`string` e `long` têm conversão para `RedisValue`). Usamos arrays explícitos, e não `[...]`, porque o `ScriptEvaluateAsync` tem várias sobrecargas e o tipo explícito evita ambiguidade.

---

## 6.7 A saga da régua de cobrança

### 6.7.1 Orquestração × coreografia

Uma **saga** é um processo de negócio que atravessa várias transações (e, muitas vezes, vários serviços), sem uma transação distribuída. A régua de cobrança é uma: "vencida → retenta → retenta → retenta → desiste e suspende", ao longo de 7 dias, envolvendo Billing, Payments e Subscriptions.

Existem duas formas de conduzir uma saga:

**Coreografia:** cada serviço reage a eventos e decide sozinho o próximo passo. Não há um "chefe".

```
Billing: InvoiceOverdue ──► Payments: "venceu? então retento em D+1"
                            Payments: ChargeFailed ──► Payments: "falhou 3x? desisto"
                                                       Payments: GaveUp ──► Subscriptions: suspende
```

**Orquestração:** um componente (o **orquestrador**, ou *process manager*) guarda o estado do processo e diz a cada participante o que fazer.

```
                 ┌──────────────────────── DunningProcess (Billing) ─────────────────────────┐
                 │  estado: passo 2 de 4; próxima ação em 04/12                              │
                 └───┬──────────────────────────┬────────────────────────────────┬───────────┘
   D+1, D+3, D+5:    │ InvoiceChargeRetryRequested                                │ D+7: InvoiceUncollectible
                     ▼                          │ InvoicePaid (encerra a régua)   ▼
                 Payments                       │                            Subscriptions
               (tenta cobrar)  ─── pagou ───────┘                            (suspende)
```

| Critério | Coreografia | Orquestração ✅ (aqui) |
|---|---|---|
| Acoplamento | Baixo: ninguém conhece o fluxo inteiro | O orquestrador conhece os participantes |
| Onde está a regra "D+1, D+3, D+5, D+7"? | Espalhada (Payments contaria tentativas, Subscriptions saberia quando suspender) | **Em um lugar**: a `DunningPolicy` |
| Mudar a régua (por merchant, por exemplo) | Mexer em vários serviços | Mexer em um |
| Visibilidade ("em que passo está a cobrança da fatura X?") | Reconstruir a partir de eventos de vários serviços | Uma linha em `dunning_processes` |
| Prazos (*timeouts*) | Cada serviço com seu próprio agendador | Um campo `next_action_on` e um job |
| Risco | Fluxo "invisível", difícil de depurar | O orquestrador vira um ponto central que concentra lógica demais |

**A regra prática:** coreografia para fluxos **curtos e estáveis** (fatura paga → assinatura renova: um evento, uma reação); orquestração para processos **longos, com estado, prazos e regras de negócio que mudam**. A régua de cobrança é o exemplo de livro do segundo caso.

> **Repare que os dois estilos convivem no Recorra.** A régua é orquestrada, mas "fatura paga → Subscriptions registra o pagamento" continua coreografado. Não é uma escolha global do sistema, é uma escolha **por fluxo**.

> **E as ações compensatórias?** Sagas clássicas (reserva de hotel + voo + carro) desfazem passos anteriores quando um passo falha. A régua quase não tem compensação: tentar cobrar não precisa ser "desfeito". A única é a **reativação**: se o cliente pagar depois da suspensão, o Subscriptions reativa a assinatura e o Billing retoma a agenda. Isso já está modelado (`Uncollectible → Paid`, `Suspended → Active`, `Resume`).

### 6.7.2 O job da régua

O job faz duas coisas a cada minuto, nesta ordem:

1. **`MarkOverdueInvoices`:** faturas em aberto com vencimento no passado viram vencidas, e cada uma ganha um `DunningProcess` (o início da saga);
2. **`AdvanceDunning`:** réguas com ação vencida executam o próximo passo.

Ele roda com o lock da seção 6.6: só **um** pod faz a varredura por vez.

Crie `services/billing/src/Recorra.Billing.Worker/Jobs/DunningJob.cs`:

```csharp
using Microsoft.Extensions.Options;
using Recorra.Billing.Application.Dunning.AdvanceDunning;
using Recorra.Billing.Application.Invoices.MarkOverdueInvoices;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Time;
using Recorra.BuildingBlocks.Infrastructure.Locking;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Worker.Jobs;

/// <summary>
/// Vencimento de faturas e passos da régua. Um pod por vez (lock de EFICIÊNCIA no Redis):
/// se dois rodarem juntos por causa de uma falha do lock, SKIP LOCKED e xmin mantêm tudo correto.
/// </summary>
internal sealed class DunningJob(
    TransactionalCommandRunner<BillingDbContext> runner,
    IDistributedLock distributedLock,
    TimeProvider timeProvider,
    IOptions<BillingJobsOptions> options,
    ILogger<DunningJob> logger) : BackgroundService
{
    public const string LockResource = "billing:dunning-job";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Falha no job da régua de cobrança");
            }

            await Task.Delay(options.Value.DunningInterval, timeProvider, stoppingToken);
        }
    }

    /// <summary>Uma rodada. Interno para os testes de integração.</summary>
    internal async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        var leaseDuration = options.Value.DunningLease;

        await using var lease = await distributedLock.TryAcquireAsync(LockResource, leaseDuration, stoppingToken);
        if (lease is null)
        {
            logger.LogDebug("Outra réplica está rodando a régua; nada a fazer nesta rodada");
            return;
        }

        // Trabalha só enquanto o lease vale, com margem. O que sobrar fica para a próxima rodada:
        // cada lote é uma transação completa, então parar no meio é seguro.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        budget.CancelAfter(leaseDuration * 0.8);

        var businessDate = timeProvider.GetBusinessToday();
        var batchSize = options.Value.BatchSize;

        try
        {
            var overdue = await DrainAsync(new MarkOverdueInvoicesCommand(businessDate, batchSize), budget.Token);
            var advanced = await DrainAsync(new AdvanceDunningCommand(businessDate, batchSize), budget.Token);

            if (overdue > 0 || advanced > 0)
                logger.LogInformation("Régua: {Overdue} faturas vencidas, {Advanced} passos executados", overdue, advanced);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning("Tempo do lease esgotado; o restante da régua fica para a próxima rodada");
        }
    }

    /// <summary>Lote após lote, em sequência, até a fila esvaziar.</summary>
    private async Task<int> DrainAsync(ICommand<int> command, CancellationToken cancellationToken)
    {
        var total = 0;

        while (true)
        {
            var result = await runner.SendAsync(command, cancellationToken);

            if (result.IsFailure)
            {
                logger.LogWarning("Lote da régua recusado: {Code} {Message}", result.Error.Code, result.Error.Message);
                return total;
            }

            total += result.Value;
            if (result.Value == 0)
                return total;
        }
    }
}
```

**Pontos de atenção:**

- **Ordem dos passos:** primeiro marcar vencidas (o que cria réguas), depois avançar réguas. Assim, uma fatura que vence hoje já tem o passo D+1 executado na mesma rodada se o worker ficou parado um dia.
- **Sequencial, e não paralelo:** a régua tem volume muito menor que o faturamento (só faturas **não pagas**). Paralelismo aqui seria complexidade sem ganho, e com o lock só um pod trabalha mesmo.
- **`budget.CancelAfter(lease × 0,8)`:** se a rodada demorar mais que o lease, o lock expira e outro pod pode começar. Como o lock é de eficiência, isso não quebraria nada; mas parar antes evita o trabalho duplicado que o lock existe para evitar. É o padrão "trabalhe dentro do lease" (a alternativa é renovar o lease periodicamente com `RenewAsync`, útil quando a duração do trabalho é imprevisível).
- **`catch (OperationCanceledException) when (!stoppingToken...)`:** distingue "acabou o tempo do lease" (normal, registra e segue) de "a aplicação está desligando" (deixa a exceção subir para encerrar o `BackgroundService`). Sem esse filtro, o cancelamento do orçamento derrubaria o serviço: desde o .NET 6, uma exceção não tratada num `BackgroundService` **para o host inteiro**.

> **Por que a régua usa o relógio do job, e não um agendamento por mensagem** (publicar "retentar a fatura X em D+3" num tópico com atraso)? O Kafka não tem entrega atrasada nativa, e simulá-la (tópicos por atraso, como o retry da Parte 5) espalharia o estado da saga por mensagens em trânsito. Com `next_action_on` no banco, o estado da saga é **consultável** ("em que passo está?"), **alterável** (o merchant estendeu o prazo) e **sobrevive** a qualquer queda. Ferramentas como Temporal ou MassTransit (com agendador) oferecem isso pronto; aqui, uma coluna e um índice parcial resolvem.

---
## 6.8 Montando os processos: Messaging, Worker e API

### 6.8.1 `Infra.Messaging`

`services/billing/src/Recorra.Billing.Infra.Messaging/Recorra.Billing.Infra.Messaging.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <ProjectReference Include="..\Recorra.Billing.Infra.Data\Recorra.Billing.Infra.Data.csproj" />
  </ItemGroup>

</Project>
```

Apague o `Class1.cs` e crie `services/billing/src/Recorra.Billing.Infra.Messaging/DependencyInjection.cs`:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Infrastructure;
using Recorra.BuildingBlocks.Messaging;
using Recorra.BuildingBlocks.Messaging.Consuming;
using Recorra.Contracts.Subscriptions;

namespace Recorra.Billing.Infra.Messaging;

public static class BillingConsumers
{
    /// <summary>O Billing escuta o ciclo de vida das assinaturas para manter a agenda.</summary>
    public static readonly ConsumerRegistration SubscriptionEvents = new(
        Name: "billing.subscription-events",
        Topics: [SubscriptionTopics.Subscription],
        RetryTopic: "billing.subscription-events.retry",
        DeadLetterTopic: "billing.subscription-events.dlq",
        RetryDelays: [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)]);
}

public static class DependencyInjection
{
    public static IServiceCollection AddBillingMessaging(
        this IServiceCollection services, Action<KafkaOptions> configureKafka)
    {
        services.AddKafkaMessaging(configureKafka);
        services.AddOutboxPublisher<BillingDbContext>();
        services.AddInboxConsumer<BillingDbContext>(BillingConsumers.SubscriptionEvents);
        return services;
    }
}
```

> **O tópico de retry ganha importância aqui.** Lembra do `ScheduleErrors.NotReady` (seção 6.3.2)? Se o `SubscriptionCanceledV1` chegar antes do `SubscriptionCreatedV1` (porque a criação foi para o retry), o cancelamento devolve `Conflict`, que agora é transitório (seção 6.1.6). Ele vai para o retry, espera 10 segundos, e nessa altura a agenda já existe. Sem a mudança da 6.1.6, o cancelamento iria para a DLQ, e a assinatura cancelada continuaria sendo faturada.

### 6.8.2 O Worker

Crie `services/billing/src/Recorra.Billing.Worker/Jobs/BillingJobsExtensions.cs`:

```csharp
namespace Recorra.Billing.Worker.Jobs;

internal static class BillingJobsExtensions
{
    public static IServiceCollection AddBillingJobs(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<BillingJobsOptions>(configuration.GetSection(BillingJobsOptions.SectionName));
        services.AddHostedService<InvoiceIssuingJob>();
        services.AddHostedService<DunningJob>();
        return services;
    }
}
```

Para testar à mão uma régua de 7 dias, ninguém vai esperar 7 dias. A Stripe resolve isso com *test clocks*: relógios que o desenvolvedor adianta. Faremos uma versão mínima, **só para desenvolvimento**.

Crie `services/billing/src/Recorra.Billing.Worker/Time/OffsetTimeProvider.cs`:

```csharp
namespace Recorra.Billing.Worker.Time;

/// <summary>O relógio do sistema adiantado (ou atrasado) em um intervalo fixo.</summary>
internal sealed class OffsetTimeProvider(TimeSpan offset) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => TimeProvider.System.GetUtcNow() + offset;
}

internal static class BusinessClockExtensions
{
    /// <summary>
    /// Registra o relógio. 'Clock:OffsetDays' desloca o tempo de negócio, para simular vencimentos
    /// e réguas. Proibido fora de Development: em produção, isso faturaria no dia errado.
    /// </summary>
    public static IServiceCollection AddBusinessClock(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var offsetDays = configuration.GetValue("Clock:OffsetDays", 0);

        if (offsetDays != 0 && !environment.IsDevelopment())
            throw new InvalidOperationException("Clock:OffsetDays só pode ser usado em desenvolvimento.");

        services.AddSingleton(offsetDays == 0 ? TimeProvider.System : new OffsetTimeProvider(TimeSpan.FromDays(offsetDays)));
        return services;
    }
}
```

> **Isso só funciona porque ninguém chamou `DateTime.Now`.** Desde a Parte 1, o domínio recebe o horário por parâmetro, e desde a Parte 2 a Application lê o `TimeProvider`. Trocar o relógio do processo inteiro é registrar **um** objeto. É o retorno de um investimento feito lá no começo, e um ótimo exemplo para a pergunta "por que injetar o relógio?".

Substitua o `services/billing/src/Recorra.Billing.Worker/Program.cs`:

```csharp
using Recorra.Billing.Application;
using Recorra.Billing.Infra.Data;
using Recorra.Billing.Infra.Messaging;
using Recorra.Billing.Worker.Jobs;
using Recorra.Billing.Worker.Time;
using Recorra.BuildingBlocks.Infrastructure.Locking;
using Recorra.BuildingBlocks.Messaging;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("BillingDb")
    ?? throw new InvalidOperationException("A connection string 'BillingDb' não foi configurada.");
var redisConnection = builder.Configuration.GetConnectionString("Redis")
    ?? throw new InvalidOperationException("A connection string 'Redis' não foi configurada.");

// Antes de tudo: os TryAdd das outras camadas respeitam o relógio registrado aqui.
builder.Services.AddBusinessClock(builder.Configuration, builder.Environment);

builder.Services.AddBillingApplication();
builder.Services.AddBillingInfrastructure(connectionString);
builder.Services.AddBillingMessaging(kafka =>
    builder.Configuration.GetSection(KafkaOptions.SectionName).Bind(kafka));
builder.Services.AddRedisDistributedLock(redisConnection);
builder.Services.AddBillingJobs(builder.Configuration);

var host = builder.Build();
host.Run();
```

`services/billing/src/Recorra.Billing.Worker/appsettings.Development.json`:

```json
{
  "ConnectionStrings": {
    "BillingDb": "Host=localhost;Port=5432;Database=recorra_billing;Username=recorra;Password=recorra",
    "Redis": "localhost:6379"
  },
  "Kafka": {
    "BootstrapServers": "localhost:9092",
    "ClientId": "billing-worker"
  },
  "BillingJobs": {
    "IssuingInterval": "00:00:10",
    "DunningInterval": "00:00:15"
  },
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.EntityFrameworkCore": "Warning"
    }
  }
}
```

> **O Worker sobe tudo o que é "de fundo":** publicador do Outbox, consumidores (principal e retry), job de faturamento e job da régua. A API do Billing (a seguir) sobe só HTTP. Na Parte 14, cada um vira um *Deployment* no Kubernetes: a API escala por CPU e requisições; o Worker, pelo volume de trabalho (lag do Kafka e tamanho da fila de agendas, com KEDA).

Rode o Worker para conferir que ele sobe (com a infraestrutura do Docker de pé):

```bash
dotnet run --project services/billing/src/Recorra.Billing.Worker
```

O log deve mostrar os dois consumidores iniciados (`billing.subscription-events` Main e Retry). Se o Subscriptions já publicou assinaturas nas partes anteriores, o consumidor vai ler o tópico **desde o início** (`AutoOffsetReset.Earliest`) e criar as agendas delas; em seguida, o job vai faturar as que já venceram. É o comportamento esperado de um serviço novo que entra num ecossistema orientado a eventos: ele **reconstrói** o estado que precisa a partir do histórico do tópico (dentro da retenção de 7 dias).

### 6.8.3 A API do Billing

A API é pequena: consultar faturas e registrar uma **baixa manual** (o merchant recebeu por fora e informa). Na Parte 7, o Payments fará a baixa automática pelo mesmo caso de uso.

`services/billing/src/Recorra.Billing.Api/Recorra.Billing.Api.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">

  <ItemGroup>
    <PackageReference Include="Microsoft.AspNetCore.OpenApi" />
    <PackageReference Include="Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\Recorra.Billing.Infra.Data\Recorra.Billing.Infra.Data.csproj" />
    <ProjectReference Include="..\..\..\..\building-blocks\src\Recorra.BuildingBlocks.Api\Recorra.BuildingBlocks.Api.csproj" />
  </ItemGroup>

</Project>
```

Crie `services/billing/src/Recorra.Billing.Api/Controllers/InvoicesController.cs`:

```csharp
using Microsoft.AspNetCore.Mvc;
using Recorra.Billing.Application.Invoices;
using Recorra.Billing.Application.Invoices.GetInvoice;
using Recorra.Billing.Application.Invoices.ListInvoices;
using Recorra.Billing.Application.Invoices.PayInvoice;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Api.Controllers;
using Recorra.BuildingBlocks.Api.Tenancy;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Pagination;

namespace Recorra.Billing.Api.Controllers;

public sealed record RegisterPaymentRequest(string PaymentReference);

[Route("v1/invoices")]
public sealed class InvoicesController(ISender sender, ICurrentTenant currentTenant) : ApiControllerBase
{
    [HttpGet("{invoiceId:guid}")]
    [ProducesResponseType<InvoiceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid invoiceId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new GetInvoiceQuery(currentTenant.TenantId, new InvoiceId(invoiceId)), cancellationToken);

        return ToActionResult(result, invoice => Ok(invoice));
    }

    [HttpGet]
    [ProducesResponseType<PagedResult<InvoiceResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] Guid subscriptionId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(
            new ListInvoicesQuery(currentTenant.TenantId, new SubscriptionId(subscriptionId), page, pageSize),
            cancellationToken);

        return ToActionResult(result, invoices => Ok(invoices));
    }

    /// <summary>Baixa manual. Repetir com a mesma referência não faz nada (idempotência natural).</summary>
    [HttpPost("{invoiceId:guid}/payments")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RegisterPayment(
        Guid invoiceId, RegisterPaymentRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new PayInvoiceCommand(currentTenant.TenantId, new InvoiceId(invoiceId), request.PaymentReference),
            cancellationToken);

        return ToActionResult(result);
    }
}
```

> **Sem `Idempotency-Key` aqui?** O `Idempotency-Key` da Parte 4 resolve o caso em que o servidor **não tem como saber** se dois POSTs são o mesmo pedido (dois "crie um cliente" idênticos podem ser dois clientes de verdade). Aqui ele sabe: a `paymentReference` identifica o pagamento, e o domínio já trata "mesma referência = mesmo pagamento". Quando o recurso tem uma **chave natural de idempotência**, ela é mais simples e mais forte que um cabeçalho, porque protege também contra repetições que chegam por outros caminhos (um evento do Payments, por exemplo).

Substitua o `services/billing/src/Recorra.Billing.Api/Program.cs`:

```csharp
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Recorra.Billing.Application;
using Recorra.Billing.Infra.Data;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.BuildingBlocks.Api;
using Recorra.BuildingBlocks.Api.Tenancy;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("BillingDb")
    ?? throw new InvalidOperationException("A connection string 'BillingDb' não foi configurada.");

builder.Services.AddBillingApplication();
builder.Services.AddBillingInfrastructure(connectionString);
builder.Services.AddRecorraApi();
builder.Services.AddOpenApi();

builder.Services.AddHealthChecks()
    .AddDbContextCheck<BillingDbContext>("postgres", tags: ["ready"]);

var app = builder.Build();

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/v1"),
    v1 => v1.UseMiddleware<TenantResolutionMiddleware>());

app.MapControllers();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.Run();

/// <summary>Exposto para testes E2E (WebApplicationFactory&lt;Program&gt;).</summary>
public partial class Program
{
}
```

`services/billing/src/Recorra.Billing.Api/appsettings.Development.json`:

```json
{
  "ConnectionStrings": {
    "BillingDb": "Host=localhost;Port=5432;Database=recorra_billing;Username=recorra;Password=recorra"
  },
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  }
}
```

Em `Properties/launchSettings.json`, no perfil `http`, troque a porta para não conflitar com o Subscriptions (5030): `"applicationUrl": "http://localhost:5040"`.

> **Mesmo `Program.cs` do Subscriptions, com metade das linhas.** A extração do `BuildingBlocks.Api` (6.1.3) já se pagou: tenant, ProblemDetails, tratamento de exceções e JSON vieram em uma linha. É o argumento que você usaria numa revisão de código para justificar a refatoração.

---

## 6.9 Ajustes no Subscriptions que a integração revelou

Integrar dois serviços de verdade costuma revelar lacunas que nenhum dos dois, sozinho, mostrava. Encontramos duas.

### 6.9.1 O trial que nunca vencia

Lembra da âncora com trial (Parte 1)? A primeira fatura vence **no fim do trial**. Agora imagine que ela não é paga: o Billing publica `InvoiceOverdueV1`, o Subscriptions chama `MarkPastDue`... e a máquina de estados **recusa**, porque `Trialing → PastDue` não estava na tabela. O teste `MarkPastDue_WhenTrialing_ShouldThrow` da Parte 1 documentava essa decisão; a integração mostrou que ela estava errada: a mensagem iria para a DLQ, e a assinatura ficaria em trial para sempre, sem pagar.

**Corrija pelo TDD: primeiro o teste.** Em `SubscriptionLifecycleTests.cs`, substitua o teste `MarkPastDue_WhenTrialing_ShouldThrow` por:

```csharp
    [Fact(DisplayName = nameof(MarkPastDue_WhenTrialEndsUnpaid_ShouldMoveToPastDue))]
    [Trait("Domain", "Subscription")]
    public void MarkPastDue_WhenTrialEndsUnpaid_ShouldMoveToPastDue()
    {
        // A primeira fatura vence no fim do trial. Não paga, a assinatura fica inadimplente.
        var subscription = new SubscriptionBuilder().InStatus(SubscriptionStatus.Trialing).Build();

        subscription.MarkPastDue(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.PastDue);
        subscription.DomainEvents.Single().ShouldBeOfType<SubscriptionPastDue>();
    }
```

Em `SubscriptionStateMachineTests.cs`, troque a linha da especificação:

```csharp
        { SubscriptionStatus.Trialing,  Operation.MarkPastDue,     SubscriptionStatus.PastDue },
```

Rode: **vermelho**, nos dois testes. Agora a correção, no `Subscription.cs`:

```csharp
        [SubscriptionStatus.Trialing] = [SubscriptionStatus.Active, SubscriptionStatus.PastDue, SubscriptionStatus.Canceled],
```

Rode: **verde**. Atualize também o diagrama Mermaid da seção 1.6.1, acrescentando `Trialing --> PastDue: MarkPastDue (trial acabou sem pagamento)`.

> **Isso é o ciclo funcionando, e não uma falha.** A especificação executável (a tabela de 25 casos) tornou a mudança **explícita** e **revisável**: o *diff* mostra exatamente qual transição mudou e por quê. Sem ela, a correção seria um `if` escondido em algum handler. Em entrevista, "o teste de especificação pegou uma decisão de negócio que precisava mudar" é uma história melhor do que "nunca tivemos bugs".

### 6.9.2 Suspender quando a régua desiste

O Billing agora publica `InvoiceUncollectibleV1`, e o Subscriptions precisa suspender a assinatura. A regra tem que tolerar eventos fora de ordem:

| Situação quando o evento chega | Resultado esperado |
|---|---|
| `PastDue` (o normal) | Suspende |
| `Active` ou `Trialing` (o `InvoiceOverdueV1` ainda está no retry) | Passa por `PastDue` e suspende: a máquina de estados não permite pular |
| O período já foi pago (o pagamento chegou antes) | Nada |
| Já suspensa ou cancelada | Nada |

#### 🔴 Red

Acrescente ao `SubscriptionLifecycleTests.cs`:

```csharp
    // ---------- SuspendForNonPayment ----------

    [Fact(DisplayName = nameof(SuspendForNonPayment_WhenPastDue_ShouldSuspend))]
    [Trait("Domain", "Subscription")]
    public void SuspendForNonPayment_WhenPastDue_ShouldSuspend()
    {
        var subscription = new SubscriptionBuilder().InStatus(SubscriptionStatus.PastDue).Build();

        subscription.SuspendForNonPayment(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Suspended);
        subscription.DomainEvents.Single().ShouldBeOfType<SubscriptionSuspended>();
    }

    [Fact(DisplayName = nameof(SuspendForNonPayment_WhenActive_ShouldPassThroughPastDue))]
    [Trait("Domain", "Subscription")]
    public void SuspendForNonPayment_WhenActive_ShouldPassThroughPastDue()
    {
        var subscription = new SubscriptionBuilder().Build();

        subscription.SuspendForNonPayment(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Suspended);
        subscription.DomainEvents.Select(e => e.GetType())
            .ShouldBe(new[] { typeof(SubscriptionPastDue), typeof(SubscriptionSuspended) });
    }

    [Fact(DisplayName = nameof(SuspendForNonPayment_WhenPeriodAlreadyPaid_ShouldBeNoOp))]
    [Trait("Domain", "Subscription")]
    public void SuspendForNonPayment_WhenPeriodAlreadyPaid_ShouldBeNoOp()
    {
        var subscription = new SubscriptionBuilder().Build();
        subscription.RegisterPayment(0, TestClock.Now);
        subscription.ClearDomainEvents();

        subscription.SuspendForNonPayment(0, TestClock.Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        subscription.DomainEvents.ShouldBeEmpty();
    }

    [Theory(DisplayName = nameof(SuspendForNonPayment_WhenSuspendedOrCanceled_ShouldBeNoOp))]
    [Trait("Domain", "Subscription")]
    [InlineData(SubscriptionStatus.Suspended)]
    [InlineData(SubscriptionStatus.Canceled)]
    public void SuspendForNonPayment_WhenSuspendedOrCanceled_ShouldBeNoOp(SubscriptionStatus status)
    {
        var subscription = new SubscriptionBuilder().InStatus(status).Build();

        subscription.SuspendForNonPayment(1, TestClock.Now);

        subscription.Status.ShouldBe(status);
        subscription.DomainEvents.ShouldBeEmpty();
    }
```

#### 🟢 Green

No `Subscription.cs`, logo depois do método `Suspend`:

```csharp
    /// <summary>
    /// A régua de cobrança desistiu da fatura do período. Tolera eventos fora de ordem:
    /// ignora períodos já pagos e passa por PastDue se o vencimento ainda não tinha chegado.
    /// </summary>
    public void SuspendForNonPayment(int periodIndex, DateTimeOffset now)
    {
        EnsureValidPeriodIndex(periodIndex);

        if (periodIndex <= LastPaidPeriodIndex)
            return;

        if (Status is SubscriptionStatus.Suspended or SubscriptionStatus.Canceled)
            return;

        MarkPastDue(periodIndex, now);
        Suspend(now);
    }
```

Rode: **verde**. Repare que o método **reutiliza** `MarkPastDue` e `Suspend`, com toda a validação da máquina de estados: nenhuma transição nova foi inventada.

Agora a Application. Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Subscriptions/SuspendForNonPayment/SuspendSubscriptionForNonPaymentCommand.cs`:

```csharp
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.SuspendForNonPayment;

public sealed record SuspendSubscriptionForNonPaymentCommand(
    TenantId TenantId,
    SubscriptionId SubscriptionId,
    int PeriodIndex) : ICommand;

public sealed class SuspendSubscriptionForNonPaymentCommandValidator
    : AbstractValidator<SuspendSubscriptionForNonPaymentCommand>
{
    public SuspendSubscriptionForNonPaymentCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.SubscriptionId).NotEmpty();
        RuleFor(command => command.PeriodIndex).GreaterThanOrEqualTo(0);
    }
}

public sealed class SuspendSubscriptionForNonPaymentCommandHandler(
    ISubscriptionRepository subscriptionRepository,
    TimeProvider timeProvider) : ICommandHandler<SuspendSubscriptionForNonPaymentCommand>
{
    public async Task<Result> Handle(SuspendSubscriptionForNonPaymentCommand command, CancellationToken cancellationToken)
    {
        var subscription = await subscriptionRepository.GetByIdAsync(
            command.TenantId, command.SubscriptionId, cancellationToken);

        if (subscription is null)
            return SubscriptionErrors.NotFound(command.SubscriptionId);

        subscription.SuspendForNonPayment(command.PeriodIndex, timeProvider.GetUtcNow());
        return Result.Success();
    }
}
```

No `InvoiceEventHandlers.cs` do Subscriptions (seção 5.6.2), acrescente o `using Recorra.Subscriptions.Application.Subscriptions.SuspendForNonPayment;` e o handler:

```csharp
/// <summary>A régua do Billing desistiu → assinatura suspensa.</summary>
public sealed class InvoiceUncollectibleV1Handler(ISender sender) : IIntegrationEventHandler<InvoiceUncollectibleV1>
{
    public Task<Result> Handle(InvoiceUncollectibleV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new SuspendSubscriptionForNonPaymentCommand(
                new TenantId(integrationEvent.TenantId),
                new SubscriptionId(integrationEvent.SubscriptionId),
                integrationEvent.PeriodIndex),
            cancellationToken);
    }
}
```

Nada mais a registrar: o `AddIntegrationEventHandlers` encontra o handler novo por varredura, e o consumidor do Subscriptions já escuta `billing.invoice.v1`. Rode `dotnet test` na solução inteira: verde.

**O ciclo completo, fechado:**

```
Billing: régua desiste ──InvoiceUncollectibleV1──► Subscriptions: suspende
Subscriptions ──SubscriptionSuspendedV1──► Billing: pausa a agenda (sem faturas novas)
Cliente paga ──InvoicePaidV1──► Subscriptions: reativa
Subscriptions ──SubscriptionReactivatedV1──► Billing: retoma a agenda, sem cobrar os meses de suspensão
```

```bash
git add .
git commit -m "feat(subscriptions): trial vencido vira inadimplente e suspensao pela regua do billing"
```

---
## 6.10 Testes de concorrência

Os testes de unidade provaram a lógica. Agora vamos provar o que só um banco e um Redis de verdade podem provar: **várias réplicas ao mesmo tempo não duplicam nada**, e uma corrida entre pagamento e régua termina num estado correto.

### 6.10.1 Um ambiente de teste compartilhado, mas sem paralelismo

Nos testes do Subscriptions (Parte 3), cada teste usava um tenant novo e ninguém via os dados de ninguém. **Aqui isso não funciona:** os jobs são *cross-tenant* (eles faturam **todos** os merchants), então um teste veria as agendas de outro. A solução:

- todos os testes do Billing ficam numa **única coleção** do xUnit, e testes de uma mesma coleção nunca rodam em paralelo;
- cada teste começa **limpando** as tabelas (`TRUNCATE`).

Crie `services/billing/tests/Recorra.Billing.IntegrationTests/Infrastructure/BillingFixture.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Recorra.Billing.Application;
using Recorra.Billing.Infra.Data;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.Billing.Worker.Jobs;
using Recorra.BuildingBlocks.Infrastructure.Locking;
using Recorra.BuildingBlocks.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace Recorra.Billing.IntegrationTests.Infrastructure;

/// <summary>Postgres + Redis reais e a mesma composição do Worker (sem Kafka).</summary>
public sealed class BillingFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17")
        .WithDatabase("recorra_billing_tests")
        .WithUsername("recorra")
        .WithPassword("recorra")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder().WithImage("redis:7.4").Build();

    private ServiceProvider? _services;

    /// <summary>26/11/2026 12:00 UTC = 09:00 em São Paulo. Cada teste ajusta o que precisar.</summary>
    public static readonly DateTimeOffset Start = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    public ManualTimeProvider Clock { get; } = new(Start);

    public IServiceProvider Services => _services ?? throw new InvalidOperationException("Fixture não inicializada.");

    public TransactionalCommandRunner<BillingDbContext> Runner =>
        Services.GetRequiredService<TransactionalCommandRunner<BillingDbContext>>();

    public InvoiceIssuingJob IssuingJob => Services.GetRequiredService<InvoiceIssuingJob>();

    public DunningJob DunningJob => Services.GetRequiredService<DunningJob>();

    public IDistributedLock Lock => Services.GetRequiredService<IDistributedLock>();

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _redis.StartAsync());

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(Clock);   // antes: os TryAdd das camadas o respeitam
        services.AddBillingApplication();
        services.AddBillingInfrastructure(_postgres.GetConnectionString());
        services.AddRedisDistributedLock(_redis.GetConnectionString());
        services.Configure<BillingJobsOptions>(options =>
        {
            options.BatchSize = 25;          // lotes pequenos: muitos lotes, mais chance de colisão
            options.IssuingParallelism = 4;
        });

        // Os jobs como objetos comuns: os testes chamam RunOnceAsync, sem o laço do BackgroundService.
        services.AddSingleton<InvoiceIssuingJob>();
        services.AddSingleton<DunningJob>();

        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        await using var dbContext = CreateDbContext();
        await dbContext.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_services is not null)
            await _services.DisposeAsync();

        await Task.WhenAll(_postgres.DisposeAsync().AsTask(), _redis.DisposeAsync().AsTask());
    }

    public BillingDbContext CreateDbContext()
    {
        var builder = new DbContextOptionsBuilder<BillingDbContext>();
        BillingDbContextOptions.Configure(builder, _postgres.GetConnectionString());
        return new BillingDbContext(builder.Options);
    }

    /// <summary>Jobs são cross-tenant: cada teste começa com as tabelas vazias.</summary>
    public async Task ResetAsync()
    {
        Clock.SetUtcNow(Start);

        await using var dbContext = CreateDbContext();
        await dbContext.Database.ExecuteSqlRawAsync("""
            TRUNCATE billing.dunning_processes, billing.invoices, billing.billing_schedules,
                     messaging.outbox_messages, messaging.inbox_messages
            """);
    }
}

[CollectionDefinition(nameof(BillingCollection))]
public sealed class BillingCollection : ICollectionFixture<BillingFixture>
{
}

/// <summary>
/// Relógio que o teste ajusta livremente, inclusive para trás (o FakeTimeProvider da Parte 2
/// só anda para frente, e aqui cada teste volta ao início).
/// </summary>
public sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _utcNow = start;

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void SetUtcNow(DateTimeOffset value) => _utcNow = value;
}
```

Crie `services/billing/tests/Recorra.Billing.IntegrationTests/Infrastructure/BillingTestBase.cs`:

```csharp
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Schedules;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.IntegrationTests.Infrastructure;

[Collection(nameof(BillingCollection))]
public abstract class BillingTestBase(BillingFixture fixture) : IAsyncLifetime
{
    protected BillingFixture Fixture { get; } = fixture;

    public Task InitializeAsync() => Fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Agendas mensais com âncora em 01/12 e 5 dias de antecedência: vencem em 26/11.</summary>
    protected async Task<IReadOnlyList<BillingSchedule>> SeedSchedulesAsync(int count, TenantId? tenantId = null)
    {
        var tenant = tenantId ?? TenantId.New();
        var schedules = Enumerable.Range(0, count)
            .Select(_ => BillingSchedule.Create(
                new SubscriptionId(Guid.CreateVersion7()),
                tenant,
                new CustomerId(Guid.CreateVersion7()),
                Money.Of(149.90m),
                BillingCycle.Monthly,
                new DateOnly(2026, 12, 1),
                leadDays: 5,
                BillingFixture.Start))
            .ToList();

        await using var dbContext = Fixture.CreateDbContext();
        dbContext.Schedules.AddRange(schedules);
        await dbContext.SaveChangesAsync();
        return schedules;
    }
}
```

> **`[Collection]` na classe base** vale para todas as classes de teste que herdam dela. Assim, ninguém esquece de colocar um teste novo na coleção certa (e de ganhar o `TRUNCATE`).

### 6.10.2 Faturamento com várias "réplicas"

Crie `services/billing/tests/Recorra.Billing.IntegrationTests/Jobs/InvoiceIssuingTests.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.Billing.IntegrationTests.Infrastructure;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Infrastructure.Outbox;
using Recorra.Contracts.Billing;

namespace Recorra.Billing.IntegrationTests.Jobs;

public sealed class InvoiceIssuingTests(BillingFixture fixture) : BillingTestBase(fixture)
{
    private const int Schedules = 300;

    [Fact(DisplayName = nameof(ThreeReplicasAtOnce_ShouldIssueEachPeriodExactlyOnce))]
    [Trait("Integration", "Concurrency")]
    public async Task ThreeReplicasAtOnce_ShouldIssueEachPeriodExactlyOnce()
    {
        await SeedSchedulesAsync(Schedules);

        // Três "pods", cada um com 4 lotes em paralelo: 12 transações disputando 300 agendas.
        var results = await Task.WhenAll(
            Fixture.IssuingJob.RunOnceAsync(CancellationToken.None),
            Fixture.IssuingJob.RunOnceAsync(CancellationToken.None),
            Fixture.IssuingJob.RunOnceAsync(CancellationToken.None));

        results.Sum().ShouldBe(Schedules);   // cada agenda processada por exatamente um lote

        await using var dbContext = Fixture.CreateDbContext();
        (await dbContext.Invoices.CountAsync()).ShouldBe(Schedules);
        (await dbContext.Invoices.Select(invoice => invoice.SubscriptionId).Distinct().CountAsync()).ShouldBe(Schedules);
        (await dbContext.Schedules.AllAsync(schedule => schedule.NextPeriodIndex == 1)).ShouldBeTrue();
        (await dbContext.Set<OutboxMessage>().CountAsync(message => message.EventType == nameof(InvoiceIssuedV1)))
            .ShouldBe(Schedules);
    }

    [Fact(DisplayName = nameof(RunningAgainTheSameDay_ShouldIssueNothing))]
    [Trait("Integration", "Concurrency")]
    public async Task RunningAgainTheSameDay_ShouldIssueNothing()
    {
        await SeedSchedulesAsync(10);
        await Fixture.IssuingJob.RunOnceAsync(CancellationToken.None);

        var secondRun = await Fixture.IssuingJob.RunOnceAsync(CancellationToken.None);

        secondRun.ShouldBe(0);
        await using var dbContext = Fixture.CreateDbContext();
        (await dbContext.Invoices.CountAsync()).ShouldBe(10);
    }

    [Fact(DisplayName = nameof(UniqueConstraint_ShouldRejectASecondInvoiceForTheSamePeriod))]
    [Trait("Integration", "Concurrency")]
    public async Task UniqueConstraint_ShouldRejectASecondInvoiceForTheSamePeriod()
    {
        // A última linha de defesa: mesmo que o código erre, o banco recusa.
        var schedule = (await SeedSchedulesAsync(1)).Single();
        await Fixture.IssuingJob.RunOnceAsync(CancellationToken.None);

        await using var scope = Fixture.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BillingDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        dbContext.Invoices.Add(Invoice.Issue(
            schedule.TenantId, schedule.Id, schedule.CustomerId,
            BillingPeriod.For(schedule.BillingAnchor, schedule.Cycle, 0),
            Money.Of(149.90m), BillingFixture.Start));

        var exception = await Should.ThrowAsync<UniqueConstraintViolationException>(
            () => unitOfWork.CommitAsync(CancellationToken.None));
        exception.ConstraintName.ShouldBe("ux_invoices_subscription_period");
    }
}
```

> **Este teste falharia se...** você tirasse o `SKIP LOCKED` (os lotes esperariam uns pelos outros, mas ainda funcionaria, só mais devagar), tirasse o `FOR UPDATE` (duas réplicas reservariam as mesmas agendas, e o `results.Sum()` passaria de 300, ou o commit bateria no índice único) ou tirasse o `EnsureInTransaction` junto com o `TransactionalCommandRunner` (o lock seria solto imediatamente). Experimente: apague o `FOR UPDATE SKIP LOCKED` da consulta, rode o teste e veja-o falhar. **Um teste de concorrência que você nunca viu falhar não prova nada.**

### 6.10.3 A corrida entre o pagamento e a régua

O cenário da seção 6.3.6, montado passo a passo para ser **determinístico** (corridas reais são aleatórias; um teste não pode depender da sorte):

```
  Pagamento (scope A)                         Régua (job)
  lê fatura (Overdue, xmin=10)
  lê régua (Running, último passo)
  MarkPaid + Resolve, ainda sem gravar
                                              reserva a régua, executa "desistir"
                                              fatura → Uncollectible (xmin=11)  COMMIT
  COMMIT → UPDATE ... WHERE xmin = 10
           → 0 linhas → ConcurrencyConflict ❌
  repete o comando (como faria o retry do consumidor ou o cliente da API)
  lê fatura (Uncollectible) → MarkPaid → Paid ✅
```

Crie `services/billing/tests/Recorra.Billing.IntegrationTests/Jobs/DunningTests.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Recorra.Billing.Application.Invoices.PayInvoice;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.IntegrationTests.Infrastructure;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Infrastructure.Outbox;
using Recorra.Contracts.Billing;

namespace Recorra.Billing.IntegrationTests.Jobs;

public sealed class DunningTests(BillingFixture fixture) : BillingTestBase(fixture)
{
    // Âncora 01/12 → vence 01/12. Datas em UTC ao meio-dia (09:00 em São Paulo).
    private static readonly DateTimeOffset DayAfterDue = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GiveUpDay = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact(DisplayName = nameof(UnpaidInvoice_ShouldBecomeOverdueAndRequestARetry))]
    [Trait("Integration", "Dunning")]
    public async Task UnpaidInvoice_ShouldBecomeOverdueAndRequestARetry()
    {
        await SeedSchedulesAsync(1);
        await Fixture.IssuingJob.RunOnceAsync(CancellationToken.None);

        Fixture.Clock.SetUtcNow(DayAfterDue);
        await Fixture.DunningJob.RunOnceAsync(CancellationToken.None);

        await using var dbContext = Fixture.CreateDbContext();
        var invoice = await dbContext.Invoices.SingleAsync();
        invoice.Status.ShouldBe(InvoiceStatus.Overdue);

        var process = await dbContext.DunningProcesses.SingleAsync();
        process.RetryAttempts.ShouldBe(1);
        process.NextActionOn.ShouldBe(new DateOnly(2026, 12, 4));

        var events = await dbContext.Set<OutboxMessage>().Select(message => message.EventType).ToListAsync();
        events.ShouldContain(nameof(InvoiceOverdueV1));
        events.ShouldContain(nameof(InvoiceChargeRetryRequestedV1));
    }

    [Fact(DisplayName = nameof(PaymentLosingTheRaceToTheGiveUp_ShouldStillEndPaid))]
    [Trait("Integration", "Dunning")]
    public async Task PaymentLosingTheRaceToTheGiveUp_ShouldStillEndPaid()
    {
        // Prepara: fatura vencida, régua no último passo (as 3 retentativas já foram feitas).
        await SeedSchedulesAsync(1);
        await Fixture.IssuingJob.RunOnceAsync(CancellationToken.None);
        Fixture.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        await Fixture.DunningJob.RunOnceAsync(CancellationToken.None);   // vence + D+1, D+3, D+5 de uma vez

        Fixture.Clock.SetUtcNow(GiveUpDay);
        Invoice invoice;
        await using (var dbContext = Fixture.CreateDbContext())
            invoice = await dbContext.Invoices.AsNoTracking().SingleAsync();

        // A: o pagamento lê e altera, mas ainda não gravou.
        await using var paymentScope = Fixture.Services.CreateAsyncScope();
        var invoices = paymentScope.ServiceProvider.GetRequiredService<IInvoiceRepository>();
        var dunning = paymentScope.ServiceProvider.GetRequiredService<IDunningProcessRepository>();
        var unitOfWork = paymentScope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var loaded = await invoices.GetByIdAsync(invoice.TenantId, invoice.Id, CancellationToken.None);
        loaded!.MarkPaid("E2E-RACE", GiveUpDay);
        (await dunning.GetByInvoiceAsync(invoice.Id, CancellationToken.None))!.Resolve(GiveUpDay);

        // B: a régua desiste e grava primeiro.
        await Fixture.DunningJob.RunOnceAsync(CancellationToken.None);

        // A grava: o xmin mudou.
        await Should.ThrowAsync<ConcurrencyConflictException>(() => unitOfWork.CommitAsync(CancellationToken.None));

        // A repete o comando inteiro, do zero (um minuto depois, como faria o retry do consumidor).
        Fixture.Clock.SetUtcNow(GiveUpDay.AddMinutes(1));
        var retry = await Fixture.Runner.SendAsync(
            new PayInvoiceCommand(invoice.TenantId, invoice.Id, "E2E-RACE"), CancellationToken.None);
        retry.IsSuccess.ShouldBeTrue();

        await using var verify = Fixture.CreateDbContext();
        (await verify.Invoices.SingleAsync()).Status.ShouldBe(InvoiceStatus.Paid);
        (await verify.DunningProcesses.SingleAsync()).Status.ShouldBe(DunningStatus.Exhausted);

        var events = await verify.Set<OutboxMessage>()
            .OrderBy(message => message.OccurredAt)
            .Select(message => message.EventType)
            .ToListAsync();
        events.ShouldContain(nameof(InvoiceUncollectibleV1));
        events.Last().ShouldBe(nameof(InvoicePaidV1));   // o Subscriptions suspende e, em seguida, reativa
    }
}
```

> **O estado final é o que importa.** A régua desistiu e o Subscriptions vai suspender a assinatura por alguns segundos; logo depois, o `InvoicePaidV1` a reativa. Para o cliente, o resultado é correto: pagou, está ativo. Em sistemas distribuídos, buscar "nunca passar por um estado intermediário estranho" costuma exigir locks globais caros; buscar "sempre **convergir** para o estado certo" é viável e é o que fizemos. Essa frase vale uma entrevista.

### 6.10.4 O lock do Redis

Crie `services/billing/tests/Recorra.Billing.IntegrationTests/Locking/RedisDistributedLockTests.cs`:

```csharp
using Recorra.Billing.IntegrationTests.Infrastructure;

namespace Recorra.Billing.IntegrationTests.Locking;

public sealed class RedisDistributedLockTests(BillingFixture fixture) : BillingTestBase(fixture)
{
    [Fact(DisplayName = nameof(TryAcquire_WhenHeld_ShouldFailForOthers))]
    [Trait("Integration", "Lock")]
    public async Task TryAcquire_WhenHeld_ShouldFailForOthers()
    {
        var resource = NewResource();

        await using var first = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);
        var second = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);

        first.ShouldNotBeNull();
        second.ShouldBeNull();
    }

    [Fact(DisplayName = nameof(Release_ShouldAllowTheNextOwner))]
    [Trait("Integration", "Lock")]
    public async Task Release_ShouldAllowTheNextOwner()
    {
        var resource = NewResource();

        var first = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);
        await first!.DisposeAsync();

        await using var second = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);
        second.ShouldNotBeNull();
    }

    [Fact(DisplayName = nameof(ExpiredOwner_CannotRenewOrReleaseTheNewOwnersLock))]
    [Trait("Integration", "Lock")]
    public async Task ExpiredOwner_CannotRenewOrReleaseTheNewOwnersLock()
    {
        var resource = NewResource();

        // A pega o lock por 300 ms e "pausa" (GC, rede) por mais tempo que isso.
        var ownerA = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromMilliseconds(300), CancellationToken.None);
        await Task.Delay(TimeSpan.FromMilliseconds(700));

        // B entra, porque o lease de A expirou.
        await using var ownerB = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);
        ownerB.ShouldNotBeNull();

        // A acorda: não consegue renovar, e o Dispose dele NÃO apaga o lock de B (o token é diferente).
        (await ownerA!.RenewAsync(TimeSpan.FromSeconds(30), CancellationToken.None)).ShouldBeFalse();
        await ownerA.DisposeAsync();

        var ownerC = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);
        ownerC.ShouldBeNull();
    }

    [Fact(DisplayName = nameof(Renew_WhileHeld_ShouldExtendTheLease))]
    [Trait("Integration", "Lock")]
    public async Task Renew_WhileHeld_ShouldExtendTheLease()
    {
        var resource = NewResource();

        await using var owner = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromMilliseconds(300), CancellationToken.None);
        (await owner!.RenewAsync(TimeSpan.FromSeconds(30), CancellationToken.None)).ShouldBeTrue();
        await Task.Delay(TimeSpan.FromMilliseconds(700));

        var other = await Fixture.Lock.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None);
        other.ShouldBeNull();
    }

    private static string NewResource() => $"tests:{Guid.NewGuid():N}";
}
```

> **O terceiro teste é o problema do "processo que pausa"**, o motivo de o lock do Redis ser só de eficiência. Ele mostra as duas proteções que funcionam (renovar e liberar só com o próprio token) e, por omissão, a que **não** existe: se o processo A, ao acordar, fosse direto escrever no banco sem perguntar nada ao lock, ninguém o impediria. Quem impede é o banco (`SKIP LOCKED`, `xmin`, índices únicos).

### 6.10.5 Rodando

```bash
dotnet test services/billing/tests/Recorra.Billing.IntegrationTests
```

O primeiro run baixa as imagens `postgres:17` e `redis:7.4` (se ainda não estiverem na sua máquina) e leva alguns segundos para subir os containers. Depois, os testes em si rodam rápido.

> 💡 **Máquina com pouca memória?** Os testes sobem **seus próprios** containers, separados dos do `docker compose`. Se a máquina estiver no limite, pare o compose (`docker compose -f deploy/docker/docker-compose.infra.yml stop`) antes de rodar os testes de integração.

```bash
git add .
git commit -m "test(billing): concorrencia do faturamento, corrida pagamento x regua e lock do redis"
```

---

## 6.11 Verificação manual: o ciclo inteiro

Suba a infraestrutura e três processos, cada um num terminal (ou, no Visual Studio, em **Vários projetos de inicialização**):

```bash
docker compose -f deploy/docker/docker-compose.infra.yml up -d

dotnet run --project services/subscriptions/src/Recorra.Subscriptions.Api --launch-profile http   # :5030
dotnet run --project services/billing/src/Recorra.Billing.Worker
dotnet run --project services/billing/src/Recorra.Billing.Api --launch-profile http             # :5040
```

Crie `services/billing/src/Recorra.Billing.Api/Recorra.Billing.Api.http`:

```http
@baseUrl = http://localhost:5040
@tenant = 0192f8a0-0000-7000-8000-000000000001
@subscriptionId = <id da assinatura criada no Subscriptions>
@invoiceId = <id da fatura>

### Faturas da assinatura
GET {{baseUrl}}/v1/invoices?subscriptionId={{subscriptionId}}
X-Tenant-Id: {{tenant}}

### Baixa manual (rode duas vezes: a segunda não muda nada)
POST {{baseUrl}}/v1/invoices/{{invoiceId}}/payments
X-Tenant-Id: {{tenant}}
Content-Type: application/json

{ "paymentReference": "E2E-MANUAL-0001" }

### Pagamento em duplicidade (outra referência): gera InvoiceRefundRequiredV1
POST {{baseUrl}}/v1/invoices/{{invoiceId}}/payments
X-Tenant-Id: {{tenant}}
Content-Type: application/json

{ "paymentReference": "E2E-MANUAL-0002" }
```

**1. Assinatura → agenda → fatura.** Pelo `.http` do Subscriptions, crie um plano **sem trial**, um cliente e uma assinatura começando **hoje**, com o mesmo `X-Tenant-Id` acima. Em até ~10 segundos:
- no log do Worker: `Faturamento: 1 agendas processadas`;
- no Kafka UI, em `billing.invoice.v1`: um `InvoiceIssuedV1` com a chave igual ao Id da assinatura;
- no `.http` do Billing: a fatura em `Open`, com `dueDate` igual a hoje.

> **Por que a fatura saiu na hora, se a antecedência é de 5 dias?** A assinatura começou hoje, então a data de emissão do período 0 (hoje − 5) já passou. Para o **primeiro** período de uma assinatura imediata, a cobrança não tem como respeitar a antecedência do Pix Automático; na Parte 7, ele será cobrado por Pix imediato, e o Automático vale a partir do período 1.

**2. Pagamento.** Rode a baixa manual. Em seguida:
- `InvoicePaidV1` em `billing.invoice.v1`;
- no Subscriptions, `GET /v1/subscriptions/{id}`: `lastPaidPeriodIndex` passou a `0`.

Rode a mesma baixa de novo: `204`, e **nenhum** evento novo. Rode a de outra referência: aparece um `InvoiceRefundRequiredV1` com `reason: duplicate_payment`.

**3. A régua, com o relógio adiantado.** Crie uma segunda assinatura e espere a fatura dela aparecer. Pare o Worker (`Ctrl+C`) e suba-o de novo **um dia no futuro**:

```bash
dotnet run --project services/billing/src/Recorra.Billing.Worker -- --Clock:OffsetDays=1
```

- `InvoiceOverdueV1` e `InvoiceChargeRetryRequestedV1` (`attempt: 1`) em `billing.invoice.v1`;
- no Subscriptions, a assinatura passa a `PastDue`.

Pare e suba de novo com `--Clock:OffsetDays=7`:

- mais duas retentativas (D+3 e D+5) e o `InvoiceUncollectibleV1`;
- o Subscriptions suspende (`Suspended`) e publica `SubscriptionSuspendedV1`;
- o Billing consome e **pausa** a agenda:

```bash
docker exec -it recorra-postgres psql -U recorra -d recorra_billing \
  -c "SELECT subscription_id, status, next_period_index FROM billing.billing_schedules;"
```

**4. A recuperação.** Faça a baixa manual da fatura incobrável. A fatura vira `Paid`, o Subscriptions **reativa** a assinatura (`SubscriptionReactivatedV1`) e o Billing **retoma** a agenda. Confira de novo no `psql`: `status = Active`.

**5. O lock.** Com o Worker rodando, abra um segundo terminal e suba **outra** instância do Worker. As duas emitem faturas (se houver), mas só uma loga as rodadas da régua; a outra fica em silêncio (o log "Outra réplica está rodando a régua" é `Debug`). Derrube a primeira: em até 2 minutos (o lease), a segunda assume a régua.

> **E se algo der errado?** Os mesmos lugares de sempre: o log do Worker; as tabelas `messaging.outbox_messages` (`last_error`) e `messaging.inbox_messages`; e o tópico `billing.subscription-events.dlq` no Kafka UI, com o erro no cabeçalho `error`.

---

## ✅ Checklist da Parte 6

- [ ] `BuildingBlocks.Api` extraído; Subscriptions continua verde (incluindo os E2E)
- [ ] `EfUnitOfWork<T>`, conversores e `TransactionalCommandRunner<T>` nos building blocks
- [ ] `InboxMessageProcessor` tratando `Conflict` como transitório
- [ ] Contratos novos do Billing publicados no mesmo tópico, sem quebrar o Subscriptions
- [ ] `BillingSchedule`, `Invoice`, `DunningPolicy` e `DunningProcess` com TDD
- [ ] Sei explicar a duplicação deliberada do `BillingPeriod` e como a mesma tabela de testes a protege
- [ ] Casos de uso: agenda, emissão em lote, vencimento, régua e baixa
- [ ] Reserva de trabalho com `SELECT *, xmin ... FOR UPDATE SKIP LOCKED` dentro de transação explícita
- [ ] Índice único `(subscription_id, period_index)` e índices parciais da varredura
- [ ] `ParallelDrain` com `SemaphoreSlim`, e sei por que concorrência sem limite derruba o banco
- [ ] Lock do Redis com lease, token e scripts Lua; sei a diferença entre lock de eficiência e de correção
- [ ] Saga da régua orquestrada, e sei quando escolheria coreografia
- [ ] Worker separado da API; relógio deslocável só em desenvolvimento
- [ ] Ajustes no Subscriptions: `Trialing → PastDue` e `SuspendForNonPayment`
- [ ] Testes de integração: 3 réplicas sem duplicar, corrida pagamento × régua, lock
- [ ] Verificação manual do ciclo: emissão, pagamento, régua, suspensão e reativação

---

## 🎤 Perguntas de entrevista desta parte

**1. "Como você garante que o job de faturamento não cobra duas vezes, mesmo com várias réplicas?"**
> Em três camadas. Primeiro, cada réplica reserva lotes de agendas com `SELECT ... FOR UPDATE SKIP LOCKED` dentro de uma transação, então duas réplicas nunca pegam a mesma agenda. Segundo, a fatura e o avanço da agenda são gravados na mesma transação, então não existe "fatura emitida, mas agenda não avançou". Terceiro, um índice único em `(subscription_id, period_index)` faz o banco recusar uma segunda fatura do mesmo período, mesmo que o código erre. Além disso, os eventos saem pelo Outbox e os consumidores deduplicam pelo Inbox.

**2. "Se o job cair no meio, como ele retoma?"**
> Não há checkpoint separado: o estado das agendas **é** o checkpoint. Cada lote é uma transação que grava as faturas e avança as agendas juntos. Se o processo cair no meio de um lote, o Postgres desfaz aquela transação e solta os locks, e a próxima varredura reserva as mesmas agendas. Os lotes anteriores já estão confirmados. Nada fica pela metade e nada se repete.

**3. "Por que `SKIP LOCKED` e não particionar por hash entre as réplicas?"**
> Porque divide o trabalho dinamicamente. Com partições fixas, um pod lento ou morto deixa a fatia dele parada, e escalar exige redistribuir as fatias. Com `SKIP LOCKED`, quem está livre pega o próximo lote: é work stealing sem configuração, e escalar é só subir mais pods. O custo é manter uma transação aberta durante o lote, e por isso os lotes são pequenos.

**4. "Quando você usaria um lock distribuído? E por que o seu é no Redis?"**
> Separo em lock de eficiência e de correção. No Recorra, todo lock é de eficiência: evita que dez pods façam a mesma varredura a cada minuto, mas, se falhar, o resultado é só trabalho repetido, porque a correção já está no banco. Para isso, um `SET NX PX` no Redis com token aleatório e liberação por script Lua basta. Para correção, um lock com timeout nunca é suficiente sozinho: um processo pode pausar depois de adquirir o lock, o lock expira e dois escrevem. A correção tem que vir de quem recebe a escrita: índice único, token de concorrência ou fencing token.

**5. "Para que serve o `SemaphoreSlim`? Por que não um `lock`?"**
> Para limitar concorrência assíncrona dentro de um processo. O `lock` não permite `await` dentro dele e bloqueia threads. No job, uso o semáforo para rodar no máximo N lotes ao mesmo tempo por pod: sem limite, mil lotes simultâneos pediriam mil conexões a um pool de cem, e o banco recusaria conexões até de outros serviços. Os cuidados são liberar a vaga sempre num `finally` e nunca descartar o semáforo com tarefas em voo.

**6. "Orquestração ou coreografia para uma saga?"**
> Depende do fluxo. Coreografia para fluxos curtos e estáveis: fatura paga, assinatura renova. Orquestração para processos longos, com estado, prazos e regras que mudam: a régua de cobrança é orquestrada por um process manager no Billing, com a política em um lugar só, o estado consultável numa tabela e os prazos num campo `next_action_on` varrido por um job. O risco da orquestração é o orquestrador concentrar lógica demais; o da coreografia é o fluxo ficar invisível.

**7. "E se o pagamento chegar exatamente quando a régua desiste da fatura?"**
> Os dois alteram a mesma fatura, e a concorrência otimista com `xmin` faz um deles falhar no commit. O que falhou é repetido e encontra o novo estado. Se o pagamento perdeu, ele encontra a fatura incobrável, e incobrável pode ser paga. Se a régua perdeu, encontra a fatura paga e a régua resolvida. Nos dois casos converge para "paga". Tenho um teste de integração que monta essa corrida de forma determinística.

**8. "O que acontece se o cliente pagar duas vezes a mesma fatura?"**
> Depende da referência do pagamento. A mesma referência é o mesmo pagamento chegando de novo, como um webhook duplicado, e não faz nada. Uma referência diferente numa fatura já paga é dinheiro a mais: a fatura continua paga, mas o domínio registra `DuplicatePaymentReceived`, que vira um `InvoiceRefundRequiredV1` para o Payments estornar. Dinheiro recebido nunca é ignorado em silêncio.

**9. "Por que o Billing tem uma cópia dos dados da assinatura em vez de consultar o Subscriptions?"**
> Para não acoplar a disponibilidade. No dia 1, o job processa centenas de milhares de agendas; uma chamada por agenda faria o faturamento parar se o Subscriptions caísse, além de gerar um pico artificial nele. A agenda local é alimentada pelos eventos do Subscriptions, e o custo é a consistência eventual, que para cobrança mensal é irrelevante.

**10. "Como você testa código concorrente?"**
> Em duas camadas. A lógica, com testes de unidade, como o limite do `SemaphoreSlim` medido com contadores atômicos. O comportamento sob concorrência, com testes de integração contra Postgres e Redis reais via Testcontainers: três "réplicas" do job ao mesmo tempo sobre 300 agendas, verificando que saem exatamente 300 faturas. Para corridas específicas, monto a intercalação passo a passo, para o teste ser determinístico. E sempre quebro o código de propósito uma vez para ver o teste falhar.

---

**Próxima parte → Parte 7: Payments e o PSP simulado.** Nasce o serviço que fala com o "banco": um **PSP Simulator** com caos configurável (latência, falhas, webhooks duplicados e fora de ordem), a cobrança Pix imediata e o **Pix Automático** com mandato, os **webhooks de entrada** com validação HMAC e deduplicação, o consumo do `InvoiceIssuedV1` e do `InvoiceChargeRetryRequestedV1` que o Billing já publica, a baixa automática pelo mesmo `PayInvoice` e o estorno pedido pelo `InvoiceRefundRequiredV1`.
