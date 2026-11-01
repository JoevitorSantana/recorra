using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Configurations;

internal sealed class PlanConfiguration : IEntityTypeConfiguration<Plan>
{
    public void Configure(EntityTypeBuilder<Plan> builder)
    {
        builder.ToTable("plans");

        builder.HasKey(plan => plan.Id);
        builder.Property(plan => plan.Id).ValueGeneratedNever();

        builder.Property(plan => plan.TenantId).IsRequired();
        builder.Property(plan => plan.Name).HasMaxLength(Plan.NameMaxLength).IsRequired();

        builder.ComplexProperty(plan => plan.Price, price =>
        {
            price.Property(money => money.Amount).HasPrecision(12, 2);
            price.Property(money => money.Currency).HasMaxLength(3).IsFixedLength();
        });

        builder.Property(plan => plan.Cycle).HasConversion<string>().HasMaxLength(20);
        builder.Property(plan => plan.TrialDays);
        builder.Property(plan => plan.IsActive);
        builder.Property(plan => plan.CreatedAt);

        builder.ConfigureConcurrencyToken();
        builder.Ignore(plan => plan.DomainEvents);

        builder.HasIndex(plan => plan.TenantId);
    }
}