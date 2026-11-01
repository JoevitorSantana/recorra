using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Recorra.Subscriptions.Infra.Data.Idempotency;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Configurations;

internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public const string TableName = "idempotency_requests";
    public const int MaxKeyLength = 255;

    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable(TableName);

        // A chave é única POR TENANT.
        builder.HasKey(record => new { record.TenantId, record.Key });

        builder.Property(record => record.Key).HasColumnName("idempotency_key").HasMaxLength(MaxKeyLength);
        builder.Property(record => record.RequestHash).HasMaxLength(64).IsFixedLength();
        builder.Property(record => record.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(record => record.ResponseContentType).HasMaxLength(200);
        builder.Property(record => record.ResponseLocation).HasMaxLength(500);

        // Para a limpeza periódica de chaves antigas.
        builder.HasIndex(record => record.CreatedAt);
    }
}