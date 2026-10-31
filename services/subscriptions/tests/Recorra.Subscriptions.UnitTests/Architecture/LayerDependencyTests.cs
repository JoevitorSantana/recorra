using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NetArchTest.Rules;
using static System.Net.Mime.MediaTypeNames;

namespace Recorra.Subscriptions.UnitTests.Architecture;
public class LayerDependencyTests
{
    private const string ApplicationNamespace = "Recorra.Subscriptions.Application";
    private const string InfraNamespace = "Recorra.Subscriptions.Infra";
    private const string ApiNamespace = "Recorra.Subscriptions.Api";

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

    private static string FormatFailures(TestResult result) =>
        result.FailingTypeNames is null
            ? string.Empty
            : "Tipos violando a regra: " + string.Join(", ", result.FailingTypeNames);
}