using System.Collections.Frozen;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Application.SemanticAssessment;
using FamilyLibrarian.Application.Security;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Evidence;
using FamilyLibrarian.Domain.Requests;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;

namespace FamilyLibrarian.Web.Endpoints;

internal static class AdminRequestEndpoints
{
    public static void MapAdminRequestEndpoints(this IEndpointRouteBuilder app)
    {
        // Request review is an administrative surface, distinct from the requester's
        // own routes. The service enforces the state matrix; this group supplies the
        // role check and anti-forgery protection for cookie-authenticated mutations.
        var adminRequests = app.MapGroup("/api/v1/admin/requests")
            .RequireAuthorization("Admin")
            .AddEndpointFilter<AntiforgeryEndpointFilter>();

        adminRequests.MapGet("/", ListAdminRequestsAsync);
        adminRequests.MapGet("/attention", GetAttentionAsync);
        adminRequests.MapGet("/active-acquisitions", GetActiveAcquisitions);
        adminRequests.MapPost("/recheck", RecheckNeedsReviewAsync);
        adminRequests.MapGet("/provider-interactions", ListProviderInteractionsAsync);
        adminRequests.MapPost("/{requestId:guid}/formats/{formatId:guid}/withdrawal/retry", RetryWithdrawalAsync);
        adminRequests.MapPost("/provider-interactions/{jobId:guid}/start", StartProviderInteractionAsync);
        adminRequests.MapPost("/provider-interactions/{jobId:guid}/fallback", UseProviderInteractionFallbackAsync);
        adminRequests.MapPost("/provider-interactions/{jobId:guid}/cancel", CancelProviderInteractionAsync);
        adminRequests.MapPost("/provider-interactions/{jobId:guid}/take-over", TakeOverProviderInteractionAsync);
        adminRequests.MapGet("/provider-interactions/{jobId:guid}/view", HandleProviderInteractionViewAsync);
        adminRequests.MapGet("/{requestId:guid}", GetAdminRequestAsync);
        adminRequests.MapGet("/{requestId:guid}/provider-interaction", GetProviderInteractionForRequestAsync);
        adminRequests.MapGet("/{requestId:guid}/provider-attempts", ListProviderAttemptsAsync);
        adminRequests.MapGet("/{requestId:guid}/provider-activity", GetProviderActivityAsync);
        adminRequests.MapGet("/{requestId:guid}/provider-activity/groups/{groupId:guid}/entries", GetProviderActivityGroupEntriesAsync);
        adminRequests.MapGet("/{requestId:guid}/search-variants", ListSearchVariantsAsync);
        adminRequests.MapGet(
            "/{requestId:guid}/formats/{formatId:guid}/providers/{providerId}/debug-search",
            DebugSearchProviderAsync);
        adminRequests.MapPost("/{requestId:guid}/transitions", ChangeAdminRequestStatusAsync);
        adminRequests.MapPost("/{requestId:guid}/approve-replacement", ApproveReplacementAsync);
        adminRequests.MapPost("/{requestId:guid}/replace-copy", ReplaceCopyAsync);
        adminRequests.MapGet("/delivered-for-others/{workId:guid}", DeliveredForOthersAsync);
        adminRequests.MapPost("/{requestId:guid}/needs-review/resolve", AdminResolveNeedsReviewAsync);
        adminRequests.MapPut("/{requestId:guid}/note", SetAdminRequestNoteAsync);
        adminRequests.MapPost("/{requestId:guid}/formats/{formatId:guid}/manual-import", ManualImportAsync);
        adminRequests.MapPost(
            "/{requestId:guid}/formats/{formatId:guid}/direct-acquisitions/{providerId}/{providerResultId}",
            AcquireDirectAsync);
    }

