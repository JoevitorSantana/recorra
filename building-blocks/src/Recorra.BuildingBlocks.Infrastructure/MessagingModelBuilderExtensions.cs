using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Infrastructure.Inbox;
using Recorra.BuildingBlocks.Infrastructure.Outbox;

namespace Recorra.BuildingBlocks.Infrastructure;

public static class MessagingModelBuilderExtensions
{
    /// <summary>
    /// Schema fixo em todos os serviços: o SQL do Outbox/Inbox pode ser constante.
    /// Nomes de colunas explícitos: não dependem da convenção de nomes de cada DbContext.
    /// </summary>
    public const string Schema = "messaging";

    public static ModelBuilder ApplyMessagingTables(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<OutboxMessage>(outbox =>
        {
            outbox.ToTable("outbox_messages", Schema);
            outbox.HasKey(message => message.Id);

            outbox.Property(message => message.Id).HasColumnName("id").ValueGeneratedNever();
            outbox.Property(message => message.Topic).HasColumnName("topic").HasMaxLength(200);
            outbox.Property(message => message.MessageKey).HasColumnName("message_key").HasMaxLength(200);
            outbox.Property(message => message.EventType).HasColumnName("event_type").HasMaxLength(200);
            outbox.Property(message => message.TenantId).HasColumnName("tenant_id");
            outbox.Property(message => message.Payload).HasColumnName("payload").HasColumnType("jsonb");
            outbox.Property(message => message.OccurredAt).HasColumnName("occurred_at");
            outbox.Property(message => message.ProcessedAt).HasColumnName("processed_at");
            outbox.Property(message => message.Attempts).HasColumnName("attempts");
            outbox.Property(message => message.LastError).HasColumnName("last_error").HasMaxLength(2000);

            // Índice parcial: só as pendentes, que são as que o publisher procura.
            outbox.HasIndex(message => message.OccurredAt)
                .HasDatabaseName("ix_outbox_messages_pending")
                .HasFilter("processed_at IS NULL");
        });

        modelBuilder.Entity<InboxMessage>(inbox =>
        {
            inbox.ToTable("inbox_messages", Schema);
            inbox.HasKey(message => new { message.Consumer, message.EventId });

            inbox.Property(message => message.Consumer).HasColumnName("consumer").HasMaxLength(200);
            inbox.Property(message => message.EventId).HasColumnName("event_id");
            inbox.Property(message => message.EventType).HasColumnName("event_type").HasMaxLength(200);
            inbox.Property(message => message.ReceivedAt).HasColumnName("received_at");
        });

        return modelBuilder;
    }
}