using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Web.Client.Authentication;

namespace FamilyLibrarian.Web.Client.Catalog;

public sealed class CatalogApiClient(HttpClient httpClient, AntiforgeryTokenProvider antiforgery)
{
    public async Task<CatalogSearchResponse> SearchAsync(
        string searchText,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.GetFromJsonAsync<CatalogSearchResponse>(
            $"api/v1/catalog/search?q={Uri.EscapeDataString(searchText)}&page={page}",
            cancellationToken);

        return response ?? new CatalogSearchResponse([], []);
    }

    public async Task<CatalogSearchRunStartedResponse> StartSearchAsync(string searchText, int page, Guid? previousRunId = null, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/catalog/search/runs")
        { Content = JsonContent.Create(new CatalogSearchRequest(searchText, page, previousRunId)) };
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CatalogSearchRunStartedResponse>(cancellationToken)
            ?? throw new HttpRequestException("The catalog did not start a search.");
    }

    public async Task<CatalogSearchRunResponse> GetSearchRunAsync(Guid runId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<CatalogSearchRunResponse>($"api/v1/catalog/search/runs/{runId}", cancellationToken)
        ?? throw new HttpRequestException("The catalog search returned no status.");

    public async Task CancelSearchRunAsync(Guid runId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"api/v1/catalog/search/runs/{runId}");
        await antiforgery.AttachAsync(request, CancellationToken.None);
        using var response = await httpClient.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    public Task<CatalogBookCandidateResponse?> GetCandidateAsync(
        string providerId,
        string externalId,
        CancellationToken cancellationToken = default) =>
        httpClient.GetFromJsonAsync<CatalogBookCandidateResponse>(
            $"api/v1/catalog/candidates/{Uri.EscapeDataString(providerId)}/{Uri.EscapeDataString(externalId)}",
            cancellationToken);

    /// <summary>Administrator correction of a saved book's title. False when the server refused it.</summary>
    public async Task<bool> RenameWorkAsync(Guid workId, string title, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"api/v1/admin/catalog/works/{workId}/title")
        { Content = JsonContent.Create(new RenameWorkRequest(title)) };
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Turns a provider candidate into a canonical catalog Work.
    /// </summary>
    /// <remarks>
    /// This writes to the catalog, so it carries an anti-forgery token like every
    /// other state-changing call.
    /// </remarks>
    public async Task<CatalogWorkResponse> ResolveCandidateAsync(
        string providerId,
        string externalId,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"api/v1/catalog/candidates/{Uri.EscapeDataString(providerId)}/{Uri.EscapeDataString(externalId)}/resolve");
        await antiforgery.AttachAsync(request, cancellationToken);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CatalogWorkResponse>(cancellationToken)
            ?? throw new HttpRequestException("The catalog did not return a resolved Work.");
    }

    public Task<CatalogWorkResponse?> GetWorkAsync(
        Guid workId,
        CancellationToken cancellationToken = default) =>
        httpClient.GetFromJsonAsync<CatalogWorkResponse>(
            $"api/v1/catalog/works/{workId}",
            cancellationToken);

    public async Task<RequestFormatsResponse?> GetRequestFormatsAsync(
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RequestFormatsResponse>(
            "api/v1/catalog/request-formats",
            cancellationToken);

    public async Task<WorkFulfillmentOptionsResponse> GetFulfillmentOptionsAsync(
        Guid workId,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.GetFromJsonAsync<WorkFulfillmentOptionsResponse>(
            $"api/v1/catalog/works/{workId}/fulfillment-options",
            cancellationToken);

        return response ?? new WorkFulfillmentOptionsResponse([], []);
    }

    public async Task<CandidateAvailabilityResponse> GetLibraryCopiesAsync(
        Guid workId,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.GetFromJsonAsync<CandidateAvailabilityResponse>(
            $"api/v1/catalog/works/{workId}/library-copies",
            cancellationToken);

        return response ?? new CandidateAvailabilityResponse([], []);
    }

    public async Task<ExternalLibraryLinksResponse> GetExternalLibraryLinksAsync(
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.GetFromJsonAsync<ExternalLibraryLinksResponse>(
            "api/v1/catalog/external-library-links",
            cancellationToken);

        return response ?? new ExternalLibraryLinksResponse(null, null);
    }
}
