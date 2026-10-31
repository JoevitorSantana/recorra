using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.Validation;

namespace Recorra.Subscriptions.Domain.Customers;

public sealed record Email
{
    public const int MaxLength = 254;

    private Email(string value) => Value = value;

    public string Value { get; }

    public static Email Parse(string? raw)
    {
        var value = Guard.NotNullOrWhiteSpace(raw, "E-mail").ToLowerInvariant();

        // MailAddress aceita formatos como "Nome <email>"; exigimos que o endereço
        // extraído seja exatamente o texto informado.
        if (value.Length > MaxLength
            || !MailAddress.TryCreate(value, out var address)
            || address.Address != value
            || !address.Host.Contains('.'))
        {
            throw new DomainException("E-mail inválido.");
        }

        return new Email(value);
    }

    public override string ToString() => Value;
}