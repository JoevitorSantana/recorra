using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Diagnostics.CodeAnalysis;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.Validation;

namespace Recorra.Subscriptions.Domain.Customers;

/// <summary>
/// CPF ou CNPJ (numérico ou alfanumérico), armazenado sem máscara e em maiúsculas.
/// </summary>
public sealed record Document
{
    private static readonly int[] CnpjFirstDigitWeights = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
    private static readonly int[] CnpjSecondDigitWeights = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];

    private Document(string value, DocumentType type)
    {
        Value = value;
        Type = type;
    }

    public string Value { get; }

    public DocumentType Type { get; }

    public string Formatted => Type == DocumentType.Cpf
        ? $"{Value[..3]}.{Value[3..6]}.{Value[6..9]}-{Value[9..]}"
        : $"{Value[..2]}.{Value[2..5]}.{Value[5..8]}/{Value[8..12]}-{Value[12..]}";

    public static Document Parse(string? raw) =>
            TryParse(raw, out var document)
                ? document
                : throw new DomainException("Documento inválido: informe um CPF ou CNPJ válido.");

    public static bool TryParse(string? raw, [NotNullWhen(true)] out Document? document)
    {
        document = null;

        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var normalized = Normalize(raw);

        document = normalized.Length switch
        {
            11 when IsValidCpf(normalized) => new Document(normalized, DocumentType.Cpf),
            14 when IsValidCnpj(normalized) => new Document(normalized, DocumentType.Cnpj),
            _ => null,
        };

        return document is not null;
    }

    public override string ToString() => Formatted;

    /// <summary>Remove máscara (pontos, barra, traço, espaços) e converte para maiúsculas.</summary>
    private static string Normalize(string raw) =>
        new(raw.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private static bool IsValidCpf(string cpf)
    {
        if (!cpf.All(char.IsAsciiDigit) || AllCharactersEqual(cpf))
            return false;

        var digits = cpf.Select(c => c - '0').ToArray();

        var firstDigit = CpfCheckDigit(digits, count: 9, firstWeight: 10);
        var secondDigit = CpfCheckDigit(digits, count: 10, firstWeight: 11);

        return digits[9] == firstDigit && digits[10] == secondDigit;
    }

    private static int CpfCheckDigit(int[] digits, int count, int firstWeight)
    {
        var sum = 0;
        for (var i = 0; i < count; i++)
            sum += digits[i] * (firstWeight - i);

        return Mod11(sum);
    }

    private static bool IsValidCnpj(string cnpj)
    {
        // 12 primeiros: dígitos ou letras (CNPJ alfanumérico). 2 últimos: sempre dígitos.
        if (!cnpj[..12].All(char.IsAsciiLetterOrDigit) || !cnpj[12..].All(char.IsAsciiDigit))
            return false;

        if (AllCharactersEqual(cnpj))
            return false;

        // Regra da Receita: valor de cada caractere = código ASCII − 48 ('0' → 0, 'A' → 17).
        var values = cnpj.Select(c => c - '0').ToArray();

        var firstDigit = WeightedCheckDigit(values, CnpjFirstDigitWeights);
        var secondDigit = WeightedCheckDigit(values, CnpjSecondDigitWeights);

        return values[12] == firstDigit && values[13] == secondDigit;
    }

    private static int WeightedCheckDigit(int[] values, int[] weights)
    {
        var sum = 0;
        for (var i = 0; i < weights.Length; i++)
            sum += values[i] * weights[i];

        return Mod11(sum);
    }

    private static int Mod11(int sum)
    {
        var remainder = sum % 11;
        return remainder < 2 ? 0 : 11 - remainder;
    }

    private static bool AllCharactersEqual(string value) => value.All(c => c == value[0]);
}