# Parte 2 — Application e CQRS

> **Objetivo da parte:** construir a camada que **orquestra** o domínio. Ela recebe um pedido (comando ou consulta), valida a entrada, carrega os agregados, executa a regra de negócio e devolve um resultado, sem saber nada de HTTP, banco ou Kafka.
>
> **Ao final você terá:**
> - um **mediator escrito do zero**, com commands, queries, handlers e **pipeline behaviors**;
> - o **Result Pattern**, com o truque de *static abstract interface members* do C# 11;
> - **validação de entrada** com FluentValidation, acumulando todos os erros (Notification Pattern);
> - **Unit of Work automático**: comandos bem-sucedidos fazem commit; consultas nunca fazem;
> - os casos de uso de planos, clientes e assinaturas, testados com dublês (NSubstitute) e relógio falso;
> - um teste que monta a **injeção de dependência inteira** e prova que tudo está registrado.

> 🔧 **Compatibilidade:** os pacotes desta parte estão na versão **9.0.0** (para .NET 9). Se você migrou para o .NET 10, troque os pacotes `Microsoft.Extensions.*` para **10.0.0**. O código é o mesmo.

---

## 2.0 Visão geral: o que é a camada de Application

```
            HTTP / Kafka / Job agendado         ← Parte 4 e Parte 5
                        │
                        ▼
              ┌───────────────────┐
              │      ISender      │  sender.Send(new CreatePlanCommand(...))
              └─────────┬─────────┘
                        │  pipeline (behaviors, de fora para dentro)
          ┌─────────────▼──────────────┐
          │ LoggingBehavior             │  loga início, fim, tempo e falha
          │  DomainExceptionBehavior    │  DomainException → Result de falha
          │   ValidationBehavior        │  FluentValidation → Result de falha
          │    UnitOfWorkBehavior       │  comando OK → commit
          │     ┌─────────────────────┐ │
          │     │ CreatePlanHandler   │ │  carrega/cria agregados, chama o domínio
          │     └─────────────────────┘ │
          └─────────────────────────────┘
                        │
              Result<PlanResponse>              ← sucesso ou erro tipado
```

### CQRS em uma frase

**Command Query Responsibility Segregation:** separar as operações que **mudam estado** (commands) das que **leem** (queries).

| | Command | Query |
|---|---|---|
| Intenção | "Faça algo" (`CreatePlan`, `CancelSubscription`) | "Me diga algo" (`GetSubscription`) |
| Efeito colateral | Sim | **Nunca** |
| Passa pelo agregado | Sim (é onde estão as regras) | **Não**: lê direto de um modelo de leitura |
| Commit | Sim, se der certo | Nunca |
| Retorno | Pouco: o Id ou um resumo do que foi criado | DTOs prontos para a tela, inclusive com dados de vários agregados |

> 💡 **CQRS não exige dois bancos.** Neste ponto do projeto, comandos e consultas usam o **mesmo** Postgres. A separação é no **código**: consultas não carregam agregados nem passam pelas regras. Isso já traz o principal benefício (consultas simples e rápidas, agregados enxutos). Ter um banco de leitura separado é uma evolução possível, que discutiremos na Parte 5.

### Ajuste de vocabulário em relação à referência

| Projeto de referência | Recorra |
|---|---|
| MediatR | Mediator próprio (ADR 0005) |
| Use case retorna o DTO ou lança exceção | Use case retorna `Result<T>` |
| O handler chama `_unitOfWork.Commit()` | O `UnitOfWorkBehavior` faz o commit, só para comandos |
| Validação dentro da entidade (Notification) | FluentValidation na entrada + domínio que falha rápido |
| `UseCases/Category/CreateCategory/` | `Plans/CreatePlan/`: mesma ideia, organizada por agregado |

---

## 2.1 Preparação: novo projeto e pacotes

### 2.1.1 Projeto `Recorra.BuildingBlocks.Application`

O mediator, o `Result` e os behaviors são **código técnico reutilizável**: todos os serviços (Billing, Payments...) vão usá-los. Por isso moram nos building blocks.

**Pela CLI** (na raiz do repositório):

```bash
dotnet new classlib -n Recorra.BuildingBlocks.Application -o building-blocks/src/Recorra.BuildingBlocks.Application
dotnet sln add building-blocks/src/Recorra.BuildingBlocks.Application

dotnet add building-blocks/src/Recorra.BuildingBlocks.Application reference building-blocks/src/Recorra.BuildingBlocks.Domain
dotnet add services/subscriptions/src/Recorra.Subscriptions.Application reference building-blocks/src/Recorra.BuildingBlocks.Application
dotnet add building-blocks/tests/Recorra.BuildingBlocks.UnitTests reference building-blocks/src/Recorra.BuildingBlocks.Application
```

**Pelo Visual Studio:** botão direito na pasta de solução `building-blocks/src` → **Adicionar → Novo Projeto → Biblioteca de Classes**, nome `Recorra.BuildingBlocks.Application`, **Local** `...\recorra\building-blocks\src`. Depois adicione as três referências de projeto acima pelo menu **Dependências → Adicionar Referência de Projeto** (seção 0.5.8, passo 8).

Apague o `Class1.cs` e deixe o `.csproj` assim:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="FluentValidation" />
    <PackageReference Include="FluentValidation.DependencyInjectionExtensions" />
    <PackageReference Include="Microsoft.Extensions.DependencyInjection.Abstractions" />
    <PackageReference Include="Microsoft.Extensions.Logging.Abstractions" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\Recorra.BuildingBlocks.Domain\Recorra.BuildingBlocks.Domain.csproj" />
  </ItemGroup>

</Project>
```

> Repare: o projeto depende só das **abstrações** (`*.Abstractions`) da injeção de dependência e do logging. Quem fornece as implementações concretas é a API, na Parte 4. Uma biblioteca nunca deve impor a implementação de logging ou de DI para quem a usa.

### 2.1.2 Versões no `Directory.Packages.props`

Adicione este grupo ao `Directory.Packages.props`:

```xml
  <ItemGroup Label="Application">
    <PackageVersion Include="FluentValidation" Version="11.11.0" />
    <PackageVersion Include="FluentValidation.DependencyInjectionExtensions" Version="11.11.0" />
    <PackageVersion Include="Microsoft.Extensions.DependencyInjection" Version="9.0.0" />
    <PackageVersion Include="Microsoft.Extensions.DependencyInjection.Abstractions" Version="9.0.0" />
    <PackageVersion Include="Microsoft.Extensions.Logging.Abstractions" Version="9.0.0" />
    <PackageVersion Include="Microsoft.Extensions.TimeProvider.Testing" Version="9.0.0" />
  </ItemGroup>
```

> **Licenças:** o FluentValidation tem licença Apache 2.0, livre para uso comercial. Ao contrário do MediatR e do FluentAssertions, ele continua gratuito, por isso ficou no projeto.

### 2.1.3 Pacotes dos projetos de teste

`building-blocks/tests/Recorra.BuildingBlocks.UnitTests/Recorra.BuildingBlocks.UnitTests.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\src\Recorra.BuildingBlocks.Domain\Recorra.BuildingBlocks.Domain.csproj" />
    <ProjectReference Include="..\..\src\Recorra.BuildingBlocks.Application\Recorra.BuildingBlocks.Application.csproj" />
  </ItemGroup>

</Project>
```

`services/subscriptions/tests/Recorra.Subscriptions.UnitTests/Recorra.Subscriptions.UnitTests.csproj`: adicione os dois pacotes (mantendo o `NetArchTest.Rules` e as referências que já existem):

```xml
  <ItemGroup>
    <PackageReference Include="NetArchTest.Rules" />
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" />
    <PackageReference Include="Microsoft.Extensions.TimeProvider.Testing" />
  </ItemGroup>
```

Rode `dotnet build` para confirmar que tudo restaura.

---

## 2.2 Result Pattern

### Por que não exceções?

Exceções são para situações **excepcionais**: banco fora do ar, bug, rede caiu. "Plano não encontrado" ou "CPF já cadastrado" são **resultados esperados** de um caso de uso. Tratá-los como exceção tem custos:

- a assinatura do método **esconde** as falhas possíveis (`Task<PlanResponse>` não avisa que pode dar "não encontrado");
- exceções são caras (montam a stack trace) e viram fluxo de controle disfarçado de `goto`;
- quem chama precisa lembrar de capturar os tipos certos.

Com `Result<T>`, a falha faz parte do **tipo de retorno**: quem recebe um `Result<PlanResponse>` é obrigado a verificar `IsSuccess` antes de usar o `Value`.

| Situação | Como é tratada |
|---|---|
| Entrada inválida (campo vazio, e-mail malformado) | `Result` de falha do tipo `Validation`, com todos os erros |
| Recurso não existe | `Result` de falha do tipo `NotFound` |
| Conflito (CPF já cadastrado) | `Result` de falha do tipo `Conflict` |
| Regra de negócio violada (assinar plano inativo) | O domínio lança `DomainException`; o `DomainExceptionBehavior` converte em `Result` do tipo `BusinessRule` |
| Banco fora do ar, bug | **Exceção** mesmo, tratada pela API como erro 500 (Parte 4) |

Na Parte 4, cada `ErrorType` vira um status HTTP: `Validation` → 400, `NotFound` → 404, `Conflict` → 409, `BusinessRule` → 422.

### 2.2.1 🔴 Red — testes do `Result`

Crie `building-blocks/tests/Recorra.BuildingBlocks.UnitTests/Results/ResultTests.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.UnitTests.Results;

public class ResultTests
{
    [Fact(DisplayName = nameof(Success_ShouldNotHaveError))]
    [Trait("BuildingBlocks", "Result")]
    public void Success_ShouldNotHaveError()
    {
        var result = Result.Success();

        result.IsSuccess.ShouldBeTrue();
        result.IsFailure.ShouldBeFalse();
        result.Error.ShouldBeNull();
    }

    [Fact(DisplayName = nameof(Failure_ShouldExposeError))]
    [Trait("BuildingBlocks", "Result")]
    public void Failure_ShouldExposeError()
    {
        var error = Error.NotFound("plan_not_found", "Plano não encontrado.");

        var result = Result.Failure(error);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(error);
    }

    [Fact(DisplayName = nameof(Failure_WithNullError_ShouldThrow))]
    [Trait("BuildingBlocks", "Result")]
    public void Failure_WithNullError_ShouldThrow()
    {
        Should.Throw<ArgumentNullException>(() => Result.Failure(null!));
    }

    [Fact(DisplayName = nameof(GenericSuccess_ShouldExposeValue))]
    [Trait("BuildingBlocks", "Result")]
    public void GenericSuccess_ShouldExposeValue()
    {
        var result = Result.Success(42);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(42);
    }

    [Fact(DisplayName = nameof(Value_OnFailure_ShouldThrow))]
    [Trait("BuildingBlocks", "Result")]
    public void Value_OnFailure_ShouldThrow()
    {
        var result = Result.Failure<int>(Error.Conflict("conflict", "Conflito."));

        Should.Throw<InvalidOperationException>(() => result.Value);
    }

    [Fact(DisplayName = nameof(ImplicitConversions_ShouldCreateSuccessAndFailure))]
    [Trait("BuildingBlocks", "Result")]
    public void ImplicitConversions_ShouldCreateSuccessAndFailure()
    {
        Result<string> success = "ok";
        Result<string> failure = Error.NotFound("x", "Não encontrado.");
        Result plainFailure = Error.Conflict("y", "Conflito.");

        success.Value.ShouldBe("ok");
        failure.Error!.Type.ShouldBe(ErrorType.NotFound);
        plainFailure.IsFailure.ShouldBeTrue();
    }

    [Fact(DisplayName = nameof(ValidationError_ShouldCarryFieldErrors))]
    [Trait("BuildingBlocks", "Result")]
    public void ValidationError_ShouldCarryFieldErrors()
    {
        var errors = new Dictionary<string, string[]> { ["Name"] = ["Obrigatório."] };

        var error = Error.Validation(errors);

        error.Type.ShouldBe(ErrorType.Validation);
        error.ValidationErrors["Name"].ShouldBe(new[] { "Obrigatório." });
    }
}
```

### 2.2.2 🟢 Green — `Error`

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Results/Error.cs`:

