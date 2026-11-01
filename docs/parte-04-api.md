# Parte 4 — API

> **Objetivo da parte:** expor os casos de uso por HTTP com ASP.NET Core, com controllers **finos** que não têm regra nenhuma: eles só traduzem HTTP em comando, chamam o `ISender` e traduzem o `Result` em HTTP.
>
> **Ao final você terá:**
> - o `Program.cs` compondo Application, Infra e API;
> - identificação do **tenant** por cabeçalho (provisória até a Parte 10) e isolamento garantido;
> - tradução de `Result` para status HTTP no padrão **ProblemDetails** (RFC 9457), com `code` estável em todo erro;
> - tratamento global de exceções sem vazar detalhes internos;
> - JSON com enums como texto, versionamento por URL e *health checks* de *liveness* e *readiness*;
> - um middleware de **`Idempotency-Key`** no estilo da Stripe, com reserva atômica no Postgres;
> - **testes End-to-End** com `WebApplicationFactory` e Postgres no Testcontainers.

> 🔧 **Compatibilidade:** pacotes em **9.0.4** (.NET 9). No .NET 10, use **10.0.x**.

---

## 4.0 O papel da API na arquitetura

```
HTTP  ──►  Controller  ──►  Comando/Consulta  ──►  ISender (pipeline + handler)  ──►  Result
                                                                                        │
HTTP  ◄──  ProblemDetails ou JSON  ◄──  ApiControllerBase.ToActionResult  ◄─────────────┘
```

**Regras da camada:**

1. **Controller não tem `if` de negócio.** Ele monta o comando, envia, traduz o resultado. Se um controller tem mais de ~5 linhas por ação, algo está no lugar errado.
2. **Contratos HTTP ≠ comandos.** O corpo da requisição é um `CreatePlanRequest` (só o que o cliente pode mandar). O comando (`CreatePlanCommand`) tem também o `TenantId`, que vem **da identidade de quem chama**, nunca do corpo.
3. **Todo erro tem o mesmo formato** (ProblemDetails) e um `code` estável, para o cliente da API tratar por programa.
4. **Nada interno vaza:** stack trace, mensagem de exceção, nome de tabela.

---

## 4.1 Complemento da Application: consultar um cliente

O `POST /v1/customers` vai devolver `201 Created` com o cabeçalho `Location` apontando para o cliente criado. Para isso, precisa existir um `GET /v1/customers/{id}`, e a Parte 2 não criou essa consulta. Vamos completá-la, nas três camadas.

### 4.1.1 Application

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Customers/ICustomerQueries.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Application.Customers;

public interface ICustomerQueries
{
    Task<CustomerResponse?> GetByIdAsync(TenantId tenantId, CustomerId customerId, CancellationToken cancellationToken);
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Customers/GetCustomer/GetCustomerQuery.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Application.Customers.GetCustomer;

public sealed record GetCustomerQuery(TenantId TenantId, CustomerId CustomerId) : IQuery<CustomerResponse>;

public sealed class GetCustomerQueryHandler(ICustomerQueries customerQueries)
    : IQueryHandler<GetCustomerQuery, CustomerResponse>
{
    public async Task<Result<CustomerResponse>> Handle(GetCustomerQuery query, CancellationToken cancellationToken)
    {
        var customer = await customerQueries.GetByIdAsync(query.TenantId, query.CustomerId, cancellationToken);

        return customer is null ? CustomerErrors.NotFound(query.CustomerId) : customer;
    }
}
```

### 4.1.2 Infra

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Queries/CustomerQueries.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Customers;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Queries;

internal sealed class CustomerQueries(SubscriptionsDbContext dbContext) : ICustomerQueries
{
    public Task<CustomerResponse?> GetByIdAsync(
        TenantId tenantId, CustomerId customerId, CancellationToken cancellationToken) =>
        dbContext.Customers
            .AsNoTracking()
            .Where(customer => customer.TenantId == tenantId && customer.Id == customerId)
            .Select(customer => new CustomerResponse(
                customer.Id.Value,
                customer.Name,
                customer.Document.Formatted,     // avaliado em memória, na projeção final
                customer.Document.Type,
                customer.Email.Value,
                customer.CreatedAt))
            .FirstOrDefaultAsync(cancellationToken);
}
```

No `DependencyInjection.cs` da Infra, registre junto das outras consultas:

```csharp
        services.AddScoped<ICustomerQueries, CustomerQueries>();
```

### 4.1.3 O teste de composição avisa

Rode `dotnet test`. O `ApplicationCompositionTests` (Parte 2) **falha**:

```
Unable to resolve service for type 'ICustomerQueries' while attempting to activate 'GetCustomerQueryHandler'.
```

É **exatamente** para isso que ele existe: um handler novo ganhou uma dependência que ninguém registrou no teste. Em produção, o mesmo erro só apareceria na primeira chamada a `GET /v1/customers/{id}`. Corrija acrescentando no construtor do `ApplicationCompositionTests`, junto dos outros dublês:

```csharp
        services.AddSingleton(Substitute.For<ICustomerQueries>());
```

(Acrescente também `using Recorra.Subscriptions.Application.Customers;` no topo.) Rode de novo: verde.

---

## 4.2 Pacotes e projeto da API

### 4.2.1 Versões

No `Directory.Packages.props`, acrescente ao grupo `API`:

```xml
  <ItemGroup Label="API">
    <PackageVersion Include="Microsoft.AspNetCore.OpenApi" Version="9.0.0" />
    <PackageVersion Include="Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore" Version="9.0.4" />
    <PackageVersion Include="Microsoft.AspNetCore.Mvc.Testing" Version="9.0.4" />
  </ItemGroup>
```

### 4.2.2 `Recorra.Subscriptions.Api.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">

