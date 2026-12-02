namespace Switchly.Licensing.Api.Retention;

public sealed class DataRetentionHostedService(
    IServiceScopeFactory scopeFactory,
    ILogger<DataRetentionHostedService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope =
                    scopeFactory.CreateAsyncScope();
                var retention = scope.ServiceProvider
                    .GetRequiredService<DataRetentionService>();

                var result = await retention.PurgeAsync(
                    stoppingToken);

                logger.LogInformation(
                    "Retention cleanup completed. Challenges={Challenges}, Sessions={Sessions}, Devices={Devices}, PaymentEvents={PaymentEvents}, BillingOrders={BillingOrders}.",
                    result.AuthChallengesDeleted,
                    result.AuthSessionsDeleted,
                    result.DeviceActivationsDeleted,
                    result.PaymentEventsDeleted,
                    result.BillingOrdersDeleted);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    "Retention cleanup failed.");
            }

            try
            {
                await Task.Delay(
                    TimeSpan.FromHours(24),
                    stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