```csharp
using System.Collections.ObjectModel;

namespace Recorra.BuildingBlocks.Application.Results;

public enum ErrorType
{
    /// <summary>Entrada inválida (HTTP 400).</summary>
    Validation = 1,

    /// <summary>Recurso inexistente (HTTP 404).</summary>
    NotFound = 2,

    /// <summary>Conflito com o estado atual, como uma duplicidade (HTTP 409).</summary>
    Conflict = 3,

    /// <summary>Regra de negócio violada (HTTP 422).</summary>
    BusinessRule = 4,
}

/// <summary>
/// Erro esperado de um caso de uso. O Code é estável e serve para o cliente da API
/// tratar o erro por programa; a Message é para pessoas.
/// </summary>
public sealed record Error(string Code, string Message, ErrorType Type)
{
    /// <summary>Erros por campo (apenas para ErrorType.Validation).</summary>
    public IReadOnlyDictionary<string, string[]> ValidationErrors { get; init; } =
        ReadOnlyDictionary<string, string[]>.Empty;

    public static Error Validation(IReadOnlyDictionary<string, string[]> errors) =>
        new("validation_failed", "Um ou mais campos são inválidos.", ErrorType.Validation)
        {
            ValidationErrors = errors,
        };

    public static Error NotFound(string code, string message) => new(code, message, ErrorType.NotFound);

    public static Error Conflict(string code, string message) => new(code, message, ErrorType.Conflict);

    public static Error BusinessRule(string code, string message) => new(code, message, ErrorType.BusinessRule);
}
```

### 2.2.3 🟢 Green — `Result` e `Result<T>` com *static abstract*

Antes do código, o problema que motiva o desenho: o `ValidationBehavior` vai rodar para **qualquer** caso de uso. Ao encontrar erros, ele precisa devolver uma falha do tipo que **aquele** caso de uso retorna: às vezes `Result`, às vezes `Result<PlanResponse>`. Como um código genérico cria "uma falha do tipo `TResponse`" sem saber qual é o tipo?

A resposta do C# 11 são os **static abstract interface members**: uma interface pode exigir que o **tipo** (não a instância) tenha um método estático. Aí o código genérico escreve `TResponse.Failure(error)`.

```csharp
public interface IResultFactory<TSelf> where TSelf : IResultFactory<TSelf>
{
    static abstract TSelf Failure(Error error);   // todo TSelf sabe criar a sua própria falha
}
```

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Results/Result.cs`:

```csharp
using System.Diagnostics.CodeAnalysis;

namespace Recorra.BuildingBlocks.Application.Results;

/// <summary>
/// Permite que código genérico (os pipeline behaviors) crie uma falha do tipo
/// concreto de resposta: TResponse.Failure(error).
/// </summary>
public interface IResultFactory<TSelf>
    where TSelf : IResultFactory<TSelf>
{
    static abstract TSelf Failure(Error error);
}

/// <summary>Resultado de uma operação sem valor de retorno.</summary>
public class Result : IResultFactory<Result>
{
    protected Result(Error? error) => Error = error;

    public Error? Error { get; }

    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Error is null;

    [MemberNotNullWhen(true, nameof(Error))]
    public bool IsFailure => Error is not null;

    public static Result Success() => new(null);

    public static Result Failure(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new Result(error);
    }

    public static Result<TValue> Success<TValue>(TValue value) => new(value, null);

    public static Result<TValue> Failure<TValue>(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new Result<TValue>(default, error);
    }

    public static implicit operator Result(Error error) => Failure(error);
}

/// <summary>Resultado de uma operação que devolve um valor quando dá certo.</summary>
public sealed class Result<TValue> : Result, IResultFactory<Result<TValue>>
{
    private readonly TValue? _value;

    internal Result(TValue? value, Error? error)
        : base(error) => _value = value;

    public TValue Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException("Não é possível acessar o valor de um resultado com falha.");

    public static implicit operator Result<TValue>(TValue value) => Success(value);

    public static implicit operator Result<TValue>(Error error) => Failure<TValue>(error);

    // Implementação explícita: atende IResultFactory<Result<TValue>> sem conflitar
    // com o Failure(Error) herdado de Result.
    static Result<TValue> IResultFactory<Result<TValue>>.Failure(Error error) => Failure<TValue>(error);
}
```

Rode os testes: **verde**.

**Pontos a observar:**
- **`[MemberNotNullWhen]`** ensina o compilador: depois de `if (result.IsFailure)`, `result.Error` não é nulo. Sem isso, o `TreatWarningsAsErrors` exigiria `!` em todo lugar.
- **Conversões implícitas** deixam os handlers limpos: `return PlanErrors.NotFound(id);` e `return PlanResponse.FromDomain(plan);` compilam direto em um método que retorna `Result<PlanResponse>`.
- **Construtor `internal`:** fora deste projeto, ninguém cria um `Result<T>` inconsistente (com valor *e* erro). Só pelas fábricas.

```bash
git add .
git commit -m "feat(building-blocks): result pattern com Error tipado"
```

---

## 2.3 O mediator

### 2.3.1 Contratos

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Messaging/IRequest.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Messaging;

/// <summary>
/// Pedido enviado ao mediator. Todo caso de uso responde com Result ou Result&lt;T&gt;:
/// a restrição garante isso em tempo de compilação.
/// </summary>
public interface IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
}

/// <summary>Marcador de comandos: usado pelo UnitOfWorkBehavior para decidir o commit.</summary>
public interface IBaseCommand
{
}

/// <summary>Comando sem valor de retorno.</summary>
public interface ICommand : IRequest<Result>, IBaseCommand
{
}

/// <summary>Comando que devolve um valor (por exemplo, o recurso criado).</summary>
public interface ICommand<TResponse> : IRequest<Result<TResponse>>, IBaseCommand
{
}

/// <summary>Consulta: nunca altera estado.</summary>
public interface IQuery<TResponse> : IRequest<Result<TResponse>>
{
}
```

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Messaging/IRequestHandler.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Messaging;

public interface IRequestHandler<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    Task<TResponse> Handle(TRequest request, CancellationToken cancellationToken);
}

public interface ICommandHandler<TCommand> : IRequestHandler<TCommand, Result>
    where TCommand : ICommand
{
}

public interface ICommandHandler<TCommand, TResponse> : IRequestHandler<TCommand, Result<TResponse>>
    where TCommand : ICommand<TResponse>
{
}

public interface IQueryHandler<TQuery, TResponse> : IRequestHandler<TQuery, Result<TResponse>>
    where TQuery : IQuery<TResponse>
{
}
```

> **Por que `ICommandHandler` e `IQueryHandler`, se no fim tudo é `IRequestHandler`?** Legibilidade e intenção: quem lê `class X : IQueryHandler<...>` sabe na hora que aquilo não pode alterar estado. O mediator só conhece `IRequestHandler`; as interfaces específicas são "açúcar" para pessoas.

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Messaging/IPipelineBehavior.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Messaging;

/// <summary>Representa "o resto do pipeline": o próximo behavior ou o handler.</summary>
public delegate Task<TResponse> RequestHandlerDelegate<TResponse>();

/// <summary>
/// Comportamento transversal que envolve a execução de um handler (decorator).
/// Pode agir antes, depois, ou interromper o pipeline sem chamar next().
/// </summary>
public interface IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken);
}
```

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Messaging/ISender.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Messaging;

/// <summary>Porta de entrada dos casos de uso: quem chama não conhece os handlers.</summary>
public interface ISender
{
    Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        where TResponse : Result, IResultFactory<TResponse>;
}
```

### 2.3.2 Como o mediator encontra o handler

O desafio: `Send` recebe um `IRequest<TResponse>`. O **tipo concreto** do pedido (`CreatePlanCommand`) só é conhecido em tempo de execução, mas para pedir o handler à injeção de dependência precisamos do tipo fechado `IRequestHandler<CreatePlanCommand, Result<PlanResponse>>`.

A técnica (a mesma que o MediatR usa por dentro):

1. Uma classe genérica `RequestPipeline<TRequest, TResponse>` que conhece os dois tipos e sabe montar o pipeline;
2. Na primeira vez que um tipo de pedido aparece, criamos essa classe por **reflection** (`MakeGenericType`);
3. Guardamos a instância em um **cache** (`ConcurrentDictionary`), porque reflection é lenta e o mesmo tipo de pedido se repete milhões de vezes.

```
Send(CreatePlanCommand)
   │
   ├─ cache[typeof(CreatePlanCommand)] existe? ── sim ──┐
   │        não                                          │
   │        └─ MakeGenericType(CreatePlanCommand,        │
   │             Result<PlanResponse>) → guarda          │
   │                                                     ▼
   └────────────────────────────── RequestPipeline<CreatePlanCommand, Result<PlanResponse>>
                                      .Handle(...)  → código 100% tipado, sem reflection
```

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Messaging/Mediator.cs`:

```csharp
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Messaging;

public sealed class Mediator(IServiceProvider serviceProvider) : ISender
{
    // Um pipeline por tipo de pedido, criado uma única vez por processo.
    private static readonly ConcurrentDictionary<Type, object> Pipelines = new();

    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        where TResponse : Result, IResultFactory<TResponse>
    {
        ArgumentNullException.ThrowIfNull(request);

        var pipeline = (RequestPipeline<TResponse>)Pipelines.GetOrAdd(
            request.GetType(),
            static (requestType, responseType) => Activator.CreateInstance(
                typeof(RequestPipeline<,>).MakeGenericType(requestType, responseType))!,
            typeof(TResponse));

        return pipeline.Handle(request, serviceProvider, cancellationToken);
    }
}

/// <summary>Base não genérica no tipo do pedido, para o Mediator poder chamar.</summary>
internal abstract class RequestPipeline<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public abstract Task<TResponse> Handle(
        IRequest<TResponse> request, IServiceProvider serviceProvider, CancellationToken cancellationToken);
}

internal sealed class RequestPipeline<TRequest, TResponse> : RequestPipeline<TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public override Task<TResponse> Handle(
        IRequest<TResponse> request, IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        var typedRequest = (TRequest)request;
        var handler = serviceProvider.GetRequiredService<IRequestHandler<TRequest, TResponse>>();

        // O núcleo do pipeline é o handler.
        RequestHandlerDelegate<TResponse> next = () => handler.Handle(typedRequest, cancellationToken);

        // Envolve de dentro para fora: o PRIMEIRO behavior registrado fica por FORA.
        foreach (var behavior in serviceProvider.GetServices<IPipelineBehavior<TRequest, TResponse>>().Reverse())
        {
            var inner = next;
            next = () => behavior.Handle(typedRequest, inner, cancellationToken);
        }

        return next();
    }
}
```

> **O detalhe do `var inner = next;`:** sem essa cópia, cada lambda capturaria a **variável** `next`, que no fim do laço aponta para o último behavior: cada behavior chamaria a si mesmo, em recursão infinita. Copiar para uma variável local dentro do laço faz cada lambda capturar o valor **daquela** iteração. É uma pergunta clássica sobre *closures* em entrevista.

### 2.3.3 Registro na injeção de dependência

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Messaging/MediatorServiceCollectionExtensions.cs`:

```csharp
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Recorra.BuildingBlocks.Application.Messaging;

public static class MediatorServiceCollectionExtensions
{
    /// <summary>Registra o mediator e todos os handlers encontrados nos assemblies informados.</summary>
    public static IServiceCollection AddMediator(this IServiceCollection services, params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddScoped<ISender, Mediator>();

        var concreteTypes = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false });

        foreach (var type in concreteTypes)
        {
            var handlerInterfaces = type.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>));

            foreach (var handlerInterface in handlerInterfaces)
                services.AddScoped(handlerInterface, type);
        }

        return services;
    }

    /// <summary>
    /// Registra um behavior genérico aberto (ex.: typeof(LoggingBehavior&lt;,&gt;)).
    /// A ordem de registro define a ordem de execução: o primeiro fica por fora.
    /// </summary>
    public static IServiceCollection AddPipelineBehavior(this IServiceCollection services, Type openGenericBehaviorType)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddScoped(typeof(IPipelineBehavior<,>), openGenericBehaviorType);
        return services;
    }
}
```

> **Por que *scoped*?** Na API, cada requisição HTTP é um *scope*. Handlers usam repositórios que usam o `DbContext` (Parte 3), que é scoped e **não é thread-safe**. Um handler singleton compartilharia o mesmo `DbContext` entre requisições simultâneas, o que corromperia dados.

---

## 2.4 Pipeline behaviors

Cada behavior resolve **uma** preocupação transversal (*cross-cutting concern*). É o padrão **Decorator**: os handlers ficam com apenas a lógica do caso de uso.

### 2.4.1 Contratos auxiliares

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Abstractions/IUnitOfWork.cs`:

```csharp
namespace Recorra.BuildingBlocks.Application.Abstractions;

/// <summary>
/// Confirma, de forma atômica, todas as alterações feitas durante um caso de uso.
/// Implementado na Infra (Parte 3) com EF Core.
/// </summary>
public interface IUnitOfWork
{
    Task CommitAsync(CancellationToken cancellationToken);
}
```

### 2.4.2 `LoggingBehavior`

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Behaviors/LoggingBehavior.cs`:

```csharp
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Behaviors;

