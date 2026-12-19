namespace Recorra.Billing.Worker.Jobs;

internal static class BillingJobsExtensions
{
    public static IServiceCollection AddBillingJobs(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<BillingJobsOptions>(configuration.GetSection(BillingJobsOptions.SectionName));
        services.AddHostedService<InvoiceIssuingJob>();
        services.AddHostedService<DunningJob>();
        return services;
    }
}