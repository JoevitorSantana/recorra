using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Bogus;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers.Events;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.UnitTests.Builders;
using Bogus.Extensions.Brazil;

namespace Recorra.Subscriptions.UnitTests.Customers;
public class CustomerTests
{
    [Fact(DisplayName = nameof(Register_WithValidData_ShouldCreateAndRaiseEvent))]
    [Trait("Domain", "Customer")]
    public void Register_WithValidData_ShouldCreateAndRaiseEvent()
    {
        var tenantId = TenantId.New();
        var document = Document.Parse("529.982.247-25");
        var email = Email.Parse("joe@exemplo.com");

        var customer = Customer.Register(tenantId, "  Joe Silva ", document, email, TestClock.Now);

        customer.TenantId.ShouldBe(tenantId);
        customer.Name.ShouldBe("Joe Silva");
        customer.Document.ShouldBe(document);
        customer.Email.ShouldBe(email);

        var registered = customer.DomainEvents.Single().ShouldBeOfType<CustomerRegistered>();
        registered.CustomerId.ShouldBe(customer.Id);
        registered.Document.ShouldBe(document);
    }

    [Fact(DisplayName = nameof(Register_WithGeneratedCnpj_ShouldBeValid))]
    [Trait("Domain", "Customer")]
    public void Register_WithGeneratedCnpj_ShouldBeValid()
    {
        var cnpj = new Faker("pt_BR").Company.Cnpj();

        var customer = new CustomerBuilder().WithDocument(cnpj).Build();

        customer.Document.Type.ShouldBe(DocumentType.Cnpj);
    }

    [Theory(DisplayName = nameof(Register_WithInvalidName_ShouldThrow))]
    [Trait("Domain", "Customer")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("J")]
    public void Register_WithInvalidName_ShouldThrow(string? name)
    {
        Should.Throw<DomainException>(() => new CustomerBuilder().WithName(name!).Build());
    }

    [Fact(DisplayName = nameof(UpdateContact_ShouldUpdateAndRaiseEvent))]
    [Trait("Domain", "Customer")]
    public void UpdateContact_ShouldUpdateAndRaiseEvent()
    {
        var customer = new CustomerBuilder().Build();
        var newEmail = Email.Parse("novo@exemplo.com");

        customer.UpdateContact("Joe Atualizado", newEmail, TestClock.Now);

        customer.Name.ShouldBe("Joe Atualizado");
        customer.Email.ShouldBe(newEmail);
        customer.DomainEvents.Single().ShouldBeOfType<CustomerContactUpdated>();
    }

    [Fact(DisplayName = nameof(UpdateContact_WithoutChanges_ShouldNotRaiseEvent))]
    [Trait("Domain", "Customer")]
    public void UpdateContact_WithoutChanges_ShouldNotRaiseEvent()
    {
        var customer = new CustomerBuilder().Build();

        customer.UpdateContact(customer.Name, customer.Email, TestClock.Now);

        customer.DomainEvents.ShouldBeEmpty();
    }
}