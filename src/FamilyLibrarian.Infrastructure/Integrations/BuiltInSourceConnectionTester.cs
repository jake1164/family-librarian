using System.Text.Json;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Infrastructure.LibriVox;
using FamilyLibrarian.Infrastructure.Providers;

namespace FamilyLibrarian.Infrastructure.Integrations;

/// <summary>Health checks for the built-in acquisition sources. Neither downloads a book.</summary>
public sealed class BuiltInSourceConnectionTester(IGutenbergCatalog gutenberg, LibriVoxApiClient libriVox)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public async Task<MetadataProviderTestOutcome> TestAsync(string providerId, CancellationToken cancellationToken)
    {
        if (string.Equals(providerId, ProviderRegistry.GutenbergProviderId, StringComparison.OrdinalIgnoreCase))
        {
            return await TestGutenbergAsync(cancellationToken);
        }

        return string.Equals(providerId, ProviderRegistry.LibriVoxProviderId, StringComparison.OrdinalIgnoreCase)
            ? await TestLibriVoxAsync(cancellationToken)
            : new MetadataProviderTestOutcome(false, "That source has no health check.");
    }

    // Searches use the local catalogue, so that is what is checked. A mirror is only contacted to fetch a book.
    private async Task<MetadataProviderTestOutcome> TestGutenbergAsync(CancellationToken cancellationToken)
    {
        var status = await gutenberg.GetStatusAsync(cancellationToken);
        return status.IsReady
            ? new MetadataProviderTestOutcome(true,
                $"The local catalogue is searchable ({status.BookCount:N0} books). Download mirrors are contacted only to fetch a book.")
            : new MetadataProviderTestOutcome(false, "The local catalogue is not downloaded yet, so this source cannot be searched.");
    }

    private async Task<MetadataProviderTestOutcome> TestLibriVoxAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            await libriVox.ProbeAsync(timeout.Token);
            return new MetadataProviderTestOutcome(true, "Connected. The LibriVox catalog answered.");
        }
        catch (HttpRequestException exception)
        {
            return new MetadataProviderTestOutcome(false, exception.StatusCode is null
                ? "Could not reach LibriVox."
                : $"LibriVox rejected the request ({(int)exception.StatusCode}).");
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            return new MetadataProviderTestOutcome(false, "LibriVox returned an unreadable response.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new MetadataProviderTestOutcome(false, "LibriVox did not answer in time.");
        }
    }
}