public sealed class LoggingBehavior<TRequest, TResponse>(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public async Task<TResponse> Handle(
        TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var requestName = typeof(TRequest).Name;
        var startedAt = Stopwatch.GetTimestamp();

        logger.LogInformation("Processando {RequestName}", requestName);

        var response = await next();
        var elapsedMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;

        if (response.IsFailure)
        {
            logger.LogWarning(
                "{RequestName} falhou em {ElapsedMs:0} ms: {ErrorCode} - {ErrorMessage}",
                requestName, elapsedMs, response.Error.Code, response.Error.Message);
        }
        else
        {
            logger.LogInformation("{RequestName} concluído em {ElapsedMs:0} ms", requestName, elapsedMs);
        }

        return response;
    }
}
```

> 🔒 **LGPD:** o behavior loga o **nome** do pedido, nunca o **conteúdo**. Os comandos carregam CPF, nome e e-mail; logar o objeto inteiro espalharia dados pessoais em todas as ferramentas de log. Na Parte 11 voltaremos a isso.

> **`{RequestName}` em vez de interpolação `$"..."`:** é *logging estruturado*. O sistema de logs guarda `RequestName` como um campo pesquisável (filtrar "todas as falhas de `CreateSubscriptionCommand`"), em vez de um texto livre.

### 2.4.3 `ValidationBehavior`

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Behaviors/ValidationBehavior.cs`:

```csharp
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Behaviors;

/// <summary>
/// Notification Pattern na entrada: roda todos os validadores do pedido e devolve
/// TODOS os erros de uma vez, sem chegar ao handler.
/// </summary>
public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public async Task<TResponse> Handle(
        TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var failures = new List<FluentValidation.Results.ValidationFailure>();

        // Em sequência, com um contexto novo por validador: o ValidationContext
        // acumula falhas e não é thread-safe.
        foreach (var validator in validators)
        {
            var result = await validator.ValidateAsync(new ValidationContext<TRequest>(request), cancellationToken);
            failures.AddRange(result.Errors);
        }

        if (failures.Count == 0)
            return await next();

        var errors = failures
            .GroupBy(failure => failure.PropertyName, failure => failure.ErrorMessage)
            .ToDictionary(group => group.Key, group => group.Distinct().ToArray());

        // static abstract em ação: cria a falha do tipo exato que o caso de uso retorna.
        return TResponse.Failure(Error.Validation(errors));
    }
}
```

### 2.4.4 `DomainExceptionBehavior`

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Behaviors/DomainExceptionBehavior.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.BuildingBlocks.Application.Behaviors;

/// <summary>
/// O domínio falha rápido com DomainException (Parte 1). Aqui, na borda da Application,
/// a exceção vira um Result do tipo BusinessRule, e quem chama não precisa conhecê-la.
/// </summary>
public sealed class DomainExceptionBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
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
        catch (DomainException exception)
        {
            return TResponse.Failure(Error.BusinessRule("business_rule_violation", exception.Message));
        }
    }
}
```

> **Só `DomainException` é capturada.** Um `NullReferenceException` ou um erro de banco **não** pode virar "regra de negócio violada": isso esconderia bugs. Essas exceções continuam subindo e viram HTTP 500 na API.

### 2.4.5 `UnitOfWorkBehavior`

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Behaviors/UnitOfWorkBehavior.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Behaviors;

/// <summary>
/// Faz o commit ao final de um COMANDO bem-sucedido. Consultas e comandos que
/// falharam nunca fazem commit.
/// </summary>
public sealed class UnitOfWorkBehavior<TRequest, TResponse>(IUnitOfWork unitOfWork)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public async Task<TResponse> Handle(
        TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is not IBaseCommand)
            return await next();

        var response = await next();

        if (response.IsSuccess)
            await unitOfWork.CommitAsync(cancellationToken);

        return response;
    }
}
```

### 2.4.6 A ordem importa

Vamos registrar os behaviors nesta ordem (de fora para dentro):

```
Logging → DomainException → Validation → UnitOfWork → Handler
```

| Se fosse diferente... | Problema |
|---|---|
| `UnitOfWork` **por fora** do `DomainException` | O `DomainExceptionBehavior` converteria a exceção em `Result` de falha **dentro**; para o UoW chegaria um `Result`, e ele precisaria checar `IsSuccess` (ele checa, mas a garantia fica frágil) |
| `Validation` **por fora** do `Logging` | Pedidos inválidos não apareceriam nos logs |
| `Validation` **por dentro** do `UnitOfWork` | Funcionaria, mas validar depois de abrir a unidade de trabalho é desperdício |

### 2.4.7 🔴🟢 Testando o mediator e os behaviors juntos

Vamos testar com uma injeção de dependência **real** (`ServiceCollection`): assim os testes verificam também o registro, a resolução e a ordem do pipeline, que são justamente as partes onde mediators costumam quebrar.

Crie `building-blocks/tests/Recorra.BuildingBlocks.UnitTests/Messaging/MediatorTestDoubles.cs`:

```csharp
using FluentValidation;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.BuildingBlocks.UnitTests.Messaging;

/// <summary>Registra a ordem em que as coisas aconteceram durante um Send.</summary>
internal sealed class CallLog
{
    public List<string> Entries { get; } = [];
}

internal sealed class FakeUnitOfWork : IUnitOfWork
{
    public int Commits { get; private set; }

    public Task CommitAsync(CancellationToken cancellationToken)
    {
        Commits++;
        return Task.CompletedTask;
    }
}

// ---------- Pedidos ----------

internal sealed record CreateThingCommand(string Name) : ICommand<string>;

internal sealed record DeleteThingCommand(bool ThrowDomainException = false, bool ReturnFailure = false) : ICommand;

internal sealed record GetThingQuery(int Id) : IQuery<string>;

/// <summary>Pedido sem handler registrado, para testar o erro de configuração.</summary>
internal sealed record OrphanQuery : IQuery<int>;

// ---------- Handlers ----------

internal sealed class CreateThingCommandHandler(CallLog log) : ICommandHandler<CreateThingCommand, string>
{
    public Task<Result<string>> Handle(CreateThingCommand command, CancellationToken cancellationToken)
    {
        log.Entries.Add("handler");
        return Task.FromResult<Result<string>>($"created:{command.Name}");
    }
}

internal sealed class DeleteThingCommandHandler(CallLog log) : ICommandHandler<DeleteThingCommand>
{
    public Task<Result> Handle(DeleteThingCommand command, CancellationToken cancellationToken)
    {
        log.Entries.Add("handler");

        if (command.ThrowDomainException)
            throw new DomainException("Regra violada.");

        return Task.FromResult(command.ReturnFailure
            ? Result.Failure(Error.Conflict("thing_conflict", "Conflito."))
            : Result.Success());
    }
}

internal sealed class GetThingQueryHandler(CallLog log) : IQueryHandler<GetThingQuery, string>
{
    public Task<Result<string>> Handle(GetThingQuery query, CancellationToken cancellationToken)
    {
        log.Entries.Add("handler");
        return Task.FromResult<Result<string>>($"thing:{query.Id}");
    }
}

// ---------- Validador ----------

internal sealed class CreateThingCommandValidator : AbstractValidator<CreateThingCommand>
{
    public CreateThingCommandValidator()
    {
        RuleFor(command => command.Name).NotEmpty().MaximumLength(10);
    }
}

// ---------- Behaviors de teste (para verificar a ordem) ----------

internal sealed class FirstBehavior<TRequest, TResponse>(CallLog log) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        log.Entries.Add("first:before");
        var response = await next();
        log.Entries.Add("first:after");
        return response;
    }
}

internal sealed class SecondBehavior<TRequest, TResponse>(CallLog log) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        log.Entries.Add("second:before");
        var response = await next();
        log.Entries.Add("second:after");
        return response;
    }
}
```

Crie `building-blocks/tests/Recorra.BuildingBlocks.UnitTests/Messaging/MediatorTests.cs`:

```csharp
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.Behaviors;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.UnitTests.Messaging;

public class MediatorTests
{
    [Fact(DisplayName = nameof(Send_Command_ShouldInvokeHandlerAndReturnValue))]
    [Trait("BuildingBlocks", "Mediator")]
    public async Task Send_Command_ShouldInvokeHandlerAndReturnValue()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var result = await sender.Send(new CreateThingCommand("abc"));

        result.Value.ShouldBe("created:abc");
    }

    [Fact(DisplayName = nameof(Send_Query_ShouldInvokeHandler))]
    [Trait("BuildingBlocks", "Mediator")]
    public async Task Send_Query_ShouldInvokeHandler()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var result = await sender.Send(new GetThingQuery(7));

        result.Value.ShouldBe("thing:7");
    }

    [Fact(DisplayName = nameof(Send_WithoutRegisteredHandler_ShouldThrow))]
    [Trait("BuildingBlocks", "Mediator")]
    public async Task Send_WithoutRegisteredHandler_ShouldThrow()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // Lambda async: garante que a exceção chegue como Task com falha, mesmo se lançada de forma síncrona.
        await Should.ThrowAsync<InvalidOperationException>(async () => await sender.Send(new OrphanQuery()));
    }

    [Fact(DisplayName = nameof(Behaviors_ShouldWrapHandlerInRegistrationOrder))]
    [Trait("BuildingBlocks", "Mediator")]
    public async Task Behaviors_ShouldWrapHandlerInRegistrationOrder()
    {
        using var provider = BuildProvider(services => services
            .AddPipelineBehavior(typeof(FirstBehavior<,>))
            .AddPipelineBehavior(typeof(SecondBehavior<,>)));
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var log = provider.GetRequiredService<CallLog>();

        await sender.Send(new GetThingQuery(1));

        log.Entries.ShouldBe(new[] { "first:before", "second:before", "handler", "second:after", "first:after" });
    }

    [Fact(DisplayName = nameof(Validation_InvalidRequest_ShouldReturnErrorsWithoutCallingHandler))]
    [Trait("BuildingBlocks", "Mediator")]
    public async Task Validation_InvalidRequest_ShouldReturnErrorsWithoutCallingHandler()
    {
        using var provider = BuildProvider(services => services.AddPipelineBehavior(typeof(ValidationBehavior<,>)));
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var log = provider.GetRequiredService<CallLog>();

        var result = await sender.Send(new CreateThingCommand(""));

        result.Error!.Type.ShouldBe(ErrorType.Validation);
        result.Error.ValidationErrors.ContainsKey(nameof(CreateThingCommand.Name)).ShouldBeTrue();
        log.Entries.ShouldBeEmpty();
    }

    [Fact(DisplayName = nameof(Validation_ValidRequest_ShouldCallHandler))]
    [Trait("BuildingBlocks", "Mediator")]
    public async Task Validation_ValidRequest_ShouldCallHandler()
    {
        using var provider = BuildProvider(services => services.AddPipelineBehavior(typeof(ValidationBehavior<,>)));
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var result = await sender.Send(new CreateThingCommand("ok"));

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact(DisplayName = nameof(UnitOfWork_SuccessfulCommand_ShouldCommitOnce))]
    [Trait("BuildingBlocks", "Mediator")]
    public async Task UnitOfWork_SuccessfulCommand_ShouldCommitOnce()
    {
        using var provider = BuildProvider(services => services.AddPipelineBehavior(typeof(UnitOfWorkBehavior<,>)));
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        await sender.Send(new DeleteThingCommand());

        provider.GetRequiredService<FakeUnitOfWork>().Commits.ShouldBe(1);
    }

    [Fact(DisplayName = nameof(UnitOfWork_FailedCommand_ShouldNotCommit))]
    [Trait("BuildingBlocks", "Mediator")]
    public async Task UnitOfWork_FailedCommand_ShouldNotCommit()
    {
        using var provider = BuildProvider(services => services.AddPipelineBehavior(typeof(UnitOfWorkBehavior<,>)));
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var result = await sender.Send(new DeleteThingCommand(ReturnFailure: true));

        result.IsFailure.ShouldBeTrue();
        provider.GetRequiredService<FakeUnitOfWork>().Commits.ShouldBe(0);
    }

    [Fact(DisplayName = nameof(UnitOfWork_Query_ShouldNeverCommit))]
    [Trait("BuildingBlocks", "Mediator")]
    public async Task UnitOfWork_Query_ShouldNeverCommit()
    {
        using var provider = BuildProvider(services => services.AddPipelineBehavior(typeof(UnitOfWorkBehavior<,>)));
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        await sender.Send(new GetThingQuery(1));

        provider.GetRequiredService<FakeUnitOfWork>().Commits.ShouldBe(0);
    }

    [Fact(DisplayName = nameof(DomainException_ShouldBecomeBusinessRuleErrorAndNotCommit))]
    [Trait("BuildingBlocks", "Mediator")]
    public async Task DomainException_ShouldBecomeBusinessRuleErrorAndNotCommit()
    {
        using var provider = BuildProvider(services => services
            .AddPipelineBehavior(typeof(DomainExceptionBehavior<,>))
            .AddPipelineBehavior(typeof(UnitOfWorkBehavior<,>)));
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var result = await sender.Send(new DeleteThingCommand(ThrowDomainException: true));

        result.Error!.Type.ShouldBe(ErrorType.BusinessRule);
        result.Error.Message.ShouldBe("Regra violada.");
        provider.GetRequiredService<FakeUnitOfWork>().Commits.ShouldBe(0);
    }

    [Fact(DisplayName = nameof(Logging_ShouldNotChangeResult))]
    [Trait("BuildingBlocks", "Mediator")]
    public async Task Logging_ShouldNotChangeResult()
    {
        using var provider = BuildProvider(services => services.AddPipelineBehavior(typeof(LoggingBehavior<,>)));
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var success = await sender.Send(new CreateThingCommand("abc"));
        var failure = await sender.Send(new DeleteThingCommand(ReturnFailure: true));

        success.Value.ShouldBe("created:abc");
        failure.Error!.Code.ShouldBe("thing_conflict");
    }

    private static ServiceProvider BuildProvider(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();

        services.AddSingleton<CallLog>();
        services.AddSingleton<FakeUnitOfWork>();
        services.AddSingleton<IUnitOfWork>(sp => sp.GetRequiredService<FakeUnitOfWork>());
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddValidatorsFromAssemblyContaining<MediatorTests>(includeInternalTypes: true);
        services.AddMediator(typeof(MediatorTests).Assembly);

        configure?.Invoke(services);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });
    }
}
```

