using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Domain.Providers;

namespace FamilyLibrarian.Web.Endpoints;

/// <summary>
/// A registered external provider is an admin-added row, not part of the
/// hardcoded <c>ProviderRegistry</c> allowlist, so it gets its own CRUD surface
/// rather than stretching the metadata-provider routes.
/// </summary>
internal static class ExternalProviderEndpoints
{
    public static void MapExternalProviderEndpoints(this IEndpointRouteBuilder app)
    {
        var adminExternalProviders = app.MapGroup("/api/v1/admin/external-providers")
            .RequireAuthorization("Admin")
            .AddEndpointFilter<AntiforgeryEndpointFilter>()
            .AddEndpointFilter(ProjectBrowserLinksAsync);

        adminExternalProviders.MapGet("/", ListExternalProvidersAsync);
        adminExternalProviders.MapPost("/", CreateExternalProviderAsync);
        adminExternalProviders.MapPost("/release-downloads", ReleaseOutstandingDownloadsAsync);
        adminExternalProviders.MapGet("/archived", ListArchivedExternalProvidersAsync);
        adminExternalProviders.MapPut("/{id:guid}/details", SetExternalProviderDetailsAsync);
        adminExternalProviders.MapPut("/{id:guid}/enabled", SetExternalProviderEnabledAsync);
        adminExternalProviders.MapPut("/{id:guid}/recheck-schedule", SetExternalProviderRecheckScheduleAsync);
        adminExternalProviders.MapPut("/{id:guid}/automatic-attempt-limit", SetExternalProviderAutomaticAttemptLimitAsync);
        adminExternalProviders.MapPut("/{id:guid}/confidence-level", SetExternalProviderConfidenceLevelAsync);
        adminExternalProviders.MapPut("/{id:guid}/fallback-search", SetExternalProviderFallbackSearchAsync);
        adminExternalProviders.MapPut("/{id:guid}/api-key", SetExternalProviderApiKeyAsync);
        adminExternalProviders.MapDelete("/{id:guid}/api-key", ClearExternalProviderApiKeyAsync);
        adminExternalProviders.MapPost("/{id:guid}/test", TestExternalProviderAsync);
        adminExternalProviders.MapPost("/{id:guid}/health-check", CheckExternalProviderHealthAsync);
        adminExternalProviders.MapDelete("/{id:guid}", RemoveExternalProviderAsync);
    }

    private static async ValueTask<object?> ProjectBrowserLinksAsync(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var result = await next(invocation);
        if (result is IValueHttpResult { Value: ExternalProviderResponse or ExternalProviderResponse[] } value)
        {
            var links = invocation.HttpContext.RequestServices.GetRequiredService<ProviderBrowserLinks>();
            await links.LoadAsync(invocation.HttpContext.RequestAborted);
            return value.Value is ExternalProviderResponse provider
                ? Results.Ok(FilterProvider(provider, links))
                : Results.Ok(((ExternalProviderResponse[])value.Value).Select(row => FilterProvider(row, links)).ToArray());
        }

        return result;
    }

    private static ExternalProviderResponse FilterProvider(ExternalProviderResponse row, ProviderBrowserLinks links) =>
        links.IsRestricted(row.ProviderId)
            ? row with
            {
                CachedManagementUrl = null,
                CachedDocumentationUrl = null,
                LastTestMessage = links.Text(row.ProviderId, row.LastTestMessage, ProviderBrowserLinks.WithheldText),
                CachedHealthIssues = row.CachedHealthIssues.Select(issue => issue with
                {
                    Message = links.Text(row.ProviderId, issue.Message, ProviderBrowserLinks.WithheldText)!
                }).ToArray()
            }
            : row;

    private static async Task<IResult> ListExternalProvidersAsync(
        ExternalProviderAdminService service, CancellationToken cancellationToken) =>
        Results.Ok((await service.ListAsync(cancellationToken)).Select(ToExternalProviderResponse).ToArray());

