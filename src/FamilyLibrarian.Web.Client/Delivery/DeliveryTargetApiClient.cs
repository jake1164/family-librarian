using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Delivery;
using FamilyLibrarian.Web.Client.Authentication;

namespace FamilyLibrarian.Web.Client.Delivery;

/// <summary>Typed client for the current user's Kindle delivery settings.</summary>
public sealed class DeliveryTargetApiClient(HttpClient httpClient, AntiforgeryTokenProvider antiforgery)
{
    public async Task<IReadOnlyList<PersonalDeliveryAttemptResponse>> ListMyAttemptsAsync(CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<PersonalDeliveryAttemptResponse[]>("api/v1/me/delivery/kindle/attempts", cancellationToken) ?? [];

    public async Task<PersonalDeliveryAttemptResponse?> GetMyAttemptAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync($"api/v1/me/delivery/kindle/attempts/{id}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PersonalDeliveryAttemptResponse>(cancellationToken);
    }

    public async Task<bool> IsKindleDeliveryAvailableAsync(CancellationToken cancellationToken = default) =>
        (await httpClient.GetFromJsonAsync<KindleDeliveryAvailabilityResponse>(
            "api/v1/me/delivery/kindle/availability", cancellationToken))?.IsAvailable ?? false;

    public async Task<IReadOnlyList<DeliveryTargetResponse>> ListMyKindlesAsync(
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<DeliveryTargetResponse[]>("api/v1/me/delivery/kindle", cancellationToken) ?? [];

    public Task<SetKindleTargetOutcome> AddKindleAsync(
        string? name, string address, bool sendByDefault, CancellationToken cancellationToken = default) =>
        SendKindleAsync(HttpMethod.Post, "api/v1/me/delivery/kindle",
            new AddKindleRequest(name, address, sendByDefault), cancellationToken);

    public Task<SetKindleTargetOutcome> UpdateKindleAsync(
        Guid targetId, string? name, string address, uint expectedVersion,
        CancellationToken cancellationToken = default) =>
        SendKindleAsync(HttpMethod.Put, $"api/v1/me/delivery/kindle/{targetId}",
            new UpdateKindleRequest(name, address, expectedVersion), cancellationToken);

    public Task<SetKindleTargetOutcome> SetKindleEnabledAsync(
        Guid targetId, bool enabled, uint expectedVersion, CancellationToken cancellationToken = default) =>
        SendKindleAsync(HttpMethod.Put, $"api/v1/me/delivery/kindle/{targetId}/enabled",
            new SetKindleEnabledRequest(enabled, expectedVersion), cancellationToken);

    public Task<SetKindleTargetOutcome> SetKindleSendByDefaultAsync(
        Guid targetId, bool sendByDefault, uint expectedVersion, CancellationToken cancellationToken = default) =>
        SendKindleAsync(HttpMethod.Put, $"api/v1/me/delivery/kindle/{targetId}/default",
            new SetKindleSendByDefaultRequest(sendByDefault, expectedVersion), cancellationToken);

    public async Task<SetKindleTargetOutcome> DeleteKindleAsync(
        Guid targetId, uint expectedVersion, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Delete, $"api/v1/me/delivery/kindle/{targetId}?expectedVersion={expectedVersion}",
            new { }, cancellationToken);

        return response.IsSuccessStatusCode
            ? new SetKindleTargetOutcome(true, null, null)
            : new SetKindleTargetOutcome(false, null, await ReadErrorAsync(response, cancellationToken));
    }

    private async Task<SetKindleTargetOutcome> SendKindleAsync<TPayload>(
        HttpMethod method, string path, TPayload payload, CancellationToken cancellationToken)
        where TPayload : class
    {
        using var response = await SendAsync(method, path, payload, cancellationToken);

        return response.IsSuccessStatusCode
            ? new SetKindleTargetOutcome(
                true,
                await response.Content.ReadFromJsonAsync<DeliveryTargetResponse>(cancellationToken),
                null)
            : new SetKindleTargetOutcome(false, null, await ReadErrorAsync(response, cancellationToken));
    }

    public async Task<TestKindleDeliveryResponse?> TestKindleDeliveryAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/me/delivery/kindle/test");
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<TestKindleDeliveryResponse>(cancellationToken)
            : null;
    }

