using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.Behaviors;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using FluentValidation;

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
}