  <ItemGroup>
    <PackageReference Include="Microsoft.AspNetCore.OpenApi" />
    <PackageReference Include="Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\Recorra.Subscriptions.Application\Recorra.Subscriptions.Application.csproj" />
    <ProjectReference Include="..\Recorra.Subscriptions.Infra.Data\Recorra.Subscriptions.Infra.Data.csproj" />
    <ProjectReference Include="..\Recorra.Subscriptions.Infra.Messaging\Recorra.Subscriptions.Infra.Messaging.csproj" />
  </ItemGroup>

</Project>
```

> O template tinha um `<Folder Include="Controllers\" />`; pode removê-lo, porque a pasta vai ter arquivos.

### 4.2.3 Estrutura

```
Recorra.Subscriptions.Api/
├── Program.cs
├── appsettings.json / appsettings.Development.json
├── Recorra.Subscriptions.Api.http        (requisições para testar no VS)
├── Contracts/          CreatePlanRequest, RegisterCustomerRequest, ...
├── Controllers/        ApiControllerBase, PlansController, CustomersController, SubscriptionsController
├── ErrorHandling/      GlobalExceptionHandler, InvalidModelStateFactory
├── Tenancy/            ICurrentTenant, CurrentTenant, TenantResolutionMiddleware
└── Idempotency/        IdempotencyMiddleware
```

---

## 4.3 Identificação do tenant (provisória)

Todo comando precisa do `TenantId`. De onde ele vem?

| Fonte | Seguro? |
|---|---|
| Corpo da requisição (`{"tenantId": "..."}`) | ❌ Qualquer um manda o id de outro merchant |
| Cabeçalho `X-Tenant-Id` | ❌ Igualmente forjável, **mas** fica isolado em um único lugar do código |
| *Claim* de um token (JWT) ou API key validada | ✅ Parte 10 |

Nesta parte, usamos o cabeçalho, sabendo que é provisório. O importante é a **abstração**: os controllers dependem de `ICurrentTenant`, e não do cabeçalho. Na Parte 10, só a implementação muda (passa a ler o token) e nenhum controller é tocado.

> ⚠️ **Nunca coloque essa versão em produção.** Ela existe para podermos construir e testar a API agora, e a segurança de verdade chega com o API Gateway.

Crie `services/subscriptions/src/Recorra.Subscriptions.Api/Tenancy/CurrentTenant.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Api.Tenancy;

/// <summary>O tenant (merchant) da requisição atual.</summary>
public interface ICurrentTenant
{
    TenantId TenantId { get; }
}

/// <summary>
/// Preenchido uma vez por requisição pelo TenantResolutionMiddleware.
/// Scoped: cada requisição tem a sua instância.
/// </summary>
internal sealed class CurrentTenant : ICurrentTenant
{
    private TenantId? _tenantId;

    public TenantId TenantId =>
        _tenantId ?? throw new InvalidOperationException("O tenant não foi resolvido para esta requisição.");

    public void Set(TenantId tenantId) => _tenantId = tenantId;
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Api/Tenancy/TenantResolutionMiddleware.cs`:

```csharp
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
```

> **Middleware recebendo serviço *scoped* no `InvokeAsync`:** o middleware em si é criado **uma vez** (singleton), então não pode receber serviços scoped no construtor. Parâmetros do `InvokeAsync` são resolvidos **a cada requisição**, do scope dela. É o jeito certo de usar `CurrentTenant` (ou um `DbContext`) em um middleware.

> **`Results.Problem(...).ExecuteAsync(context)`:** reaproveita, dentro de um middleware, o mesmo gerador de ProblemDetails dos endpoints. A resposta sai com `Content-Type: application/problem+json` e o `traceId`, igual a todos os outros erros.

> **Por que 401 e não 400?** O problema é de **identificação** de quem chama, e não do conteúdo da requisição. Na Parte 10, a ausência de token também será 401; o cliente da API não precisará mudar o tratamento.

---

## 4.4 Contratos HTTP

Crie `services/subscriptions/src/Recorra.Subscriptions.Api/Contracts/Requests.cs`:

```csharp
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Api.Contracts;

// Só o que o cliente PODE mandar. TenantId nunca aparece aqui.

public sealed record CreatePlanRequest(
    string Name,
    decimal Price,
    string Currency,
    BillingCycle Cycle,
    int TrialDays);

public sealed record RegisterCustomerRequest(
    string Name,
    string Document,
    string Email);

public sealed record CreateSubscriptionRequest(
    Guid CustomerId,
    Guid PlanId,
    DateOnly? StartDate);

public sealed record CancelSubscriptionRequest(string Reason);
```

> **Overposting (mass assignment):** se o controller recebesse o próprio `CreatePlanCommand` no corpo, um cliente malicioso poderia mandar `"tenantId": "<id de outro merchant>"` e o model binding preencheria. Com um contrato separado, a propriedade simplesmente não existe no que vem da rede. Essa falha é a **API3:2023 (Broken Object Property Level Authorization)** do OWASP API Top 10.

> **Respostas reaproveitam os DTOs da Application** (`PlanResponse`, `SubscriptionResponse`...). Eles já foram desenhados para fora (Guid em vez de Ids tipados, sem `TenantId`). Se um dia a API precisar de um formato diferente do caso de uso, aí sim criamos respostas próprias.

---

## 4.5 Do `Result` ao HTTP: ProblemDetails

### 4.5.1 O formato

O **ProblemDetails** (RFC 9457, que substituiu a RFC 7807) é o padrão para erros em APIs HTTP. Todo erro do Recorra terá esta forma:

```json
HTTP/1.1 422 Unprocessable Entity
Content-Type: application/problem+json

{
  "type": "https://tools.ietf.org/html/rfc4918#section-11.2",
  "title": "Regra de negócio violada",
  "status": 422,
  "detail": "Não é possível assinar um plano inativo.",
  "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
  "code": "business_rule_violation"
}
```

E os erros de validação, com o detalhe por campo:

```json
HTTP/1.1 400 Bad Request

{
  "title": "Um ou mais campos são inválidos.",
  "status": 400,
  "errors": {
    "name": ["'Name' não pode ser vazio."],
    "price": ["'Price' deve ser superior a '0'."]
  },
  "traceId": "...",
  "code": "validation_failed"
}
```

| Campo | Para quem |
|---|---|
| `status`, `title` | Pessoas e ferramentas genéricas |
| `detail` | Pessoas: o que deu errado neste caso |
| `code` | **Programas**: estável, nunca muda de texto. O cliente faz `if (code == "customer_document_conflict")` |
| `errors` | Formulários: qual campo mostrar em vermelho |
| `traceId` | Suporte: liga a resposta aos logs e ao trace distribuído (Parte 12) |

### 4.5.2 `ApiControllerBase`

Crie `services/subscriptions/src/Recorra.Subscriptions.Api/Controllers/ApiControllerBase.cs`:

```csharp
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Subscriptions.Api.Controllers;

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
                // "Name" (FluentValidation) → "name" (como o campo aparece no JSON)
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

> **`ProblemDetailsFactory`** (propriedade do `ControllerBase`) preenche `type` com o link da RFC correspondente ao status e acrescenta o `traceId`. Usá-lo garante que nossos erros e os erros automáticos do ASP.NET Core tenham exatamente o mesmo formato.

> **`ContentTypes.Add("application/problem+json")`:** a RFC 9457 define esse *media type* para erros. Declarando-o explicitamente, o cliente consegue distinguir uma resposta de erro de uma resposta de sucesso só pelo cabeçalho, antes de ler o corpo. É também por isso que a classe base **não** usa `[Produces("application/json")]`: esse atributo forçaria `application/json` em todas as respostas, inclusive nas de erro.

> **409 × 422, a dúvida clássica:** **409 Conflict** quando a requisição conflita com o **estado atual** de um recurso, e repetir mais tarde pode dar certo (documento já cadastrado, versão desatualizada). **422 Unprocessable Entity** quando a requisição é bem formada, mas viola uma **regra de negócio** (assinar um plano inativo).

### 4.5.3 Erros de *model binding* no mesmo formato

Antes de chegar ao nosso código, o ASP.NET Core já pode rejeitar a requisição: JSON malformado, `"cycle": "Semanal"` (que não existe no enum). Com `[ApiController]`, ele devolve um 400 automático. Vamos garantir que esse 400 também tenha `code`.

Crie `services/subscriptions/src/Recorra.Subscriptions.Api/ErrorHandling/InvalidModelStateFactory.cs`:

```csharp
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Recorra.Subscriptions.Api.ErrorHandling;

internal static class InvalidModelStateFactory
{
    /// <summary>JSON malformado ou tipo inválido: 400 com o mesmo formato dos demais erros.</summary>
    public static IActionResult Create(ActionContext context)
    {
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

### 4.5.4 Exceções não tratadas

Crie `services/subscriptions/src/Recorra.Subscriptions.Api/ErrorHandling/GlobalExceptionHandler.cs`:

```csharp
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Recorra.Subscriptions.Api.ErrorHandling;

/// <summary>
/// Última linha de defesa: bug, banco fora do ar, timeout. Loga tudo e devolve
/// um 500 genérico. Nenhum detalhe interno (mensagem, stack trace) vai para o cliente.
/// </summary>
internal sealed class GlobalExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    /// <summary>Convenção (nginx) para "o cliente desistiu da requisição".</summary>
    private const int ClientClosedRequest = 499;

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        // O cliente fechou a conexão: não é erro nosso, e não há a quem responder.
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

> 🔒 **Nunca devolva `exception.Message` em um 500.** Ela pode conter nome de tabela, string de conexão, caminho de arquivo: um mapa do seu sistema para quem está atacando. O cliente recebe o `traceId`; o detalhe fica nos logs. Isso é a **API8:2023 (Security Misconfiguration)** do OWASP.

---

## 4.6 Controllers

### 4.6.1 Planos

Crie `services/subscriptions/src/Recorra.Subscriptions.Api/Controllers/PlansController.cs`:

```csharp
using Microsoft.AspNetCore.Mvc;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.Subscriptions.Api.Contracts;
using Recorra.Subscriptions.Api.Tenancy;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Application.Plans.CreatePlan;
using Recorra.Subscriptions.Application.Plans.DeactivatePlan;
using Recorra.Subscriptions.Application.Plans.GetPlan;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Api.Controllers;

[Route("v1/plans")]
public sealed class PlansController(ISender sender, ICurrentTenant currentTenant) : ApiControllerBase
{
    [HttpPost]
    [ProducesResponseType<PlanResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(CreatePlanRequest request, CancellationToken cancellationToken)
    {
        var command = new CreatePlanCommand(
            currentTenant.TenantId,
            request.Name,
            request.Price,
            request.Currency,
            request.Cycle,
            request.TrialDays);

        var result = await sender.Send(command, cancellationToken);

        return ToActionResult(result, plan => CreatedAtAction(nameof(GetById), new { planId = plan.Id }, plan));
    }

    [HttpGet("{planId:guid}")]
    [ProducesResponseType<PlanResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid planId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetPlanQuery(currentTenant.TenantId, new PlanId(planId)), cancellationToken);

        return ToActionResult(result, plan => Ok(plan));
    }

    [HttpPost("{planId:guid}/deactivate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Deactivate(Guid planId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new DeactivatePlanCommand(currentTenant.TenantId, new PlanId(planId)), cancellationToken);

        return ToActionResult(result);
    }
}
```

> **`CancellationToken` como parâmetro da ação:** o ASP.NET Core o liga ao `HttpContext.RequestAborted`. Se o cliente desistir (fechou a aba, deu timeout), a consulta ao banco é cancelada também, em vez de continuar gastando recursos para ninguém.

> **`CreatedAtAction`** monta o `201 Created` com o cabeçalho `Location: http://.../v1/plans/{id}`, apontando para a ação `GetById`. É o comportamento esperado de um `POST` que cria um recurso.

> **`POST /{id}/deactivate` e não `PATCH {"isActive": false}`?** Desativar é uma **operação de negócio** com regras (idempotência, evento `PlanDeactivated`), e não a edição de um campo. Modelar a API por **intenções** (ações) em vez de por "atualizações de campo" mantém a regra no domínio e deixa a API autodescritiva.

### 4.6.2 Clientes

Crie `services/subscriptions/src/Recorra.Subscriptions.Api/Controllers/CustomersController.cs`:

```csharp
using Microsoft.AspNetCore.Mvc;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.Subscriptions.Api.Contracts;
using Recorra.Subscriptions.Api.Tenancy;
using Recorra.Subscriptions.Application.Customers;
using Recorra.Subscriptions.Application.Customers.GetCustomer;
using Recorra.Subscriptions.Application.Customers.RegisterCustomer;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Api.Controllers;

[Route("v1/customers")]
public sealed class CustomersController(ISender sender, ICurrentTenant currentTenant) : ApiControllerBase
{
    [HttpPost]
    [ProducesResponseType<CustomerResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Register(RegisterCustomerRequest request, CancellationToken cancellationToken)
    {
        var command = new RegisterCustomerCommand(
            currentTenant.TenantId, request.Name, request.Document, request.Email);

        var result = await sender.Send(command, cancellationToken);

        return ToActionResult(result, customer =>
            CreatedAtAction(nameof(GetById), new { customerId = customer.Id }, customer));
    }

    [HttpGet("{customerId:guid}")]
    [ProducesResponseType<CustomerResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid customerId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new GetCustomerQuery(currentTenant.TenantId, new CustomerId(customerId)), cancellationToken);

        return ToActionResult(result, customer => Ok(customer));
    }
}
```

### 4.6.3 Assinaturas

Crie `services/subscriptions/src/Recorra.Subscriptions.Api/Controllers/SubscriptionsController.cs`:

```csharp
using Microsoft.AspNetCore.Mvc;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.Subscriptions.Api.Contracts;
using Recorra.Subscriptions.Api.Tenancy;
using Recorra.Subscriptions.Application.Subscriptions;
using Recorra.Subscriptions.Application.Subscriptions.CancelSubscription;
using Recorra.Subscriptions.Application.Subscriptions.CreateSubscription;
using Recorra.Subscriptions.Application.Subscriptions.GetSubscription;
using Recorra.Subscriptions.Application.Subscriptions.ListSubscriptions;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Api.Controllers;

[Route("v1/subscriptions")]
public sealed class SubscriptionsController(ISender sender, ICurrentTenant currentTenant) : ApiControllerBase
{
    [HttpPost]
    [ProducesResponseType<SubscriptionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(CreateSubscriptionRequest request, CancellationToken cancellationToken)
    {
        var command = new CreateSubscriptionCommand(
            currentTenant.TenantId,
            new CustomerId(request.CustomerId),
            new PlanId(request.PlanId),
            request.StartDate);

        var result = await sender.Send(command, cancellationToken);

        return ToActionResult(result, subscription =>
            CreatedAtAction(nameof(GetById), new { subscriptionId = subscription.Id }, subscription));
    }

    [HttpGet("{subscriptionId:guid}")]
    [ProducesResponseType<SubscriptionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid subscriptionId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new GetSubscriptionQuery(currentTenant.TenantId, new SubscriptionId(subscriptionId)), cancellationToken);

        return ToActionResult(result, subscription => Ok(subscription));
    }

    [HttpGet]
    [ProducesResponseType<PagedResult<SubscriptionSummary>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] SubscriptionStatus? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await sender.Send(
            new ListSubscriptionsQuery(currentTenant.TenantId, status, page, pageSize), cancellationToken);

        return ToActionResult(result, subscriptions => Ok(subscriptions));
    }

    [HttpPost("{subscriptionId:guid}/cancel")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Cancel(
        Guid subscriptionId, CancelSubscriptionRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new CancelSubscriptionCommand(currentTenant.TenantId, new SubscriptionId(subscriptionId), request.Reason),
            cancellationToken);

        return ToActionResult(result);
    }
}
```

> **Cancelar com `POST /cancel` e não `DELETE`:** o recurso **continua existindo** depois do cancelamento (com status `Canceled`, histórico, faturas). `DELETE` comunicaria "isto deixou de existir". E o cancelamento tem corpo (o motivo), que `DELETE` não deveria ter.

### 4.6.4 Versionamento

A versão está no **caminho** (`/v1/...`). Alternativas:

| Estratégia | Exemplo | Prós | Contras |
|---|---|---|---|
| **Caminho** ✅ | `/v1/plans` | Visível, fácil de rotear no gateway e de testar no navegador | "Polui" a URL |
| Cabeçalho | `Api-Version: 1` | URL limpa | Invisível em logs e links; fácil de esquecer |
| Media type | `Accept: application/vnd.recorra.v1+json` | Purista (REST) | Complexo para clientes |

Escolhemos o caminho porque o **API Gateway** (Parte 10) vai rotear por prefixo. Para regras sofisticadas (deprecar versões, várias versões no mesmo controller), existe o pacote `Asp.Versioning.Mvc`; por enquanto, um prefixo é suficiente.

---

## 4.7 Idempotency-Key

### 4.7.1 O problema

```
Merchant                                   Recorra
  │  POST /v1/customers  ───────────────────►│ cria o cliente
  │                                          │ responde 201
  │       ✖ a resposta se perde (timeout)    │
  │                                          │
  │  POST /v1/customers  (tenta de novo) ───►│ cria OUTRO cliente?!
```

`GET`, `PUT` e `DELETE` são idempotentes por definição no HTTP: repetir dá o mesmo resultado. `POST` **não é**. Para um sistema de cobrança, um `POST` repetido pode significar **cobrar duas vezes**.

No caso do cliente, o índice único de documento nos protege (o segundo `POST` recebe 409). Mas o cliente que tentou de novo recebe um **erro** quando, para ele, a operação **deu certo**. E em `POST /v1/subscriptions` nada impede duas assinaturas iguais.

### 4.7.2 A solução da Stripe

O cliente gera um identificador único por **intenção** (um UUID) e o manda no cabeçalho `Idempotency-Key`. O servidor:

```
1ª vez que vê a chave   → reserva a chave, executa, GUARDA a resposta, devolve
mesma chave + mesmo corpo, já concluída  → devolve a resposta GUARDADA (sem executar de novo)
mesma chave + mesmo corpo, em andamento  → 409 (outra requisição está processando agora)
mesma chave + corpo DIFERENTE            → 422 (uso indevido da chave)
erro 5xx na 1ª vez                       → libera a chave (o cliente pode tentar de novo)
```

**Detalhes que fazem diferença:**
- a **reserva** é um `INSERT ... ON CONFLICT DO NOTHING`: se duas requisições com a mesma chave chegarem no mesmo milissegundo, o banco garante que só uma consegue inserir;
- a chave é **por tenant**: dois merchants podem usar a mesma chave sem interferir;
- o **hash do corpo** detecta o bug do cliente que reaproveita a mesma chave para operações diferentes;
- se o processo **morrer** no meio, a reserva fica "presa". Uma reserva em andamento há mais de 30 segundos é considerada abandonada e pode ser **retomada**, também de forma atômica, com um `UPDATE ... WHERE created_at < limite`.

### 4.7.3 Tabela e store (Infra)

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Idempotency/IdempotencyRecord.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Infra.Data.Idempotency;

public enum IdempotencyStatus
{
    InProgress = 1,
    Completed = 2,
}

/// <summary>Registro técnico (não é agregado de domínio): uma requisição idempotente.</summary>
public sealed class IdempotencyRecord
{
    public required TenantId TenantId { get; init; }

    public required string Key { get; init; }

    public required string RequestHash { get; init; }

    public required IdempotencyStatus Status { get; set; }

    public int? ResponseStatusCode { get; set; }

    public string? ResponseContentType { get; set; }

    public string? ResponseLocation { get; set; }

    public byte[]? ResponseBody { get; set; }

    public required DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}
```

> **Por que esta classe pode ser "anêmica"?** Ela não é domínio de negócio; é um detalhe técnico da borda HTTP, como um log. DDD rico é para o **negócio**; infraestrutura pode (e deve) ser simples.

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Persistence/Configurations/IdempotencyRecordConfiguration.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Subscriptions.Infra.Data.Idempotency;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Configurations;

internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public const string TableName = "idempotency_requests";
    public const int MaxKeyLength = 255;

    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable(TableName);

        // A chave é única POR TENANT.
        builder.HasKey(record => new { record.TenantId, record.Key });

        builder.Property(record => record.Key).HasColumnName("idempotency_key").HasMaxLength(MaxKeyLength);
        builder.Property(record => record.RequestHash).HasMaxLength(64).IsFixedLength();
        builder.Property(record => record.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(record => record.ResponseContentType).HasMaxLength(200);
        builder.Property(record => record.ResponseLocation).HasMaxLength(500);

        // Para a limpeza periódica de chaves antigas.
        builder.HasIndex(record => record.CreatedAt);
    }
}
```

No `SubscriptionsDbContext`, acrescente o `DbSet` (e o `using Recorra.Subscriptions.Infra.Data.Idempotency;`):

```csharp
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Idempotency/IIdempotencyStore.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Infra.Data.Idempotency;

public enum IdempotencyOutcome
{
    /// <summary>A chave é nossa: execute a requisição.</summary>
    Acquired,

    /// <summary>Já existe resposta guardada: devolva-a.</summary>
    Completed,

    /// <summary>Outra requisição está processando esta chave agora.</summary>
    InProgress,

    /// <summary>A chave já foi usada com outro conteúdo.</summary>
    HashMismatch,
}

public sealed record IdempotencyAcquisition(IdempotencyOutcome Outcome, IdempotencyRecord? Record = null);

public interface IIdempotencyStore
{
    Task<IdempotencyAcquisition> TryAcquireAsync(
        TenantId tenantId, string key, string requestHash, DateTimeOffset now, CancellationToken cancellationToken);

    Task CompleteAsync(
        TenantId tenantId,
        string key,
        int statusCode,
        string? contentType,
        string? location,
        byte[] body,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task ReleaseAsync(TenantId tenantId, string key, CancellationToken cancellationToken);
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Infra.Data/Idempotency/PostgresIdempotencyStore.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.Infra.Data.Idempotency;

internal sealed class PostgresIdempotencyStore(SubscriptionsDbContext dbContext) : IIdempotencyStore
{
    /// <summary>Reserva "em andamento" mais antiga que isso é considerada abandonada.</summary>
    public static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(30);

    public async Task<IdempotencyAcquisition> TryAcquireAsync(
        TenantId tenantId, string key, string requestHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var nowUtc = now.ToUniversalTime();
        var inProgress = nameof(IdempotencyStatus.InProgress);

        // 1) Reserva atômica: só UMA requisição consegue inserir a chave.
        var inserted = await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO subscriptions.idempotency_requests
                (tenant_id, idempotency_key, request_hash, status, created_at)
            VALUES ({tenantId.Value}, {key}, {requestHash}, {inProgress}, {nowUtc})
            ON CONFLICT (tenant_id, idempotency_key) DO NOTHING
            """, cancellationToken);

        if (inserted == 1)
            return new IdempotencyAcquisition(IdempotencyOutcome.Acquired);

        // 2) Retomada atômica de uma reserva abandonada (o processo morreu no meio).
        var abandonedBefore = nowUtc - LockTimeout;
        var takenOver = await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE subscriptions.idempotency_requests
               SET created_at = {nowUtc}
             WHERE tenant_id = {tenantId.Value}
               AND idempotency_key = {key}
               AND request_hash = {requestHash}
               AND status = {inProgress}
               AND created_at < {abandonedBefore}
            """, cancellationToken);

        if (takenOver == 1)
            return new IdempotencyAcquisition(IdempotencyOutcome.Acquired);

        // 3) A chave existe e não é nossa: decidir com base no registro.
        var existing = await dbContext.IdempotencyRecords
            .AsNoTracking()
            .SingleOrDefaultAsync(record => record.TenantId == tenantId && record.Key == key, cancellationToken);

        if (existing is null)
            return new IdempotencyAcquisition(IdempotencyOutcome.InProgress);   // liberada agora há pouco; o cliente tenta de novo

        if (existing.RequestHash != requestHash)
            return new IdempotencyAcquisition(IdempotencyOutcome.HashMismatch);

        return existing.Status == IdempotencyStatus.Completed
            ? new IdempotencyAcquisition(IdempotencyOutcome.Completed, existing)
            : new IdempotencyAcquisition(IdempotencyOutcome.InProgress);
    }

    public Task CompleteAsync(
        TenantId tenantId,
        string key,
        int statusCode,
        string? contentType,
        string? location,
        byte[] body,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        dbContext.IdempotencyRecords
            .Where(record => record.TenantId == tenantId && record.Key == key)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(record => record.Status, IdempotencyStatus.Completed)
                .SetProperty(record => record.ResponseStatusCode, statusCode)
                .SetProperty(record => record.ResponseContentType, contentType)
                .SetProperty(record => record.ResponseLocation, location)
                .SetProperty(record => record.ResponseBody, body)
                .SetProperty(record => record.CompletedAt, now),
                cancellationToken);

    public Task ReleaseAsync(TenantId tenantId, string key, CancellationToken cancellationToken) =>
        dbContext.IdempotencyRecords
            .Where(record => record.TenantId == tenantId
                && record.Key == key
                && record.Status == IdempotencyStatus.InProgress)
            .ExecuteDeleteAsync(cancellationToken);
}
```

> **`ExecuteSqlInterpolatedAsync` é seguro contra SQL injection?** Sim. Cada `{valor}` da string interpolada vira um **parâmetro** (`@p0`, `@p1`...), e não texto concatenado. O que seria perigoso é `ExecuteSqlRawAsync($"... {key} ...")`, que concatena.

> **`ExecuteUpdateAsync` / `ExecuteDeleteAsync`** (EF Core 7+): geram um `UPDATE`/`DELETE` direto no banco, sem carregar o registro e sem passar pelo change tracker. Perfeito para operações técnicas como esta, que não envolvem agregados.

> **SQL escrito à mão aqui, por quê?** O EF não tem uma API para `INSERT ... ON CONFLICT DO NOTHING`. E é justamente essa instrução que dá a atomicidade da reserva. Usar SQL direto onde ele é a ferramenta certa, e EF no resto, é pragmatismo.

No `DependencyInjection.cs` da Infra, registre (e acrescente `using Recorra.Subscriptions.Infra.Data.Idempotency;`):

```csharp
        services.AddScoped<IIdempotencyStore, PostgresIdempotencyStore>();
```

Gere a migration da tabela:

```bash
dotnet ef migrations add AddIdempotencyRequests \
  --project services/subscriptions/src/Recorra.Subscriptions.Infra.Data \
  --output-dir Persistence/Migrations

dotnet ef database update --project services/subscriptions/src/Recorra.Subscriptions.Infra.Data
```

Revise: a migration deve criar **só** a tabela `idempotency_requests`, com chave primária `(tenant_id, idempotency_key)` e índice em `created_at`. Se ela tentar alterar outras tabelas, algo no modelo mudou sem querer.

### 4.7.4 O middleware

Crie `services/subscriptions/src/Recorra.Subscriptions.Api/Idempotency/IdempotencyMiddleware.cs`:

```csharp
using System.Security.Cryptography;
using System.Text;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Api.Tenancy;
using Recorra.Subscriptions.Infra.Data.Idempotency;

namespace Recorra.Subscriptions.Api.Idempotency;

/// <summary>
/// Torna POSTs seguros para retentativa (padrão da Stripe): a mesma Idempotency-Key
/// com o mesmo corpo devolve a mesma resposta, sem executar a operação de novo.
/// </summary>
internal sealed class IdempotencyMiddleware(RequestDelegate next)
{
    public const string HeaderName = "Idempotency-Key";
    public const string ReplayedHeaderName = "Idempotent-Replayed";
    private const int MaxKeyLength = 255;

    public async Task InvokeAsync(
        HttpContext context, IIdempotencyStore store, ICurrentTenant currentTenant, TimeProvider timeProvider)
    {
        // Só POST, e só quando o cliente pede.
        if (!HttpMethods.IsPost(context.Request.Method)
            || !context.Request.Headers.TryGetValue(HeaderName, out var headerValues))
        {
            await next(context);
            return;
        }

        var key = headerValues.ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length > MaxKeyLength)
        {
            await WriteProblemAsync(context, StatusCodes.Status400BadRequest, "invalid_idempotency_key",
                $"O cabeçalho {HeaderName} deve ter entre 1 e {MaxKeyLength} caracteres.");
            return;
        }

        var tenantId = currentTenant.TenantId;
        var requestHash = await ComputeRequestHashAsync(context.Request, context.RequestAborted);

        var acquisition = await store.TryAcquireAsync(
            tenantId, key, requestHash, timeProvider.GetUtcNow(), context.RequestAborted);

        switch (acquisition.Outcome)
        {
            case IdempotencyOutcome.Acquired:
                await ExecuteAndStoreAsync(context, store, tenantId, key, timeProvider);
                break;

            case IdempotencyOutcome.Completed:
                await ReplayAsync(context, acquisition.Record!);
                break;

            case IdempotencyOutcome.InProgress:
                await WriteProblemAsync(context, StatusCodes.Status409Conflict, "idempotency_request_in_progress",
                    "Uma requisição com esta Idempotency-Key ainda está em processamento. Tente novamente em instantes.");
                break;

            case IdempotencyOutcome.HashMismatch:
                await WriteProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "idempotency_key_reused",
                    "Esta Idempotency-Key já foi usada com um conteúdo diferente.");
                break;

            default:
                throw new InvalidOperationException($"Resultado de idempotência desconhecido: {acquisition.Outcome}.");
        }
    }

    private async Task ExecuteAndStoreAsync(
        HttpContext context, IIdempotencyStore store, TenantId tenantId, string key, TimeProvider timeProvider)
    {
        // Captura a resposta em memória para poder guardá-la.
        var originalBody = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;

        try
        {
            await next(context);
        }
        catch
        {
            // Exceção = nada foi concluído: libera a chave para nova tentativa.
            await store.ReleaseAsync(tenantId, key, CancellationToken.None);
            throw;
        }
        finally
        {
            context.Response.Body = originalBody;
        }

        var statusCode = context.Response.StatusCode;

        if (statusCode >= StatusCodes.Status500InternalServerError)
        {
            // Falha do servidor: não guardamos; o cliente deve poder tentar de novo.
            await store.ReleaseAsync(tenantId, key, CancellationToken.None);
        }
        else
        {
            // CancellationToken.None: mesmo que o cliente desista agora, o registro precisa ser concluído.
            await store.CompleteAsync(
                tenantId,
                key,
                statusCode,
                context.Response.ContentType,
                context.Response.Headers.Location.ToString() is { Length: > 0 } location ? location : null,
                buffer.ToArray(),
                timeProvider.GetUtcNow(),
                CancellationToken.None);
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(originalBody, context.RequestAborted);
    }

    private static async Task ReplayAsync(HttpContext context, IdempotencyRecord record)
    {
        context.Response.StatusCode = record.ResponseStatusCode ?? StatusCodes.Status200OK;

        if (record.ResponseContentType is not null)
            context.Response.ContentType = record.ResponseContentType;

        if (record.ResponseLocation is not null)
            context.Response.Headers.Location = record.ResponseLocation;

        context.Response.Headers[ReplayedHeaderName] = "true";

        if (record.ResponseBody is { Length: > 0 } body)
            await context.Response.Body.WriteAsync(body, context.RequestAborted);
    }

    /// <summary>SHA-256 de "método + caminho + corpo": detecta reuso da chave com outro conteúdo.</summary>
    private static async Task<string> ComputeRequestHashAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        // Permite ler o corpo aqui e de novo no model binding do controller.
        request.EnableBuffering();

        using var content = new MemoryStream();
        await request.Body.CopyToAsync(content, cancellationToken);
        request.Body.Position = 0;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"{request.Method} {request.Path}\n"));
        hash.AppendData(content.ToArray());

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static Task WriteProblemAsync(HttpContext context, int statusCode, string code, string detail) =>
        Results.Problem(
                statusCode: statusCode,
                detail: detail,
                extensions: new Dictionary<string, object?> { ["code"] = code })
            .ExecuteAsync(context);
}
```

> **`request.EnableBuffering()`:** o corpo de uma requisição HTTP é um *stream* que, por padrão, só pode ser lido **uma vez**. Lemos aqui para calcular o hash; sem o *buffering*, o controller receberia um corpo vazio. Com ele, voltamos a posição para o início (`Position = 0`).

> **Por que guardar respostas 4xx também?** Se a primeira tentativa recebeu `409 customer_document_conflict`, a segunda, com a mesma chave, deve receber **a mesma** resposta. A chave representa uma intenção, e a resposta para aquela intenção já foi dada. Só os 5xx (falha nossa) liberam a chave.

> ⚠️ **A janela que sobra (e que vale ouro em entrevista).** O commit do caso de uso e o `CompleteAsync` são **duas gravações separadas**. Se o processo morrer **entre** as duas, a chave fica "em andamento"; depois de 30 segundos, uma nova tentativa a retoma e **executa a operação de novo**. Fechar essa janela exigiria gravar a resposta na **mesma transação** do caso de uso. É possível, mas acopla a camada HTTP à transação de negócio. A Stripe documenta janelas parecidas, e a defesa em profundidade está nas camadas de baixo: o índice único de documento (Parte 3) e a idempotência do domínio (Parte 1). Saber explicar **onde** a garantia termina é mais valioso do que fingir que ela é absoluta.

---

## 4.8 `Program.cs`, configuração e health checks

### 4.8.1 Configuração

`services/subscriptions/src/Recorra.Subscriptions.Api/appsettings.json`:

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  },
  "AllowedHosts": "*"
}
```

`services/subscriptions/src/Recorra.Subscriptions.Api/appsettings.Development.json`:

```json
{
  "ConnectionStrings": {
    "SubscriptionsDb": "Host=localhost;Port=5432;Database=recorra_subscriptions;Username=recorra;Password=recorra"
  },
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning",
      "Microsoft.EntityFrameworkCore.Database.Command": "Information"
    }
  }
}
```

> **A string de conexão fica só no `appsettings.Development.json`**, que tem apenas credenciais do Docker local. Em outros ambientes, ela vem de variável de ambiente (`ConnectionStrings__SubscriptionsDb`) ou de um cofre de segredos (Parte 11). O `appsettings.json` "base" não tem segredo nenhum.

> **`Microsoft.EntityFrameworkCore.Database.Command: Information`** mostra no console **cada SQL** executado. É a forma mais fácil de ver as consultas da Parte 3 funcionando de verdade. Em produção, fica desligado.

### 4.8.2 `Program.cs`

Substitua o conteúdo do `services/subscriptions/src/Recorra.Subscriptions.Api/Program.cs`:

```csharp
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Recorra.Subscriptions.Api.ErrorHandling;
using Recorra.Subscriptions.Api.Idempotency;
using Recorra.Subscriptions.Api.Tenancy;
using Recorra.Subscriptions.Application;
using Recorra.Subscriptions.Infra.Data;
using Recorra.Subscriptions.Infra.Data.Persistence;

