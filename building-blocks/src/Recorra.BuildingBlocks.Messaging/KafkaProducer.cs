using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Options;

namespace Recorra.BuildingBlocks.Messaging;

public interface IKafkaProducer
{
    Task ProduceAsync(
        string topic,
        string key,
        byte[] value,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken);
}

internal sealed class KafkaProducer : IKafkaProducer, IDisposable
{
    private readonly IProducer<string, byte[]> _producer;

    public KafkaProducer(IOptions<KafkaOptions> options)
    {
        var config = new ProducerConfig
        {
            BootstrapServers = options.Value.BootstrapServers,
            ClientId = options.Value.ClientId,

            // Durabilidade: só confirma quando TODAS as réplicas em sincronia gravaram.
            Acks = Acks.All,

            // Idempotência do produtor: retentativas internas do cliente não duplicam
            // mensagens nem trocam a ordem dentro da partição.
            EnableIdempotence = true,

            // Agrupa mensagens por até 5 ms: mais vazão, latência quase igual.
            LingerMs = 5,
        };

        _producer = new ProducerBuilder<string, byte[]>(config).Build();
    }

    public async Task ProduceAsync(
        string topic,
        string key,
        byte[] value,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        var kafkaHeaders = new Headers();
        foreach (var (name, headerValue) in headers)
            kafkaHeaders.Add(name, Encoding.UTF8.GetBytes(headerValue));

        // Aguarda a confirmação do broker (delivery report); lança ProduceException se falhar.
        await _producer.ProduceAsync(
            topic,
            new Message<string, byte[]> { Key = key, Value = value, Headers = kafkaHeaders },
            cancellationToken);
    }

    public void Dispose()
    {
        // Entrega o que ainda estiver no buffer antes de encerrar.
        _producer.Flush(TimeSpan.FromSeconds(10));
        _producer.Dispose();
    }
}