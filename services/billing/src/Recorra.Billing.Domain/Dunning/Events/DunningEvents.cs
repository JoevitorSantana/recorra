using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Domain.SeedWork;

namespace Recorra.Billing.Domain.Dunning.Events;

public sealed record DunningRetryRequested(
    DunningProcessId ProcessId, InvoiceId InvoiceId, int Attempt, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record DunningExhausted(
    DunningProcessId ProcessId, InvoiceId InvoiceId, DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);