> **`ValidateScopes` e `ValidateOnBuild`:** fazem a DI reclamar na hora de montar o container se algo estiver mal registrado (por exemplo, um singleton dependendo de um scoped). Por isso os testes criam um **scope** antes de pedir o `ISender`, exatamente como a API fará a cada requisição.

Rode `dotnet test`: **verde**.

```bash
git add .
git commit -m "feat(building-blocks): mediator com pipeline behaviors de log, validacao, dominio e unit of work"
```

---

## 2.5 Utilitários: tempo e paginação

### 2.5.1 A data "de hoje" no Brasil

O servidor roda em **UTC**. Às 22h de 31/10 em São Paulo, já é **01h de 01/11 em UTC**. Se a assinatura usar "a data de hoje" em UTC, um cliente que assinou na noite de 31/10 terá a âncora em 01/11, e o problema do dia 31 (Parte 1) volta pela porta dos fundos.

**Regra do projeto:** instantes (`DateTimeOffset`) são sempre gravados em **UTC**; **datas de negócio** (`DateOnly`: vencimento, início da assinatura) são calculadas no **fuso do negócio**.

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Time/TimeProviderExtensions.cs`:

```csharp
namespace Recorra.BuildingBlocks.Application.Time;

public static class TimeProviderExtensions
{
    /// <summary>Fuso de negócio da plataforma (Brasil não tem horário de verão desde 2019).</summary>
    public static readonly TimeZoneInfo BusinessTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    /// <summary>A data de "hoje" no fuso de negócio, e não em UTC.</summary>
    public static DateOnly GetBusinessToday(this TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        var localNow = TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), BusinessTimeZone);
        return DateOnly.FromDateTime(localNow.DateTime);
    }
}
```

> O `TimeProvider` (.NET 8+) é a abstração oficial de relógio do .NET. Em produção usamos `TimeProvider.System`; nos testes, o `FakeTimeProvider`, cujo horário controlamos. O id `America/Sao_Paulo` (padrão IANA) funciona no Windows e no Linux a partir do .NET 6.

> **Simplificação consciente:** um único fuso para toda a plataforma. Um produto real com clientes em vários países guardaria o fuso **por merchant**. Fica registrado como evolução.

### 2.5.2 Paginação

Crie `building-blocks/src/Recorra.BuildingBlocks.Application/Pagination/PagedResult.cs`:

```csharp
namespace Recorra.BuildingBlocks.Application.Pagination;

public sealed record PageRequest(int Page, int PageSize)
{
    public const int MaxPageSize = 100;

