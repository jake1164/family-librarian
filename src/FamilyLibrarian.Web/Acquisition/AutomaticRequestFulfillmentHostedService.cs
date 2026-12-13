using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Security;

namespace FamilyLibrarian.Web.Acquisition;

/// <summary>
/// Processes newly submitted requests independently from the browser request.
/// A restart leaves the request pending, so the next host instance safely picks
/// it up instead of relying on a fire-and-forget task tied to an HTTP request.
/// </summary>
public sealed partial class AutomaticRequestFulfillmentHostedService(
    IServiceScopeFactory scopeFactory,
    AutomaticFulfillmentSignal wakeUp,
    ILogger<AutomaticRequestFulfillmentHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(2);
    private const int HeldCopyCleanupBatch = 50;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var fulfillment = scope.ServiceProvider.GetRequiredService<AutomaticRequestFulfillmentService>();
                var rechecks = scope.ServiceProvider.GetRequiredService<ExternalProviderRecheckService>();
                // The restricted search goes first: it is made for every request, and an ordinary external download
                // waits for its answer when the "ask me when a restricted copy exists" setting is on.
                var checkedProviders = await scope.ServiceProvider.GetRequiredService<SupervisedSearchService>()
                    .ProcessDueAsync(stoppingToken);
                var processed = await fulfillment.ProcessPendingAsync(stoppingToken);
                checkedProviders += await rechecks.ProcessDueAsync(stoppingToken);
                if (processed > 0)
                {
                    LogProcessedRequests(processed);
                }
                if (checkedProviders > 0)
                {
                    LogCheckedProviders(checkedProviders);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // A temporary provider or destination problem must not stop the
                // host. The request remains pending and will be retried after a
                // restart or processed normally on the next pass.
                LogProcessingPassFailed(exception);
            }

            try
            {
                // Its own step, so a cleanup problem never stops fulfilment (or the reverse).
                await using var scope = scopeFactory.CreateAsyncScope();
                var discards = scope.ServiceProvider.GetRequiredService<AssetDiscardService>();
                var deleted = await discards.DiscardSettledHeldCopiesAsync(HeldCopyCleanupBatch, stoppingToken) +
                    await discards.DiscardSupersededHeldCopiesAsync(HeldCopyCleanupBatch, stoppingToken);
                if (deleted > 0)
                {
                    LogDeletedHeldCopies(deleted);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogHeldCopyCleanupFailed(exception);
            }

            try
            {
                // Wakes early when a failed copy has just been ruled out, so
                // the next candidate starts immediately rather than at the
                // next sweep; otherwise this is the same fixed interval as
                // before, and a missed signal costs only that wait.
                await wakeUp.WaitAsync(PollInterval, stoppingToken);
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
        Message = "Automatically acquired {RequestFormatCount} requested book formats.")]
    private partial void LogProcessedRequests(int requestFormatCount);

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Information,
        Message = "Checked {ProviderLookupCount} scheduled external provider lookups.")]
    private partial void LogCheckedProviders(int providerLookupCount);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Warning,
        Message = "Automatic request-fulfillment pass failed.")]
    private partial void LogProcessingPassFailed(Exception exception);

    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Information,
        Message = "Deleted {FileCount} held copies whose request format is settled.")]
    private partial void LogDeletedHeldCopies(int fileCount);

    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Warning,
        Message = "Deleting held copies of settled request formats failed.")]
    private partial void LogHeldCopyCleanupFailed(Exception exception);
}
