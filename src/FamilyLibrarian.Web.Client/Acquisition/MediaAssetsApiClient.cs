using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Security;
using FamilyLibrarian.Web.Client.Authentication;
using Microsoft.AspNetCore.Components.Forms;

namespace FamilyLibrarian.Web.Client.Acquisition;

/// <summary>
/// Typed client for the manual-import upload and the acquisition/security
/// review queue.
/// </summary>
public sealed class MediaAssetsApiClient(HttpClient httpClient, AntiforgeryTokenProvider antiforgery)
{
    /// <summary>The server enforces its own cap; this only avoids buffering an
    /// obviously oversized file into memory before the request is even sent.</summary>
    private const long MaxUploadSizeBytes = 500L * 1024 * 1024;

    public async Task<IReadOnlyList<MediaAssetAdminResponse>> GetRecentAsync(
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.GetFromJsonAsync<MediaAssetAdminListResponse>(
            $"api/v1/admin/media-assets/recent?limit={limit}", cancellationToken);
        return response?.Assets ?? [];
    }

    public async Task<IReadOnlyList<MediaAssetAdminResponse>> GetReviewFilesAsync(
        Guid requestId, CancellationToken cancellationToken = default) =>
        (await httpClient.GetFromJsonAsync<MediaAssetAdminListResponse>(
            $"api/v1/admin/media-assets?requestId={requestId}", cancellationToken))?.Assets ?? [];

    public async Task<ManualImportOutcome> ImportAsync(
        Guid requestId,
        Guid formatId,
        IBrowserFile file,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"api/v1/admin/requests/{requestId}/formats/{formatId}/manual-import");
        await antiforgery.AttachAsync(request, cancellationToken);