    public int Skip => (Page - 1) * PageSize;
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalItems)
{
    public int TotalPages => PageSize == 0 ? 0 : (int)Math.Ceiling(TotalItems / (double)PageSize);
}
```

---

## 2.6 Ajustes no domínio: `TryParse`

Os validadores de entrada vão precisar perguntar "este texto é um CPF/CNPJ válido?" **sem** capturar exceções (exceção como fluxo de controle é justamente o que estamos evitando). Vamos acrescentar `TryParse` ao `Document` e ao `Email`, no mesmo padrão do `int.TryParse` do .NET.

### 🔴 Red

Acrescente ao final da classe `DocumentTests` (Parte 1):

```csharp
    [Theory(DisplayName = nameof(TryParse_ShouldReportValidity))]
    [Trait("Domain", "Document")]
    [InlineData("529.982.247-25", true)]
    [InlineData("12.ABC.345/01DE-35", true)]
    [InlineData("529.982.247-24", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryParse_ShouldReportValidity(string? input, bool expected)
    {
        var valid = Document.TryParse(input, out var document);

        valid.ShouldBe(expected);
        (document is not null).ShouldBe(expected);
    }
```

E ao final da classe `EmailTests`:

```csharp
    [Theory(DisplayName = nameof(TryParse_ShouldReportValidity))]
    [Trait("Domain", "Email")]
    [InlineData("joe@exemplo.com", true)]
    [InlineData("joe@localhost", false)]
    [InlineData(null, false)]
    public void TryParse_ShouldReportValidity(string? input, bool expected)
    {
        var valid = Email.TryParse(input, out var email);

        valid.ShouldBe(expected);
        (email is not null).ShouldBe(expected);
    }
```

### 🟢 Green

No `Document.cs`, acrescente `using System.Diagnostics.CodeAnalysis;` no topo e **substitua** o método `Parse` por estes dois:

```csharp
    public static Document Parse(string? raw) =>
        TryParse(raw, out var document)
            ? document
            : throw new DomainException("Documento inválido: informe um CPF ou CNPJ válido.");

    public static bool TryParse(string? raw, [NotNullWhen(true)] out Document? document)
    {
        document = null;

        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var normalized = Normalize(raw);

        document = normalized.Length switch
        {
            11 when IsValidCpf(normalized) => new Document(normalized, DocumentType.Cpf),
            14 when IsValidCnpj(normalized) => new Document(normalized, DocumentType.Cnpj),
            _ => null,
        };

        return document is not null;
    }
```

> O `using Recorra.BuildingBlocks.Domain.Validation;` do `Document.cs` deixa de ser usado. Pode removê-lo.

No `Email.cs`, acrescente `using System.Diagnostics.CodeAnalysis;` e **substitua** o método `Parse` por:

```csharp
    public static Email Parse(string? raw) =>
        TryParse(raw, out var email) ? email : throw new DomainException("E-mail inválido.");

    public static bool TryParse(string? raw, [NotNullWhen(true)] out Email? email)
    {
        email = null;

        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var value = raw.Trim().ToLowerInvariant();

        // MailAddress aceita formatos como "Nome <email>"; exigimos que o endereço
        // extraído seja exatamente o texto informado.
        if (value.Length > MaxLength
            || !MailAddress.TryCreate(value, out var address)
            || address.Address != value
            || !address.Host.Contains('.'))
        {
            return false;
        }

        email = new Email(value);
        return true;
    }
```

> O `Guard` também sai do `Email.cs`; remova o `using` correspondente.

> **`[NotNullWhen(true)]`** diz ao compilador: quando o método retorna `true`, o `out` não é nulo. É assim que o `if (Document.TryParse(x, out var doc)) doc.Value...` compila sem avisos de nulidade.

Rode **todos** os testes: os da Parte 1 continuam verdes. Isso é **refatoração protegida por testes**: mudamos a implementação do `Parse` e os 30 testes de documento e e-mail garantem que o comportamento ficou igual.

```bash
git add .
git commit -m "refactor(subscriptions): TryParse em Document e Email"
```

---

## 2.7 Portas: repositórios e consultas

### 2.7.1 Repositórios (lado de escrita)

**Onde fica a interface do repositório?** No **domínio**. Ela é uma *porta*: o domínio diz "preciso guardar e recuperar planos", e a infraestrutura (Parte 3) fornece o *adaptador*. É a inversão de dependência que mantém o teste de arquitetura verde.

**Regras dos repositórios do Recorra:**
- **um repositório por agregado** (nunca `IPlanoRepository` com métodos de assinatura);
- **toda busca exige o `TenantId`**: é impossível, por construção, carregar o plano de outro merchant;
- **sem `Update`**: o EF Core rastreia as alterações nos agregados carregados, e o commit as grava;
- **só o que os comandos precisam**: listagens e filtros ficam no lado de leitura.

Crie `services/subscriptions/src/Recorra.Subscriptions.Domain/Plans/IPlanRepository.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Domain.Plans;

public interface IPlanRepository
{
    Task AddAsync(Plan plan, CancellationToken cancellationToken);

    Task<Plan?> GetByIdAsync(TenantId tenantId, PlanId planId, CancellationToken cancellationToken);
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Domain/Customers/ICustomerRepository.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Domain.Customers;

public interface ICustomerRepository
{
    Task AddAsync(Customer customer, CancellationToken cancellationToken);

    Task<Customer?> GetByIdAsync(TenantId tenantId, CustomerId customerId, CancellationToken cancellationToken);

    Task<bool> ExistsWithDocumentAsync(TenantId tenantId, Document document, CancellationToken cancellationToken);
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Domain/Subscriptions/ISubscriptionRepository.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Domain.Subscriptions;

public interface ISubscriptionRepository
{
    Task AddAsync(Subscription subscription, CancellationToken cancellationToken);

    Task<Subscription?> GetByIdAsync(TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken);
}
```

### 2.7.2 Consultas (lado de leitura)

As consultas devolvem **DTOs prontos**, e não agregados. Na Parte 3, elas serão implementadas com projeções `AsNoTracking()` direto para o DTO: sem carregar o agregado, sem rastreamento de mudanças, e juntando dados de várias tabelas (nome do plano + nome do cliente) em uma única consulta SQL.

Essas interfaces ficam na **Application**, junto dos DTOs que elas devolvem (o domínio não conhece DTOs). Vamos criá-las nas próximas seções, junto de cada caso de uso.

---

## 2.8 Casos de uso de Planos

### Estrutura de pastas

```
Recorra.Subscriptions.Application/
├── AssemblyReference.cs              (já existe, da Parte 0)
├── DependencyInjection.cs
├── Plans/
│   ├── PlanErrors.cs
│   ├── PlanResponse.cs
│   ├── IPlanQueries.cs
│   ├── CreatePlan/        CreatePlanCommand.cs, CreatePlanCommandHandler.cs
│   ├── DeactivatePlan/    DeactivatePlanCommand.cs, DeactivatePlanCommandHandler.cs
│   └── GetPlan/           GetPlanQuery.cs, GetPlanQueryHandler.cs
├── Customers/ ...
└── Subscriptions/ ...
```

> Cada caso de uso tem uma pasta com o pedido (**+ validador**, no mesmo arquivo) e o handler. É a organização do projeto de referência (`UseCases/Category/CreateCategory/`), só que agrupada por agregado.

### 2.8.1 Tipos comuns

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Plans/PlanResponse.cs`:

```csharp
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans;

public sealed record PlanResponse(
    Guid Id,
    string Name,
    decimal Price,
    string Currency,
    BillingCycle Cycle,
    int TrialDays,
    bool IsActive,
    DateTimeOffset CreatedAt)
{
    public static PlanResponse FromDomain(Plan plan) => new(
        plan.Id.Value,
        plan.Name,
        plan.Price.Amount,
        plan.Price.Currency,
        plan.Cycle,
        plan.TrialDays,
        plan.IsActive,
        plan.CreatedAt);
}
```

> **O DTO não expõe o `TenantId`.** Quem consulta já é o próprio tenant; devolver o id do tenant não ajuda o cliente e ainda vaza um identificador interno.

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Plans/PlanErrors.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans;

/// <summary>Catálogo de erros de planos: códigos estáveis, que fazem parte do contrato da API.</summary>
public static class PlanErrors
{
    public static Error NotFound(PlanId planId) =>
        Error.NotFound("plan_not_found", $"Plano {planId} não encontrado.");
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Plans/IPlanQueries.cs`:

```csharp
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans;

public interface IPlanQueries
{
    Task<PlanResponse?> GetByIdAsync(TenantId tenantId, PlanId planId, CancellationToken cancellationToken);
}
```

### 2.8.2 `CreatePlan`

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Plans/CreatePlan/CreatePlanCommand.cs`:

```csharp
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans.CreatePlan;

public sealed record CreatePlanCommand(
    TenantId TenantId,
    string Name,
    decimal Price,
    string Currency,
    BillingCycle Cycle,
    int TrialDays) : ICommand<PlanResponse>;

public sealed class CreatePlanCommandValidator : AbstractValidator<CreatePlanCommand>
{
    public CreatePlanCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();

        RuleFor(command => command.Name)
            .NotEmpty()
            .MinimumLength(Plan.NameMinLength)
            .MaximumLength(Plan.NameMaxLength);

        RuleFor(command => command.Price)
            .GreaterThan(0)
            .PrecisionScale(12, 2, ignoreTrailingZeros: true);

        RuleFor(command => command.Currency)
            .NotEmpty()
            .Matches("^[A-Z]{3}$").WithMessage("Use um código de moeda ISO 4217, como BRL.");

        RuleFor(command => command.Cycle).IsInEnum();

        RuleFor(command => command.TrialDays).InclusiveBetween(0, Plan.MaxTrialDays);
    }
}
```

> **Validação duplicada?** As regras parecem repetir as do domínio, e de propósito:
>
> | | Validador (Application) | Domínio |
> |---|---|---|
> | Objetivo | Experiência de quem usa a API: **todos** os erros de uma vez, por campo | **Garantia**: um plano inválido nunca existe |
> | Falha como | `Result` de validação → HTTP 400 com a lista de erros | `DomainException` → HTTP 422 (não deveria acontecer se o validador fez seu trabalho) |
>
> Para não divergirem, o validador **reaproveita as constantes do domínio** (`Plan.NameMaxLength`, `Plan.MaxTrialDays`).

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Plans/CreatePlan/CreatePlanCommandHandler.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans.CreatePlan;

public sealed class CreatePlanCommandHandler(IPlanRepository planRepository, TimeProvider timeProvider)
    : ICommandHandler<CreatePlanCommand, PlanResponse>
{
    public async Task<Result<PlanResponse>> Handle(CreatePlanCommand command, CancellationToken cancellationToken)
    {
        var plan = Plan.Create(
            command.TenantId,
            command.Name,
            Money.Of(command.Price, command.Currency),
            command.Cycle,
            command.TrialDays,
            timeProvider.GetUtcNow());

        await planRepository.AddAsync(plan, cancellationToken);

        // Sem commit aqui: o UnitOfWorkBehavior cuida disso.
        return PlanResponse.FromDomain(plan);
    }
}
```

### 2.8.3 `DeactivatePlan`

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Plans/DeactivatePlan/DeactivatePlanCommand.cs`:

```csharp
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans.DeactivatePlan;

public sealed record DeactivatePlanCommand(TenantId TenantId, PlanId PlanId) : ICommand;

public sealed class DeactivatePlanCommandValidator : AbstractValidator<DeactivatePlanCommand>
{
    public DeactivatePlanCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.PlanId).NotEmpty();
    }
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Plans/DeactivatePlan/DeactivatePlanCommandHandler.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans.DeactivatePlan;

public sealed class DeactivatePlanCommandHandler(IPlanRepository planRepository, TimeProvider timeProvider)
    : ICommandHandler<DeactivatePlanCommand>
{
    public async Task<Result> Handle(DeactivatePlanCommand command, CancellationToken cancellationToken)
    {
        var plan = await planRepository.GetByIdAsync(command.TenantId, command.PlanId, cancellationToken);
        if (plan is null)
            return PlanErrors.NotFound(command.PlanId);

        plan.Deactivate(timeProvider.GetUtcNow());

        return Result.Success();
    }
}
```

> Repare que nada foi "salvo" explicitamente: o plano foi **carregado** pelo repositório e alterado. Na Parte 3, o EF Core percebe a alteração e o `CommitAsync` grava. Esse é o padrão de repositório com *change tracking*.

### 2.8.4 `GetPlan`

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Plans/GetPlan/GetPlanQuery.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans.GetPlan;

public sealed record GetPlanQuery(TenantId TenantId, PlanId PlanId) : IQuery<PlanResponse>;
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Plans/GetPlan/GetPlanQueryHandler.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.Subscriptions.Application.Plans.GetPlan;

public sealed class GetPlanQueryHandler(IPlanQueries planQueries) : IQueryHandler<GetPlanQuery, PlanResponse>
{
    public async Task<Result<PlanResponse>> Handle(GetPlanQuery query, CancellationToken cancellationToken)
    {
        var plan = await planQueries.GetByIdAsync(query.TenantId, query.PlanId, cancellationToken);

        return plan is null ? PlanErrors.NotFound(query.PlanId) : plan;
    }
}
```

> **Cuidado com o operador ternário:** `plan is null ? PlanErrors.NotFound(...) : plan` mistura um `Error` e um `PlanResponse`. Funciona porque o C# converte os dois ramos para o tipo de retorno do método (`Result<PlanResponse>`) usando as conversões implícitas. Isso é a *conversão de expressão condicional com tipo alvo*, disponível desde o C# 9.

### 2.8.5 🔴🟢 Testes dos casos de uso de planos

Nos testes de handlers, os repositórios são **dublês** criados com NSubstitute, e o relógio é um `FakeTimeProvider`.

Crie `services/subscriptions/tests/Recorra.Subscriptions.UnitTests/UseCases/ApplicationTestClock.cs`:

```csharp
using Microsoft.Extensions.Time.Testing;

namespace Recorra.Subscriptions.UnitTests.UseCases;

internal static class ApplicationTestClock
{
    /// <summary>01/11/2026 02:00 UTC = 31/10/2026 23:00 em São Paulo.</summary>
    public static readonly DateTimeOffset UtcNow = new(2026, 11, 1, 2, 0, 0, TimeSpan.Zero);

    public static FakeTimeProvider Create() => new(UtcNow);
}
```

> ⚠️ **Por que `UseCases/` e não `Application/`?** O mesmo motivo da Parte 1: um namespace `Recorra.Subscriptions.UnitTests.Application` faria `typeof(Application.AssemblyReference)`, no teste de arquitetura, apontar para o namespace errado.

> **O horário foi escolhido a dedo:** 23h em São Paulo e já "amanhã" em UTC. É o cenário que pega o bug de fuso, e vamos usá-lo nos testes de assinatura.

Crie `services/subscriptions/tests/Recorra.Subscriptions.UnitTests/UseCases/Plans/CreatePlanTests.cs`:

```csharp
using FluentValidation.TestHelper;
using NSubstitute;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Plans.CreatePlan;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.UnitTests.UseCases.Plans;

public class CreatePlanTests
{
    private readonly IPlanRepository _planRepository = Substitute.For<IPlanRepository>();

    [Fact(DisplayName = nameof(Handle_ValidCommand_ShouldAddPlanAndReturnResponse))]
    [Trait("Application", "CreatePlan")]
    public async Task Handle_ValidCommand_ShouldAddPlanAndReturnResponse()
    {
        var handler = new CreatePlanCommandHandler(_planRepository, ApplicationTestClock.Create());
        var command = ValidCommand();

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Name.ShouldBe(command.Name);
        result.Value.Price.ShouldBe(command.Price);
        result.Value.IsActive.ShouldBeTrue();
        result.Value.CreatedAt.ShouldBe(ApplicationTestClock.UtcNow);
        await _planRepository.Received(1).AddAsync(
            Arg.Is<Plan>(plan => plan.Id.Value == result.Value.Id && plan.TenantId == command.TenantId),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = nameof(Validator_ValidCommand_ShouldPass))]
    [Trait("Application", "CreatePlan")]
    public void Validator_ValidCommand_ShouldPass()
    {
        new CreatePlanCommandValidator().TestValidate(ValidCommand()).ShouldNotHaveAnyValidationErrors();
    }

    [Fact(DisplayName = nameof(Validator_InvalidCommand_ShouldReportEveryField))]
    [Trait("Application", "CreatePlan")]
    public void Validator_InvalidCommand_ShouldReportEveryField()
    {
        var command = new CreatePlanCommand(default, "", -1m, "real", (BillingCycle)2, 999);

        var result = new CreatePlanCommandValidator().TestValidate(command);

        // Notification Pattern: todos os erros de uma vez.
        result.ShouldHaveValidationErrorFor(c => c.TenantId);
        result.ShouldHaveValidationErrorFor(c => c.Name);
        result.ShouldHaveValidationErrorFor(c => c.Price);
        result.ShouldHaveValidationErrorFor(c => c.Currency);
        result.ShouldHaveValidationErrorFor(c => c.Cycle);
        result.ShouldHaveValidationErrorFor(c => c.TrialDays);
    }

    [Fact(DisplayName = nameof(Validator_PriceWithThreeDecimals_ShouldFail))]
    [Trait("Application", "CreatePlan")]
    public void Validator_PriceWithThreeDecimals_ShouldFail()
    {
        var command = ValidCommand() with { Price = 10.999m };

        new CreatePlanCommandValidator().TestValidate(command).ShouldHaveValidationErrorFor(c => c.Price);
    }

    private static CreatePlanCommand ValidCommand() =>
        new(TenantId.New(), "Plano Ouro", 149.90m, "BRL", BillingCycle.Monthly, 7);
}
```

Crie `services/subscriptions/tests/Recorra.Subscriptions.UnitTests/UseCases/Plans/DeactivateAndGetPlanTests.cs`:

```csharp
using NSubstitute;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Application.Plans.DeactivatePlan;
using Recorra.Subscriptions.Application.Plans.GetPlan;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.UseCases.Plans;

public class DeactivateAndGetPlanTests
{
    private readonly IPlanRepository _planRepository = Substitute.For<IPlanRepository>();
    private readonly IPlanQueries _planQueries = Substitute.For<IPlanQueries>();

    [Fact(DisplayName = nameof(Deactivate_ExistingPlan_ShouldDeactivate))]
    [Trait("Application", "DeactivatePlan")]
    public async Task Deactivate_ExistingPlan_ShouldDeactivate()
    {
        var plan = new PlanBuilder().Build();
        _planRepository.GetByIdAsync(plan.TenantId, plan.Id, Arg.Any<CancellationToken>()).Returns(plan);
        var handler = new DeactivatePlanCommandHandler(_planRepository, ApplicationTestClock.Create());

        var result = await handler.Handle(new DeactivatePlanCommand(plan.TenantId, plan.Id), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        plan.IsActive.ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(Deactivate_PlanOfAnotherTenant_ShouldReturnNotFound))]
    [Trait("Application", "DeactivatePlan")]
    public async Task Deactivate_PlanOfAnotherTenant_ShouldReturnNotFound()
    {
        // O repositório só encontra o plano com o tenant correto. Outro tenant → null.
        var plan = new PlanBuilder().Build();
        _planRepository.GetByIdAsync(plan.TenantId, plan.Id, Arg.Any<CancellationToken>()).Returns(plan);
        var handler = new DeactivatePlanCommandHandler(_planRepository, ApplicationTestClock.Create());

        var result = await handler.Handle(new DeactivatePlanCommand(TenantId.New(), plan.Id), CancellationToken.None);

        result.Error!.Type.ShouldBe(ErrorType.NotFound);
        plan.IsActive.ShouldBeTrue();
    }

    [Fact(DisplayName = nameof(Get_ExistingPlan_ShouldReturnResponse))]
    [Trait("Application", "GetPlan")]
    public async Task Get_ExistingPlan_ShouldReturnResponse()
    {
        var plan = new PlanBuilder().Build();
        var response = PlanResponse.FromDomain(plan);
        _planQueries.GetByIdAsync(plan.TenantId, plan.Id, Arg.Any<CancellationToken>()).Returns(response);
        var handler = new GetPlanQueryHandler(_planQueries);

        var result = await handler.Handle(new GetPlanQuery(plan.TenantId, plan.Id), CancellationToken.None);

        result.Value.ShouldBe(response);
    }

    [Fact(DisplayName = nameof(Get_MissingPlan_ShouldReturnNotFound))]
    [Trait("Application", "GetPlan")]
    public async Task Get_MissingPlan_ShouldReturnNotFound()
    {
        var handler = new GetPlanQueryHandler(_planQueries);

        var result = await handler.Handle(new GetPlanQuery(TenantId.New(), PlanId.New()), CancellationToken.None);

        result.Error!.Code.ShouldBe("plan_not_found");
    }
}
```

> **Um substitute não configurado** devolve o valor padrão: para `Task<Plan?>`, uma `Task` completa com `null`. É por isso que o teste `Get_MissingPlan` não precisa configurar nada.

Rode: **verde**.

```bash
git add .
git commit -m "feat(subscriptions): casos de uso de planos"
```

---

## 2.9 Casos de uso de Clientes

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Customers/CustomerResponse.cs`:

```csharp
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Application.Customers;

public sealed record CustomerResponse(
    Guid Id,
    string Name,
    string Document,
    DocumentType DocumentType,
    string Email,
    DateTimeOffset CreatedAt)
{
    public static CustomerResponse FromDomain(Customer customer) => new(
        customer.Id.Value,
        customer.Name,
        customer.Document.Formatted,
        customer.Document.Type,
        customer.Email.Value,
        customer.CreatedAt);
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Customers/CustomerErrors.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Application.Customers;

public static class CustomerErrors
{
    public static Error NotFound(CustomerId customerId) =>
        Error.NotFound("customer_not_found", $"Cliente {customerId} não encontrado.");

    public static Error DocumentAlreadyRegistered(Document document) =>
        Error.Conflict("customer_document_conflict", $"Já existe um cliente com o documento {document.Formatted}.");
}
```

### `RegisterCustomer`

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Customers/RegisterCustomer/RegisterCustomerCommand.cs`:

```csharp
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Application.Customers.RegisterCustomer;

public sealed record RegisterCustomerCommand(
    TenantId TenantId,
    string Name,
    string Document,
    string Email) : ICommand<CustomerResponse>;

public sealed class RegisterCustomerCommandValidator : AbstractValidator<RegisterCustomerCommand>
{
    public RegisterCustomerCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();

        RuleFor(command => command.Name)
            .NotEmpty()
            .Length(Customer.NameMinLength, Customer.NameMaxLength);

        RuleFor(command => command.Document)
            .Must(document => Document.TryParse(document, out _))
            .WithMessage("Informe um CPF ou CNPJ válido.");

        RuleFor(command => command.Email)
            .Must(email => Email.TryParse(email, out _))
            .WithMessage("Informe um e-mail válido.");
    }
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Customers/RegisterCustomer/RegisterCustomerCommandHandler.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Application.Customers.RegisterCustomer;

public sealed class RegisterCustomerCommandHandler(ICustomerRepository customerRepository, TimeProvider timeProvider)
    : ICommandHandler<RegisterCustomerCommand, CustomerResponse>
{
    public async Task<Result<CustomerResponse>> Handle(RegisterCustomerCommand command, CancellationToken cancellationToken)
    {
        var document = Document.Parse(command.Document);

        if (await customerRepository.ExistsWithDocumentAsync(command.TenantId, document, cancellationToken))
            return CustomerErrors.DocumentAlreadyRegistered(document);

        var customer = Customer.Register(
            command.TenantId,
            command.Name,
            document,
            Email.Parse(command.Email),
            timeProvider.GetUtcNow());

        await customerRepository.AddAsync(customer, cancellationToken);

        return CustomerResponse.FromDomain(customer);
    }
}
```

> ⚠️ **Verificar e depois inserir não é suficiente.** Se duas requisições com o mesmo CPF chegarem **ao mesmo tempo**, as duas podem passar pelo `ExistsWithDocumentAsync` antes de qualquer uma gravar (*race condition* do tipo *check-then-act*). A verificação no handler dá uma mensagem amigável no caso comum; a **garantia** virá de um **índice único** `(tenant_id, document)` no banco, na Parte 3, cujo erro também será traduzido para `Conflict`. Em entrevista: "validação na aplicação para a experiência; constraint no banco para a garantia".

### 🔴🟢 Testes

Crie `services/subscriptions/tests/Recorra.Subscriptions.UnitTests/UseCases/Customers/RegisterCustomerTests.cs`:

```csharp
using FluentValidation.TestHelper;
using NSubstitute;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Customers.RegisterCustomer;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.UnitTests.UseCases.Customers;

public class RegisterCustomerTests
{
    private readonly ICustomerRepository _customerRepository = Substitute.For<ICustomerRepository>();

    [Fact(DisplayName = nameof(Handle_NewCustomer_ShouldRegister))]
    [Trait("Application", "RegisterCustomer")]
    public async Task Handle_NewCustomer_ShouldRegister()
    {
        var handler = new RegisterCustomerCommandHandler(_customerRepository, ApplicationTestClock.Create());

        var result = await handler.Handle(ValidCommand(), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Document.ShouldBe("529.982.247-25");
        result.Value.DocumentType.ShouldBe(DocumentType.Cpf);
        result.Value.Email.ShouldBe("joe@exemplo.com");
        await _customerRepository.Received(1).AddAsync(Arg.Any<Customer>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = nameof(Handle_DuplicateDocument_ShouldReturnConflict))]
    [Trait("Application", "RegisterCustomer")]
    public async Task Handle_DuplicateDocument_ShouldReturnConflict()
    {
        var command = ValidCommand();
        _customerRepository
            .ExistsWithDocumentAsync(command.TenantId, Document.Parse(command.Document), Arg.Any<CancellationToken>())
            .Returns(true);
        var handler = new RegisterCustomerCommandHandler(_customerRepository, ApplicationTestClock.Create());

        var result = await handler.Handle(command, CancellationToken.None);

        result.Error!.Type.ShouldBe(ErrorType.Conflict);
        result.Error.Code.ShouldBe("customer_document_conflict");
        await _customerRepository.DidNotReceive().AddAsync(Arg.Any<Customer>(), Arg.Any<CancellationToken>());
    }

    [Theory(DisplayName = nameof(Validator_InvalidDocumentOrEmail_ShouldFail))]
    [Trait("Application", "RegisterCustomer")]
    [InlineData("529.982.247-24", "joe@exemplo.com", "Document")]
    [InlineData("529.982.247-25", "joe@localhost", "Email")]
    public void Validator_InvalidDocumentOrEmail_ShouldFail(string document, string email, string expectedField)
    {
        var command = ValidCommand() with { Document = document, Email = email };

        var result = new RegisterCustomerCommandValidator().TestValidate(command);

        result.ShouldHaveValidationErrorFor(expectedField);
    }

    private static RegisterCustomerCommand ValidCommand() =>
        new(TenantId.New(), "Joe Silva", "529.982.247-25", "Joe@Exemplo.com");
}
```

> **Por que o teste de duplicidade funciona?** O NSubstitute compara os argumentos com `Equals`. O `Document` é um `record`, então o `Document.Parse(...)` do teste é **igual por valor** ao que o handler cria. Se `Document` fosse uma classe comum, a configuração do substitute nunca casaria. Mais um benefício concreto dos Value Objects.

Rode: **verde**.

---

## 2.10 Casos de uso de Assinaturas

### 2.10.1 Tipos comuns

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Subscriptions/SubscriptionResponse.cs`:

```csharp
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions;

public sealed record SubscriptionResponse(
    Guid Id,
    Guid CustomerId,
    Guid PlanId,
    SubscriptionStatus Status,
    decimal Price,
    string Currency,
    BillingCycle Cycle,
    DateOnly StartDate,
    DateOnly? TrialEndsOn,
    DateOnly BillingAnchor,
    int LastPaidPeriodIndex,
    DateTimeOffset? CanceledAt,
    DateTimeOffset CreatedAt)
{
    public static SubscriptionResponse FromDomain(Subscription subscription) => new(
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
        subscription.CreatedAt);
}

/// <summary>
/// Linha da listagem: junta dados de três agregados (assinatura, cliente e plano).
/// Esse é o tipo de DTO que só o lado de leitura do CQRS consegue montar de forma barata.
/// </summary>
public sealed record SubscriptionSummary(
    Guid Id,
    Guid CustomerId,
    string CustomerName,
    Guid PlanId,
    string PlanName,
    SubscriptionStatus Status,
    decimal Price,
    string Currency,
    DateTimeOffset CreatedAt);
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Subscriptions/SubscriptionErrors.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions;

public static class SubscriptionErrors
{
    public static Error NotFound(SubscriptionId subscriptionId) =>
        Error.NotFound("subscription_not_found", $"Assinatura {subscriptionId} não encontrada.");
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Subscriptions/ISubscriptionQueries.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions;

public interface ISubscriptionQueries
{
    Task<SubscriptionResponse?> GetByIdAsync(
        TenantId tenantId, SubscriptionId subscriptionId, CancellationToken cancellationToken);

    Task<PagedResult<SubscriptionSummary>> ListAsync(
        TenantId tenantId, SubscriptionStatus? status, PageRequest page, CancellationToken cancellationToken);
}
```

### 2.10.2 `CreateSubscription`

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Subscriptions/CreateSubscription/CreateSubscriptionCommand.cs`:

```csharp
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Time;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Subscriptions.CreateSubscription;

/// <param name="StartDate">Opcional: quando ausente, a assinatura começa hoje (fuso de negócio).</param>
public sealed record CreateSubscriptionCommand(
    TenantId TenantId,
    CustomerId CustomerId,
    PlanId PlanId,
    DateOnly? StartDate = null) : ICommand<SubscriptionResponse>;

public sealed class CreateSubscriptionCommandValidator : AbstractValidator<CreateSubscriptionCommand>
{
    public const int MaxDaysInFuture = 90;

    // Validadores também recebem dependências por injeção: aqui, o relógio.
    public CreateSubscriptionCommandValidator(TimeProvider timeProvider)
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.CustomerId).NotEmpty();
        RuleFor(command => command.PlanId).NotEmpty();

        RuleFor(command => command.StartDate)
            .Must(startDate => IsWithinAllowedWindow(startDate, timeProvider.GetBusinessToday()))
            .WithMessage($"A data de início deve estar entre hoje e {MaxDaysInFuture} dias no futuro.");
    }

    private static bool IsWithinAllowedWindow(DateOnly? startDate, DateOnly today) =>
        startDate is null || (startDate >= today && startDate <= today.AddDays(MaxDaysInFuture));
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Subscriptions/CreateSubscription/CreateSubscriptionCommandHandler.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Application.Time;
using Recorra.Subscriptions.Application.Customers;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.CreateSubscription;

public sealed class CreateSubscriptionCommandHandler(
    IPlanRepository planRepository,
    ICustomerRepository customerRepository,
    ISubscriptionRepository subscriptionRepository,
    TimeProvider timeProvider)
    : ICommandHandler<CreateSubscriptionCommand, SubscriptionResponse>
{
    public async Task<Result<SubscriptionResponse>> Handle(
        CreateSubscriptionCommand command, CancellationToken cancellationToken)
    {
        var plan = await planRepository.GetByIdAsync(command.TenantId, command.PlanId, cancellationToken);
        if (plan is null)
            return PlanErrors.NotFound(command.PlanId);

        var customer = await customerRepository.GetByIdAsync(command.TenantId, command.CustomerId, cancellationToken);
        if (customer is null)
            return CustomerErrors.NotFound(command.CustomerId);

        var startDate = command.StartDate ?? timeProvider.GetBusinessToday();

        // Plano inativo? O domínio lança DomainException; o pipeline converte em BusinessRule.
        var subscription = Subscription.Create(customer, plan, startDate, timeProvider.GetUtcNow());

        await subscriptionRepository.AddAsync(subscription, cancellationToken);

        return SubscriptionResponse.FromDomain(subscription);
    }
}
```

> **O handler é "fino" de propósito.** Ele carrega, delega ao domínio e salva. Nenhuma regra de negócio (trial, âncora, tenant, plano ativo) está aqui: todas estão no agregado, testadas na Parte 1. Se você se pegar escrevendo um `if` de regra de negócio em um handler, provavelmente ele pertence ao domínio. Handler gordo com domínio anêmico é o antipadrão mais comum em projetos "DDD".

### 2.10.3 `CancelSubscription`

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Subscriptions/CancelSubscription/CancelSubscriptionCommand.cs`:

```csharp
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.CancelSubscription;

public sealed record CancelSubscriptionCommand(
    TenantId TenantId,
    SubscriptionId SubscriptionId,
    string Reason) : ICommand;

public sealed class CancelSubscriptionCommandValidator : AbstractValidator<CancelSubscriptionCommand>
{
    public CancelSubscriptionCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.SubscriptionId).NotEmpty();
        RuleFor(command => command.Reason)
            .NotEmpty()
            .MaximumLength(Subscription.CancellationReasonMaxLength);
    }
}
```

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Subscriptions/CancelSubscription/CancelSubscriptionCommandHandler.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.CancelSubscription;

public sealed class CancelSubscriptionCommandHandler(
    ISubscriptionRepository subscriptionRepository,
    TimeProvider timeProvider)
    : ICommandHandler<CancelSubscriptionCommand>
{
    public async Task<Result> Handle(CancelSubscriptionCommand command, CancellationToken cancellationToken)
    {
        var subscription = await subscriptionRepository.GetByIdAsync(
            command.TenantId, command.SubscriptionId, cancellationToken);

        if (subscription is null)
            return SubscriptionErrors.NotFound(command.SubscriptionId);

        // Idempotente no domínio: cancelar de novo não faz nada e devolve sucesso.
        subscription.Cancel(command.Reason, timeProvider.GetUtcNow());

        return Result.Success();
    }
}
```

> **Cancelar duas vezes devolve sucesso, não erro.** Do ponto de vista de quem chama a API, o objetivo ("esta assinatura está cancelada") foi atingido. Isso torna o `DELETE`/`cancel` seguro para *retry*: se a primeira resposta se perdeu na rede e o cliente tentou de novo, ele não recebe um erro confuso.

### 2.10.4 `GetSubscription` e `ListSubscriptions`

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Subscriptions/GetSubscription/GetSubscriptionQuery.cs`:

```csharp
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.GetSubscription;

public sealed record GetSubscriptionQuery(TenantId TenantId, SubscriptionId SubscriptionId)
    : IQuery<SubscriptionResponse>;

public sealed class GetSubscriptionQueryHandler(ISubscriptionQueries subscriptionQueries)
    : IQueryHandler<GetSubscriptionQuery, SubscriptionResponse>
{
    public async Task<Result<SubscriptionResponse>> Handle(GetSubscriptionQuery query, CancellationToken cancellationToken)
    {
        var subscription = await subscriptionQueries.GetByIdAsync(
            query.TenantId, query.SubscriptionId, cancellationToken);

        return subscription is null ? SubscriptionErrors.NotFound(query.SubscriptionId) : subscription;
    }
}
```

> Consultas simples, sem validador, podem ter pedido e handler no mesmo arquivo. Use o critério que deixar o código mais fácil de achar; o importante é ser consistente.

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/Subscriptions/ListSubscriptions/ListSubscriptionsQuery.cs`:

```csharp
using FluentValidation;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.ListSubscriptions;

public sealed record ListSubscriptionsQuery(
    TenantId TenantId,
    SubscriptionStatus? Status = null,
    int Page = 1,
    int PageSize = 20) : IQuery<PagedResult<SubscriptionSummary>>;

public sealed class ListSubscriptionsQueryValidator : AbstractValidator<ListSubscriptionsQuery>
{
    public ListSubscriptionsQueryValidator()
    {
        RuleFor(query => query.TenantId).NotEmpty();
        RuleFor(query => query.Status).IsInEnum();
        RuleFor(query => query.Page).GreaterThanOrEqualTo(1);
        RuleFor(query => query.PageSize).InclusiveBetween(1, PageRequest.MaxPageSize);
    }
}

public sealed class ListSubscriptionsQueryHandler(ISubscriptionQueries subscriptionQueries)
    : IQueryHandler<ListSubscriptionsQuery, PagedResult<SubscriptionSummary>>
{
    public async Task<Result<PagedResult<SubscriptionSummary>>> Handle(
        ListSubscriptionsQuery query, CancellationToken cancellationToken)
    {
        var page = new PageRequest(query.Page, query.PageSize);

        return await subscriptionQueries.ListAsync(query.TenantId, query.Status, page, cancellationToken);
    }
}
```

> **`PageSize` máximo de 100:** sem esse limite, um único `?pageSize=1000000` faz a API carregar a tabela inteira na memória. É uma das falhas do **OWASP API Security Top 10** (*Unrestricted Resource Consumption*), que veremos na Parte 11.

> **`IsInEnum()` em um `SubscriptionStatus?`:** o FluentValidation aceita `null` (filtro opcional) e rejeita números que não existem no enum.

> **`return await subscriptionQueries.ListAsync(...)`:** o `await` devolve um `PagedResult<SubscriptionSummary>`, que a conversão implícita transforma em `Result<...>`. Sem o `await`, teríamos uma `Task<PagedResult<...>>`, que não pode ser convertida.

### 2.10.5 🔴🟢 Testes dos casos de uso de assinaturas

Crie `services/subscriptions/tests/Recorra.Subscriptions.UnitTests/UseCases/Subscriptions/CreateSubscriptionTests.cs`:

```csharp
using FluentValidation.TestHelper;
using NSubstitute;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Subscriptions.CreateSubscription;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.UseCases.Subscriptions;

public class CreateSubscriptionTests
{
    private readonly IPlanRepository _planRepository = Substitute.For<IPlanRepository>();
    private readonly ICustomerRepository _customerRepository = Substitute.For<ICustomerRepository>();
    private readonly ISubscriptionRepository _subscriptionRepository = Substitute.For<ISubscriptionRepository>();

    [Fact(DisplayName = nameof(Handle_WithoutStartDate_ShouldStartOnBusinessToday))]
    [Trait("Application", "CreateSubscription")]
    public async Task Handle_WithoutStartDate_ShouldStartOnBusinessToday()
    {
        var (plan, customer) = ArrangeExisting();

        var result = await CreateHandler().Handle(
            new CreateSubscriptionCommand(plan.TenantId, customer.Id, plan.Id), CancellationToken.None);

        // 01/11 02:00 UTC é 31/10 23:00 em São Paulo: a data de negócio é 31/10.
        result.Value.StartDate.ShouldBe(new DateOnly(2026, 10, 31));
        result.Value.Status.ShouldBe(SubscriptionStatus.Active);
        await _subscriptionRepository.Received(1).AddAsync(Arg.Any<Subscription>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = nameof(Handle_WithStartDate_ShouldUseIt))]
    [Trait("Application", "CreateSubscription")]
    public async Task Handle_WithStartDate_ShouldUseIt()
    {
        var (plan, customer) = ArrangeExisting();
        var startDate = new DateOnly(2026, 11, 15);

        var result = await CreateHandler().Handle(
            new CreateSubscriptionCommand(plan.TenantId, customer.Id, plan.Id, startDate), CancellationToken.None);

        result.Value.StartDate.ShouldBe(startDate);
        result.Value.BillingAnchor.ShouldBe(startDate);
    }

    [Fact(DisplayName = nameof(Handle_PlanNotFound_ShouldReturnNotFound))]
    [Trait("Application", "CreateSubscription")]
    public async Task Handle_PlanNotFound_ShouldReturnNotFound()
    {
        var (plan, customer) = ArrangeExisting();

        var result = await CreateHandler().Handle(
            new CreateSubscriptionCommand(plan.TenantId, customer.Id, PlanId.New()), CancellationToken.None);

        result.Error!.Code.ShouldBe("plan_not_found");
        await _subscriptionRepository.DidNotReceive().AddAsync(Arg.Any<Subscription>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = nameof(Handle_CustomerNotFound_ShouldReturnNotFound))]
    [Trait("Application", "CreateSubscription")]
    public async Task Handle_CustomerNotFound_ShouldReturnNotFound()
    {
        var (plan, _) = ArrangeExisting();

        var result = await CreateHandler().Handle(
            new CreateSubscriptionCommand(plan.TenantId, CustomerId.New(), plan.Id), CancellationToken.None);

        result.Error!.Type.ShouldBe(ErrorType.NotFound);
        result.Error.Code.ShouldBe("customer_not_found");
    }

    [Fact(DisplayName = nameof(Handle_InactivePlan_ShouldLetDomainExceptionPropagate))]
    [Trait("Application", "CreateSubscription")]
    public async Task Handle_InactivePlan_ShouldLetDomainExceptionPropagate()
    {
        // O handler não captura: quem converte é o DomainExceptionBehavior (testado na seção 2.11).
        var (plan, customer) = ArrangeExisting(new PlanBuilder().Inactive());

        await Should.ThrowAsync<DomainException>(() => CreateHandler().Handle(
            new CreateSubscriptionCommand(plan.TenantId, customer.Id, plan.Id), CancellationToken.None));
    }

    [Theory(DisplayName = nameof(Validator_StartDateOutsideWindow_ShouldFail))]
    [Trait("Application", "CreateSubscription")]
    [InlineData(-1)]
    [InlineData(CreateSubscriptionCommandValidator.MaxDaysInFuture + 1)]
    public void Validator_StartDateOutsideWindow_ShouldFail(int daysFromBusinessToday)
    {
        var businessToday = new DateOnly(2026, 10, 31);
        var command = new CreateSubscriptionCommand(
            TenantId.New(), CustomerId.New(), PlanId.New(),
            businessToday.AddDays(daysFromBusinessToday));

        var result = new CreateSubscriptionCommandValidator(ApplicationTestClock.Create()).TestValidate(command);

        result.ShouldHaveValidationErrorFor(c => c.StartDate);
    }

    [Fact(DisplayName = nameof(Validator_StartDateToday_ShouldPass))]
    [Trait("Application", "CreateSubscription")]
    public void Validator_StartDateToday_ShouldPass()
    {
        var command = new CreateSubscriptionCommand(
            TenantId.New(), CustomerId.New(), PlanId.New(),
            new DateOnly(2026, 10, 31));

        var result = new CreateSubscriptionCommandValidator(ApplicationTestClock.Create()).TestValidate(command);

        result.ShouldNotHaveValidationErrorFor(c => c.StartDate);
    }

    private CreateSubscriptionCommandHandler CreateHandler() => new(
        _planRepository, _customerRepository, _subscriptionRepository, ApplicationTestClock.Create());

    private (Plan Plan, Customer Customer) ArrangeExisting(PlanBuilder? planBuilder = null)
    {
        var plan = (planBuilder ?? new PlanBuilder()).Build();
        var customer = new CustomerBuilder().ForTenant(plan.TenantId).Build();

        _planRepository.GetByIdAsync(plan.TenantId, plan.Id, Arg.Any<CancellationToken>()).Returns(plan);
        _customerRepository.GetByIdAsync(plan.TenantId, customer.Id, Arg.Any<CancellationToken>()).Returns(customer);

        return (plan, customer);
    }
}
```

Crie `services/subscriptions/tests/Recorra.Subscriptions.UnitTests/UseCases/Subscriptions/CancelAndQuerySubscriptionTests.cs`:

```csharp
using NSubstitute;
using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.Subscriptions;
using Recorra.Subscriptions.Application.Subscriptions.CancelSubscription;
using Recorra.Subscriptions.Application.Subscriptions.GetSubscription;
using Recorra.Subscriptions.Application.Subscriptions.ListSubscriptions;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.UseCases.Subscriptions;

public class CancelAndQuerySubscriptionTests
{
    private readonly ISubscriptionRepository _subscriptionRepository = Substitute.For<ISubscriptionRepository>();
    private readonly ISubscriptionQueries _subscriptionQueries = Substitute.For<ISubscriptionQueries>();

    [Fact(DisplayName = nameof(Cancel_ExistingSubscription_ShouldCancel))]
    [Trait("Application", "CancelSubscription")]
    public async Task Cancel_ExistingSubscription_ShouldCancel()
    {
        var subscription = new SubscriptionBuilder().Build();
        _subscriptionRepository
            .GetByIdAsync(subscription.TenantId, subscription.Id, Arg.Any<CancellationToken>())
            .Returns(subscription);
        var handler = new CancelSubscriptionCommandHandler(_subscriptionRepository, ApplicationTestClock.Create());

        var result = await handler.Handle(
            new CancelSubscriptionCommand(subscription.TenantId, subscription.Id, "Cliente pediu"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        subscription.Status.ShouldBe(SubscriptionStatus.Canceled);
        subscription.CanceledAt.ShouldBe(ApplicationTestClock.UtcNow);
    }

    [Fact(DisplayName = nameof(Cancel_AlreadyCanceled_ShouldStillSucceed))]
    [Trait("Application", "CancelSubscription")]
    public async Task Cancel_AlreadyCanceled_ShouldStillSucceed()
    {
        var subscription = new SubscriptionBuilder().InStatus(SubscriptionStatus.Canceled).Build();
        _subscriptionRepository
            .GetByIdAsync(subscription.TenantId, subscription.Id, Arg.Any<CancellationToken>())
            .Returns(subscription);
        var handler = new CancelSubscriptionCommandHandler(_subscriptionRepository, ApplicationTestClock.Create());

        var result = await handler.Handle(
            new CancelSubscriptionCommand(subscription.TenantId, subscription.Id, "De novo"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact(DisplayName = nameof(Cancel_Missing_ShouldReturnNotFound))]
    [Trait("Application", "CancelSubscription")]
    public async Task Cancel_Missing_ShouldReturnNotFound()
    {
        var handler = new CancelSubscriptionCommandHandler(_subscriptionRepository, ApplicationTestClock.Create());

        var result = await handler.Handle(
            new CancelSubscriptionCommand(TenantId.New(), SubscriptionId.New(), "Motivo"), CancellationToken.None);

        result.Error!.Code.ShouldBe("subscription_not_found");
    }

    [Fact(DisplayName = nameof(Get_Missing_ShouldReturnNotFound))]
    [Trait("Application", "GetSubscription")]
    public async Task Get_Missing_ShouldReturnNotFound()
    {
        var handler = new GetSubscriptionQueryHandler(_subscriptionQueries);

        var result = await handler.Handle(
            new GetSubscriptionQuery(TenantId.New(), SubscriptionId.New()), CancellationToken.None);

        result.Error!.Code.ShouldBe("subscription_not_found");
    }

    [Fact(DisplayName = nameof(List_ShouldPassFiltersAndPagingToReadSide))]
    [Trait("Application", "ListSubscriptions")]
    public async Task List_ShouldPassFiltersAndPagingToReadSide()
    {
        var tenantId = TenantId.New();
        var page = new PagedResult<SubscriptionSummary>([], 2, 10, 0);
        _subscriptionQueries
            .ListAsync(tenantId, SubscriptionStatus.PastDue, new PageRequest(2, 10), Arg.Any<CancellationToken>())
            .Returns(page);
        var handler = new ListSubscriptionsQueryHandler(_subscriptionQueries);

        var result = await handler.Handle(
            new ListSubscriptionsQuery(tenantId, SubscriptionStatus.PastDue, 2, 10), CancellationToken.None);

        result.Value.ShouldBe(page);
    }
}
```

Rode: **verde**.

```bash
git add .
git commit -m "feat(subscriptions): casos de uso de clientes e assinaturas"
```

---

## 2.11 Montando a Application e provando que a DI funciona

### 2.11.1 Registro

Crie `services/subscriptions/src/Recorra.Subscriptions.Application/DependencyInjection.cs`:

```csharp
using System.Globalization;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Recorra.BuildingBlocks.Application.Behaviors;
using Recorra.BuildingBlocks.Application.Messaging;

namespace Recorra.Subscriptions.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddSubscriptionsApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        // TryAdd: os testes (e a Parte 4) podem registrar outro relógio antes.
        services.TryAddSingleton(TimeProvider.System);

        services.AddMediator(assembly);

        // Ordem = de fora para dentro (seção 2.4.6).
        services
            .AddPipelineBehavior(typeof(LoggingBehavior<,>))
            .AddPipelineBehavior(typeof(DomainExceptionBehavior<,>))
            .AddPipelineBehavior(typeof(ValidationBehavior<,>))
            .AddPipelineBehavior(typeof(UnitOfWorkBehavior<,>));

        services.AddValidatorsFromAssembly(assembly, ServiceLifetime.Scoped);

        // Mensagens padrão do FluentValidation em português.
        ValidatorOptions.Global.LanguageManager.Culture = new CultureInfo("pt-BR");

        return services;
    }
}
```

### 2.11.2 O teste que monta tudo

Os testes de handler da seção anterior chamam o handler **diretamente**. Falta provar que, montado com a DI real e os behaviors reais, o conjunto funciona: validação barra antes do handler, commit acontece só quando deve, `DomainException` vira `BusinessRule`. É um teste de **composição**.

Crie `services/subscriptions/tests/Recorra.Subscriptions.UnitTests/UseCases/ApplicationCompositionTests.cs`:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Application.Plans.CreatePlan;
using Recorra.Subscriptions.Application.Subscriptions;
using Recorra.Subscriptions.Application.Subscriptions.CreateSubscription;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.UnitTests.Builders;

namespace Recorra.Subscriptions.UnitTests.UseCases;

public sealed class ApplicationCompositionTests : IDisposable
{
    private readonly IPlanRepository _planRepository = Substitute.For<IPlanRepository>();
    private readonly ICustomerRepository _customerRepository = Substitute.For<ICustomerRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;

    public ApplicationCompositionTests()
    {
        var services = new ServiceCollection();

        // Infraestrutura substituída por dublês (a de verdade chega na Parte 3).
        services.AddSingleton(_planRepository);
        services.AddSingleton(_customerRepository);
        services.AddSingleton(Substitute.For<ISubscriptionRepository>());
        services.AddSingleton(Substitute.For<IPlanQueries>());
        services.AddSingleton(Substitute.For<ISubscriptionQueries>());
        services.AddSingleton(_unitOfWork);
        services.AddSingleton<TimeProvider>(ApplicationTestClock.Create());
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));

        services.AddSubscriptionsApplication();

        // ValidateOnBuild: se faltar o registro de qualquer dependência de handler, falha AQUI.
        _provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
        _scope = _provider.CreateScope();
    }

    private ISender Sender => _scope.ServiceProvider.GetRequiredService<ISender>();

    [Fact(DisplayName = nameof(ValidCommand_ShouldCommitOnce))]
    [Trait("Application", "Composition")]
    public async Task ValidCommand_ShouldCommitOnce()
    {
        var result = await Sender.Send(
            new CreatePlanCommand(TenantId.New(), "Plano Ouro", 99.90m, "BRL", BillingCycle.Monthly, 0));

        result.IsSuccess.ShouldBeTrue();
        await _unitOfWork.Received(1).CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = nameof(InvalidCommand_ShouldReturnValidationErrorsAndNotCommit))]
    [Trait("Application", "Composition")]
    public async Task InvalidCommand_ShouldReturnValidationErrorsAndNotCommit()
    {
        var result = await Sender.Send(
            new CreatePlanCommand(TenantId.New(), "", 0m, "BRL", BillingCycle.Monthly, 0));

        result.Error!.Type.ShouldBe(ErrorType.Validation);
        result.Error.ValidationErrors.Keys.ShouldBe(new[] { "Name", "Price" }, ignoreOrder: true);
        await _planRepository.DidNotReceive().AddAsync(Arg.Any<Plan>(), Arg.Any<CancellationToken>());
        await _unitOfWork.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = nameof(DomainRuleViolation_ShouldReturnBusinessRuleAndNotCommit))]
    [Trait("Application", "Composition")]
    public async Task DomainRuleViolation_ShouldReturnBusinessRuleAndNotCommit()
    {
        var plan = new PlanBuilder().Inactive().Build();
        var customer = new CustomerBuilder().ForTenant(plan.TenantId).Build();
        _planRepository.GetByIdAsync(plan.TenantId, plan.Id, Arg.Any<CancellationToken>()).Returns(plan);
        _customerRepository.GetByIdAsync(plan.TenantId, customer.Id, Arg.Any<CancellationToken>()).Returns(customer);

        var result = await Sender.Send(new CreateSubscriptionCommand(plan.TenantId, customer.Id, plan.Id));

        result.Error!.Type.ShouldBe(ErrorType.BusinessRule);
        await _unitOfWork.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    public void Dispose()
    {
        _scope.Dispose();
        _provider.Dispose();
    }
}
```

> **Construtor e `Dispose` no lugar de `[SetUp]`/`[TearDown]`:** no xUnit, uma instância nova da classe de teste é criada **para cada teste**. O construtor prepara, o `Dispose` limpa. Cada teste recebe seus próprios dublês, sem vazamento de estado entre eles.

### 2.11.3 Atualizando os testes de arquitetura

Acrescente duas regras ao `LayerDependencyTests` (Parte 0). Primeiro, inclua `"FluentValidation"` e `"Microsoft.Extensions"` na lista de frameworks proibidos no domínio:

```csharp
            .HaveDependencyOnAny(
                "Microsoft.EntityFrameworkCore",
                "Microsoft.AspNetCore",
                "Microsoft.Extensions",
                "FluentValidation",
                "Confluent.Kafka",
                "Npgsql")
```

Depois, acrescente um teste de **convenção** para os handlers, escrito com reflection pura:

```csharp
    [Fact(DisplayName = nameof(Handlers_ShouldBeSealedAndFollowNamingConvention))]
    [Trait("Architecture", "Conventions")]
    public void Handlers_ShouldBeSealedAndFollowNamingConvention()
    {
        var handlers = typeof(Application.AssemblyReference).Assembly
            .GetTypes()
            .Where(type => type.GetInterfaces().Any(i =>
                i.IsGenericType
                && i.GetGenericTypeDefinition() == typeof(BuildingBlocks.Application.Messaging.IRequestHandler<,>)))
            .ToList();

        handlers.ShouldNotBeEmpty();
        handlers.ShouldAllBe(type => type.IsSealed && type.Name.EndsWith("Handler", StringComparison.Ordinal));
    }
```

> Testes de convenção mantêm o código uniforme sem depender da memória de quem revisa o PR: se alguém criar um handler chamado `CriarPlanoService`, o build quebra e explica o motivo.

Rode **todos** os testes:

```bash
dotnet test
```

Tudo verde. 🎉

```bash
git add .
git commit -m "feat(subscriptions): composicao da application e testes de convencao"
```

---

## ✅ Checklist da Parte 2

- [ ] `Result`/`Result<T>` com `Error` tipado e *static abstract* (`IResultFactory<TSelf>`)
- [ ] Mediator próprio: contratos, `RequestPipeline` com cache e registro por varredura de assembly
- [ ] Sei explicar o bug do *closure* que o `var inner = next;` evita
- [ ] Quatro behaviors (Logging, DomainException, Validation, UnitOfWork) na ordem certa
- [ ] `GetBusinessToday()` com fuso de São Paulo, e teste do caso 23h/UTC
- [ ] `TryParse` em `Document` e `Email`, com a Parte 1 ainda verde
- [ ] Repositórios no domínio (sempre com `TenantId`) e consultas na Application
- [ ] 7 casos de uso: `CreatePlan`, `DeactivatePlan`, `GetPlan`, `RegisterCustomer`, `CreateSubscription`, `CancelSubscription`, `GetSubscription`/`ListSubscriptions`
- [ ] Teste de composição com `ValidateOnBuild`
- [ ] Testes de arquitetura e de convenção atualizados

---

## 🎤 Perguntas de entrevista desta parte

**1. "O que é CQRS? Precisa de dois bancos?"**
> É separar operações que mudam estado (commands) das que leem (queries). Não precisa de dois bancos: no projeto, os dois lados usam o mesmo Postgres. A separação é no código: comandos passam pelos agregados e pelas regras; consultas leem direto para DTOs, sem carregar agregados nem rastrear mudanças, e podem juntar dados de vários agregados em uma consulta. Bancos separados são uma evolução quando a leitura precisa escalar de forma independente, e aí você aceita consistência eventual.

**2. "Para que serve um mediator? Não é só indireção?"**
> O ganho real são os pipeline behaviors: logging, validação, tratamento de exceções de domínio e unit of work ficam em um só lugar, aplicados a todos os casos de uso, e os handlers ficam só com a lógica do caso de uso. A desvantagem é a indireção: "ir para a definição" do `Send` não leva ao handler. Por isso uso convenções fortes de nome (`XCommand` → `XCommandHandler`), garantidas por teste.

**3. "Por que Result Pattern em vez de exceções?"**
> Porque erros esperados ("não encontrado", "documento duplicado") fazem parte do contrato do caso de uso e devem aparecer no tipo de retorno. Exceções ficam para o que é realmente excepcional (banco fora, bug). No projeto, o domínio ainda lança `DomainException` para proteger invariantes, e um behavior converte isso em `Result` na borda da Application.

**4. "Como um behavior genérico cria um resultado de falha do tipo certo?"**
> Com static abstract interface members, do C# 11. A interface `IResultFactory<TSelf>` exige um `static abstract TSelf Failure(Error)`. `Result` e `Result<T>` implementam, e o behavior, que tem a restrição `TResponse : IResultFactory<TResponse>`, chama `TResponse.Failure(error)`. Antes do C# 11, isso exigia reflection ou um `dynamic`.

**5. "Onde fica a interface do repositório? E por que o repositório não tem `Update`?"**
> No domínio, como uma porta: o domínio declara do que precisa e a infraestrutura implementa (inversão de dependência). Não tem `Update` porque o EF Core rastreia as mudanças nos agregados carregados; o commit do unit of work grava tudo. E toda busca exige o `TenantId`, o que torna impossível, por construção, ler dados de outro merchant.

**6. "O que acontece se dois pedidos tentarem cadastrar o mesmo CPF ao mesmo tempo?"**
> A verificação no handler (`ExistsWithDocumentAsync`) tem uma condição de corrida do tipo check-then-act: os dois podem passar antes de qualquer um gravar. Ela existe para dar uma mensagem clara no caso comum. A garantia vem de um índice único no banco; o erro de violação é traduzido para o mesmo `Conflict`. Validação na aplicação para a experiência; constraint no banco para a garantia.

**7. "Como você lida com datas e fusos?"**
> Instantes são `DateTimeOffset` em UTC. Datas de negócio, como o início da assinatura, são `DateOnly` calculadas no fuso do negócio (`America/Sao_Paulo`). Às 23h em São Paulo já é o dia seguinte em UTC; se eu usasse a data UTC, o cliente teria a cobrança ancorada no dia errado. O relógio é o `TimeProvider`, substituído por um `FakeTimeProvider` nos testes, e tenho um teste exatamente para esse horário.

**8. "Como garantir que o container de DI está correto antes de ir para produção?"**
> Com um teste de composição que monta a coleção de serviços real e usa `ValidateOnBuild` e `ValidateScopes`: se faltar o registro de qualquer dependência, ou se um singleton depender de um serviço scoped, o teste falha. Sem isso, o erro só apareceria na primeira requisição em produção.

---

**Próxima parte → Parte 3: Infraestrutura de dados.** Vamos implementar os repositórios, as consultas e o Unit of Work com **EF Core + PostgreSQL**: mapeamento de IDs fortemente tipados e Value Objects, concorrência otimista com `xmin`, índice único com tradução para `Conflict`, migrations e testes de integração com **Testcontainers** (um Postgres de verdade, criado e destruído a cada execução).
