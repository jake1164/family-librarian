using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Web.Client.Authentication;

namespace FamilyLibrarian.Web.Client.Acquisition;

/// <summary>
/// Typed client for an administrator approving a provider's copy. Only a person's own click reaches it; nothing in the
/// application calls it by itself.
/// </summary>
public sealed class ProviderApprovalApiClient(HttpClient httpClient, AntiforgeryTokenProvider antiforgery)
{
    private const string BasePath = "api/v1/admin/requests";

    public async Task<ProviderApprovalsResponse?> GetAsync(Guid requestId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<ProviderApprovalsResponse>($"{BasePath}/{requestId}/approvals", cancellationToken);

    /// <summary>Information beside a waiting copy. Null when it could not be read here; approval does not depend on it.</summary>
    public async Task<ProviderCopyAccountResponse?> GetAccountAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await httpClient.GetFromJsonAsync<ProviderCopyAccountResponse>(
                $"{BasePath}/provider-interactions/{jobId}/account", cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or NotSupportedException
            or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public Task<ProviderApprovalOutcome> ApproveAsync(
        Guid jobId, ApproveProviderCopyRequest choice, CancellationToken cancellationToken = default) =>
        SendAsync(jobId, "approve", JsonContent.Create(choice), cancellationToken);

    public Task<ProviderApprovalOutcome> CheckAsync(Guid jobId, CancellationToken cancellationToken = default) =>
        SendAsync(jobId, "check", null, cancellationToken);

    public async Task<bool> ReconcileAsync(Guid requestId, Guid jobId, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BasePath}/{requestId}/approvals/{jobId}/reconcile");
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        return response.StatusCode == HttpStatusCode.Accepted;
    }

    private async Task<ProviderApprovalOutcome> SendAsync(
        Guid jobId, string action, HttpContent? content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BasePath}/provider-interactions/{jobId}/{action}")
        {
            Content = content
        };
        await antiforgery.AttachAsync(request, cancellationToken);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new ProviderApprovalOutcome(null, "That request is no longer waiting for approval.");
        }

        try
        {
            if (await response.Content.ReadFromJsonAsync<ProviderApprovalCommandResponse>(cancellationToken) is { } body)
            {
                return new ProviderApprovalOutcome(body, null);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or NotSupportedException
            or System.Text.Json.JsonException)
        {
            // Not an answer from this application: fall through to the generic message.
        }

        return new ProviderApprovalOutcome(null, "That could not be done. Please reload and try again.");
    }
}

/// <summary><see cref="Command"/> is null when there was no usable answer, and <see cref="Error"/> says so.</summary>
public sealed record ProviderApprovalOutcome(ProviderApprovalCommandResponse? Command, string? Error);
