using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Application.Customers;
public static class CustomerErrors
{
    public static Error NotFound(CustomerId customerId) =>
        Error.NotFound("customer_not_found", $"Cliente {customerId} não encontrado.");

    public static Error DocumentAlreadyRegistered(Document document) =>
        Error.Conflict("customer_document_conflict", $"Já existe um cliente com o documento {document.Formatted}.");
}