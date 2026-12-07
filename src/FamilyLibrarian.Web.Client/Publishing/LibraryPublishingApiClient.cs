using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Publishing;
using FamilyLibrarian.Web.Client.Authentication;

namespace FamilyLibrarian.Web.Client.Publishing;

/// <summary>Typed client for the admin Library Publishing queue.</summary>
public sealed class LibraryPublishingApiClient(HttpClient httpClient, AntiforgeryTokenProvider antiforgery)
{
    public async Task<PublishingQueueResponse> GetQueueAsync(CancellationToken cancellationToken = default)
    {
        var response = await httpClient.GetFromJsonAsync<PublishingQueueResponse>(
            "api/v1/admin/publishing/queue", cancellationToken);
        return response ?? new PublishingQueueResponse([], [], []);
    }

    /// <summary>
    /// One page of the finished publishing records. Blank filters mean "any"; the host counts, filters and pages in the
    /// database and returns the last page when the requested one is past the end.
    /// </summary>
    public async Task<PublishingHistoryResponse> GetHistoryAsync(
        string destination, string status, string title, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrWhiteSpace(destination)) query.Add($"destination={Uri.EscapeDataString(destination)}");
        if (!string.IsNullOrWhiteSpace(status)) query.Add($"status={Uri.EscapeDataString(status)}");
        if (!string.IsNullOrWhiteSpace(title)) query.Add($"title={Uri.EscapeDataString(title)}");
        var response = await httpClient.GetFromJsonAsync<PublishingHistoryResponse>(
            $"api/v1/admin/publishing/history?{string.Join('&', query)}", cancellationToken);
        return response ?? new PublishingHistoryResponse([], 0, 1, pageSize);
    }

    public Task<bool> RecheckLibraryImportAsync(Guid id, CancellationToken cancellationToken = default) =>
        PostAsync($"api/v1/admin/publishing/library-imports/{id}/recheck", cancellationToken);

    /// <summary>Retry publishing a failed delivery, or Recheck one awaiting the library or held for review.</summary>
    public Task<bool> RecheckDeliveryAsync(
        Guid id, bool confirmPossibleDuplicate = false, CancellationToken cancellationToken = default) =>
        PostAsync(
            $"api/v1/admin/publishing/deliveries/{id}/recheck?confirmPossibleDuplicate={confirmPossibleDuplicate.ToString().ToLowerInvariant()}",
            cancellationToken);

    public async Task<string?> LinkExistingDeliveryAsync(Guid id, string itemId, bool confirmed, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/v1/admin/publishing/deliveries/{id:D}/link-existing")
        {
            Content = JsonContent.Create(new LinkAudiobookshelfItemRequest(itemId, confirmed))
        };
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode) return null;
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<RecoveryProblem>(cancellationToken);
            return problem?.Detail ?? "That Audiobookshelf item could not be linked.";
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException)
        {
            return "That Audiobookshelf item could not be linked.";
        }
    }

    private sealed record RecoveryProblem(string? Detail);

    public Task<bool> RetryDeliveryAttemptAsync(Guid id, bool confirmPossibleDuplicate = false,
        CancellationToken cancellationToken = default) =>
        PostAsync($"api/v1/admin/publishing/delivery-attempts/{id}/retry?confirmPossibleDuplicate={confirmPossibleDuplicate}", cancellationToken);

    /// <summary>Shared by every fire-and-check-success admin action on this queue (recheck, retry).</summary>
    private async Task<bool> PostAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode;
    }
}
