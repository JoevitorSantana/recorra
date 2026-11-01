using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Subscriptions.Domain.Customers;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Configurations;

internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public const string UniqueDocumentIndex = "ux_customers_tenant_document";

    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable("customers");

        builder.HasKey(customer => customer.Id);
        builder.Property(customer => customer.Id).ValueGeneratedNever();

        builder.Property(customer => customer.TenantId).IsRequired();
        builder.Property(customer => customer.Name).HasMaxLength(Customer.NameMaxLength).IsRequired();

        // Value Objects de uma única coluna: value converter.
        builder.Property(customer => customer.Document)
            .HasConversion(document => document.Value, value => Document.Parse(value))
            .HasMaxLength(14)
            .IsRequired();

        builder.Property(customer => customer.Email)
            .HasConversion(email => email.Value, value => Email.Parse(value))
            .HasMaxLength(Email.MaxLength)
            .IsRequired();

        builder.Property(customer => customer.CreatedAt);

        builder.ConfigureConcurrencyToken();
        builder.Ignore(customer => customer.DomainEvents);

        // A garantia definitiva contra CPF/CNPJ duplicado no mesmo tenant (seção 2.9).
        builder.HasIndex(customer => new { customer.TenantId, customer.Document })
            .IsUnique()
            .HasDatabaseName(UniqueDocumentIndex);
    }
}