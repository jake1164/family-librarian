using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Web.Client.Authentication;

namespace FamilyLibrarian.Web.Client.Requests;

/// <summary>Typed client for the administrator's request-review queue.</summary>
public sealed class AdminRequestsApiClient(HttpClient httpClient, AntiforgeryTokenProvider antiforgery)
{
    public async Task<IReadOnlyList<AdminActiveAcquisitionResponse>> GetActiveAcquisitionsAsync(
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<AdminActiveAcquisitionResponse[]>(
            "api/v1/admin/requests/active-acquisitions", cancellationToken) ?? [];

    public async Task<AdminRequestAttentionResponse> GetAttentionAsync(
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<AdminRequestAttentionResponse>(
            "api/v1/admin/requests/attention", cancellationToken)
        ?? new AdminRequestAttentionResponse(new AdminAttentionCountsResponse(0, 0, 0, 0, 0), [], []);

    /// <summary>This request's own waiting provider interaction, or null if none is waiting.</summary>
    public Task<ProviderInteractionResponse?> GetProviderInteractionAsync(
        Guid requestId,
        CancellationToken cancellationToken = default) =>
        httpClient.GetFromJsonAsync<ProviderInteractionResponse>(
            $"api/v1/admin/requests/{requestId}/provider-interaction", cancellationToken);

    /// <param name="attention">
    /// <c>any</c> or one Needs attention reason (<c>Approval</c>, <c>MatchReview</c>, <c>PublishingFailure</c>,
    /// <c>ReadinessAction</c>); the server filters so the list always agrees with the counts.
    /// </param>
    public async Task<IReadOnlyList<AdminBookRequestResponse>> GetQueueAsync(
        string? status,
        string? attention = null,
        CancellationToken cancellationToken = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(status))
        {
            query.Add($"status={Uri.EscapeDataString(status)}");
        }

        if (!string.IsNullOrWhiteSpace(attention))
        {
            query.Add($"attention={Uri.EscapeDataString(attention)}");
        }

        var path = query.Count == 0 ? "api/v1/admin/requests/" : $"api/v1/admin/requests/?{string.Join('&', query)}";
        var response = await httpClient.GetFromJsonAsync<AdminBookRequestListResponse>(path, cancellationToken);
        return response?.Requests ?? [];
    }

    public Task<AdminBookRequestResponse?> GetAsync(
        Guid requestId,
        CancellationToken cancellationToken = default) =>
        httpClient.GetFromJsonAsync<AdminBookRequestResponse>(
            $"api/v1/admin/requests/{requestId}", cancellationToken);

    /// <summary>
    /// The latest outcome per source, format and search mode, and one page of the grouped history. Blank filters mean
    /// "any"; the host filters, groups and pages, and returns the last page when the requested one is past the end.
    /// </summary>
    public async Task<ProviderActivityResponse> GetProviderActivityAsync(
        Guid requestId, string provider, string format, string outcome, int page, int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrWhiteSpace(provider)) query.Add($"provider={Uri.EscapeDataString(provider)}");
        if (!string.IsNullOrWhiteSpace(format)) query.Add($"format={Uri.EscapeDataString(format)}");
        if (!string.IsNullOrWhiteSpace(outcome)) query.Add($"outcome={Uri.EscapeDataString(outcome)}");
        var response = await httpClient.GetFromJsonAsync<ProviderActivityResponse>(
            $"api/v1/admin/requests/{requestId}/provider-activity?{string.Join('&', query)}", cancellationToken);
        return response ?? new ProviderActivityResponse(
            [], new ProviderHistoryResponse([], 0, 0, 1, pageSize, new ProviderHistoryOptionsResponse([], [], [])));
    }

