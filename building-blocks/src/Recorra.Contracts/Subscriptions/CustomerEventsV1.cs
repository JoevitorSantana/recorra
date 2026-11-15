namespace Recorra.Contracts.Subscriptions;

/// <summary>
/// LGPD (minimização): leva só o necessário para notificar o pagador.
/// O documento (CPF/CNPJ) NÃO sai do serviço.
/// </summary>
public sealed record CustomerRegisteredV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid CustomerId,
    string Name,
    string Email) : IIntegrationEvent;