using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Subscriptions.Domain.Customers.Events;

public sealed record CustomerRegistered(
    CustomerId CustomerId,
    TenantId TenantId,
    string Name,
    Document Document,
    Email Email,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

public sealed record CustomerContactUpdated(
    CustomerId CustomerId,
    string Name,
    Email Email,
    DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);