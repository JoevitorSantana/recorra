using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Bogus;
using Bogus.Extensions.Brazil;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.UnitTests.Builders;

internal sealed class CustomerBuilder
{
    private readonly Faker _faker = new("pt_BR");
    private TenantId _tenantId = TenantId.New();
    private string _name;
    private string _document;
    private string _email;

    public CustomerBuilder()
    {
        _name = _faker.Person.FullName;
        _document = _faker.Person.Cpf();          // CPF válido, com máscara
        _email = _faker.Internet.Email(provider: "exemplo.com");
    }

    public CustomerBuilder ForTenant(TenantId tenantId)
    {
        _tenantId = tenantId;
        return this;
    }

    public CustomerBuilder WithName(string name)
    {
        _name = name;
        return this;
    }

    public CustomerBuilder WithDocument(string document)
    {
        _document = document;
        return this;
    }

    public Customer Build()
    {
        var customer = Customer.Register(
            _tenantId, _name, Document.Parse(_document), Email.Parse(_email), TestClock.Now);

        customer.ClearDomainEvents();
        return customer;
    }
}