    private static async Task<IResult> ListArchivedExternalProvidersAsync(
        ExternalProviderAdminService service, CancellationToken cancellationToken) =>
        Results.Ok((await service.ListArchivedAsync(cancellationToken))
            .Select(provider => new ArchivedExternalProviderResponse(
                provider.ProviderId, provider.DisplayName, provider.ArchivedAtUtc))
            .ToArray());

    private static async Task<IResult> CreateExternalProviderAsync(
        CreateExternalProviderRequest request, ExternalProviderAdminService service, CancellationToken cancellationToken) =>
        ToExternalProviderResult(
            await service.CreateAsync(request.ProviderId, request.DisplayName, request.BaseUrl, cancellationToken));

    private static async Task<IResult> SetExternalProviderDetailsAsync(
        Guid id, SetExternalProviderDetailsRequest request, ExternalProviderAdminService service,
        CancellationToken cancellationToken) =>
        ToExternalProviderResult(await service.SetDetailsAsync(id, request.DisplayName, request.BaseUrl, cancellationToken));

    private static async Task<IResult> SetExternalProviderEnabledAsync(
        Guid id, SetExternalProviderEnabledRequest request, ExternalProviderAdminService service,
        CancellationToken cancellationToken) =>
        ToExternalProviderResult(await service.SetEnabledAsync(id, request.Enabled, cancellationToken));

