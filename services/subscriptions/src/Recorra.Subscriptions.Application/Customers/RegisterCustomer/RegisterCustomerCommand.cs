using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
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