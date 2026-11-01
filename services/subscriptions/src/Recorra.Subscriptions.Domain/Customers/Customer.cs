using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Domain.Validation;
using Recorra.Subscriptions.Domain.Customers.Events;

namespace Recorra.Subscriptions.Domain.Customers;

/// <summary>Pagador: quem paga a assinatura.</summary>
public sealed class Customer : AggregateRoot<CustomerId>
{
    public const int NameMinLength = 2;
    public const int NameMaxLength = 150;

    private Customer(
        CustomerId id,
        TenantId tenantId,
        string name,
        Document document,
        Email email,
        DateTimeOffset createdAt)
        : base(id)
    {
        TenantId = tenantId;
        Name = name;
        Document = document;
        Email = email;
        CreatedAt = createdAt;
    }
#pragma warning disable CS8618 // Usado apenas pelo EF Core, que preenche as propriedades a partir do banco.
    private Customer()
    {
    }
#pragma warning restore CS8618

    public TenantId TenantId { get; }

    public string Name { get; private set; }

    /// <summary>Imutável: trocar o documento é, na prática, outro pagador.</summary>
    public Document Document { get; }

    public Email Email { get; private set; }

    public DateTimeOffset CreatedAt { get; }

    public static Customer Register(
        TenantId tenantId,
        string name,
        Document document,
        Email email,
        DateTimeOffset now)
    {
        Guard.NotDefault(tenantId, "Tenant");
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(email);
        var validName = ValidateName(name);

        var customer = new Customer(CustomerId.New(), tenantId, validName, document, email, now);
        customer.Raise(new CustomerRegistered(customer.Id, tenantId, validName, document, email, now));

        return customer;
    }

    public void UpdateContact(string name, Email email, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(email);
        var validName = ValidateName(name);

        if (validName == Name && email == Email)
            return;

        Name = validName;
        Email = email;
        Raise(new CustomerContactUpdated(Id, validName, email, now));
    }

    private static string ValidateName(string? name)
    {
        var trimmed = Guard.NotNullOrWhiteSpace(name, "Nome do cliente");
        return Guard.Length(trimmed, NameMinLength, NameMaxLength, "Nome do cliente");
    }
}