    public async Task<SendExistingBookResponse?> SendExistingBookAsync(
        Guid workId,
        bool confirmLowConfidenceMatch = false,
        IReadOnlyList<Guid>? deliveryTargetIds = null,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Post,
            "api/v1/me/delivery/kindle/send-existing",
            new SendExistingBookRequest(workId, confirmLowConfidenceMatch, deliveryTargetIds),
            cancellationToken);

        // Success, a "not owned"/"not configured" 404, and a "low-confidence
        // match" 409 all carry a body with the message to show the user --
        // only 401 (no session) has none.
        return response.StatusCode == HttpStatusCode.Unauthorized
            ? null
            : await response.Content.ReadFromJsonAsync<SendExistingBookResponse>(cancellationToken);
    }

    public async Task<bool> RetryDeliveryAsync(Guid attemptId, bool confirmPossibleDuplicate = false,
        CancellationToken cancellationToken = default) =>
        await PostAttemptActionAsync(attemptId, confirmPossibleDuplicate ? "retry?confirmPossibleDuplicate=true" : "retry", cancellationToken);

    /// <summary>KINDLE-7: the user confirms a submitted delivery arrived on their Kindle.</summary>
    public async Task<bool> ConfirmDeliveryReceivedAsync(
        Guid attemptId, CancellationToken cancellationToken = default) =>
        await PostAttemptActionAsync(attemptId, "confirm-received", cancellationToken);

    /// <summary>KINDLE-7: the user reports a submitted delivery never arrived.</summary>
    public async Task<bool> ReportDeliveryMissingAsync(
        Guid attemptId, CancellationToken cancellationToken = default) =>
        await PostAttemptActionAsync(attemptId, "report-missing", cancellationToken);

    private async Task<bool> PostAttemptActionAsync(
        Guid attemptId, string action, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"api/v1/me/delivery/kindle/attempts/{attemptId}/{action}");
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    private async Task<HttpResponseMessage> SendAsync<TPayload>(
        HttpMethod method,
        string path,
        TPayload payload,
        CancellationToken cancellationToken)
        where TPayload : class
    {
        var response = await SendOnceAsync(method, path, payload, cancellationToken);

        // A token that outlived its identity cookie reads as a bad request. Retry
        // once with a fresh one before showing the user an error they cannot act on.
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            antiforgery.Invalidate();
            var retry = await SendOnceAsync(method, path, payload, cancellationToken);
            if (retry.IsSuccessStatusCode)
            {
                response.Dispose();
                return retry;
            }

            retry.Dispose();
        }

        return response;
    }

    private async Task<HttpResponseMessage> SendOnceAsync<TPayload>(
        HttpMethod method,
        string path,
        TPayload payload,
        CancellationToken cancellationToken)
        where TPayload : class
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(payload)
        };

        await antiforgery.AttachAsync(request, cancellationToken);
        return await httpClient.SendAsync(request, cancellationToken);
    }

    private static async Task<string> ReadErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return "That Kindle is no longer saved. Reload and try again.";
        }

        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            return "This has changed since you loaded it. Reload and try again.";
        }

        try
        {
            var problem = await response.Content.ReadFromJsonAsync<ValidationProblemPayload>(
                cancellationToken);
            var message = problem?.Errors?.Values
                .SelectMany(messages => messages)
                .FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(message))
            {
                return message;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or NotSupportedException
            or System.Text.Json.JsonException)
        {
            // Fall through to the generic message below.
        }

        return "That change could not be saved. Please try again.";
    }

    private sealed record ValidationProblemPayload(Dictionary<string, string[]>? Errors);
}

public sealed record SetKindleTargetOutcome(bool Succeeded, DeliveryTargetResponse? Target, string? Error);
