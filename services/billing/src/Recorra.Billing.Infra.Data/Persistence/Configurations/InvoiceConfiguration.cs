using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Persistence.Configurations;

internal sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    /// <summary>A garantia definitiva da idempotência por ciclo.</summary>
    public const string UniquePeriodIndex = "ux_invoices_subscription_period";

    public void Configure(EntityTypeBuilder<Invoice> builder)
    {
        builder.ToTable("invoices");

        builder.HasKey(invoice => invoice.Id);
        builder.Property(invoice => invoice.Id).ValueGeneratedNever();

        builder.Property(invoice => invoice.TenantId).IsRequired();
        builder.Property(invoice => invoice.SubscriptionId).IsRequired();
        builder.Property(invoice => invoice.CustomerId).IsRequired();
        builder.Property(invoice => invoice.PeriodIndex);
        builder.Property(invoice => invoice.PeriodStart);
        builder.Property(invoice => invoice.PeriodEnd);
        builder.Property(invoice => invoice.DueDate);

        builder.ComplexProperty(invoice => invoice.Total, total =>
        {
            total.Property(money => money.Amount).HasPrecision(12, 2);
            total.Property(money => money.Currency).HasMaxLength(3).IsFixedLength();
        });

        builder.Property(invoice => invoice.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(invoice => invoice.IssuedAt);
        builder.Property(invoice => invoice.PaidAt);
        builder.Property(invoice => invoice.PaymentReference).HasMaxLength(Invoice.PaymentReferenceMaxLength);
        builder.Property(invoice => invoice.VoidReason).HasMaxLength(Invoice.VoidReasonMaxLength);

        builder.ConfigureConcurrencyToken();
        builder.Ignore(invoice => invoice.DomainEvents);

        builder.HasIndex(invoice => new { invoice.SubscriptionId, invoice.PeriodIndex })
            .IsUnique()
            .HasDatabaseName(UniquePeriodIndex);

        // O índice da varredura de vencidas: só as em aberto.
        builder.HasIndex(invoice => invoice.DueDate)
            .HasDatabaseName("ix_invoices_open_due")
            .HasFilter("status = 'Open'");

        builder.HasIndex(invoice => new { invoice.TenantId, invoice.SubscriptionId });
    }
}