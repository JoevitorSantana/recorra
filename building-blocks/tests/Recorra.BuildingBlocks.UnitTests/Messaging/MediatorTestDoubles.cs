using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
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

internal sealed class ConflictingUnitOfWork : IUnitOfWork
{
    public Task CommitAsync(CancellationToken cancellationToken) =>
        throw new ConcurrencyConflictException("Alterado por outra operação.");
}