    /// <summary>
    /// The only reasons the queue can be filtered by, by name. <c>Enum.TryParse</c> is deliberately not used for this:
    /// it also accepts numbers ("1") and comma-separated combinations ("Approval,MatchReview"), neither of which is part
    /// of the filter's contract. Names are matched whole and without regard to case; padding is not forgiven.
    /// </summary>
    private static readonly FrozenDictionary<string, RequestAttentionReason> AttentionFilterReasons =
        new Dictionary<string, RequestAttentionReason>(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(RequestAttentionReason.Approval)] = RequestAttentionReason.Approval,
            [nameof(RequestAttentionReason.MatchReview)] = RequestAttentionReason.MatchReview,
            [nameof(RequestAttentionReason.PublishingFailure)] = RequestAttentionReason.PublishingFailure,
            [nameof(RequestAttentionReason.ReadinessAction)] = RequestAttentionReason.ReadinessAction
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static async Task<IResult> ListAdminRequestsAsync(
        string? status,
        string? attention,
        BookRequestService requests,
        ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        // The Needs attention filter: "any", or one reason. Server-side, so the list always agrees with the counts.
        RequestAttentionReason? reason = null;
        var filterByAttention = !string.IsNullOrWhiteSpace(attention);
        if (filterByAttention && !string.Equals(attention, "any", StringComparison.OrdinalIgnoreCase))
        {
            if (!AttentionFilterReasons.TryGetValue(attention!, out var parsedReason))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["attention"] = ["Use any, Approval, MatchReview, PublishingFailure or ReadinessAction."]
                });
            }

            reason = parsedReason;
        }

        RequestStatus? requestedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<RequestStatus>(status, ignoreCase: true, out var parsed) ||
                !Enum.IsDefined(parsed))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["status"] = ["That is not a request status."]
                });
            }

            requestedStatus = parsed;
        }

        var queue = filterByAttention && requestedStatus is null
            ? await requests.ListOpenForAdminAsync(cancellationToken)
            : await requests.ListForAdminAsync(requestedStatus, cancellationToken);
        if (filterByAttention)
        {
            queue = queue.Where(item => item.Request.Formats.Any(format => FormatAttentionCounts.Matches(format, reason))).ToArray();
        }

        await links.LoadAsync(cancellationToken);
        return Results.Ok(new AdminBookRequestListResponse(
            queue.Select(item => ToAdminRequestResponse(item, links)).ToArray()));
    }

    private static IResult GetActiveAcquisitions(ActiveAcquisitionTracker tracker, IProviderRegistry registry)
    {
        var now = DateTimeOffset.UtcNow;
        return Results.Ok(tracker.Snapshot().Select(activity => new AdminActiveAcquisitionResponse(
            activity.RequestId,
            activity.RequestFormatId,
            activity.ProviderId,
            registry.Find(activity.ProviderId)?.DisplayName ?? activity.ProviderId,
            activity.Stage,
            activity.WorkTitle,
            activity.BytesReceived,
            activity.TotalBytes,
            activity.Stage == "Downloading" && activity.TransferStartedAtUtc is { } startedAt && now > startedAt
                ? (long)(Math.Max(0, activity.BytesReceived - activity.TransferStartBytesReceived) / (now - startedAt).TotalSeconds)
                : null,
            activity.StartedAtUtc)).ToArray());
    }

    private static async Task<IResult> GetAdminRequestAsync(
        Guid requestId,
        BookRequestService requests,
        ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        var request = await requests.GetForAdminAsync(requestId, cancellationToken);
        await links.LoadAsync(cancellationToken);
        return request is null ? Results.NotFound() : Results.Ok(ToAdminRequestResponse(request, links));
    }

    private static async Task<IResult> ListProviderInteractionsAsync(
        ProviderInteractionService service,
        ICurrentUser currentUser,
        ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        await links.LoadAsync(cancellationToken);
        return Results.Ok((await service.ListAsync(currentUser.UserId, cancellationToken))
            .Select(interaction => ToProviderInteractionResponse(interaction, links)).ToArray());
    }

    private static async Task<IResult> GetProviderInteractionForRequestAsync(
        Guid requestId,
        ProviderInteractionService service,
        ICurrentUser currentUser,
        ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        // 200/null, not 404: "no interaction waiting" is this request's
        // ordinary state, not an exceptional one -- the client deserializes
        // straight to null without a caught-exception round trip. Since
        // .NET 7/8, Results.Ok(null) writes zero bytes rather than the JSON
        // literal "null" (https://github.com/dotnet/aspnetcore/issues/53509),
        // which GetFromJsonAsync<T> on the Blazor WASM client cannot parse
        // (JsonException: ExpectedJsonTokens) -- write the literal ourselves.
        var interaction = await service.FindForRequestAsync(requestId, currentUser.UserId, cancellationToken);
        await links.LoadAsync(cancellationToken);
        return interaction is null
            ? Results.Text("null", "application/json")
            : Results.Ok(ToProviderInteractionResponse(interaction, links));
    }

    private static ProviderInteractionResponse ToProviderInteractionResponse(ProviderInteractionView interaction, ProviderBrowserLinks links) => new(
        interaction.ProviderAcquisitionJobId,
        interaction.RequestId,
        interaction.RequestFormatId,
        interaction.ProviderId,
        interaction.Type,
        links.Text(interaction.ProviderId, interaction.Message, ProviderBrowserLinks.WithheldText),
        interaction.ExpiresAtUtc,
        interaction.ResumeSupported,
        interaction.IsExpired,
        interaction.CanStart,
        interaction.CanUseFallback,
        interaction.CanCancel,
        interaction.CanViewNow,
        interaction.WorkTitle,
        interaction.Authors,
        interaction.RequesterDisplayName,
        interaction.ClaimedByDisplayName,
        interaction.IsClaimedByCurrentUser);

    private static async Task<IResult> StartProviderInteractionAsync(
        Guid jobId,
        ProviderInteractionService service,
        ICurrentUser currentUser,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Results.Unauthorized();
        }

        return await ToProviderInteractionResult(service.StartAsync(jobId, userId, cancellationToken));
    }

    private static Task<IResult> UseProviderInteractionFallbackAsync(
        Guid jobId,
        ProviderInteractionService service,
        CancellationToken cancellationToken) =>
        ToProviderInteractionResult(service.UseFallbackAsync(jobId, cancellationToken));

    private static Task<IResult> CancelProviderInteractionAsync(
        Guid jobId,
        ProviderInteractionService service,
        CancellationToken cancellationToken) =>
        ToProviderInteractionResult(service.CancelAsync(jobId, cancellationToken));

    /// <summary>Explicit, audited override: replaces whoever currently holds the claim, then starts the session.</summary>
    private static async Task<IResult> TakeOverProviderInteractionAsync(
        Guid jobId,
        ProviderInteractionClaimService claimService,
        ProviderInteractionService service,
        ICurrentUser currentUser,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Results.Unauthorized();
        }

        try
        {
            await claimService.TakeOverAsync(jobId, userId, cancellationToken);
        }
        catch (TimeoutException)
        {
            return Results.Conflict(new { message = "The current view is still closing. Try taking over again." });
        }
        catch (InvalidOperationException)
        {
            return Results.Conflict(new { message = "This job is no longer waiting for interaction." });
        }
        return await ToProviderInteractionResult(service.StartAsync(jobId, userId, cancellationToken));
    }

    /// <summary>
    /// An administrator asks for a format's pending withdrawal to be tried again now. It changes nothing about what the
    /// source decides: the withdrawal is carried out and confirmed by the background pass as ever.
    /// </summary>
    private static async Task<IResult> RetryWithdrawalAsync(
        Guid requestId, Guid formatId, ProviderJobWithdrawalService service, CancellationToken cancellationToken) =>
        await service.RetryForFormatAsync(requestId, formatId, cancellationToken) > 0
            ? Results.NoContent()
            : Results.Conflict(new { message = "Nothing is waiting to be withdrawn for this format. Reload the request." });

    private static async Task<IResult> ToProviderInteractionResult(Task<ProviderInteractionCommandOutcome> operation)
    {
        var outcome = await operation;
        return outcome.Result switch
        {
            ProviderInteractionCommandResult.Success => Results.NoContent(),
            ProviderInteractionCommandResult.WithdrawalPending => Results.Json(new
            {
                message = "Cancellation pending. Family Librarian will retry until the source confirms the outcome."
            }, statusCode: StatusCodes.Status202Accepted),
            ProviderInteractionCommandResult.NotFound => Results.NotFound(),
            ProviderInteractionCommandResult.NotWaiting => Results.Conflict(new
            {
                message = "This provider acquisition is no longer waiting for human interaction. Reload the queue."
            }),
            ProviderInteractionCommandResult.Expired => Results.Conflict(new
            {
                message = "This provider interaction has expired. Reload the queue before choosing a new action."
            }),
            ProviderInteractionCommandResult.Unsupported => Results.Conflict(new
            {
                message = "This provider does not support administrator interaction control."
            }),
            ProviderInteractionCommandResult.ClaimedByAnother => Results.Conflict(new
            {
                message = $"Being handled by {outcome.ClaimedByDisplayName}. Use Take over if they're stuck.",
                claimedBy = outcome.ClaimedByDisplayName
            }),
            _ => Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
        };
    }

    /// <summary>
    /// The brokered remote-view WebSocket (HUMAN-ACQ-1 Phase 3, docs/04 §8
    /// "Optional interaction view"). Eligibility is checked <em>before</em>
    /// accepting the upgrade so an ineligible request gets a plain HTTP
    /// status, not an upgrade immediately followed by a close.
    /// </summary>
    private static async Task<IResult> HandleProviderInteractionViewAsync(
        Guid jobId,
        HttpContext context,
        ProviderRemoteViewBrokerService broker,
        ProviderInteractionClaimService claimService,
        ICurrentUser currentUser,
        IHostApplicationLifetime lifetime,
        CancellationToken cancellationToken)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            return Results.BadRequest(new { message = "This route only accepts a WebSocket upgrade." });
        }

        // Opening the remote view also counts as a claim (HUMAN-ACQ-1 D7) --
        // checked, and rejected with a plain HTTP status, before the WebSocket
        // upgrade so a busy admin never sees an upgrade immediately closed.
        if (currentUser.UserId is not { } userId)
        {
            return Results.Unauthorized();
        }

        var claim = await claimService.TryClaimForUserAsync(
            jobId, userId, ProviderInteractionClaimChannel.InApp, alertId: null, cancellationToken);
        if (claim.Kind == ClaimOutcomeKind.HeldByOther)
        {
            return Results.Conflict(new
            {
                message = $"Being handled by {claim.HeldByDisplayName}. Use Take over if they're stuck.",
                claimedBy = claim.HeldByDisplayName
            });
        }

        return await RemoteViewSocketHandler.HandleAsync(jobId, context, broker, lifetime, cancellationToken);
    }

    /// <summary>
    /// SELFSERV-1: admin counterpart of the requester's own needs-review
    /// resolve route -- additive, not exclusive. No ownership check.
    /// </summary>
    private static async Task<IResult> AdminResolveNeedsReviewAsync(
        Guid requestId,
        ResolveNeedsReviewRequest request,
        AutomaticRequestFulfillmentService fulfillment,
        BookRequestService requests,
        ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        if (request.AlwaysAccept)
            return Results.BadRequest(new { message = "Save personal preferences from your own request's question card." });
        var outcome = request.CandidateId is { } candidateId
            ? await fulfillment.AdminResolvePreferenceAmbiguityAsync(requestId, candidateId, request.ExpectedVersion, cancellationToken)
            : await fulfillment.AdminDismissPreferenceAmbiguityAsync(requestId, request.ExpectedVersion, cancellationToken);

        if (outcome == PreferenceAmbiguityResolutionOutcome.NotFound)
        {
            return Results.NotFound();
        }

        if (outcome == PreferenceAmbiguityResolutionOutcome.Deferred)
        {
            return Results.Conflict(new { message = "The acquisition queue is paused or every workflow slot is busy. The review is still open." });
        }

        if (outcome == PreferenceAmbiguityResolutionOutcome.Held)
        {
            return Results.Conflict(new { message = "This copy was not started because another copy of this format is approved for download. The review is still open." });
        }

        if (outcome == PreferenceAmbiguityResolutionOutcome.Conflict)
        {
            return Results.Conflict(new { message = "Someone else updated this request. Reload it before making another change." });
        }

        var view = await requests.GetForAdminAsync(requestId, cancellationToken);
        await links.LoadAsync(cancellationToken);
        return view is null ? Results.NotFound() : Results.Ok(ToAdminRequestResponse(view, links));
    }

    private static async Task<IResult> RecheckNeedsReviewAsync(
        RecheckNeedsReviewRequest request,
        BookRequestService requests,
        IEnumerable<IAutomaticDirectAcquisitionProvider> automaticProviders,
        CancellationToken cancellationToken)
    {
        string? providerId = string.IsNullOrWhiteSpace(request.ProviderId) ? null : request.ProviderId.Trim();
        if (providerId is not null &&
            !automaticProviders.Any(provider => string.Equals(provider.Id, providerId, StringComparison.OrdinalIgnoreCase)))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["providerId"] = ["That provider is not registered for automatic acquisition."]
            });
        }

        var result = await requests.AdminBulkRecheckAsync(providerId, cancellationToken);
        return result.Outcome switch
        {
            BulkRecheckOutcome.Success => Results.Ok(new RecheckNeedsReviewResponse(result.RequeuedCount)),
            _ => Results.Unauthorized()
        };
    }

    // Enough recent lookups to see a run of failures for every provider.
    private const int RecentAttemptWindow = 300;

    /// <summary>
    /// The sources that have a problem of their own right now, shared by the header badge and the Tasks count. A book
    /// that did not work out is not one, and neither is a source an administrator has switched off.
    /// </summary>
    internal static async Task<AdminProviderIssueResponse[]> CurrentSourceIssuesAsync(
        IProviderAttemptRepository attempts,
        IProviderRegistry registry,
        IExternalProviderStore externalProviders,
        ProviderAdminService builtIns,
        ProviderBrowserLinks links,
        IClock clock,
        CancellationToken cancellationToken)
    {
        var recentAttempts = await attempts.ListRecentForHealthAsync(RecentAttemptWindow, cancellationToken);
        var registeredExternalProviders = await externalProviders.ListAsync(cancellationToken);

        var displayNames = registry.GetInstalledProviders()
            .ToDictionary(provider => provider.Id, provider => provider.DisplayName, StringComparer.OrdinalIgnoreCase);
        foreach (var provider in registeredExternalProviders)
        {
            displayNames[provider.ProviderId] = provider.DisplayName;
        }

        foreach (var disabled in (await builtIns.GetStatusesAsync(cancellationToken)).Where(source => !source.IsEnabled))
        {
            displayNames.Remove(disabled.ProviderId);
        }

        foreach (var disabled in registeredExternalProviders.Where(provider => !provider.IsEnabled))
        {
            displayNames.Remove(disabled.ProviderId);
        }

        var providerHealth = registeredExternalProviders.ToDictionary(
            provider => provider.ProviderId,
            provider => new ProviderHealthSnapshot(
                provider.LastTestedAtUtc, provider.LastTestSucceeded,
                provider.CachedSearchOperationStatus, provider.CachedAcquireOperationStatus),
            StringComparer.OrdinalIgnoreCase);
        await links.LoadAsync(cancellationToken);
        return ProviderSourceHealth.CurrentIssues(recentAttempts, clock.UtcNow, providerHealth)
            // Historic provider activity stays available on the request's
            // timeline, but only a source that is installed or registered, and
            // switched on, can be an active source-health issue.
            .Where(attempt => displayNames.ContainsKey(attempt.ProviderId))
            .OrderByDescending(attempt => attempt.AttemptedAtUtc)
            .Select(attempt => new AdminProviderIssueResponse(
                attempt.ProviderId,
                displayNames.GetValueOrDefault(attempt.ProviderId, attempt.ProviderId),
                (links.Text(attempt.ProviderId, attempt.Summary, ProviderBrowserLinks.WithheldText) ?? ProviderBrowserLinks.WithheldText),
                attempt.AttemptedAtUtc,
                attempt.IssueKind!.Value.ToString()))
            .ToArray();
    }

    private static async Task<IResult> GetAttentionAsync(
        BookRequestService requests,
        IProviderAttemptRepository attempts,
        IProviderRegistry registry,
        IExternalProviderStore externalProviders,
        ProviderAdminService builtIns,
        ProviderInteractionService providerInteractions,
        ICurrentUser currentUser,
        IClock clock,
        ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        // All stores here are scoped over the same AppDbContext. EF Core does
        // not allow concurrent operations on that context, so keep these small
        // administrative projections sequential rather than fanning them out.
        // The same projection the queue filter and Tasks read: a format counts once, and routine waiting never does.
        var needsAttention = FormatAttentionCounts.From((await requests.ListOpenForAdminAsync(cancellationToken)).Select(item => item.Request));
        var providerIssues = await CurrentSourceIssuesAsync(
            attempts, registry, externalProviders, builtIns, links, clock, cancellationToken);
        var waitingInteractions = await providerInteractions.ListAsync(currentUser.UserId, cancellationToken);

        var providerInteractionsWaiting = waitingInteractions
            .Select(interaction => new AdminProviderInteractionAttentionResponse(
                interaction.ProviderAcquisitionJobId,
                interaction.RequestId,
                interaction.RequestFormatId,
                interaction.WorkTitle,
                interaction.ProviderId,
                interaction.Type,
                links.Text(interaction.ProviderId, interaction.Message, ProviderBrowserLinks.WithheldText),
                interaction.ExpiresAtUtc,
                interaction.IsExpired,
                interaction.ClaimedByDisplayName,
                interaction.IsClaimedByCurrentUser))
            .ToArray();

        return Results.Ok(new AdminRequestAttentionResponse(
            AdminTasksEndpoints.ToCounts(needsAttention), providerIssues, providerInteractionsWaiting));
    }

    private static async Task<IResult> ListProviderAttemptsAsync(
        Guid requestId,
        IRequestRepository requests,
        IProviderAttemptRepository attempts,
        IProviderAcquisitionJobStore providerJobs,
        ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        var request = await requests.FindRequestForAdminAsync(requestId, cancellationToken);
        if (request is null)
        {
            return Results.NotFound();
        }

        var ledger = await attempts.ListForRequestAsync(requestId, cancellationToken);
        var displayOutcomes = ProviderAttemptDisplay.Derive(
            ledger,
            await providerJobs.ListAttemptJobFactsAsync(
                [.. ledger.Where(attempt => attempt.ProviderAcquisitionJobId != null).Select(attempt => attempt.ProviderAcquisitionJobId!.Value)],
                cancellationToken));
        var mediaTypes = request.Formats.ToDictionary(format => format.Id, format => format.MediaType.ToString());

        await links.LoadAsync(cancellationToken);
        return Results.Ok(ledger
            .Select(attempt => new ProviderAttemptResponse(
                attempt.Id,
                attempt.RequestFormatId,
                attempt.ProviderId,
                attempt.Outcome.ToString(),
                (links.Text(attempt.ProviderId, attempt.Summary, ProviderBrowserLinks.WithheldText) ?? ProviderBrowserLinks.WithheldText),
                attempt.AttemptedAtUtc,
                attempt.NextEligibleCheckAtUtc,
                displayOutcomes[attempt.Id],
                mediaTypes.GetValueOrDefault(attempt.RequestFormatId)))
            .ToArray());
    }

    /// <summary>
    /// A request's provider activity: the latest outcome per source, format and search mode, then the history of lookups with
    /// identical consecutive results grouped, filtered by source, format and outcome, newest first and paged. The raw ledger
    /// stays available through <see cref="ListProviderAttemptsAsync"/>; nothing is removed or hidden here.
    /// </summary>
    private static async Task<IResult> GetProviderActivityAsync(
        Guid requestId,
        ProviderActivityService service,
        ProviderBrowserLinks links,
        CancellationToken cancellationToken,
        string? provider = null, string? format = null, string? outcome = null,
        int page = 1, int pageSize = ProviderActivityPaging.DefaultPageSize)
    {
        var problems = new Dictionary<string, string[]>();
        var providerFilter = string.IsNullOrWhiteSpace(provider) ? null : provider.Trim();
        if (providerFilter is { Length: > ProviderActivityPaging.MaximumProviderIdLength })
        {
            problems["provider"] = [$"A source id is at most {ProviderActivityPaging.MaximumProviderIdLength} characters."];
        }

        Guid? formatFilter = null;
        if (!string.IsNullOrWhiteSpace(format))
        {
            if (Guid.TryParse(format, out var formatId))
            {
                formatFilter = formatId;
            }
            else
            {
                problems["format"] = ["A format filter is the id of one of the request's formats."];
            }
        }

        // By name only: Enum.TryParse would also accept numbers and comma-separated combinations.
        var outcomeFilter = string.IsNullOrWhiteSpace(outcome) ? null : outcome.Trim();
        if (outcomeFilter is not null && !ProviderActivityOutcomes.IsKnown(outcomeFilter))
        {
            problems["outcome"] = ["That is not an outcome the activity records."];
        }

        if (page < 1)
        {
            problems["page"] = ["The page starts at 1."];
        }

        if (!ProviderActivityPaging.PageSizes.Contains(pageSize))
        {
            problems["pageSize"] = [$"The page size is one of {string.Join(", ", ProviderActivityPaging.PageSizes)}."];
        }

        if (problems.Count > 0)
        {
            return Results.ValidationProblem(problems);
        }

        var activity = await service.GetAsync(
            requestId, new ProviderHistoryFilter(providerFilter, formatFilter, outcomeFilter), page, pageSize, cancellationToken);
        if (activity is null)
        {
            return Results.NotFound();
        }

        await links.LoadAsync(cancellationToken);
        var history = activity.History;
        return Results.Ok(new ProviderActivityResponse(
            [.. activity.Latest.Select(item => new ProviderLatestOutcomeResponse(
                item.RequestFormatId, item.MediaType, item.ProviderId, item.ProviderName, item.Mode.ToString(), item.Outcome,
                (links.Text(item.ProviderId, item.Summary, ProviderBrowserLinks.WithheldText) ?? ProviderBrowserLinks.WithheldText), item.LastRecordedAtUtc, item.LastCompleteAnswerAtUtc, item.NextCheck, item.NextCheckAtUtc,
                item.RecordedCount))],
            new ProviderHistoryResponse(
                [.. history.Groups.Select(group => new ProviderHistoryGroupResponse(
                    group.Id, group.LastEntryId, group.RequestFormatId, group.MediaType, group.ProviderId, group.ProviderName,
                    group.Outcome, (links.Text(group.ProviderId, group.Summary, ProviderBrowserLinks.WithheldText) ?? ProviderBrowserLinks.WithheldText), group.FirstAtUtc, group.LastAtUtc, group.Count, group.CompleteAnswer,
                    group.NewestNextEligibleCheckAtUtc))],
                history.TotalGroups, history.TotalRecords, history.Page, history.PageSize,
                new ProviderHistoryOptionsResponse(
                    [.. history.Options.Providers.Select(item => new ProviderFilterProviderResponse(item.ProviderId, item.ProviderName))],
                    [.. history.Options.Formats.Select(item => new ProviderFilterFormatResponse(item.RequestFormatId, item.MediaType))],
                    history.Options.Outcomes))));
    }

    /// <summary>
    /// One page, newest first, of a repeat group's lookups: the group a history page named by its two end records
    /// (<paramref name="groupId"/> is the oldest, <paramref name="through"/> the newest). Reads one page and a count, so a
    /// group of any size is reachable without ever being loaded whole. 404 when the records are not part of this request, are
    /// not the same format and source, or are out of order, so a record of another request is never read through this one.
    /// </summary>
    private static async Task<IResult> GetProviderActivityGroupEntriesAsync(
        Guid requestId,
        Guid groupId,
        ProviderActivityService service,
        CancellationToken cancellationToken,
        Guid? through = null, int page = 1, int pageSize = ProviderActivityPaging.EntriesPageSize)
    {
        var problems = new Dictionary<string, string[]>();
        if (through is null)
        {
            problems["through"] = ["The group's newest record id is required."];
        }

        if (page < 1)
        {
            problems["page"] = ["The page starts at 1."];
        }

        if (!ProviderActivityPaging.PageSizes.Contains(pageSize))
        {
            problems["pageSize"] = [$"The page size is one of {string.Join(", ", ProviderActivityPaging.PageSizes)}."];
        }

        if (problems.Count > 0)
        {
            return Results.ValidationProblem(problems);
        }

        var entries = await service.GetGroupEntriesAsync(requestId, groupId, through!.Value, page, pageSize, cancellationToken);
        return entries is null
            ? Results.NotFound()
            : Results.Ok(new ProviderHistoryEntriesResponse(
                [.. entries.Entries.Select(entry => new ProviderHistoryEntryResponse(
                    entry.Id, entry.AttemptedAtUtc, entry.CompleteAnswer, entry.NextEligibleCheckAtUtc))],
                entries.Total, entries.Page, entries.PageSize));
    }

    /// <summary>AUTOFIND 2b: how each provider was searched for this request, one line per format and provider.</summary>
    private static async Task<IResult> ListSearchVariantsAsync(
        Guid requestId,
        IRequestRepository requests,
        IProviderAttemptRepository attempts,
        CancellationToken cancellationToken)
    {
        if (await requests.FindRequestForAdminAsync(requestId, cancellationToken) is null)
        {
            return Results.NotFound();
        }

        return Results.Ok((await attempts.ListVariantAttemptsForRequestAsync(requestId, cancellationToken))
            .GroupBy(row => (row.RequestFormatId, row.ProviderId))
            .Select(group =>
            {
                var last = group.Max(row => row.LastTriedAtUtc);
                var foundBy = group.Where(row => row.FoundSelectedAtUtc is not null)
                    .OrderByDescending(row => row.FoundSelectedAtUtc).Select(row => row.VariantKind).FirstOrDefault();
                var summary = $"Searched {group.Count()} way(s) at {group.Key.ProviderId}, last on {last:yyyy-MM-dd HH:mm} UTC" +
                    (foundBy is null ? string.Empty : $"; found by {foundBy}");
                return new SearchVariantSummaryResponse(
                    group.Key.RequestFormatId, group.Key.ProviderId, group.Count(), last, foundBy, summary);
            })
            .ToArray());
    }
    /// <summary>
    /// ADMIN-DEBUG-1: asks one admin-registered external provider right now,
    /// outside its recheck schedule, and returns its raw results plus the
    /// matcher's verdict on each one. Nothing here is persisted and nothing
    /// is acquired -- this exists only so a librarian can see what a source
    /// actually returned (and why the matcher did or didn't accept it)
    /// without waiting on <see cref="ExternalProviderRecheckService"/>'s own
    /// Daily/Weekly cadence, which can otherwise leave a request showing no
    /// provider activity at all for a provider that is enabled but on a
    /// schedule, or on Manual.
    /// </summary>
    private static async Task<IResult> DebugSearchProviderAsync(
        Guid requestId,
        Guid formatId,
        string providerId,
        IRequestRepository requests,
        IExternalProviderStore externalProviders,
        IWorkLookup workLookup,
        ExternalCandidateAvailabilityChecker candidateChecker,
        ISemanticFindingStore semanticFindings,
        ICandidateSemanticShadow semanticShadow,
        ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        var request = await requests.FindRequestForAdminAsync(requestId, cancellationToken);
        if (request is null)
        {
            return Results.NotFound();
        }

        var format = request.Formats.SingleOrDefault(candidate => candidate.Id == formatId);
        if (format is null)
        {
            return Results.NotFound();
        }

        var provider = await externalProviders.FindByProviderIdAsync(providerId, cancellationToken);
        if (provider is null or { IsArchived: true })
        {
            return Results.NotFound();
        }

        var work = await workLookup.FindAsync(request.WorkId, cancellationToken);
        if (work is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["request"] = ["The requested work is no longer available for provider lookup."]
            });
        }

        await links.LoadAsync(cancellationToken);
        var identity = new BookIdentity(
            work.Title, work.PrimaryAuthor, work.Isbn13s,
            work.Authors, work.Series, work.Language, work.PublicationYear, work.Publisher,
            work.AlternateTitles, work.SameLanguageTitles);

        IReadOnlyList<FulfillmentOption> options;
        try
        {
            options = await candidateChecker.FindForProviderAsync(
                provider, identity, format.MediaType, cancellationToken, administratorInitiated: true);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return Results.Problem(
                detail: links.IsRestricted(providerId) ? "The source could not be reached." :
                    $"{provider.DisplayName} could not be reached: {exception.Message}",
                statusCode: StatusCodes.Status502BadGateway);
        }

        // Shadow only: queue unsettled candidates for a background model review, and show any review already finished.
        // Neither step can change what is listed below.
        semanticShadow.Observe(requestId, options);
        var findings = await semanticFindings.FindLatestAsync(
            SemanticSubjectKind.Candidate,
            [.. options.Where(option => option.IdentityAssessment is not null).Select(option => CandidateSemanticEvidence.Digest(option.IdentityAssessment!)).Distinct()],
            cancellationToken);

        return Results.Ok(options.Select(option => new AdminProviderDebugCandidateResponse(
            option.ProviderResultId,
            links.Text(providerId, option.Title) ?? string.Empty,
            links.Text(providerId, option.Author),
            option.Language,
            option.Format,
            option.SizeBytes,
            option.PublicationYear,
            links.Text(providerId, option.Publisher),
            links.Text(providerId, option.ReleaseName),
            option.MatchBasis?.ToString(),
            option.RequiresLanguageConfirmation,
            option.RequiresReleaseConfirmation,
            links.Text(providerId, option.ReleaseConcern),
            links.Project(providerId, provider.Id, option.ProviderResultId, option.AdminInspectionUri?.ToString(), null),
            links.IsRestricted(providerId) ? null : ToIdentityEvidenceResponse(option),
            !links.IsRestricted(providerId) && option.IdentityAssessment is { } assessment && findings.TryGetValue(CandidateSemanticEvidence.Digest(assessment), out var finding)
                ? ToResponse(finding)
                : null,
            option.AdminInspectionUri is not null && links.IsRestricted(providerId))).ToArray());
    }

    private static AdminSemanticFindingResponse ToResponse(SemanticFinding finding) => new(
        finding.Outcome.ToString(), finding.Verdict,
        [.. CandidateSemanticAnalyzer.DeserializeClaims(finding.ClaimsJson)
            .Select(claim => new AdminSemanticClaimResponse(claim.Kind, claim.Stance, claim.EvidenceIds, claim.Note))],
        finding.FailureDetail, finding.DeterministicDecision, finding.Model, finding.IsCloud, finding.CreatedAtUtc);

    private static AdminCandidateIdentityEvidenceResponse? ToIdentityEvidenceResponse(FulfillmentOption option)
    {
        if (option.IdentityAssessment is not { } evidence) return null;
        return new(evidence.WorkIdentity.ToString(), option.AcquisitionAssessment?.Suitability.ToString() ?? "IdentityReview",
            evidence.RequestedMetadata.Title, evidence.RequestedMetadata.Author,
            evidence.TitleEvidence.State.ToString(), evidence.TitleEvidence.Observed,
            evidence.AuthorEvidence.Kind.ToString(), evidence.AuthorEvidence.DetectedAuthor,
            evidence.LanguageEvidence.ToString(), evidence.ReleaseEvidence.NormalizedRelease,
            evidence.ReleaseEvidence.Tokens ?? [],
            evidence.SeriesEvidence.Select(series => new AdminCandidateSeriesEvidenceResponse(
                series.State.ToString(), series.Name, series.ExpectedPosition, series.ObservedPosition)).ToArray(),
            evidence.ReleaseEvidence.UnexplainedTokens, evidence.Contradictions,
            evidence.Conditions.Select(condition => condition.Reason).ToArray(), evidence.Reasons,
            evidence.ReleaseEvidence.Part?.Number, evidence.ReleaseEvidence.Part?.Total,
            evidence.Findings.Select(finding => new AdminCandidateEvidenceFindingResponse(
                finding.Id, finding.Code, finding.Polarity.ToString(), finding.Text)).ToArray());
    }

    /// <summary>Approves a wrong-copy report: removes the delivered copy from the library and puts the book back in the queue.</summary>
    private static async Task<IResult> ApproveReplacementAsync(
        Guid requestId, FamilyLibrarian.Application.Upgrades.WrongCopyReplacementService replacement, bool? removedByHand, CancellationToken cancellationToken)
    {
        return ToResult(await replacement.ApproveAsync(requestId, removedByHand ?? false, cancellationToken));
    }

    /// <summary>Replaces delivered formats of one request the administrator found to be the wrong book.</summary>
    private static async Task<IResult> ReplaceCopyAsync(
        Guid requestId, ReplaceWrongCopyRequest request,
        FamilyLibrarian.Application.Upgrades.WrongCopyReplacementService replacement, bool? removedByHand, CancellationToken cancellationToken) =>
        ToResult(await replacement.ReplaceForRequestAsync(
            requestId, request.FormatIds ?? [], removedByHand ?? false, cancellationToken));

    private static async Task<IResult> DeliveredForOthersAsync(
        Guid workId, FamilyLibrarian.Application.Upgrades.WrongCopyReplacementService replacement,
        CancellationToken cancellationToken) =>
        Results.Ok((await replacement.DeliveredForOthersAsync(workId, cancellationToken))
            .Select(copy => new DeliveredForOthersResponse(copy.RequestId, copy.MediaType.ToString())).ToArray());

    private static IResult ToResult(FamilyLibrarian.Application.Upgrades.LibraryUpgradeAdminResult result)
    {
        return result switch
        {
            { Succeeded: true } => Results.NoContent(),
            { Forbidden: true } => Results.StatusCode(StatusCodes.Status403Forbidden),
            { NotFound: true } => Results.NotFound(),
            // The same shape every other admin action uses: the client reads the reason from "errors", not from "detail".
            _ => Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["request"] = [result.Error ?? "That request could not be updated."]
            }, extensions: result.CanConfirmRemoved
                ? new Dictionary<string, object?> { ["canConfirmRemoved"] = true }
                : null)
        };
    }

    private static async Task<IResult> ChangeAdminRequestStatusAsync(
        Guid requestId,
        ChangeBookRequestStatusRequest request,
        BookRequestService requests,
        ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<RequestStatus>(request.Status, ignoreCase: true, out var status) ||
            !Enum.IsDefined(status))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["status"] = ["That is not a request status."]
            });
        }

        if (request.ExpectedVersion is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["expectedVersion"] = ["Reload the request before changing its status."]
            });
        }

        var result = await requests.AdminTransitionAsync(
            requestId,
            status,
            request.Reason,
            request.ExpectedVersion.Value,
            cancellationToken);

        return await ToAdminCommandResult(result, requestId, requests, links, cancellationToken);
    }

    private static async Task<IResult> SetAdminRequestNoteAsync(
        Guid requestId,
        SetAdminBookRequestNoteRequest request,
        BookRequestService requests,
        ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        var result = await requests.SetAdminNoteAsync(
            requestId,
            request.Note,
            request.ExpectedVersion,
            cancellationToken);

        return await ToAdminCommandResult(result, requestId, requests, links, cancellationToken);
    }

    private static async Task<IResult> ManualImportAsync(
        Guid requestId,
        Guid formatId,
        HttpRequest request,
        ManualImportService manualImport,
        AutomatedSecurityPipeline securityPipeline,
        ManualImportPolicy policy,
        CancellationToken cancellationToken)
    {
        // Deliberately not bound as [FromForm]/IFormFile: minimal-API model binding
        // for those runs before any endpoint filter or handler code executes, which
        // would already have buffered the whole body to a temp file before this
        // method could enforce a size limit. Reading the multipart body by hand lets
        // the size cap below apply before a single byte is accepted.
        if (!request.HasFormContentType)
        {
            return Results.BadRequest();
        }

        var sizeFeature = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false })
        {
            sizeFeature.MaxRequestBodySize = policy.MaxUploadSizeBytes;
        }

        var boundary = Microsoft.Net.Http.Headers.MediaTypeHeaderValue.Parse(request.ContentType).Boundary.Value;
        if (string.IsNullOrEmpty(boundary))
        {
            return Results.BadRequest();
        }

        var reader = new MultipartReader(boundary, request.Body);
        for (var section = await reader.ReadNextSectionAsync(cancellationToken);
            section is not null;
            section = await reader.ReadNextSectionAsync(cancellationToken))
        {
            var fileSection = section.AsFileSection();
            if (fileSection is null)
            {
                continue;
            }

            var fileName = fileSection.FileName;
            if (string.IsNullOrEmpty(fileName))
            {
                return Results.BadRequest();
            }

            ManualImportResult result;
            try
            {
                result = await manualImport.ImportAsync(
                    requestId,
                    formatId,
                    fileSection.FileStream ?? section.Body,
                    fileName,
                    cancellationToken);

                // Every successful upload is evaluated immediately. A clean,
                // valid result is trusted and dispatched by the policy; only
                // failed or inconclusive evaluations need follow-up.
                if (result.Outcome == ManualImportOutcome.Success)
                {
                    await securityPipeline.EvaluateAsync(result.MediaAssetId!.Value, cancellationToken);
                }
            }
            catch (BadHttpRequestException)
            {
                // The body exceeded the size limit set above.
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            return ToManualImportResult(result);
        }

        // No file section was present in the form.
        return Results.BadRequest();
    }

    private static async Task<IResult> AcquireDirectAsync(
        Guid requestId,
        Guid formatId,
        string providerId,
        string providerResultId,
        DirectAcquisitionSecurityService acquisitions,
        IProviderAttemptRepository providerAttempts,
        IClock clock,
        CancellationToken cancellationToken,
        bool confirmLowConfidenceMatch = false,
        bool acknowledgeCompetingDownload = false,
        bool supervisedSearch = false)
    {
        var (acquired, identityFailure) = await acquisitions.AcquireEvaluateAndVerifyAsync(
            requestId, formatId, providerId, providerResultId, cancellationToken, confirmLowConfidenceMatch,
            administratorInitiated: true, acknowledgeCompetingDownload: acknowledgeCompetingDownload,
            supervisedSearch: supervisedSearch);
        var result = identityFailure is null ? acquired : ManualImportResult.Invalid(
            $"The downloaded file was held for identity review. {identityFailure} Open Security scans to review it.");

        if (result.IsQuestionOrRefusalNotFailure)
        {
            // Nothing was started and nothing went wrong: the administrator is asked to confirm, or the source's own
            // policy refused the copy before it was sent. Neither is source activity, and recording one as a failure
            // would raise a false "Failed" row and source-attention count. A confirmed retry is recorded as usual.
            return ToManualImportResult(result);
        }

        // A librarian's manual "get free copy" click is still a provider
        // lookup; record it in the same ledger the automatic poller uses so
        // "Provider activity" and the Tasks dashboard's "Source and download
        // activity" don't go stale the moment an admin works around an
        // automatic failure by retrying manually — see ProviderAttempt.
        var attemptOutcome = result.Outcome switch
        {
            ManualImportOutcome.Success => ProviderAttemptOutcome.Acquired,
            ManualImportOutcome.AcquisitionInProgress => ProviderAttemptOutcome.Submitted,
            _ => ProviderAttemptOutcome.Failed
        };
        var attemptSummary = result.Outcome switch
        {
            ManualImportOutcome.Success => "A copy was manually fetched by a librarian and sent through the security pipeline.",
            ManualImportOutcome.AcquisitionInProgress => "A librarian started an acquisition; it is being tracked to completion.",
            _ => result.Error ?? "The manual fetch could not be completed."
        };
        providerAttempts.Add(new ProviderAttempt(
            requestId,
            formatId,
            providerId,
            attemptOutcome,
            attemptSummary,
            clock.UtcNow,
            nextEligibleCheckAtUtc: result.Outcome == ManualImportOutcome.TransferInterrupted
                ? clock.UtcNow.AddMinutes(2)
                : null,
            providerAcquisitionJobId: result.ProviderAcquisitionJobId).AsSourceFailure(result.SourceFailed));
        await providerAttempts.SaveChangesAsync(cancellationToken);

        return ToManualImportResult(result);
    }

    private static IResult ToManualImportResult(ManualImportResult result) => result.Outcome switch
    {
        ManualImportOutcome.Success => Results.Ok(
            new ManualImportResultResponse(result.AcquisitionJobId!.Value, result.MediaAssetId!.Value)),
        ManualImportOutcome.AcquisitionInProgress => Results.Accepted(
            value: new ManualAcquisitionInProgressResponse(result.ProviderAcquisitionJobId!.Value)),
        ManualImportOutcome.Invalid when result.SearchAgain || result.BlockingJobId is not null =>
            Results.Conflict(new { message = result.Error, result.SearchAgain, result.BlockingJobId }),
        ManualImportOutcome.DuplicateDetected or ManualImportOutcome.Deferred or ManualImportOutcome.PolicyBlocked =>
            Results.Conflict(new { message = result.Error }),
        ManualImportOutcome.LowConfidenceMatchConfirmationRequired => Results.Conflict(
            new { message = result.Error, requiresConfirmation = true }),
        ManualImportOutcome.ReleaseConfirmationRequired => Results.Conflict(
            new { message = result.Error, requiresConfirmation = true }),
        ManualImportOutcome.CompetingDownloadAcknowledgementRequired => Results.Conflict(
            new { message = result.Error, requiresCompetingAcknowledgement = true }),
        ManualImportOutcome.WaitingForSecurityScanner => Results.Problem(
            detail: result.Error,
            statusCode: StatusCodes.Status503ServiceUnavailable,
            type: "WAITING_FOR_SECURITY_SCANNER"),
        ManualImportOutcome.TransferInterrupted => Results.Problem(
            detail: result.Error,
            statusCode: StatusCodes.Status503ServiceUnavailable,
            type: "ACQUISITION_TRANSFER_INTERRUPTED"),
        _ => Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["file"] = [result.Error ?? "That file could not be imported."]
        })
    };

    private static async Task<IResult> ToAdminCommandResult(
        BookRequestCommandResult result,
        Guid requestId,
        BookRequestService requests,
        ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        if (result.Outcome == BookRequestCommandOutcome.Success)
        {
            var updated = await requests.GetForAdminAsync(requestId, cancellationToken);
            await links.LoadAsync(cancellationToken);
            return Results.Ok(ToAdminRequestResponse(updated!, links));
        }

        return result.Outcome switch
        {
            BookRequestCommandOutcome.NotFound => Results.NotFound(),
            BookRequestCommandOutcome.Unauthenticated => Results.Unauthorized(),
            BookRequestCommandOutcome.Conflict or BookRequestCommandOutcome.Restricted =>
                Results.Conflict(new { message = result.Error }),
            _ => Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["request"] = [result.Error ?? "That request could not be updated."]
            })
        };
    }

    private static AdminBookRequestResponse ToAdminRequestResponse(AdminBookRequestView request, ProviderBrowserLinks links) => new(
        RequestEndpoints.ToRequestResponse(
            request.Request,
            BookRequestService.AdminTransitionsFrom(request.Request.Status)
                .Where(status => !request.Request.RequiresManualFulfillment || status != RequestStatus.PendingAcquisition).ToArray(),
            administrator: true),
        request.RequesterDisplayName,
        request.RequesterEmail,
        request.StatusHistory
            .Select(history => new BookRequestStatusHistoryResponse(
                history.FromStatus?.ToString(),
                history.ToStatus.ToString(),
                history.Reason,
                history.OccurredAtUtc))
            .ToArray(),
        request.Participants?.Select(participant => new RequestParticipantResponse(
            participant.DisplayName, participant.Email, participant.Note, participant.Withdrawn)).ToArray(),
        request.ReviewCandidates?.Select(candidate => new AdminRequestReviewCandidateResponse(
            candidate.CandidateId,
            candidate.RequestFormatId,
            candidate.ProviderId,
            candidate.ProviderResultId,
            links.Text(candidate.ProviderId, candidate.Title, request.Request.WorkTitle)!,
            // Legacy fallback rows may have inherited the catalog author. They contain
            // no provenance that can establish this as a structured source claim.
            candidate.TitleIsRequestFallback ? null : links.Text(candidate.ProviderId, candidate.Author),
            links.Text(candidate.ProviderId, candidate.Language),
            links.Text(candidate.ProviderId, candidate.Details),
            links.Project(candidate.ProviderId, null, candidate.ProviderResultId, ResolveInspectionUri(candidate),
                ProviderBrowserLinkEndpoints.ReviewPath(request.Request.Id, candidate.CandidateId), candidate.CreatedAtUtc),
            links.Text(candidate.ProviderId, candidate.ReleaseName),
            candidate.TitleIsRequestFallback,
            !candidate.TitleIsRequestFallback && WorkTitlePlausibility.NamesRequestedWork(
                request.Request.WorkTitle,
                request.Request.Authors is { Count: > 0 } authors ? authors[0] : null,
                candidate.Title) ||
            ExternalReleaseNameEvidence.Evaluate(candidate.ReleaseName,
                [request.Request.WorkTitle],
                request.Request.Authors is { Count: > 0 } releaseAuthors ? releaseAuthors[0] : null,
                creditedAuthors: request.Request.Authors)
                .AssertsExpectedTitle,
            links.Text(candidate.ProviderId, candidate.SourceSummary),
            candidate.InspectionUri is not null && links.IsRestricted(candidate.ProviderId))).ToArray(),
        request.ProviderJobs?.Select(job => new AdminProviderJobProgressResponse(
            job.RequestFormatId, job.ProviderId, job.Phase, job.Percent, links.Text(job.ProviderId, job.Message))).ToArray());

    private static string? ResolveInspectionUri(AdminRequestReviewCandidateView candidate)
{
    if (!string.IsNullOrWhiteSpace(candidate.InspectionUri))
    {
        return candidate.InspectionUri;
    }

    // Older built-in-provider reviews predate AdminInspectionUri. Their
    // positive catalogue IDs are still sufficient to point an administrator at
    // the same public record; no opaque external-provider result is inferred.
    return candidate.ProviderId.Equals("gutendex", StringComparison.OrdinalIgnoreCase) &&
           int.TryParse(candidate.ProviderResultId, out var gutenbergId) && gutenbergId > 0
        ? $"https://www.gutenberg.org/ebooks/{gutenbergId}"
        : null;
    }
}
