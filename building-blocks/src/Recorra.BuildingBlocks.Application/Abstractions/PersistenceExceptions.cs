namespace Recorra.BuildingBlocks.Application.Abstractions;

/// <summary>O registro foi alterado por outra operação entre a leitura e a gravação.</summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>Uma restrição de unicidade do banco foi violada.</summary>
public sealed class UniqueConstraintViolationException : Exception
{
    public UniqueConstraintViolationException(string? constraintName, Exception? innerException = null)
        : base("Já existe um registro com estes dados.", innerException)
    {
        ConstraintName = constraintName;
    }

    public string? ConstraintName { get; }
}