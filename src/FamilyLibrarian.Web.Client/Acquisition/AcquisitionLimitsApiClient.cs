using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Web.Client.Authentication;

namespace FamilyLibrarian.Web.Client.Acquisition;

/// <summary>The outcome of a change. <paramref name="Problems"/> lists every value the host refused and why.</summary>
public sealed record AcquisitionSaveResult<TResponse>(TResponse? Response, IReadOnlyList<string> Problems, string? Error)
    where TResponse : class
{
    public bool Succeeded => Response is not null;
}

/// <summary>Typed client for acquisition limits, pause controls, capacity and the caller's own allowance.</summary>
public sealed class AcquisitionLimitsApiClient(HttpClient httpClient, AntiforgeryTokenProvider antiforgery)
{
    private const string AdminPath = "api/v1/admin/acquisition";

    public async Task<AcquisitionLimitSettingsResponse> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var settings = await httpClient.GetFromJsonAsync<AcquisitionLimitSettingsResponse>($"{AdminPath}/limits", cancellationToken);
        // A reply that is not the settings is a failure to load, never a screen of zeros that could then be saved.
        return settings is { Values.GlobalQuota: not null, FactoryDefaults.GlobalQuota: not null, Bounds: not null }
            ? settings
            : throw new InvalidOperationException("The host returned no acquisition limits.");
    }

    public async Task<AcquisitionCapacityResponse> GetCapacityAsync(CancellationToken cancellationToken = default)
    {
        var capacity = await httpClient.GetFromJsonAsync<AcquisitionCapacityResponse>($"{AdminPath}/capacity", cancellationToken);
        return capacity is { GlobalQuota: not null, GlobalOutstanding: not null }
            ? capacity
            : throw new InvalidOperationException("The host returned no capacity information.");
    }

    public async Task<MyAcquisitionAllowanceResponse> GetMyAllowanceAsync(CancellationToken cancellationToken = default)
    {
        var allowance = await httpClient.GetFromJsonAsync<MyAcquisitionAllowanceResponse>(
            "api/v1/me/acquisition-allowance", cancellationToken);
        return allowance is { Quota: not null, Outstanding: not null }
            ? allowance
            : throw new InvalidOperationException("The host returned no allowance.");
    }

    public async Task<IReadOnlyList<AccountAllowanceResponse>> ListAllowancesAsync(CancellationToken cancellationToken = default) =>
        (await httpClient.GetFromJsonAsync<AccountAllowanceListResponse>($"{AdminPath}/allowances", cancellationToken))?.Accounts ?? [];

    public Task<AcquisitionSaveResult<AcquisitionLimitSettingsResponse>> SaveLimitsAsync(
        UpdateAcquisitionLimitsRequest request, CancellationToken cancellationToken = default) =>
        PutAsync<AcquisitionLimitSettingsResponse>($"{AdminPath}/limits", request, cancellationToken);

    public Task<AcquisitionSaveResult<AcquisitionLimitSettingsResponse>> SetAcceptNewRequestsAsync(
        bool enabled, CancellationToken cancellationToken = default) =>
        PutAsync<AcquisitionLimitSettingsResponse>(
            $"{AdminPath}/controls/accept-new-requests", new SetAcquisitionControlRequest(enabled), cancellationToken);

    public Task<AcquisitionSaveResult<AcquisitionLimitSettingsResponse>> SetProcessQueueAsync(
        bool enabled, CancellationToken cancellationToken = default) =>
        PutAsync<AcquisitionLimitSettingsResponse>(
            $"{AdminPath}/controls/process-queue", new SetAcquisitionControlRequest(enabled), cancellationToken);

    public Task<AcquisitionSaveResult<AccountAllowanceResponse>> SetAllowanceAsync(
        Guid userId, AccountAllowanceDto allowance, CancellationToken cancellationToken = default) =>
        PutAsync<AccountAllowanceResponse>($"{AdminPath}/allowances/{userId}", allowance, cancellationToken);

    private async Task<AcquisitionSaveResult<TResponse>> PutAsync<TResponse>(
        string path, object payload, CancellationToken cancellationToken)
        where TResponse : class
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(payload, payload.GetType()) };
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return new(await response.Content.ReadFromJsonAsync<TResponse>(cancellationToken), [], null);
        }

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            try
            {
                var problem = await response.Content.ReadFromJsonAsync<ProblemPayload>(cancellationToken);
                var problems = problem?.Errors?.Values.SelectMany(messages => messages).ToArray() ?? [];
                if (problems.Length > 0) return new(null, problems, null);
            }
            catch (Exception exception) when (exception is NotSupportedException or System.Text.Json.JsonException)
            {
                // Fall through to the general message.
            }
        }

        return new(null, [], response.StatusCode == HttpStatusCode.Forbidden
            ? "Only an administrator can change these settings."
            : "The host could not save the change. Try again.");
    }

    private sealed record ProblemPayload(Dictionary<string, string[]>? Errors);
}

/// <summary>Plain-language wording for limits, used by every page that shows one.</summary>
public static class AcquisitionLimitText
{
    public static string Per(string period) => period switch
    {
        "Weekly" => "per week",
        "Monthly" => "per month",
        _ => "per day"
    };

    public static string Quota(AcquisitionQuotaDto quota) =>
        quota.Unlimited ? "Unlimited" : $"{quota.Limit} {Per(quota.Period)}";

    public static string Capacity(AcquisitionCapacityLimitDto limit) =>
        limit.Unlimited ? "Unlimited" : limit.Limit.ToString(CultureInfo.CurrentCulture);

    public static string Used(int used, bool unlimited, int limit) =>
        unlimited ? $"{used} (no limit)" : $"{used} of {limit}";

    public static string When(DateTimeOffset when) => when.ToLocalTime().ToString("f", CultureInfo.CurrentCulture);
}
