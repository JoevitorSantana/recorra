using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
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