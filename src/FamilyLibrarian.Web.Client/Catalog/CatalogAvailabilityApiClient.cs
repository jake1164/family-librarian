using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Web.Client.Authentication;

namespace FamilyLibrarian.Web.Client.Catalog;

/// <summary>
/// Loads optional source availability after catalog metadata is already visible.
/// Its HTTP client has no independent deadline: cancellation comes from the
/// current browser search or navigation instead.
/// </summary>
public sealed class CatalogAvailabilityApiClient(HttpClient httpClient, AntiforgeryTokenProvider antiforgery)
{
    public Task<CandidateAvailabilityResponse> GetAvailabilityAsync(
        CatalogBookCandidateResponse candidate,
        bool libraryAlreadyChecked,
        CancellationToken cancellationToken = default) =>
        PostAsync(CreateRequest(candidate, "api/v1/catalog/availability", libraryAlreadyChecked), cancellationToken);

    /// <summary>Only what the household's own libraries already hold, so it answers without waiting on any source.</summary>
    public Task<CandidateAvailabilityResponse> GetLibraryCopiesAsync(
        CatalogBookCandidateResponse candidate,
        CancellationToken cancellationToken = default) =>
        PostAsync(CreateRequest(candidate, "api/v1/catalog/availability/library"), cancellationToken);

    /// <summary>
    /// What every source offers for a Work. It waits for slow sources, which can take longer than the browser's
    /// default request timeout.
    /// </summary>
    public async Task<WorkFulfillmentOptionsResponse> GetFulfillmentOptionsAsync(
        Guid workId,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.GetFromJsonAsync<WorkFulfillmentOptionsResponse>(
            $"api/v1/catalog/works/{workId}/fulfillment-options",
            cancellationToken);

        return response ?? new WorkFulfillmentOptionsResponse([], []);
    }

    private async Task<CandidateAvailabilityResponse> PostAsync(
        HttpRequestMessage message,
        CancellationToken cancellationToken)
    {
        using var request = message;
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CandidateAvailabilityResponse>(cancellationToken)
            ?? new CandidateAvailabilityResponse([], []);
    }

    /// <summary>
    /// Checks a raw search candidate against configured availability sources,
    /// without resolving it into a Work first.
    /// </summary>
    public async Task<CandidateAvailabilityRunStartedResponse> StartAsync(
        CatalogBookCandidateResponse candidate,
        bool libraryAlreadyChecked,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(candidate, "api/v1/catalog/availability/runs", libraryAlreadyChecked);
        await antiforgery.AttachAsync(request, cancellationToken);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CandidateAvailabilityRunStartedResponse>(cancellationToken)
            ?? throw new HttpRequestException("The catalog did not return an availability run.");
    }

    private static HttpRequestMessage CreateRequest(
        CatalogBookCandidateResponse candidate, string uri, bool libraryAlreadyChecked = false)
    {
        var isbn13s = candidate.Editions
            .Select(edition => edition.Isbn13)
            .Where(isbn13 => !string.IsNullOrWhiteSpace(isbn13))
            .Distinct()
            .ToArray();
        return new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = JsonContent.Create(new CandidateAvailabilityRequest(
                candidate.Title, candidate.Authors, isbn13s!, libraryAlreadyChecked))
        };
    }

    public async Task<CandidateAvailabilityRunResponse> GetAsync(Guid runId, CancellationToken cancellationToken)
    {
        var response = await httpClient.GetFromJsonAsync<CandidateAvailabilityRunResponse>(
            $"api/v1/catalog/availability/runs/{runId}", cancellationToken);
        return response ?? throw new HttpRequestException("The catalog did not return availability progress.");
    }

    public async Task CancelAsync(Guid runId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"api/v1/catalog/availability/runs/{runId}");
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
