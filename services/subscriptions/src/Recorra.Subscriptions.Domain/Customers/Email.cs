using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using System.Diagnostics.CodeAnalysis;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.Validation;

namespace Recorra.Subscriptions.Domain.Customers;

public sealed record Email
{
    public const int MaxLength = 254;

    private Email(string value) => Value = value;

    public string Value { get; }

    public static Email Parse(string? raw) =>
        TryParse(raw, out var email) ? email : throw new DomainException("E-mail inválido.");

    public static bool TryParse(string? raw, [NotNullWhen(true)] out Email? email)
    {
        email = null;

        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var value = raw.Trim().ToLowerInvariant();

        // MailAddress aceita formatos como "Nome <email>"; exigimos que o endereço
        // extraído seja exatamente o texto informado.
        if (value.Length > MaxLength
            || !MailAddress.TryCreate(value, out var address)
            || address.Address != value
            || !address.Host.Contains('.'))
        {
            return false;
        }

        email = new Email(value);
        return true;
    }

    public override string ToString() => Value;
}