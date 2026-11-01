using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application;
using Recorra.Subscriptions.Application.Customers;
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
        services.AddSingleton(Substitute.For<ICustomerQueries>());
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