using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Recorra.BuildingBlocks.Infrastructure.Persistence;

public static class PersistenceExtensions
{
    public const string ConcurrencyTokenProperty = "Version";

    /// <summary>Concorrência otimista com a coluna de sistema 'xmin' do PostgreSQL (Parte 3).</summary>
    public static void ConfigureConcurrencyToken<TEntity>(this EntityTypeBuilder<TEntity> builder)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Property<uint>(ConcurrencyTokenProperty)
            .HasColumnName("xmin")
            .HasColumnType("xid")
            .IsRowVersion();
    }

    /// <summary>
    /// Garante que há uma transação aberta. Consultas com FOR UPDATE só seguram os locks
    /// até o fim da transação: fora de uma, o lock é solto no mesmo instante e não protege nada.
    /// </summary>
    public static void EnsureInTransaction(this DbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        if (dbContext.Database.CurrentTransaction is null)
            throw new InvalidOperationException(
                "Esta operação reserva linhas com FOR UPDATE e precisa rodar dentro de uma transação explícita.");
    }
}