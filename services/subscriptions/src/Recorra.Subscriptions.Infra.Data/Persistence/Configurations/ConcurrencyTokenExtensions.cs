using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Configurations;

internal static class ConcurrencyTokenExtensions
{
    public const string PropertyName = "Version";

    /// <summary>
    /// Concorrência otimista com a coluna de sistema 'xmin' do PostgreSQL: o id da transação
    /// que gravou a linha por último. Não é uma coluna nossa; o Postgres a mantém sozinho.
    /// </summary>
    public static void ConfigureConcurrencyToken<TEntity>(this EntityTypeBuilder<TEntity> builder)
        where TEntity : class
    {
        builder.Property<uint>(PropertyName)
            .HasColumnName("xmin")
            .HasColumnType("xid")
            .IsRowVersion();
    }
}