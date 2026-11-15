using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using Recorra.Contracts;

namespace Recorra.BuildingBlocks.Messaging.Serialization;

public static class IntegrationEventSerializer
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>O nome do tipo é o identificador do evento no cabeçalho 'event-type'.</summary>
    public static string GetEventTypeName(Type eventType) => eventType.Name;

    public static string Serialize(IIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType(), Options);
    }

    public static IIntegrationEvent Deserialize(ReadOnlySpan<byte> utf8Json, Type eventType) =>
        (IIntegrationEvent)(JsonSerializer.Deserialize(utf8Json, eventType, Options)
            ?? throw new JsonException("O payload do evento está vazio."));
}

/// <summary>Traduz o nome do cabeçalho 'event-type' para o tipo .NET do contrato.</summary>
public sealed class IntegrationEventTypeRegistry
{
    private readonly Dictionary<string, Type> _types;

    public IntegrationEventTypeRegistry(params Assembly[] assemblies)
    {
        _types = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false }
                && typeof(IIntegrationEvent).IsAssignableFrom(type))
            .ToDictionary(IntegrationEventSerializer.GetEventTypeName, StringComparer.Ordinal);
    }

    public bool TryResolve(string eventTypeName, [NotNullWhen(true)] out Type? eventType) =>
        _types.TryGetValue(eventTypeName, out eventType);
}