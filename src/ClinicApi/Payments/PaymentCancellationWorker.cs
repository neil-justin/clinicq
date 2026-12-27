namespace ClinicApi.Payments;

public sealed class PaymentCancellationWorker(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<PaymentCancellationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Payments:Cancellation:Enabled", true))
            return;

        var pollSeconds = configuration.GetValue("Payments:Cancellation:PollSeconds", 5);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var sweep = scope.ServiceProvider.GetRequiredService<PaymentCancellationSweep>();
                await sweep.SweepOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Payment cancellation sweep pass failed.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(pollSeconds), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