var builder = WebApplication.CreateBuilder(args);

// ---------- Composição das camadas ----------

var connectionString = builder.Configuration.GetConnectionString("SubscriptionsDb")
    ?? throw new InvalidOperationException("A connection string 'SubscriptionsDb' não foi configurada.");

builder.Services.AddSubscriptionsApplication();
builder.Services.AddSubscriptionsInfrastructure(connectionString);
builder.Services.AddTenancy();

// ---------- HTTP ----------

builder.Services
    .AddControllers(options =>
    {
        // A validação de campos obrigatórios é do FluentValidation (com mensagens e 'code' nossos),
        // não do atributo [Required] implícito que o MVC criaria para cada string não anulável.
        options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
    })
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .ConfigureApiBehaviorOptions(options =>
        options.InvalidModelStateResponseFactory = InvalidModelStateFactory.Create);

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddOpenApi();

builder.Services.AddHealthChecks()
    .AddDbContextCheck<SubscriptionsDbContext>("postgres", tags: ["ready"]);

var app = builder.Build();

// ---------- Pipeline (a ordem importa) ----------

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

// Tenant e idempotência só para a API de negócio; health checks e OpenAPI ficam de fora.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/v1"),
    v1 =>
    {
        v1.UseMiddleware<TenantResolutionMiddleware>();
        v1.UseMiddleware<IdempotencyMiddleware>();
    });