    private static async Task<IResult> SetExternalProviderRecheckScheduleAsync(
        Guid id, SetExternalProviderRecheckScheduleRequest request, ExternalProviderAdminService service,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<ProviderRecheckSchedule>(request.RecheckSchedule, ignoreCase: true, out var schedule) ||
            !Enum.IsDefined(schedule))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["recheckSchedule"] = ["Choose Manual, Daily, or Weekly."]
            });
        }

        return ToExternalProviderResult(await service.SetRecheckScheduleAsync(id, schedule, cancellationToken));
    }

    /// <summary>
    /// Asks every provider to let go of every download Family Librarian knows about: running downloads are cancelled and
    /// every job's staged files are deleted through the provider's own protocol. For resetting an installation without
    /// leaving downloaded, never-approved files at the providers; safe to repeat.
    /// </summary>
    private static async Task<IResult> ReleaseOutstandingDownloadsAsync(
        ProviderJobReleaseService release, CancellationToken cancellationToken)
    {
        var result = await release.ReleaseAllAsync(cancellationToken);
        return Results.Ok(new ProviderJobReleaseResponse(result.Cancelled, result.Released, result.Failed));
    }

    private static async Task<IResult> SetExternalProviderAutomaticAttemptLimitAsync(
        Guid id, SetExternalProviderAutomaticAttemptLimitRequest request, ExternalProviderAdminService service,
        CancellationToken cancellationToken) =>
        ToExternalProviderResult(await service.SetAutomaticAttemptLimitAsync(id, request.Limit, cancellationToken));

    private static async Task<IResult> SetExternalProviderConfidenceLevelAsync(
        Guid id, SetExternalProviderConfidenceLevelRequest request, ExternalProviderAdminService service,
        CancellationToken cancellationToken)
    {
        static bool TryLevel(string? value, out ProviderConfidenceLevel level) =>
            Enum.TryParse(value, ignoreCase: true, out level) && Enum.IsDefined(level);
        if (!TryLevel(request.Level, out var level) ||
            request.Ebook is not null && !TryLevel(request.Ebook, out _) ||
            request.Audiobook is not null && !TryLevel(request.Audiobook, out _))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            { ["confidenceLevel"] = ["Choose Strict, Standard, Liberal, or SuggestOnly; use no override to inherit the source level."] });

        var ebook = request.Ebook is null ? (ProviderConfidenceLevel?)null : Enum.Parse<ProviderConfidenceLevel>(request.Ebook, ignoreCase: true);
        var audiobook = request.Audiobook is null ? (ProviderConfidenceLevel?)null : Enum.Parse<ProviderConfidenceLevel>(request.Audiobook, ignoreCase: true);
        return ToExternalProviderResult(await service.SetConfidenceLevelsAsync(id, level, ebook, audiobook, cancellationToken));
    }

    private static async Task<IResult> SetExternalProviderApiKeyAsync(
        Guid id, SetExternalProviderApiKeyRequest request, ExternalProviderAdminService service,
        CancellationToken cancellationToken) =>
        ToExternalProviderResult(await service.SetApiKeyAsync(id, request.ApiKey, cancellationToken));

    private static async Task<IResult> ClearExternalProviderApiKeyAsync(
        Guid id, ExternalProviderAdminService service, CancellationToken cancellationToken) =>
        ToExternalProviderResult(await service.ClearApiKeyAsync(id, cancellationToken));

    private static async Task<IResult> TestExternalProviderAsync(
        Guid id, ExternalProviderAdminService service, CancellationToken cancellationToken) =>
        ToExternalProviderResult(await service.TestConnectionAsync(id, cancellationToken));

    // The health probe only: unlike Test connection it leaves the manifest's facts as that test observed them.
    private static async Task<IResult> CheckExternalProviderHealthAsync(
        Guid id, ExternalProviderHealthPollService poller, CancellationToken cancellationToken) =>
        await poller.CheckOneAsync(id, cancellationToken) ? Results.NoContent() : Results.NotFound();

    private static async Task<IResult> RemoveExternalProviderAsync(
        Guid id, ExternalProviderAdminService service, CancellationToken cancellationToken)
    {
        var result = await service.RemoveAsync(id, cancellationToken);
        return result.Succeeded
            ? Results.Ok(new ExternalProviderRemovalResponse(result.Archived))
            : Results.ValidationProblem(new Dictionary<string, string[]> { ["externalProvider"] = [result.Error!] });
    }

    private static async Task<IResult> SetExternalProviderFallbackSearchAsync(
        Guid id, SetExternalProviderFallbackSearchRequest request, ExternalProviderAdminService service,
        CancellationToken cancellationToken) =>
        ToExternalProviderResult(await service.SetFallbackSearchAsync(
            id, request.Enabled, request.GraceMinutes, cancellationToken));

    private static IResult ToExternalProviderResult(ExternalProviderCommandResult result) => result.Outcome switch
    {
        ExternalProviderCommandOutcome.Invalid => Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["externalProvider"] = [result.Error ?? "That change is not allowed."]
        }),
        _ => Results.Ok(ToExternalProviderResponse(result.Status!))
    };

    private static ExternalProviderResponse ToExternalProviderResponse(ExternalProviderStatus status) => new(
        status.Id,
        status.ProviderId,
        status.DisplayName,
        status.BaseUrl,
        status.IsEnabled,
        status.RecheckSchedule,
        status.AutomaticAttemptLimit,
        status.HasApiKey,
        status.ApiKeyHint,
        status.ApiKeySetAtUtc,
        status.CachedProtocolVersion,
        status.CachedProviderVersion,
        status.CachedCapabilities,
        status.CachedInstanceId,
        status.InstanceReplacedSincePreviousTest,
        status.CachedHealthStatus,
        status.CachedSearchOperationStatus,
        status.CachedAcquireOperationStatus,
        status.CachedManagementUrl,
        status.CachedDocumentationUrl,
        status.LastTestedAtUtc,
        status.LastTestSucceeded,
        status.LastTestMessage,
        status.CachedHealthIssues
            .Select(issue => new ExternalProviderHealthIssueResponse(issue.Operation, issue.Code, issue.Message))
            .ToList(),
        status.ConfidenceLevel, status.EbookConfidenceLevel, status.AudiobookConfidenceLevel, status.ConfidenceReviewed,
        status.SupportsFallbackSearch, status.FallbackSearchEnabled, status.InconclusiveSourceGraceMinutes);
}
