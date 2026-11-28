using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;

namespace FamilyLibrarian.Application.Admission;

public sealed record AcquisitionLimitSettingsView(
    AcquisitionLimitValues Values,
    AcquisitionLimitValues FactoryDefaults,
    bool IsCustomized,
    string TimeZoneId,
    string DefaultTimeZoneId,
    bool AcceptNewRequests,
    bool ProcessQueue);

public sealed record AllowanceChange(
    AllowanceMode QuotaMode, int QuotaLimit, QuotaPeriod QuotaPeriod, AllowanceMode OutstandingMode, int OutstandingLimit);

public sealed record AccountAllowanceView(
    Guid UserId, AllowanceChange Configured, EffectiveAllowance Effective);

public sealed record AcquisitionSettingsResult(bool Succeeded, bool Forbidden, bool NotFound, IReadOnlyList<string> Problems)
{
    public static AcquisitionSettingsResult Ok() => new(true, false, false, []);

    public static AcquisitionSettingsResult NotAllowed() => new(false, true, false, []);

    public static AcquisitionSettingsResult Missing() => new(false, false, true, []);

    public static AcquisitionSettingsResult Invalid(IReadOnlyList<string> problems) => new(false, false, false, problems);
}

/// <summary>
/// The administrator's side of acquisition limits: system limits, the two pause controls and per-account allowances. Every
/// method requires an administrator and audits what changed. Lowering a limit never cancels, deletes or stops anything:
/// it only affects what is admitted or started next.
/// </summary>
public sealed class AcquisitionLimitSettingsService(
    IAcquisitionLimitStore store,
    ICurrentUser currentUser,
    ICurrentAdministrator administrator,
    IAuditWriter audit,
    IClock clock,
    IAutomaticFulfillmentSignal? fulfillmentSignal = null)
{
    private bool IsAdmin => currentUser.UserId is not null && administrator.IsAdministrator;

    public async Task<(bool Forbidden, AcquisitionLimitSettingsView? View)> GetAsync(CancellationToken cancellationToken)
    {
        if (!IsAdmin) return (true, null);
        return (false, View(await store.ReadSettingsAsync(cancellationToken) ?? new AcquisitionControlSettings(clock.UtcNow)));
    }

    public async Task<AcquisitionSettingsResult> UpdateLimitsAsync(
        AcquisitionLimitValues values, string? timeZoneId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (!IsAdmin) return AcquisitionSettingsResult.NotAllowed();

        var problems = values.Problems().ToList();
        var zone = timeZoneId?.Trim() ?? string.Empty;
        if (zone.Length is 0 or > AcquisitionControlSettings.MaxTimeZoneIdLength ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
        {
            problems.Add("Quota time zone must be a time zone name this server knows, such as UTC or America/New_York.");
        }

        if (problems.Count > 0) return AcquisitionSettingsResult.Invalid(problems);

        var change = await store.InAdmissionScopeAsync(async token =>
        {
            var row = await store.GetSettingsForUpdateAsync(clock.UtcNow, token);
            var before = new { Limits = row.Limits, row.TimeZoneId };
            row.SetLimits(values, zone, currentUser.UserId, clock.UtcNow);
            await store.SaveChangesAsync(token);
            return before;
        }, cancellationToken);

        await audit.WriteAsync(AuditActions.AcquisitionLimitsChanged, AuditSubjectTypes.AcquisitionControls, null,
            new { Previous = change, Current = new { Limits = values, TimeZoneId = zone } }, cancellationToken);
        // A raised limit lets waiting work start now rather than at the next sweep.
        fulfillmentSignal?.Request();
        return AcquisitionSettingsResult.Ok();
    }

    public Task<AcquisitionSettingsResult> SetAcceptNewRequestsAsync(bool accept, CancellationToken cancellationToken) =>
        SetControlAsync("AcceptNewRequests", accept, (row, at) => row.SetAcceptNewRequests(accept, currentUser.UserId, at), cancellationToken);

    public Task<AcquisitionSettingsResult> SetProcessQueueAsync(bool process, CancellationToken cancellationToken) =>
        SetControlAsync("ProcessQueue", process, (row, at) => row.SetProcessQueue(process, currentUser.UserId, at), cancellationToken);

    public async Task<(bool Forbidden, IReadOnlyList<AccountAllowanceView> Accounts)> ListAllowancesAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        if (!IsAdmin) return (true, []);
        var limits = (await store.ReadSettingsAsync(cancellationToken))?.Limits ?? AcquisitionLimitValues.FactoryDefaults;
        var saved = (await store.ListAllowancesAsync(cancellationToken)).ToDictionary(allowance => allowance.UserId);
        return (false, userIds.Select(userId => AllowanceView(limits, userId, saved.GetValueOrDefault(userId))).ToArray());
    }

    public async Task<AcquisitionSettingsResult> SetAllowanceAsync(
        Guid userId, AllowanceChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (!IsAdmin) return AcquisitionSettingsResult.NotAllowed();
        var problems = UserAcquisitionAllowance.Problems(
            change.QuotaMode, change.QuotaLimit, change.QuotaPeriod, change.OutstandingMode, change.OutstandingLimit);
        if (problems.Count > 0) return AcquisitionSettingsResult.Invalid(problems);
        if (!await store.UserExistsAsync(userId, cancellationToken)) return AcquisitionSettingsResult.Missing();

        await store.InAdmissionScopeAsync(async token =>
        {
            var row = await store.FindAllowanceForUpdateAsync(userId, token);
            var isNew = row is null;
            row ??= new UserAcquisitionAllowance(userId, clock.UtcNow);
            row.Set(change.QuotaMode, change.QuotaLimit, change.QuotaPeriod,
                change.OutstandingMode, change.OutstandingLimit, currentUser.UserId, clock.UtcNow);
            if (row.InheritsEverything)
            {
                if (!isNew) store.RemoveAllowance(row);
            }
            else if (isNew)
            {
                store.AddAllowance(row);
            }

            await store.SaveChangesAsync(token);
            return true;
        }, cancellationToken);

        await audit.WriteAsync(AuditActions.AccountAcquisitionAllowanceChanged, AuditSubjectTypes.Account, userId.ToString(),
            new
            {
                UserId = userId,
                QuotaMode = change.QuotaMode.ToString(),
                change.QuotaLimit,
                QuotaPeriod = change.QuotaPeriod.ToString(),
                OutstandingMode = change.OutstandingMode.ToString(),
                change.OutstandingLimit
            }, cancellationToken);
        fulfillmentSignal?.Request();
        return AcquisitionSettingsResult.Ok();
    }

    private async Task<AcquisitionSettingsResult> SetControlAsync(
        string control, bool value, Action<AcquisitionControlSettings, DateTimeOffset> apply, CancellationToken cancellationToken)
    {
        if (!IsAdmin) return AcquisitionSettingsResult.NotAllowed();
        await store.InAdmissionScopeAsync(async token =>
        {
            var row = await store.GetSettingsForUpdateAsync(clock.UtcNow, token);
            apply(row, clock.UtcNow);
            await store.SaveChangesAsync(token);
            return true;
        }, cancellationToken);
        await audit.WriteAsync(AuditActions.AcquisitionControlsChanged, AuditSubjectTypes.AcquisitionControls, null,
            new { Control = control, Enabled = value }, cancellationToken);
        if (value) fulfillmentSignal?.Request();
        return AcquisitionSettingsResult.Ok();
    }

    private static AcquisitionLimitSettingsView View(AcquisitionControlSettings settings) => new(
        settings.Limits, AcquisitionLimitValues.FactoryDefaults, settings.LimitsCustomized, settings.TimeZoneId,
        AcquisitionControlSettings.DefaultTimeZoneId, settings.AcceptNewRequests, settings.ProcessQueue);

    private static AccountAllowanceView AllowanceView(AcquisitionLimitValues limits, Guid userId, UserAcquisitionAllowance? saved) => new(
        userId,
        new AllowanceChange(
            saved?.QuotaMode ?? AllowanceMode.Inherit, saved?.QuotaLimit ?? 0, saved?.QuotaPeriod ?? QuotaPeriod.Daily,
            saved?.OutstandingMode ?? AllowanceMode.Inherit, saved?.OutstandingLimit ?? 0),
        EffectiveAllowance.Resolve(limits, saved));
}
