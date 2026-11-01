using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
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