app.MapControllers();

// Liveness: o processo está vivo? (nenhuma dependência é consultada)
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });

// Readiness: posso receber tráfego? (o banco responde?)
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.Run();

/// <summary>Exposto para os testes End-to-End (WebApplicationFactory&lt;Program&gt;).</summary>
public partial class Program
{
}
```

**A ordem do pipeline:**

```
Requisição
  │
  ├─ UseExceptionHandler        ← por fora de tudo: captura exceções de qualquer camada
  ├─ (só /v1) TenantResolution   ← sem tenant, nem chega à idempotência
  ├─ (só /v1) Idempotency        ← precisa do tenant (a chave é por tenant)
  ├─ Controllers                 ← ISender → behaviors → handler
  │
Resposta
```

> **`UseHttpsRedirection` saiu.** Em produção, a API roda atrás do API Gateway e do *ingress* do Kubernetes, que fazem a terminação TLS; dentro do cluster o tráfego é HTTP. Redirecionar para HTTPS ali quebraria as chamadas internas.

> **Liveness × Readiness** (o Kubernetes usa os dois, na Parte 14):
>
> | Sonda | Pergunta | Se falhar, o Kubernetes... |
> |---|---|---|
> | **Liveness** (`/health/live`) | O processo travou? | **Reinicia** o pod |
> | **Readiness** (`/health/ready`) | Consigo atender agora? | **Tira o pod do balanceamento** (sem reiniciar) |
>
> O erro clássico é colocar a checagem do banco na *liveness*: o banco tem uma instabilidade, **todos** os pods são reiniciados ao mesmo tempo, e uma falha passageira vira indisponibilidade total.

> **`public partial class Program { }`:** com *top-level statements*, a classe `Program` é gerada pelo compilador como `internal`. Os testes E2E precisam referenciá-la (`WebApplicationFactory<Program>`); a declaração parcial a torna pública.

### 4.8.3 Rodando a API

Com a infraestrutura do Docker de pé:

```bash
dotnet run --project services/subscriptions/src/Recorra.Subscriptions.Api --launch-profile http
```

Ou, no Visual Studio, defina `Recorra.Subscriptions.Api` como **projeto de inicialização** e escolha o perfil **http** (F5).

```bash
curl http://localhost:5030/health/ready
# Healthy
```

O documento OpenAPI fica em `http://localhost:5030/openapi/v1.json`.

