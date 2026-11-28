using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Accounts;
using FamilyLibrarian.Application.Admission;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Web.Endpoints;

internal static class AcquisitionLimitEndpoints
{
    public static void MapAcquisitionLimitEndpoints(this IEndpointRouteBuilder app)
    {
        // A member's own allowance: the account comes from the signed-in user, never from the request.
        app.MapGet("/api/v1/me/acquisition-allowance", GetMyAllowanceAsync)
            .RequireAuthorization();

        // Limits, pause controls, household capacity and other accounts' allowances are administrator-only.
        var admin = app.MapGroup("/api/v1/admin/acquisition")
            .RequireAuthorization("Admin")
            .AddEndpointFilter<AntiforgeryEndpointFilter>();

        admin.MapGet("/limits", GetLimitsAsync);
        admin.MapPut("/limits", UpdateLimitsAsync);
        admin.MapPut("/controls/accept-new-requests", SetAcceptNewRequestsAsync);
        admin.MapPut("/controls/process-queue", SetProcessQueueAsync);
        admin.MapGet("/capacity", GetCapacityAsync);
        admin.MapGet("/allowances", ListAllowancesAsync);
        admin.MapPut("/allowances/{userId:guid}", SetAllowanceAsync);
    }

    private static async Task<IResult> GetMyAllowanceAsync(
        AcquisitionAdmissionService admission, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Results.Unauthorized();
        }