    /// <summary>
    /// One page, newest first, of a repeat group's recorded lookups. <paramref name="groupId"/> and <paramref name="lastEntryId"/>
    /// are the group's two end records as the history page returned them.
    /// </summary>
    public async Task<ProviderHistoryEntriesResponse> GetProviderActivityGroupEntriesAsync(
        Guid requestId, Guid groupId, Guid lastEntryId, int page, int pageSize,
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<ProviderHistoryEntriesResponse>(
            $"api/v1/admin/requests/{requestId}/provider-activity/groups/{groupId}/entries?through={lastEntryId}&page={page}&pageSize={pageSize}",
            cancellationToken) ?? new ProviderHistoryEntriesResponse([], 0, 1, pageSize);

    public async Task<IReadOnlyList<SearchVariantSummaryResponse>> GetSearchVariantsAsync(
        Guid requestId,
        CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<SearchVariantSummaryResponse[]>(
            $"api/v1/admin/requests/{requestId}/search-variants", cancellationToken) ?? [];

    /// <summary>
    /// ADMIN-DEBUG-1: asks one external provider right now and returns its
    /// raw results, outside that provider's own recheck schedule. Never
    /// acquires anything and writes nothing -- a librarian-facing debug tool.
    /// </summary>
    public async Task<ProviderDebugSearchOutcome> DebugSearchProviderAsync(
        Guid requestId,
        Guid formatId,
        string providerId,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(
            $"api/v1/admin/requests/{requestId}/formats/{formatId}/providers/{Uri.EscapeDataString(providerId)}/debug-search",
            cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            var candidates = await response.Content.ReadFromJsonAsync<AdminProviderDebugCandidateResponse[]>(
                cancellationToken);
            return new ProviderDebugSearchOutcome(true, candidates ?? [], null);
        }

        return new ProviderDebugSearchOutcome(
            false, [], await ReadDebugSearchErrorAsync(response, cancellationToken));
    }

    private static async Task<string> ReadDebugSearchErrorAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return "That request, format, or provider no longer exists.";
        }

        try
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsPayload>(cancellationToken);
            var message = problem?.Detail ??
                problem?.Errors?.Values.SelectMany(messages => messages).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(message))
            {
                return message;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or NotSupportedException
            or System.Text.Json.JsonException)
        {
            // The generic message below is safe when an intermediary returned a
            // response outside the application's problem-details shape.
        }

