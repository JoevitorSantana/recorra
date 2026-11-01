using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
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