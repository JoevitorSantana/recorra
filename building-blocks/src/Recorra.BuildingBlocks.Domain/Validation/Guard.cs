using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.BuildingBlocks.Domain.Validation;

/// <summary>
/// Cláusulas de guarda para invariantes do domínio. Cada método devolve o valor
/// validado, o que permite encadear: Guard.Length(Guard.NotNullOrWhiteSpace(x, ...), ...).
/// </summary>
public static class Guard
{
    public static string NotNullOrWhiteSpace(string? value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new DomainException($"{fieldName} é obrigatório.");

        return value.Trim();
    }

    public static string Length(string value, int min, int max, string fieldName)
    {
        if (value.Length < min || value.Length > max)
            throw new DomainException($"{fieldName} deve ter entre {min} e {max} caracteres.");

        return value;
    }

    public static int InRange(int value, int min, int max, string fieldName)
    {
        if (value < min || value > max)
            throw new DomainException($"{fieldName} deve estar entre {min} e {max}.");

        return value;
    }

    public static T NotDefault<T>(T value, string fieldName)
        where T : struct
    {
        if (EqualityComparer<T>.Default.Equals(value, default))
            throw new DomainException($"{fieldName} é obrigatório.");

        return value;
    }

    public static TEnum EnumDefined<TEnum>(TEnum value, string fieldName)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
            throw new DomainException($"{fieldName} inválido: {value}.");

        return value;
    }
}