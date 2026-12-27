namespace ClinicApi.Payments;

public sealed class PaymentReconciliationWorker(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<PaymentReconciliationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Payments:Reconciliation:Enabled", true))
            return;

        var pollSeconds = configuration.GetValue("Payments:Reconciliation:PollSeconds", 30);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var reconciliation = scope.ServiceProvider.GetRequiredService<PaymentReconciliation>();
                await reconciliation.ReconcileOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Payment reconciliation pass failed.");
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
