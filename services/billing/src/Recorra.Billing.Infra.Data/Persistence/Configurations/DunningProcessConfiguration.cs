using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Persistence.Configurations;

internal sealed class DunningProcessConfiguration : IEntityTypeConfiguration<DunningProcess>
{
    public void Configure(EntityTypeBuilder<DunningProcess> builder)
    {
        builder.ToTable("dunning_processes");

        builder.HasKey(process => process.Id);
        builder.Property(process => process.Id).ValueGeneratedNever();

        builder.Property(process => process.TenantId).IsRequired();
        builder.Property(process => process.InvoiceId).IsRequired();
        builder.Property(process => process.SubscriptionId).IsRequired();
        builder.Property(process => process.InvoiceDueDate);
        builder.Property(process => process.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(process => process.NextStepIndex);
        builder.Property(process => process.NextActionOn);
        builder.Property(process => process.RetryAttempts);
        builder.Property(process => process.StartedAt);
        builder.Property(process => process.FinishedAt);

        builder.ConfigureConcurrencyToken();
        builder.Ignore(process => process.DomainEvents);

        // No máximo uma régua por fatura, mesmo que a varredura de vencidas rode duas vezes.
        builder.HasIndex(process => process.InvoiceId)
            .IsUnique()
            .HasDatabaseName("ux_dunning_processes_invoice");

        builder.HasIndex(process => process.NextActionOn)
            .HasDatabaseName("ix_dunning_processes_due")
            .HasFilter("status = 'Running'");

        builder.HasOne<Invoice>()
            .WithMany()
            .HasForeignKey(process => process.InvoiceId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}