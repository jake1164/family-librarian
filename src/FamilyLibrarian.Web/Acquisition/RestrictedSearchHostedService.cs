using FamilyLibrarian.Application.Acquisition;

namespace FamilyLibrarian.Web.Acquisition;

/// <summary>
/// Searches the restricted sources for every actual request, and retries the searches that failed, independently of
/// ordinary fulfillment. These searches can be slow and a source can be rate limited, so they must never delay an
/// ordinary download that is not waiting for them: while the "ask me when a restricted copy exists" setting is off nothing
/// waits, and while it is on a download waits on its own for the answer, which this worker announces by waking
/// fulfillment. The worker only searches and records; it downloads nothing.
/// </summary>
public sealed partial class RestrictedSearchHostedService(
    IServiceScopeFactory scopeFactory,
    AutomaticFulfillmentSignal wakeUp,
    ILogger<RestrictedSearchHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var searched = await scope.ServiceProvider.GetRequiredService<SupervisedSearchService>()
                    .ProcessDueAsync(stoppingToken);
                if (searched > 0)
                {
                    LogSearched(searched);
                    // A download that waited for these answers can decide now rather than at its next sweep.
                    wakeUp.RequestFulfillment();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // A source that is down must not stop the worker; the next pass tries again.
                LogPassFailed(exception);
            }

            try
            {
                await wakeUp.WaitForDiscoveryAsync(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Searched restricted sources {SearchCount} time(s).")]
    private partial void LogSearched(int searchCount);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Warning,
        Message = "Restricted-source search pass failed.")]
    private partial void LogPassFailed(Exception exception);
}