### 4.8.4 Testando à mão com o arquivo `.http`

O Visual Studio (e o VS Code com a extensão REST Client) executa requisições direto de um arquivo `.http`. Substitua o conteúdo de `services/subscriptions/src/Recorra.Subscriptions.Api/Recorra.Subscriptions.Api.http`:

```http
@baseUrl = http://localhost:5030
@tenant = 0192f8a0-0000-7000-8000-000000000001

### Criar plano
# @name createPlan
POST {{baseUrl}}/v1/plans
Content-Type: application/json
X-Tenant-Id: {{tenant}}

{
  "name": "Plano Ouro",
  "price": 149.90,
  "currency": "BRL",
  "cycle": "Monthly",
  "trialDays": 7
}

### Registrar cliente (com Idempotency-Key: rode duas vezes e compare)
# @name createCustomer
POST {{baseUrl}}/v1/customers
Content-Type: application/json
X-Tenant-Id: {{tenant}}
Idempotency-Key: 6b0f3d4e-cliente-joe-001

{
  "name": "Joe Silva",
  "document": "529.982.247-25",
  "email": "joe@exemplo.com"
}

### Criar assinatura
# @name createSubscription
POST {{baseUrl}}/v1/subscriptions
Content-Type: application/json
X-Tenant-Id: {{tenant}}

{
  "customerId": "{{createCustomer.response.body.$.id}}",
  "planId": "{{createPlan.response.body.$.id}}"
}

### Consultar assinatura
GET {{baseUrl}}/v1/subscriptions/{{createSubscription.response.body.$.id}}
X-Tenant-Id: {{tenant}}

### Listar inadimplentes
GET {{baseUrl}}/v1/subscriptions?status=PastDue&page=1&pageSize=20
X-Tenant-Id: {{tenant}}

### Cancelar
POST {{baseUrl}}/v1/subscriptions/{{createSubscription.response.body.$.id}}/cancel
Content-Type: application/json
X-Tenant-Id: {{tenant}}

{
  "reason": "Cliente pediu"
}

### Erro de validação (400 com todos os campos)
POST {{baseUrl}}/v1/plans
Content-Type: application/json
X-Tenant-Id: {{tenant}}

{
  "name": "",
  "price": 0,
  "currency": "real",
  "cycle": "Monthly",
  "trialDays": 999
}

### Sem tenant (401)
GET {{baseUrl}}/v1/plans/{{createPlan.response.body.$.id}}
```

