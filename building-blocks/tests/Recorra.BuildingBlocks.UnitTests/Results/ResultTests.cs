using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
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