using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;

namespace Recorra.BuildingBlocks.Domain.SharedKernel;

/// <summary>
/// Quantia monetária: valor não negativo, com até 2 casas decimais, em uma moeda ISO 4217.
/// </summary>
public sealed record Money
{
    public const string DefaultCurrency = "BRL";

    private Money(decimal amount, string currency)
    {
        Amount = amount;
        Currency = currency;
    }

    public decimal Amount { get; }

    public string Currency { get; }

    public bool IsZero => Amount == 0m;

    public static Money Of(decimal amount, string currency = DefaultCurrency)
    {
        if (string.IsNullOrEmpty(currency) || currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
            throw new DomainException("A moeda deve ser um código ISO 4217 com 3 letras maiúsculas (ex.: BRL).");

        if (amount < 0)
            throw new DomainException("Um valor monetário não pode ser negativo.");

        if (decimal.Round(amount, 2) != amount)
            throw new DomainException("Um valor monetário deve ter no máximo 2 casas decimais.");

        return new Money(amount, currency);
    }

    public static Money Zero(string currency = DefaultCurrency) => Of(0m, currency);

    public Money Add(Money other)
    {
        EnsureSameCurrency(other);
        return new Money(Amount + other.Amount, Currency);
    }

    public Money Subtract(Money other)
    {
        EnsureSameCurrency(other);

        var result = Amount - other.Amount;
        if (result < 0)
            throw new DomainException("O resultado da subtração não pode ser negativo.");

        return new Money(result, Currency);
    }

    public static Money operator +(Money left, Money right) => left.Add(right);

    public static Money operator -(Money left, Money right) => left.Subtract(right);

    public override string ToString() =>
        $"{Currency} {Amount.ToString("0.00", CultureInfo.InvariantCulture)}";

    private void EnsureSameCurrency(Money other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (other.Currency != Currency)
            throw new DomainException($"Não é possível operar {Currency} com {other.Currency}.");
    }
}