        var status = await admission.GetAccountStatusAsync(userId, cancellationToken);
        return Results.Ok(new MyAcquisitionAllowanceResponse(
            ToDto(status.Quota.Quota),
            status.Quota.Used,
            status.Quota.Remaining,
            status.Quota.ResetsAtUtc,
            ToDto(status.Outstanding.Limit),
            status.Outstanding.Used,
            status.Outstanding.Remaining,
            status.AwaitingSource,
            status.TimeZoneId,
            ToDto(status.Restriction)));
    }

    private static async Task<IResult> GetLimitsAsync(
        AcquisitionLimitSettingsService settings, CancellationToken cancellationToken)
    {
        var (forbidden, view) = await settings.GetAsync(cancellationToken);
        return forbidden ? Results.Forbid() : Results.Ok(ToResponse(view!));
    }

    private static async Task<IResult> UpdateLimitsAsync(
        UpdateAcquisitionLimitsRequest request,
        AcquisitionLimitSettingsService settings,
        CancellationToken cancellationToken)
    {
        if (!TryParse(request.Values, out var values))
        {
            return Invalid("limits", ["Choose a period of Daily, Weekly or Monthly, and give every limit."]);
        }

        var result = await settings.UpdateLimitsAsync(values!, request.TimeZoneId, cancellationToken);
        return await ToLimitsResultAsync(result, settings, cancellationToken);
    }

    private static async Task<IResult> SetAcceptNewRequestsAsync(
        SetAcquisitionControlRequest request, AcquisitionLimitSettingsService settings, CancellationToken cancellationToken) =>
        await ToLimitsResultAsync(
            await settings.SetAcceptNewRequestsAsync(request.Enabled, cancellationToken), settings, cancellationToken);

    private static async Task<IResult> SetProcessQueueAsync(
        SetAcquisitionControlRequest request, AcquisitionLimitSettingsService settings, CancellationToken cancellationToken) =>
        await ToLimitsResultAsync(
            await settings.SetProcessQueueAsync(request.Enabled, cancellationToken), settings, cancellationToken);

    private static async Task<IResult> GetCapacityAsync(
        AcquisitionAdmissionService admission, AcquisitionWorkflowGate workflows, CancellationToken cancellationToken)
    {
        var overview = await admission.GetOverviewAsync(
            await workflows.ListActiveAsync(cancellationToken), cancellationToken);
        return Results.Ok(new AcquisitionCapacityResponse(
            ToDto(overview.GlobalQuota.Quota),
            overview.GlobalQuota.Used,
            overview.GlobalQuota.Remaining,
            overview.GlobalQuota.ResetsAtUtc,
            ToDto(overview.GlobalOutstanding.Limit),
            overview.GlobalOutstanding.Used,
            overview.AwaitingSource,
            overview.Actionable,
            overview.Queued,
            overview.NeedsReview,
            overview.UnresolvedFailures,
            overview.ActiveWorkflows,
            overview.MaxConcurrentWorkflows,
            overview.AcceptNewRequests,
            overview.ProcessQueue,
            overview.TimeZoneId,
            overview.RequestRestrictions,
            overview.WorkflowRestrictions));
    }

    private static async Task<IResult> ListAllowancesAsync(
        AcquisitionLimitSettingsService settings, AccountAdminService accounts, CancellationToken cancellationToken)
    {
        var userIds = (await accounts.ListAsync(cancellationToken)).Select(account => account.Id).ToArray();
        var (forbidden, allowances) = await settings.ListAllowancesAsync(userIds, cancellationToken);
        return forbidden
            ? Results.Forbid()
            : Results.Ok(new AccountAllowanceListResponse(allowances.Select(ToResponse).ToArray()));
    }

    private static async Task<IResult> SetAllowanceAsync(
        Guid userId,
        AccountAllowanceDto request,
        AcquisitionLimitSettingsService settings,
        CancellationToken cancellationToken)
    {
        if (!TryParseName<AllowanceMode>(request.QuotaMode, out var quotaMode) ||
            !TryParseName<AllowanceMode>(request.OutstandingMode, out var outstandingMode) ||
            !TryParseName<QuotaPeriod>(request.QuotaPeriod, out var period))
        {
            return Invalid("allowance", ["Choose inherit, custom or unlimited, and a period of Daily, Weekly or Monthly."]);
        }

        var result = await settings.SetAllowanceAsync(userId, new AllowanceChange(
            quotaMode, request.QuotaLimit, period, outstandingMode, request.OutstandingLimit), cancellationToken);
        if (result.Forbidden) return Results.Forbid();
        if (result.NotFound) return Results.NotFound();
        if (!result.Succeeded) return Invalid("allowance", result.Problems);
        var (_, saved) = await settings.ListAllowancesAsync([userId], cancellationToken);
        return Results.Ok(ToResponse(saved[0]));
    }

    private static async Task<IResult> ToLimitsResultAsync(
        AcquisitionSettingsResult result, AcquisitionLimitSettingsService settings, CancellationToken cancellationToken)
    {
        if (result.Forbidden) return Results.Forbid();
        if (!result.Succeeded) return Invalid("limits", result.Problems);
        var (_, view) = await settings.GetAsync(cancellationToken);
        return Results.Ok(ToResponse(view!));
    }

    private static IResult Invalid(string field, IReadOnlyList<string> problems) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [.. problems] });

    internal static AcquisitionRestrictionDto? ToDto(AcquisitionRestriction? restriction) => restriction is null
        ? null
        : new AcquisitionRestrictionDto(restriction.Code.ToString(), restriction.Message, restriction.ResetsAtUtc);

    private static AcquisitionQuotaDto ToDto(AcquisitionQuota quota) =>
        new(quota.Unlimited, quota.Limit, quota.Period.ToString());

    private static AcquisitionCapacityLimitDto ToDto(CapacityLimit limit) => new(limit.Unlimited, limit.Limit);

    private static AcquisitionLimitValuesDto ToDto(AcquisitionLimitValues values) => new(
        ToDto(values.GlobalQuota), ToDto(values.GlobalOutstanding), values.MaxConcurrentWorkflows,
        ToDto(values.UserQuota), ToDto(values.UserOutstanding));

    private static AcquisitionLimitSettingsResponse ToResponse(AcquisitionLimitSettingsView view) => new(
        ToDto(view.Values), ToDto(view.FactoryDefaults), view.IsCustomized, view.TimeZoneId, view.DefaultTimeZoneId,
        view.AcceptNewRequests, view.ProcessQueue,
        new AcquisitionLimitBoundsDto(
            AcquisitionLimitValues.MaxQuota, AcquisitionLimitValues.MaxOutstanding,
            AcquisitionLimitValues.MinConcurrency, AcquisitionLimitValues.MaxConcurrency));

    private static AccountAllowanceResponse ToResponse(AccountAllowanceView view) => new(
        view.UserId,
        new AccountAllowanceDto(
            view.Configured.QuotaMode.ToString(), view.Configured.QuotaLimit, view.Configured.QuotaPeriod.ToString(),
            view.Configured.OutstandingMode.ToString(), view.Configured.OutstandingLimit),
        ToDto(view.Effective.Quota), view.Effective.QuotaInherited,
        ToDto(view.Effective.Outstanding), view.Effective.OutstandingInherited);

    private static bool TryParse(AcquisitionLimitValuesDto? dto, out AcquisitionLimitValues? values)
    {
        values = null;
        if (dto is not { GlobalQuota: not null, GlobalOutstanding: not null, UserQuota: not null, UserOutstanding: not null } ||
            !TryParseName<QuotaPeriod>(dto.GlobalQuota.Period, out var globalPeriod) ||
            !TryParseName<QuotaPeriod>(dto.UserQuota.Period, out var userPeriod))
        {
            return false;
        }

        values = new AcquisitionLimitValues(
            new AcquisitionQuota(dto.GlobalQuota.Unlimited, dto.GlobalQuota.Limit, globalPeriod),
            new CapacityLimit(dto.GlobalOutstanding.Unlimited, dto.GlobalOutstanding.Limit),
            dto.MaxConcurrentWorkflows,
            new AcquisitionQuota(dto.UserQuota.Unlimited, dto.UserQuota.Limit, userPeriod),
            new CapacityLimit(dto.UserOutstanding.Unlimited, dto.UserOutstanding.Limit));
        return true;
    }

    private static bool TryParseName<TEnum>(string? value, out TEnum parsed) where TEnum : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out parsed) && Enum.IsDefined(parsed) &&
        !int.TryParse(value, out _);
}
