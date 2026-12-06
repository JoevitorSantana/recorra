using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Schedules;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Application.Time;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.Application.Schedules.ScheduleLifecycle;

public sealed record PauseBillingScheduleCommand(TenantId TenantId, SubscriptionId SubscriptionId) : ICommand;

public sealed record ResumeBillingScheduleCommand(TenantId TenantId, SubscriptionId SubscriptionId) : ICommand;

public sealed record EndBillingScheduleCommand(TenantId TenantId, SubscriptionId SubscriptionId) : ICommand;

public sealed class PauseBillingScheduleCommandHandler(IBillingScheduleRepository scheduleRepository)
    : ICommandHandler<PauseBillingScheduleCommand>
{
    public async Task<Result> Handle(PauseBillingScheduleCommand command, CancellationToken cancellationToken)
    {
        var schedule = await scheduleRepository.GetAsync(command.TenantId, command.SubscriptionId, cancellationToken);
        if (schedule is null)
            return ScheduleErrors.NotReady(command.SubscriptionId);

        schedule.Pause();
        return Result.Success();
    }
}

public sealed class ResumeBillingScheduleCommandHandler(
    IBillingScheduleRepository scheduleRepository,
    TimeProvider timeProvider) : ICommandHandler<ResumeBillingScheduleCommand>
{
    public async Task<Result> Handle(ResumeBillingScheduleCommand command, CancellationToken cancellationToken)
    {
        var schedule = await scheduleRepository.GetAsync(command.TenantId, command.SubscriptionId, cancellationToken);
        if (schedule is null)
            return ScheduleErrors.NotReady(command.SubscriptionId);

        schedule.Resume(timeProvider.GetBusinessToday());
        return Result.Success();
    }
}

public sealed class EndBillingScheduleCommandHandler(
    IBillingScheduleRepository scheduleRepository,
    IInvoiceRepository invoiceRepository,
    TimeProvider timeProvider) : ICommandHandler<EndBillingScheduleCommand>
{
    public const string VoidReason = "Assinatura cancelada antes do vencimento";

    public async Task<Result> Handle(EndBillingScheduleCommand command, CancellationToken cancellationToken)
    {
        var schedule = await scheduleRepository.GetAsync(command.TenantId, command.SubscriptionId, cancellationToken);
        if (schedule is null)
            return ScheduleErrors.NotReady(command.SubscriptionId);

        schedule.End();

        // Faturas ainda não vencidas deixam de fazer sentido. As VENCIDAS continuam:
        // são dívida real, e a régua segue com elas.
        var now = timeProvider.GetUtcNow();
        var openInvoices = await invoiceRepository.ListOpenBySubscriptionAsync(
            command.TenantId, command.SubscriptionId, cancellationToken);

        foreach (var invoice in openInvoices)
            invoice.Void(VoidReason, now);

        return Result.Success();
    }
}