> **Variáveis de resposta** (`{{createPlan.response.body.$.id}}`): o `# @name` dá nome à requisição, e as seguintes reaproveitam campos da resposta. Rode de cima para baixo.

> Rode o **"Registrar cliente"** duas vezes: a segunda resposta vem com o cabeçalho `Idempotent-Replayed: true` e o **mesmo** `id`. Troque o e-mail e rode de novo com a mesma chave: `422 idempotency_key_reused`.

```bash
git add .
git commit -m "feat(subscriptions): API HTTP com ProblemDetails, tenant e Idempotency-Key"
```

---

## 4.9 Testes End-to-End

Os testes E2E sobem **a API inteira em memória** (`WebApplicationFactory`) contra um **Postgres real** (Testcontainers) e falam com ela por HTTP. Eles verificam o que nenhum outro teste verifica: rotas, model binding, JSON, middlewares, códigos HTTP e a integração de todas as camadas.

### 4.9.1 Projeto

`services/subscriptions/tests/Recorra.Subscriptions.EndToEndTests/Recorra.Subscriptions.EndToEndTests.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="Microsoft.AspNetCore.Mvc.Testing" />
    <PackageReference Include="Testcontainers.PostgreSql" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\src\Recorra.Subscriptions.Api\Recorra.Subscriptions.Api.csproj" />
  </ItemGroup>

</Project>
```

