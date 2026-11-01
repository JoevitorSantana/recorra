using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Recorra.BuildingBlocks.Application.Results;

public enum ErrorType
{
    /// <summary>Entrada inválida (HTTP 400).</summary>
    Validation = 1,

    /// <summary>Recurso inexistente (HTTP 404).</summary>
    NotFound = 2,

    /// <summary>Conflito com o estado atual, como uma duplicidade (HTTP 409).</summary>
    Conflict = 3,

    /// <summary>Regra de negócio violada (HTTP 422).</summary>
    BusinessRule = 4,
}

/// <summary>
/// Erro esperado de um caso de uso. O Code é estável e serve para o cliente da API
/// tratar o erro por programa; a Message é para pessoas.
/// </summary>
public sealed record Error(string Code, string Message, ErrorType Type)
{
    /// <summary>Erros por campo (apenas para ErrorType.Validation).</summary>
    public IReadOnlyDictionary<string, string[]> ValidationErrors { get; init; } =
        ReadOnlyDictionary<string, string[]>.Empty;

    public static Error Validation(IReadOnlyDictionary<string, string[]> errors) =>
        new("validation_failed", "Um ou mais campos são inválidos.", ErrorType.Validation)
        {
            ValidationErrors = errors,
        };

    public static Error NotFound(string code, string message) => new(code, message, ErrorType.NotFound);

    public static Error Conflict(string code, string message) => new(code, message, ErrorType.Conflict);

    public static Error BusinessRule(string code, string message) => new(code, message, ErrorType.BusinessRule);
}