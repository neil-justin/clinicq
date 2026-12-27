namespace ClinicApi.Payments;

public sealed class PaymentWebhookRetryWorker(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<PaymentWebhookRetryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Payments:Webhook:Enabled", true))
            return;

        var pollSeconds = configuration.GetValue("Payments:Webhook:PollSeconds", 5);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var processor = scope.ServiceProvider.GetRequiredService<PaymentWebhookProcessor>();
                await processor.ProcessPendingOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Payment webhook retry pass failed.");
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
