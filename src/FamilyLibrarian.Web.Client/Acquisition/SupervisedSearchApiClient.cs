using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Web.Client.Authentication;

namespace FamilyLibrarian.Web.Client.Acquisition;

/// <summary>Typed client for an administrator's view of a request's supervised searches.</summary>
public sealed class SupervisedSearchApiClient(HttpClient httpClient, AntiforgeryTokenProvider antiforgery)
{
    public async Task<SupervisedSearchResponse?> GetAsync(Guid requestId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<SupervisedSearchResponse>(
            $"api/v1/admin/requests/{requestId}/supervised-searches", cancellationToken);

    public Task<SupervisedSearchOutcome> SearchNowAsync(
        Guid requestId, Guid formatId, CancellationToken cancellationToken = default) =>
        PostAsync($"api/v1/admin/requests/{requestId}/formats/{formatId}/supervised-searches", cancellationToken);

    /// <summary>Tells the server not to wait for the restricted copies, so an ordinary copy may download.</summary>
    public Task<SupervisedSearchOutcome> ReleaseHoldAsync(
        Guid requestId, Guid formatId, CancellationToken cancellationToken = default) =>
        PostAsync($"api/v1/admin/requests/{requestId}/formats/{formatId}/supervised-searches/release", cancellationToken);

    private async Task<SupervisedSearchOutcome> PostAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        await antiforgery.AttachAsync(request, cancellationToken);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return new SupervisedSearchOutcome(
                await response.Content.ReadFromJsonAsync<SupervisedSearchResponse>(cancellationToken), null);
        }

        var message = response.StatusCode == HttpStatusCode.Conflict
            ? (await response.Content.ReadFromJsonAsync<Refusal>(cancellationToken))?.Message
            : null;
        return new SupervisedSearchOutcome(null, message ?? "The search could not be run. Please try again.");
    }

    private sealed record Refusal(string? Message);
}

public sealed record SupervisedSearchOutcome(SupervisedSearchResponse? Response, string? Error);
