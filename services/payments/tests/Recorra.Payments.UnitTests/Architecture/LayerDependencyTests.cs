using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NetArchTest.Rules;
using static System.Net.Mime.MediaTypeNames;

namespace Recorra.Payments.UnitTests.Architecture;
public class LayerDependencyTests
{
    private const string ApplicationNamespace = "Recorra.Payments.Application";
    private const string InfraNamespace = "Recorra.Payments.Infra";
    private const string ApiNamespace = "Recorra.Payments.Api";

    [Fact(DisplayName = nameof(Domain_ShouldNotDependOnOuterLayers))]
    [Trait("Architecture", "Layers")]
    public void Domain_ShouldNotDependOnOuterLayers()
    {
        var result = Types
            .InAssembly(typeof(Domain.AssemblyReference).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(ApplicationNamespace, InfraNamespace, ApplicationNamespace)
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(FormatFailures(result));
    }

    [Fact(DisplayName = nameof(Domain_ShouldNotDependOnFrameworks))]
    [Trait("Architecture", "Layers")]
    public void Domain_ShouldNotDependOnFrameworks()
    {
        var result = Types
            .InAssembly(typeof(Domain.AssemblyReference).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "Microsoft.EntityFrameworkCore",
                "Microsoft.AspNetCore",
                "Microsoft.Extensions",
                "FluentValidation",
                "Confluent.Kafka",
                "Npgsql")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(FormatFailures(result));
    }

    [Fact(DisplayName = nameof(Application_ShouldNotDependOnInfraOrApi))]
    [Trait("Architecture", "Layers")]
    public void Application_ShouldNotDependOnInfraOrApi()
    {
        var result = Types
            .InAssembly(typeof(Application.AssemblyReference).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(InfraNamespace, ApiNamespace)
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(FormatFailures(result));
    }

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

    [Fact(DisplayName = nameof(Billing_ShouldNotDependOnOtherServices))]
    [Trait("Architecture", "Services")]
    public void Billing_ShouldNotDependOnOtherServices()
    {
        // Serviços conversam por contratos (Recorra.Contracts), nunca por código uns dos outros.
        var result = Types
            .InAssemblies([typeof(Domain.AssemblyReference).Assembly, typeof(Application.AssemblyReference).Assembly])
            .ShouldNot()
            .HaveDependencyOnAny("Recorra.Subscriptions", "Recorra.Billing", "Recorra.Accounts")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(FormatFailures(result));
    }

    private static string FormatFailures(TestResult result) =>
        result.FailingTypeNames is null
            ? string.Empty
            : "Tipos violando a regra: " + string.Join(", ", result.FailingTypeNames);
}