using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Billing.Domain.Schedules;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data.Persistence.Configurations;

internal sealed class BillingScheduleConfiguration : IEntityTypeConfiguration<BillingSchedule>
{
    public void Configure(EntityTypeBuilder<BillingSchedule> builder)
    {
        builder.ToTable("billing_schedules");

        // A identidade da agenda é o Id da assinatura: a coluna diz isso.
        builder.HasKey(schedule => schedule.Id);
        builder.Property(schedule => schedule.Id).HasColumnName("subscription_id").ValueGeneratedNever();

        builder.Property(schedule => schedule.TenantId).IsRequired();
        builder.Property(schedule => schedule.CustomerId).IsRequired();

        builder.ComplexProperty(schedule => schedule.Price, price =>
        {
            price.Property(money => money.Amount).HasPrecision(12, 2);
            price.Property(money => money.Currency).HasMaxLength(3).IsFixedLength();
        });

        builder.Property(schedule => schedule.Cycle).HasConversion<string>().HasMaxLength(20);
        builder.Property(schedule => schedule.BillingAnchor);
        builder.Property(schedule => schedule.LeadDays);
        builder.Property(schedule => schedule.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(schedule => schedule.NextPeriodIndex);
        builder.Property(schedule => schedule.NextInvoiceOn);
        builder.Property(schedule => schedule.CreatedAt);

        builder.ConfigureConcurrencyToken();
        builder.Ignore(schedule => schedule.DomainEvents);

        // O índice do job: só as agendas ativas, na ordem em que vencem.
        builder.HasIndex(schedule => schedule.NextInvoiceOn)
            .HasDatabaseName("ix_billing_schedules_due")
            .HasFilter("status = 'Active'");
    }
}