### 4.9.2 A fábrica da API

Crie `services/subscriptions/tests/Recorra.Subscriptions.EndToEndTests/Infrastructure/RecorraApiFactory.cs`:

```csharp
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Recorra.Subscriptions.Api.Tenancy;
using Recorra.Subscriptions.Infra.Data.Persistence;
using Testcontainers.PostgreSql;

namespace Recorra.Subscriptions.EndToEndTests.Infrastructure;

/// <summary>Sobe a API em memória, apontando para um Postgres descartável.</summary>
public sealed class RecorraApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17")
        .WithDatabase("recorra_subscriptions_e2e")
        .WithUsername("recorra")
        .WithPassword("recorra")
        .Build();

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        var options = new DbContextOptionsBuilder<SubscriptionsDbContext>();
        SubscriptionsDbContextOptions.Configure(options, _postgres.GetConnectionString());

        await using var dbContext = new SubscriptionsDbContext(options.Options);
        await dbContext.Database.MigrateAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:SubscriptionsDb", _postgres.GetConnectionString());
    }

    /// <summary>Um HttpClient já identificado como um tenant novo (isolamento por teste).</summary>
    public HttpClient CreateTenantClient(Guid? tenantId = null)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(
            TenantResolutionMiddleware.HeaderName, (tenantId ?? Guid.CreateVersion7()).ToString());
        return client;
    }
}

[CollectionDefinition(nameof(ApiCollection))]
public sealed class ApiCollection : ICollectionFixture<RecorraApiFactory>
{
}
```

> **`IAsyncLifetime.DisposeAsync` explícito:** o `WebApplicationFactory` já tem um `DisposeAsync()` que devolve `ValueTask`, e o do xUnit devolve `Task`. Mesmo nome, retornos diferentes: a implementação **explícita** da interface resolve o conflito.

> **`UseEnvironment("Testing")`:** fora de `Development`, o `appsettings.Development.json` não é carregado; a string de conexão vem **só** do container, pelo `UseSetting`. Nada de os testes caírem, sem querer, no banco de desenvolvimento.

> O `TenantResolutionMiddleware` é `internal`. Para os testes usarem a constante `HeaderName`, acrescente no `Recorra.Subscriptions.Api.csproj`:
>
> ```xml
>   <ItemGroup>
>     <InternalsVisibleTo Include="Recorra.Subscriptions.EndToEndTests" />
>   </ItemGroup>
> ```

### 4.9.3 Base dos testes

Crie `services/subscriptions/tests/Recorra.Subscriptions.EndToEndTests/Infrastructure/ApiTestBase.cs`:

```csharp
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
```

> **Por que `Clone()`?** O `JsonElement` aponta para a memória do `JsonDocument`. Quando o `using` descarta o documento, o elemento ficaria inválido. O `Clone()` cria uma cópia independente.

