using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Configurations;

internal sealed class SubscriptionConfiguration : IEntityTypeConfiguration<Subscription>
{
    public void Configure(EntityTypeBuilder<Subscription> builder)
    {
        builder.ToTable("subscriptions");

        builder.HasKey(subscription => subscription.Id);
        builder.Property(subscription => subscription.Id).ValueGeneratedNever();

        builder.Property(subscription => subscription.TenantId).IsRequired();
        builder.Property(subscription => subscription.CustomerId).IsRequired();
        builder.Property(subscription => subscription.PlanId).IsRequired();

        builder.ComplexProperty(subscription => subscription.Price, price =>
        {
            price.Property(money => money.Amount).HasPrecision(12, 2);
            price.Property(money => money.Currency).HasMaxLength(3).IsFixedLength();
        });

        builder.Property(subscription => subscription.Cycle).HasConversion<string>().HasMaxLength(20);
        builder.Property(subscription => subscription.Status).HasConversion<string>().HasMaxLength(20);

        builder.Property(subscription => subscription.StartDate);
        builder.Property(subscription => subscription.TrialEndsOn);
        builder.Property(subscription => subscription.BillingAnchor);
        builder.Property(subscription => subscription.LastPaidPeriodIndex);
        builder.Property(subscription => subscription.CancellationReason)
            .HasMaxLength(Subscription.CancellationReasonMaxLength);
        builder.Property(subscription => subscription.CanceledAt);
        builder.Property(subscription => subscription.CreatedAt);

        builder.ConfigureConcurrencyToken();
        builder.Ignore(subscription => subscription.DomainEvents);

        // Chaves estrangeiras: dentro do MESMO bounded context, a integridade é do banco.
        // Entre serviços diferentes, nunca (cada um tem seu banco).
        builder.HasOne<Customer>()
            .WithMany()
            .HasForeignKey(subscription => subscription.CustomerId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Plan>()
            .WithMany()
            .HasForeignKey(subscription => subscription.PlanId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(subscription => new { subscription.TenantId, subscription.Status });
    }
}