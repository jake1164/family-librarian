using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Domain.Requests;
using Microsoft.Extensions.DependencyInjection;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace FamilyLibrarian.Infrastructure.Catalog;

/// <summary>
/// Checks a <see cref="BookIdentity"/> against the household's own libraries
/// (CWA, Audiobookshelf) first, and only when neither holds it fans out across
/// the direct-acquisition and enabled external providers. Calls within each
/// step run in parallel for both media types, unlike
/// <see cref="WorkFulfillmentOptionsService"/>'s sequential fan-out, since this
/// drives an interactive search results page.
/// The browser performs this enrichment after it has rendered catalog results
/// and cancels it when that search is superseded. A source is therefore
/// allowed to complete on the caller's lifetime rather than an arbitrary
/// server-side deadline that could turn a slow valid result into a false
/// absence.
/// </summary>
/// <remarks>
/// Each parallel branch resolves its provider fresh from its own
/// <see cref="IServiceScopeFactory"/> scope rather than reusing the providers
/// injected into this class: EF Core's <c>DbContext</c> is request-scoped and
/// not safe for concurrent use, so running every provider's own settings-
/// store read against the same instance (as <c>Task.WhenAll</c> over the
/// injected providers directly would) throws
/// <see cref="InvalidOperationException"/> the moment two of them overlap.
/// A fresh scope per branch gives each its own <c>DbContext</c> instead.
/// </remarks>
public sealed class CandidateAvailabilityService(
    IEnumerable<IOwnedLibraryProvider> ownedLibraryProviders,
    IEnumerable<IDirectAcquisitionProvider> directAcquisitionProviders,
    IServiceScopeFactory scopeFactory) : ICandidateAvailabilityService
{
    private static readonly RequestMediaType[] MediaTypes = [RequestMediaType.Ebook, RequestMediaType.Audiobook];

    public async Task<CandidateAvailabilityResult> GetAvailabilityAsync(
        BookIdentity identity, CancellationToken cancellationToken, AvailabilityScope scope = AvailabilityScope.LibraryFirst)
    {
        var options = new List<FulfillmentOption>();
        await foreach (var update in GetAvailabilityUpdatesAsync(identity, cancellationToken, scope))
        {
            options.AddRange(update.Options);
        }

        return new CandidateAvailabilityResult(
            options.Where(option => option.MediaType == RequestMediaType.Ebook).ToArray(),
            options.Where(option => option.MediaType == RequestMediaType.Audiobook).ToArray());
    }

    public async IAsyncEnumerable<CandidateAvailabilityUpdate> GetAvailabilityUpdatesAsync(
        BookIdentity identity,
        [EnumeratorCancellation] CancellationToken cancellationToken,
        AvailabilityScope scope = AvailabilityScope.LibraryFirst)
    {
        if (scope != AvailabilityScope.SourcesOnly)
        {
            var owned = false;
            await foreach (var update in ReadLibraryAsync(identity, cancellationToken))
            {
                owned = true;
                yield return update;
            }

            if (owned || scope == AvailabilityScope.LibraryOnly)
            {
                yield break;
            }
        }

        await foreach (var update in ReadSourcesAsync(identity, cancellationToken))
        {
            yield return update;
        }
    }

    private IAsyncEnumerable<CandidateAvailabilityUpdate> ReadLibraryAsync(
        BookIdentity identity, CancellationToken cancellationToken)
    {
        // Only the provider ids are captured from this request's own scope --
        // each task below re-resolves its provider inside a brand-new scope
        // rather than calling back into these instances directly.
        var ownedIds = ownedLibraryProviders.Select(provider => provider.Id).ToArray();

        return ReadAsync(writer => MediaTypes.SelectMany(mediaType => ownedIds.Select(id =>
            PublishAsync(SafeCallInScopeAsync(
                scope => scope.ServiceProvider.GetServices<IOwnedLibraryProvider>().First(provider => provider.Id == id),
                (provider, ct) => provider.FindOwnedMatchesAsync(identity, mediaType, ct),
                cancellationToken), writer, cancellationToken))), cancellationToken);
    }

    private IAsyncEnumerable<CandidateAvailabilityUpdate> ReadSourcesAsync(
        BookIdentity identity, CancellationToken cancellationToken)
    {
        var directIds = directAcquisitionProviders.Select(provider => provider.Id).ToArray();

        return ReadAsync(writer => MediaTypes.SelectMany(mediaType => directIds
            .Select(id => PublishAsync(SafeCallInScopeAsync(
                scope => scope.ServiceProvider.GetServices<IDirectAcquisitionProvider>().First(provider => provider.Id == id),
                (provider, ct) => provider.FindDirectAcquisitionsAsync(identity, mediaType, ct),
                cancellationToken), writer, cancellationToken))
            .Append(PublishExternalAsync(identity, mediaType, writer, cancellationToken))), cancellationToken);
    }

    private static async IAsyncEnumerable<CandidateAvailabilityUpdate> ReadAsync(
        Func<ChannelWriter<CandidateAvailabilityUpdate>, IEnumerable<Task>> start,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var updates = Channel.CreateUnbounded<CandidateAvailabilityUpdate>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        _ = CompleteAsync(start(updates.Writer).ToArray(), updates.Writer);
        await foreach (var update in updates.Reader.ReadAllAsync(cancellationToken))
        {
            yield return update;
        }
    }

    private static async Task PublishAsync(
        Task<IReadOnlyList<FulfillmentOption>> source,
        ChannelWriter<CandidateAvailabilityUpdate> writer,
        CancellationToken cancellationToken)
    {
        var options = await source;
        if (options.Count > 0)
        {
            await writer.WriteAsync(new CandidateAvailabilityUpdate(options), cancellationToken);
        }
    }

    private async Task PublishExternalAsync(
        BookIdentity identity,
        RequestMediaType mediaType,
        ChannelWriter<CandidateAvailabilityUpdate> writer,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var checker = scope.ServiceProvider.GetRequiredService<ExternalCandidateAvailabilityChecker>();
        await foreach (var options in checker.FindUpdatesAsync(identity, mediaType, cancellationToken))
        {
            await writer.WriteAsync(new CandidateAvailabilityUpdate(options), cancellationToken);
        }
    }

    private static async Task CompleteAsync(IReadOnlyList<Task> tasks, ChannelWriter<CandidateAvailabilityUpdate> writer)
    {
        try
        {
            await Task.WhenAll(tasks);
            writer.TryComplete();
        }
        catch (Exception exception)
        {
            writer.TryComplete(exception);
        }
    }

    /// <summary>
    /// Same "degrade one source to empty, never fail the whole check" posture
    /// <see cref="WorkFulfillmentOptionsService"/> uses. Interactive calls
    /// run until the browser/API caller cancels them, rather than inventing a
    /// false absence after a server-side deadline.
    /// </summary>
    private async Task<IReadOnlyList<FulfillmentOption>> SafeCallInScopeAsync<TService>(
        Func<IServiceScope, TService> resolve,
        Func<TService, CancellationToken, Task<IReadOnlyList<FulfillmentOption>>> call,
        CancellationToken cancellationToken)
        where TService : notnull
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var service = resolve(scope);
            return await call(service, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return [];
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A source-owned cancellation remains optional enrichment; a
            // caller-owned cancellation propagates so the browser can stop
            // work when its search has been superseded.
            return [];
        }
    }
}