### 4.9.4 Testes de planos e erros

Crie `services/subscriptions/tests/Recorra.Subscriptions.EndToEndTests/Api/PlansApiTests.cs`:

```csharp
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
```

> **O teste `Get_FromAnotherTenant` é o teste de segurança mais importante da API.** Ele prova que um merchant não lê o plano de outro, mesmo conhecendo o Id. Repare: a resposta é **404**, e não 403. Responder "proibido" confirmaria que o recurso **existe**, o que já é vazamento de informação. Essa falha é a **API1:2023 (Broken Object Level Authorization)**, a primeira do OWASP API Top 10.

### 4.9.5 Testes de assinaturas

Crie `services/subscriptions/tests/Recorra.Subscriptions.EndToEndTests/Api/SubscriptionsApiTests.cs`:

```csharp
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
```

### 4.9.6 Testes de clientes e idempotência

Crie `services/subscriptions/tests/Recorra.Subscriptions.EndToEndTests/Api/IdempotencyApiTests.cs`:

```csharp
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
```

> **O teste paralelo** é o coração da idempotência: 5 requisições idênticas disparadas ao mesmo tempo. Sem a reserva atômica do `INSERT ... ON CONFLICT`, duas poderiam passar pela verificação ao mesmo tempo e criar dois clientes (aqui o índice único ainda salvaria; numa assinatura, não). Com ela, exatamente uma executa.

### 4.9.7 Rodando

Com o Docker Desktop aberto:

```bash
dotnet test services/subscriptions/tests/Recorra.Subscriptions.EndToEndTests
```

```
Passed!  - Failed: 0, Passed: 14, Skipped: 0, Total: 14 - Recorra.Subscriptions.EndToEndTests.dll
```

E a solução inteira:

```bash
dotnet test
```

```bash
git add .
git commit -m "test(subscriptions): testes end-to-end da API com WebApplicationFactory"
```

---

## A pirâmide de testes até aqui

```
                ▲   E2E (14)           API inteira + Postgres real: rotas, JSON, middlewares
               ▲▲▲  Integração (11)    Infra + Postgres real: mapeamento, constraints, concorrência
             ▲▲▲▲▲▲ Unitários (~200)   Domínio e Application: regras e orquestração, em milissegundos
```

Cada nível testa **o que os de baixo não conseguem**. Uma regra de negócio é testada uma vez, no domínio; o E2E não repete os 25 casos da máquina de estados, só verifica que um cancelamento atravessa todas as camadas.

---

## ✅ Checklist da Parte 4

- [ ] `GetCustomer` nas três camadas, e o teste de composição atualizado (ele avisou!)
- [ ] `ICurrentTenant` + middleware de tenant (provisório, isolado em um lugar só)
- [ ] Contratos HTTP separados dos comandos (sem `TenantId` no corpo)
- [ ] `ApiControllerBase` traduzindo `Result` em ProblemDetails com `code`
- [ ] Erros de model binding e exceções não tratadas no mesmo formato, sem vazar detalhes
- [ ] Controllers com no máximo poucas linhas por ação
- [ ] Enums como texto no JSON; versionamento `/v1`
- [ ] Health checks de liveness e readiness
- [ ] `Idempotency-Key` com reserva atômica, retomada de reserva abandonada e replay
- [ ] Migration `AddIdempotencyRequests` aplicada
- [ ] Arquivo `.http` funcionando no Visual Studio
- [ ] 14 testes E2E verdes, incluindo isolamento de tenant e idempotência em paralelo

---

## 🎤 Perguntas de entrevista desta parte

**1. "Como você torna um POST seguro para retentativas?"**
> Com uma `Idempotency-Key`, como a Stripe: o cliente gera um identificador por intenção. No servidor, reservo a chave com um `INSERT ... ON CONFLICT DO NOTHING` (atômico: em requisições simultâneas, só uma ganha), executo, guardo status, cabeçalhos e corpo da resposta, e as repetições recebem a resposta guardada. Mesma chave com outro corpo dá 422; em andamento, 409; e um erro 5xx libera a chave. Também sei onde a garantia termina: o commit do caso de uso e o registro da resposta são duas gravações, e se o processo cair entre elas, uma retentativa pode executar de novo. Por isso há defesas nas camadas de baixo: constraints únicas e idempotência no domínio.

**2. "Quais métodos HTTP são idempotentes?"**
> `GET`, `HEAD`, `PUT`, `DELETE` e `OPTIONS` são idempotentes pela especificação: repetir produz o mesmo estado. `POST` e `PATCH` não são. Idempotente não quer dizer "mesma resposta": um `DELETE` repetido pode responder 404, mas o estado do servidor é o mesmo.

**3. "Como você padroniza erros na API?"**
> Com ProblemDetails (RFC 9457) em todas as respostas de erro: validação, regra de negócio, não encontrado, model binding e exceções não tratadas. Cada erro tem um `code` estável, para tratamento por programa, e o `traceId`, para ligar a resposta aos logs. Nos 500, nunca devolvo a mensagem da exceção.

**4. "409 ou 422? 401 ou 403? 403 ou 404?"**
> 409 quando conflita com o estado atual do recurso (duplicidade, versão desatualizada); 422 quando a requisição é válida, mas viola uma regra de negócio. 401 quando não sei quem você é; 403 quando sei, mas você não pode. E para recursos de outro tenant devolvo 404 em vez de 403, para não confirmar que o recurso existe.

**5. "Por que não receber o comando direto no controller?"**
> Por causa do overposting: o comando tem o `TenantId`, e se ele viesse no corpo, um cliente poderia mandar o tenant de outro merchant. Os contratos HTTP só têm o que o cliente pode enviar; o tenant vem da identidade autenticada. Isso também separa a evolução do contrato público da evolução dos casos de uso.

**6. "Qual a diferença entre liveness e readiness?"**
> Liveness pergunta se o processo travou; se falhar, o Kubernetes reinicia o pod, então não deve depender de nada externo. Readiness pergunta se o pod pode receber tráfego agora; se falhar, ele sai do balanceamento sem reiniciar. Colocar a checagem do banco na liveness faz uma instabilidade do banco reiniciar todos os pods ao mesmo tempo.

**7. "Como você testa uma API de ponta a ponta?"**
> Com `WebApplicationFactory`, que sobe a aplicação real em memória, e um Postgres no Testcontainers, com as migrations reais. Os testes falam HTTP e verificam o que só esse nível cobre: rotas, model binding, serialização, middlewares, status codes, isolamento entre tenants e idempotência sob concorrência. As regras de negócio ficam nos testes unitários; o E2E só verifica que as camadas estão bem ligadas.

**8. "Como você versiona uma API?"**
> Por caminho (`/v1`), porque é explícito, aparece em logs e o API Gateway roteia por prefixo. Mudanças compatíveis (campos novos opcionais) não mudam a versão; mudanças que quebram contrato criam `/v2`, e a `/v1` convive com um prazo de descontinuação anunciado.

---

**Próxima parte → Parte 5: Arquitetura orientada a eventos com Kafka.** Os eventos de domínio que até agora ficavam guardados nos agregados vão finalmente sair do serviço: **Transactional Outbox** (o evento e o dado na mesma transação), publicação no Kafka com chave por agregado, **Inbox** para consumidores idempotentes, *retry topics* e *dead letter queue*, contratos de eventos versionados e a diferença entre evento de domínio e evento de integração.