        using var content = new MultipartFormDataContent();
        using var fileContent = new StreamContent(file.OpenReadStream(MaxUploadSizeBytes, cancellationToken));
        content.Add(fileContent, "file", file.Name);
        request.Content = content;

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            var result = await response.Content.ReadFromJsonAsync<ManualImportResultResponse>(cancellationToken);
            return new ManualImportOutcome(true, result, null);
        }

        var (error, requiresConfirmation, _, _, _) = await ReadImportErrorAsync(response, cancellationToken);
        return new ManualImportOutcome(false, null, error, requiresConfirmation);
    }

    public async Task<ManualImportOutcome> AcquireDirectAsync(
        Guid requestId,
        Guid formatId,
        string providerId,
        string providerResultId,
        bool confirmLowConfidenceMatch = false,
        bool acknowledgeCompetingDownload = false,
        bool supervisedSearch = false,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"api/v1/admin/requests/{requestId}/formats/{formatId}/direct-acquisitions/" +
            $"{Uri.EscapeDataString(providerId)}/{Uri.EscapeDataString(providerResultId)}" +
            $"?confirmLowConfidenceMatch={confirmLowConfidenceMatch}" +
            $"&acknowledgeCompetingDownload={acknowledgeCompetingDownload}" +
            $"&supervisedSearch={supervisedSearch}");
        await antiforgery.AttachAsync(request, cancellationToken);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        // A protocol-v2 provider can answer 202 Accepted
        // when it has only durably submitted a job, not delivered bytes --
        // that must not be reported to the librarian as "fetched" the same
        // way a 200 OK immediate copy is (see AdminRequestEndpoints.ToManualImportResult).
        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            var accepted = await response.Content.ReadFromJsonAsync<ManualAcquisitionInProgressResponse>(cancellationToken);
            return new ManualImportOutcome(true, null, null, AcquisitionInProgress: true, ProviderAcquisitionJobId: accepted?.ProviderAcquisitionJobId);
        }

        if (response.IsSuccessStatusCode)
        {
            var result = await response.Content.ReadFromJsonAsync<ManualImportResultResponse>(cancellationToken);
            return new ManualImportOutcome(true, result, null);
        }

        var (error, requiresConfirmation, requiresCompetingAcknowledgement, searchAgain, blockingJobId) =
            await ReadImportErrorAsync(response, cancellationToken);
        return new ManualImportOutcome(
            false, null, error, requiresConfirmation,
            RequiresCompetingAcknowledgement: requiresCompetingAcknowledgement,
            SearchAgain: searchAgain, BlockingJobId: blockingJobId);
    }

    public Task<MediaAssetActionOutcome> EvaluateAsync(Guid assetId, CancellationToken cancellationToken = default) =>
        SendActionAsync($"api/v1/admin/media-assets/{assetId}/evaluate", reason: null, cancellationToken);

    public Task<MediaAssetActionOutcome> RetryIdentityAsync(Guid assetId, CancellationToken cancellationToken = default) =>
        SendActionAsync($"api/v1/admin/media-assets/{assetId}/retry-identity", reason: null, cancellationToken);

    public Task<MediaAssetActionOutcome> OverrideIdentityAsync(Guid assetId, string reason, CancellationToken cancellationToken = default) =>
        SendActionAsync($"api/v1/admin/media-assets/{assetId}/override-identity", reason, cancellationToken);

    public Task<MediaAssetActionOutcome> ApproveAsync(Guid assetId, CancellationToken cancellationToken = default) =>
        SendActionAsync($"api/v1/admin/media-assets/{assetId}/approve", reason: null, cancellationToken);

    public Task<MediaAssetActionOutcome> RejectAsync(Guid assetId, CancellationToken cancellationToken = default) =>
        SendActionAsync($"api/v1/admin/media-assets/{assetId}/reject", reason: null, cancellationToken);

    public Task<MediaAssetActionOutcome> DiscardAsync(Guid assetId, CancellationToken cancellationToken = default) =>
        SendActionAsync($"api/v1/admin/media-assets/{assetId}", HttpMethod.Delete, reason: null, cancellationToken);

    private async Task<MediaAssetActionOutcome> SendActionAsync(
        string path,
        string? reason,
        CancellationToken cancellationToken)
        => await SendActionAsync(path, HttpMethod.Post, reason, cancellationToken);

    private async Task<MediaAssetActionOutcome> SendActionAsync(
        string path,
        HttpMethod method,
        string? reason,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (method != HttpMethod.Delete)
        {
            request.Content = JsonContent.Create(new ApprovalDecisionRequest(reason));
        }
        await antiforgery.AttachAsync(request, cancellationToken);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return new MediaAssetActionOutcome(true, null);
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new MediaAssetActionOutcome(false, "That file no longer exists.");
        }

        var problem = await TryReadValidationProblemAsync(response, cancellationToken);
        return new MediaAssetActionOutcome(
            false, problem ?? "That action could not be completed. Please try again.");
    }

    private static async Task<(string Error, bool RequiresConfirmation, bool RequiresCompetingAcknowledgement,
        bool SearchAgain, Guid? BlockingJobId)>
        ReadImportErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var conflict = await TryReadAsync<ConflictPayload>(response, cancellationToken);
            return (conflict?.Message ?? "A file already exists for this format.",
                conflict?.RequiresConfirmation ?? false, conflict?.RequiresCompetingAcknowledgement ?? false,
                conflict?.SearchAgain ?? false, conflict?.BlockingJobId);
        }

        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            var problem = await TryReadAsync<ProblemPayload>(response, cancellationToken);
            return (problem?.Detail
                ?? "The security scanner is unavailable, so no file can be accepted right now.", false, false, false, null);
        }

        var validation = await TryReadValidationProblemAsync(response, cancellationToken);
        return (validation ?? "That file could not be imported. Please try again.", false, false, false, null);
    }

    private static async Task<string?> TryReadValidationProblemAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var payload = await TryReadAsync<ValidationProblemPayload>(response, cancellationToken);
        return payload?.Errors?.Values.SelectMany(messages => messages).FirstOrDefault();
    }

    private static async Task<TPayload?> TryReadAsync<TPayload>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
        where TPayload : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<TPayload>(cancellationToken);
        }
        catch (Exception exception) when (exception is NotSupportedException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private sealed record ValidationProblemPayload(Dictionary<string, string[]>? Errors);

    private sealed record ConflictPayload(
        string? Message, bool RequiresConfirmation = false, bool RequiresCompetingAcknowledgement = false,
        bool SearchAgain = false, Guid? BlockingJobId = null);

    private sealed record ProblemPayload(string? Detail);
}

public sealed record ManualImportOutcome(
    bool Succeeded,
    ManualImportResultResponse? Result,
    string? Error,
    bool RequiresConfirmation = false,
    bool AcquisitionInProgress = false,
    Guid? ProviderAcquisitionJobId = null,
    bool RequiresCompetingAcknowledgement = false,
    bool SearchAgain = false,
    Guid? BlockingJobId = null);

public sealed record MediaAssetActionOutcome(bool Succeeded, string? Error);