        return "That provider could not be searched right now. Please try again.";
    }

    private sealed record ProblemDetailsPayload(string? Detail, Dictionary<string, string[]>? Errors);

    public Task<AdminRequestActionOutcome> ChangeStatusAsync(
        Guid requestId,
        string status,
        string? reason,
        uint expectedVersion,
        CancellationToken cancellationToken = default) =>
        SendForOutcomeAsync(
            HttpMethod.Post,
            $"api/v1/admin/requests/{requestId}/transitions",
            new ChangeBookRequestStatusRequest(status, reason, expectedVersion),
            cancellationToken);

    /// <summary>
    /// Approves a wrong-copy report: the delivered copy is removed from the library and the book goes back in the queue. A refusal
    /// (the library will not confirm it can remove the copy) comes back with its reason, and nothing has changed.
    /// </summary>
    public async Task<AdminRequestActionOutcome> ApproveReplacementAsync(
        Guid requestId, bool removedByHand = false, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"api/v1/admin/requests/{requestId}/approve-replacement?removedByHand={removedByHand}");
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        return await ReadRemovalOutcomeAsync(response, cancellationToken);
    }

    /// <summary>Removes delivered formats of a request that were the wrong book and looks for them again.</summary>
    public async Task<AdminRequestActionOutcome> ReplaceCopyAsync(
        Guid requestId, IReadOnlyList<Guid> formatIds, bool removedByHand = false, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"api/v1/admin/requests/{requestId}/replace-copy?removedByHand={removedByHand}")
        {
            Content = JsonContent.Create(new ReplaceWrongCopyRequest(formatIds))
        };
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        return await ReadRemovalOutcomeAsync(response, cancellationToken);
    }

    private static async Task<AdminRequestActionOutcome> ReadRemovalOutcomeAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return new AdminRequestActionOutcome(true, null, null);

        // Buffered first: the body is read once for the flag and once for the reason.
        await response.Content.LoadIntoBufferAsync(cancellationToken);
        var canConfirmRemoved = false;
        try
        {
            using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            canConfirmRemoved = body.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                body.RootElement.TryGetProperty("canConfirmRemoved", out var flag) &&
                flag.ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch (System.Text.Json.JsonException)
        {
            // Not a problem document; there is only the reason to show.
        }

        return new AdminRequestActionOutcome(false, null, await ReadErrorAsync(response, cancellationToken))
        {
            CanConfirmRemoved = canConfirmRemoved
        };
    }

    /// <summary>Delivered copies of a book that belong to other people's requests; empty when it cannot be read.</summary>
    public async Task<IReadOnlyList<DeliveredForOthersResponse>> GetDeliveredForOthersAsync(
        Guid workId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await httpClient.GetFromJsonAsync<DeliveredForOthersResponse[]>(
                $"api/v1/admin/requests/delivered-for-others/{workId}", cancellationToken) ?? [];
        }
        catch (Exception exception) when (exception is HttpRequestException or NotSupportedException
            or System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>Asks for a format's pending withdrawal to be tried again now.</summary>
    public async Task<WithdrawalRetryOutcome> RetryWithdrawalAsync(
        Guid requestId, Guid formatId, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"api/v1/admin/requests/{requestId}/formats/{formatId}/withdrawal/retry");
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return new WithdrawalRetryOutcome(true, null);
        }

        return new WithdrawalRetryOutcome(
            false,
            response.StatusCode == HttpStatusCode.Conflict
                ? await ReadConflictAsync(response, cancellationToken)
                : await ReadErrorAsync(response, cancellationToken));
    }

    public async Task<RecheckOutcome> RecheckNeedsReviewAsync(
        string? providerId,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/admin/requests/recheck")
        {
            Content = JsonContent.Create(new RecheckNeedsReviewRequest(providerId))
        };
        await antiforgery.AttachAsync(request, cancellationToken);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadFromJsonAsync<RecheckNeedsReviewResponse>(cancellationToken);
            return new RecheckOutcome(true, body?.RequeuedCount ?? 0, null);
        }

        return new RecheckOutcome(false, 0, await ReadErrorAsync(response, cancellationToken));
    }

    /// <summary>
    /// Admin counterpart of the requester's own needs-review resolve route --
    /// additive, not exclusive. A non-null <paramref name="candidateId"/>
    /// accepts that candidate ("get it anyway"); null declines every offered
    /// candidate ("keep looking").
    /// </summary>
    public Task<AdminRequestActionOutcome> ResolveNeedsReviewAsync(
        Guid requestId,
        Guid? candidateId,
        uint? expectedVersion,
        CancellationToken cancellationToken = default) =>
        SendForOutcomeAsync(
            HttpMethod.Post,
            $"api/v1/admin/requests/{requestId}/needs-review/resolve",
            new ResolveNeedsReviewRequest(candidateId, expectedVersion),
            cancellationToken);

    public Task<AdminRequestActionOutcome> SetNoteAsync(
        Guid requestId,
        string? note,
        uint expectedVersion,
        CancellationToken cancellationToken = default) =>
        SendForOutcomeAsync(
            HttpMethod.Put,
            $"api/v1/admin/requests/{requestId}/note",
            new SetAdminBookRequestNoteRequest(note, expectedVersion),
            cancellationToken);

    private async Task<AdminRequestActionOutcome> SendForOutcomeAsync<TPayload>(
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

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return new AdminRequestActionOutcome(
                true,
                await response.Content.ReadFromJsonAsync<AdminBookRequestResponse>(cancellationToken),
                null);
        }

        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            // A conflict is also how a limit or a pause is reported, so the host's own explanation is shown.
            return new AdminRequestActionOutcome(false, null, await ReadConflictAsync(response, cancellationToken));
        }

        return new AdminRequestActionOutcome(false, null, await ReadErrorAsync(response, cancellationToken));
    }

    private static async Task<string> ReadConflictAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var conflict = await response.Content.ReadFromJsonAsync<ConflictPayload>(cancellationToken);
            if (!string.IsNullOrWhiteSpace(conflict?.Message))
            {
                return conflict.Message;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or NotSupportedException
            or System.Text.Json.JsonException)
        {
            // Fall through to the usual meaning of a conflict.
        }

        return "Someone else updated this request. Reload it before making another change.";
    }

    private sealed record ConflictPayload(string? Message);

    private static async Task<string> ReadErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return "That request no longer exists.";
        }

        try
        {
            var problem = await response.Content.ReadFromJsonAsync<ValidationProblemPayload>(cancellationToken);
            var message = problem?.Errors?.Values.SelectMany(messages => messages).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(message))
            {
                return message;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or NotSupportedException
            or System.Text.Json.JsonException)
        {
            // The generic message below is safe when an intermediary returned a
            // response outside the application's problem-details shape.
        }

        return "That request could not be updated. Please try again.";
    }

    private sealed record ValidationProblemPayload(Dictionary<string, string[]>? Errors);
}

public sealed record AdminRequestActionOutcome(
    bool Succeeded,
    AdminBookRequestResponse? Request,
    string? Error)
{
    /// <summary>A copy could not be removed; the administrator may remove it by hand and carry on.</summary>
    public bool CanConfirmRemoved { get; init; }
}

public sealed record WithdrawalRetryOutcome(bool Succeeded, string? Error);

public sealed record RecheckOutcome(
    bool Succeeded,
    int RequeuedCount,
    string? Error);

public sealed record ProviderDebugSearchOutcome(
    bool Succeeded,
    IReadOnlyList<AdminProviderDebugCandidateResponse> Candidates,
    string? Error);
