using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.BuildingBlocks.Domain.SeedWork;

/// <summary>
/// Entidade: tem identidade própria e ciclo de vida.
/// Duas entidades são iguais quando têm o mesmo tipo e o mesmo Id.
/// </summary>
/// <typeparam name="TId">Id fortemente tipado (readonly record struct).</typeparam>
public abstract class Entity<TId> : IEquatable<Entity<TId>> where TId : struct
{
    protected Entity(TId id)
    {
        if (EqualityComparer<TId>.Default.Equals(id, default))
            throw new DomainException("O identificador da entidade não pode ser vazio.");

        Id = id;
    }

    /// <summary>Usado apenas por ORMs: o Id é preenchido a partir do banco.</summary>
    protected Entity()
    {
    }

    public TId Id { get; }

    public bool Equals(Entity<TId>? other)
    {
        if (other is null)
            return false;

        if (ReferenceEquals(this, other))
            return true;

        return other.GetType() == GetType()
            && EqualityComparer<TId>.Default.Equals(Id, other.Id);
    }

    public override bool Equals(object? obj) => obj is Entity<TId> other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(GetType(), Id);
    public static bool operator ==(Entity<TId>? left, Entity<TId>? right) =>
    left is null ? right is null : left.Equals(right);
    public static bool operator !=(Entity<TId>? left, Entity<TId>? right) => !(left == right);
}