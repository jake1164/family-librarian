using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Admission;

/// <summary>
/// What one command wants to add. <paramref name="NewUnits"/> are formats never accepted before: they use quota and
/// outstanding capacity and are charged to <paramref name="ChargedUserId"/>. <paramref name="ReopenedUnitOwners"/> names the
/// owner of each format brought back from a closed request: a retry, so it uses outstanding capacity but no quota.
/// </summary>
public sealed record AdmissionDemand(Guid ChargedUserId, int NewUnits, IReadOnlyList<Guid> ReopenedUnitOwners)
{
    public static AdmissionDemand New(Guid userId, int units) => new(userId, units, []);

    public int TotalUnits => NewUnits + ReopenedUnitOwners.Count;
}

public sealed record QuotaUsage(AcquisitionQuota Quota, int Used, DateTimeOffset ResetsAtUtc)
{
    public int? Remaining => Quota.Unlimited ? null : Math.Max(0, Quota.Limit - Used);
}

public sealed record CapacityUsage(CapacityLimit Limit, int Used)
{
    public int? Remaining => Limit.Unlimited ? null : Math.Max(0, Limit.Limit - Used);
}

/// <summary>What one account may see about its own allowance. It carries no household totals.</summary>
public sealed record AccountAcquisitionStatus(
    EffectiveAllowance Allowance,
    QuotaUsage Quota,
    CapacityUsage Outstanding,
    int AwaitingSource,
    string TimeZoneId,
    AcquisitionRestriction? Restriction);

/// <summary>The administrator's household-wide view. Counts are requested formats.</summary>
public sealed record AcquisitionCapacityOverview(
    QuotaUsage GlobalQuota,
    CapacityUsage GlobalOutstanding,
    int AwaitingSource,
    int Actionable,
    int Queued,
    int NeedsReview,
    int UnresolvedFailures,
    int ActiveWorkflows,
    int MaxConcurrentWorkflows,
    bool AcceptNewRequests,
    bool ProcessQueue,
    string TimeZoneId,
    IReadOnlyList<string> RequestRestrictions,
    IReadOnlyList<string> WorkflowRestrictions);

/// <summary>
/// Request admission: quotas, outstanding capacity and the capacity an "awaiting source" format must take back. Every check
/// that leads to new work holds the household-wide admission lock until the work is committed, so concurrent callers can
/// never both take the last place.
/// </summary>
public sealed class AcquisitionAdmissionService(IAcquisitionLimitStore store, IClock clock)
{
    /// <summary>
    /// Decides whether <paramref name="demand"/> fits, all of it or none of it. Must run inside the caller's transaction,
    /// which then also saves the work and its charges; nothing is written when a restriction is returned.
    /// </summary>
    public async Task<AcquisitionRestriction?> CheckAsync(
        AdmissionDemand demand, Guid viewerUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(demand);
        if (demand.TotalUnits == 0)
        {
            return null;
        }

        await store.LockAdmissionAsync(cancellationToken);
        return await EvaluateAsync(demand, viewerUserId, cancellationToken);
    }

    /// <summary>
    /// Who each format of a closed request would be counted against once it is open again, with
    /// <paramref name="rejoiningUserId"/> (if any) taking part again.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> OwnersAfterReopenAsync(
        BookRequest request, Guid? rejoiningUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var formats = request.Formats.Where(format => format.Status != RequestFormatStatus.Available).ToArray();
        var charged = await store.GetChargedUsersAsync(formats.Select(format => format.Id).ToArray(), cancellationToken);
        var participants = request.Participants.Select(participant => new OpenAcquisitionParticipant(
            participant.UserId, participant.WantsEbook, participant.WantsAudiobook, participant.JoinedAtUtc,
            participant.UserId == rejoiningUserId ? null : participant.WithdrawnAtUtc)).ToArray();
        return formats.Select(format => new OpenAcquisition(
            format.Id, request.Id, rejoiningUserId ?? request.UserId, format.MediaType, RequestStatus.PendingAcquisition,
            null, null, null, charged.TryGetValue(format.Id, out var owner) ? owner : null, participants).OwnerUserId).ToArray();
    }

    /// <summary>Records accepted new formats in the quota ledger, in the same transaction as the request itself.</summary>
    public void Charge(Guid userId, Guid requestId, IEnumerable<Guid> requestFormatIds)
    {
        var now = clock.UtcNow;
        foreach (var formatId in requestFormatIds)
        {
            store.AddCharge(new AcquisitionCharge(formatId, requestId, userId, now));
        }
    }

    /// <summary>
    /// Takes a format that was waiting for a source back into outstanding work, if the limits have room. Returns true at
    /// once for a format that already uses capacity. A false answer writes nothing: the request stays as it was. No quota
    /// is used, and the "accept new requests" pause does not apply, because this request was accepted long ago.
    /// </summary>
    public async Task<bool> TryResumeAsync(RequestFormat format, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (format.AwaitingSourceSinceUtc is null)
        {
            return true;
        }

        return await store.InAdmissionScopeAsync(async token =>
        {
            var snapshot = await LoadCapacityAsync(token);
            if (!snapshot.CanResume(format.Id))
            {
                return false;
            }

            format.ResumeAcquisition(clock.UtcNow);
            await store.SaveChangesAsync(token);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// An unlocked look ahead, so a source is not even searched for a format that could not proceed. Only
    /// <see cref="TryResumeAsync"/> decides.
    /// </summary>
    public async Task<bool> HasRoomToResumeAsync(RequestFormat format, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(format);
        return format.AwaitingSourceSinceUtc is null || (await LoadCapacityAsync(cancellationToken)).CanResume(format.Id);
    }

    /// <summary>The awaiting-source formats that could not resume now, so background passes can look past them.</summary>
    public async Task<IReadOnlyCollection<Guid>> ListCapacityDeferredFormatIdsAsync(CancellationToken cancellationToken)
    {
        var snapshot = await LoadCapacityAsync(cancellationToken);
        return snapshot.Open
            .Where(unit => !unit.UsesCapacity && !snapshot.CanResume(unit.RequestFormatId))
            .Select(unit => unit.RequestFormatId)
            .ToHashSet();
    }

    public async Task<AccountAcquisitionStatus> GetAccountStatusAsync(Guid userId, CancellationToken cancellationToken)
    {
        var settings = await ReadControlsAsync(cancellationToken);
        var allowance = EffectiveAllowance.Resolve(settings.Limits, await store.ReadAllowanceAsync(userId, cancellationToken));
        var zone = Zone(settings.TimeZoneId);
        var window = QuotaWindow.For(allowance.Quota.Period, zone, clock.UtcNow);
        var used = await store.CountChargesAsync(window.StartUtc, userId, cancellationToken);
        var mine = (await store.ListOpenAcquisitionsAsync(cancellationToken))
            .Where(unit => unit.OwnerUserId == userId)
            .ToArray();
        var restriction = await EvaluateAsync(AdmissionDemand.New(userId, 1), userId, cancellationToken);
        return new AccountAcquisitionStatus(
            allowance,
            new QuotaUsage(allowance.Quota, used, window.ResetsAtUtc),
            new CapacityUsage(allowance.Outstanding, mine.Count(unit => unit.UsesCapacity)),
            mine.Count(unit => !unit.UsesCapacity),
            zone.Id,
            restriction);
    }

    /// <summary>The household view. <paramref name="activeFormatIds"/> are the formats holding a workflow slot now.</summary>
    public async Task<AcquisitionCapacityOverview> GetOverviewAsync(
        IReadOnlyCollection<Guid> activeFormatIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(activeFormatIds);
        var settings = await ReadControlsAsync(cancellationToken);
        var limits = settings.Limits;
        var zone = Zone(settings.TimeZoneId);
        var window = QuotaWindow.For(limits.GlobalQuota.Period, zone, clock.UtcNow);
        var quotaUsed = await store.CountChargesAsync(window.StartUtc, null, cancellationToken);
        var open = await store.ListOpenAcquisitionsAsync(cancellationToken);
        var actionable = open.Where(unit => unit.UsesCapacity).ToArray();
        var ids = actionable.Select(unit => unit.RequestFormatId).ToArray();
        var withFile = (await store.ListFormatIdsWithLiveFileAsync(ids, cancellationToken)).ToHashSet();
        var failedDelivery = (await store.ListFormatIdsWithFailedDeliveryAsync(ids, cancellationToken)).ToHashSet();

        var failures = actionable.Count(unit =>
            unit.AcquisitionFailedAtUtc is not null ||
            failedDelivery.Contains(unit.RequestFormatId) ||
            unit.RequestStatus == RequestStatus.NeedsReview &&
            unit.ReviewCategory == RequestReviewCategory.SecurityOrIdentityFailure);
        var queued = actionable.Count(unit =>
            unit.RequestStatus == RequestStatus.PendingAcquisition &&
            !activeFormatIds.Contains(unit.RequestFormatId) &&
            !withFile.Contains(unit.RequestFormatId));

        var requestRestrictions = new List<string>();
        if (!settings.AcceptNewRequests)
        {
            requestRestrictions.Add("Accepting new requests is paused.");
        }

        if (!limits.GlobalQuota.Unlimited && quotaUsed >= limits.GlobalQuota.Limit)
        {
            requestRestrictions.Add("The global request quota is used up until it resets.");
        }

        if (!limits.GlobalOutstanding.Unlimited && actionable.Length >= limits.GlobalOutstanding.Limit)
        {
            requestRestrictions.Add(
                "The global outstanding limit is reached. New requests are rejected, and requests awaiting a source are not rechecked until there is room.");
        }

        var workflowRestrictions = new List<string>();
        if (!settings.ProcessQueue)
        {
            workflowRestrictions.Add("The acquisition queue is paused. No new workflow starts; running ones finish.");
        }

        if (activeFormatIds.Count >= limits.MaxConcurrentWorkflows)
        {
            workflowRestrictions.Add("Every acquisition workflow slot is in use. Other requests wait in the queue.");
        }

        return new AcquisitionCapacityOverview(
            new QuotaUsage(limits.GlobalQuota, quotaUsed, window.ResetsAtUtc),
            new CapacityUsage(limits.GlobalOutstanding, actionable.Length),
            open.Count - actionable.Length,
            actionable.Length,
            queued,
            actionable.Count(unit => unit.RequestStatus == RequestStatus.NeedsReview),
            failures,
            activeFormatIds.Count,
            limits.MaxConcurrentWorkflows,
            settings.AcceptNewRequests,
            settings.ProcessQueue,
            zone.Id,
            requestRestrictions,
            workflowRestrictions);
    }

    private async Task<AcquisitionRestriction?> EvaluateAsync(
        AdmissionDemand demand, Guid viewerUserId, CancellationToken cancellationToken)
    {
        var settings = await ReadControlsAsync(cancellationToken);
        if (!settings.AcceptNewRequests)
        {
            return AcquisitionRestriction.Paused();
        }

        var limits = settings.Limits;
        var zone = Zone(settings.TimeZoneId);
        var allowances = new Dictionary<Guid, EffectiveAllowance>();

        async Task<EffectiveAllowance> AllowanceOfAsync(Guid userId)
        {
            if (!allowances.TryGetValue(userId, out var found))
            {
                found = EffectiveAllowance.Resolve(limits, await store.ReadAllowanceAsync(userId, cancellationToken));
                allowances[userId] = found;
            }

            return found;
        }

        if (demand.NewUnits > 0)
        {
            var own = (await AllowanceOfAsync(demand.ChargedUserId)).Quota;
            if (!own.Unlimited)
            {
                var window = QuotaWindow.For(own.Period, zone, clock.UtcNow);
                var used = await store.CountChargesAsync(window.StartUtc, demand.ChargedUserId, cancellationToken);
                if (used + demand.NewUnits > own.Limit)
                {
                    return AcquisitionRestriction.UserQuota(
                        own, used, demand.NewUnits, window.ResetsAtUtc, zone, demand.ChargedUserId == viewerUserId);
                }
            }

            if (!limits.GlobalQuota.Unlimited)
            {
                var window = QuotaWindow.For(limits.GlobalQuota.Period, zone, clock.UtcNow);
                var used = await store.CountChargesAsync(window.StartUtc, null, cancellationToken);
                if (used + demand.NewUnits > limits.GlobalQuota.Limit)
                {
                    return AcquisitionRestriction.GlobalQuota(limits.GlobalQuota, used, window.ResetsAtUtc, zone);
                }
            }
        }

        var counted = (await store.ListOpenAcquisitionsAsync(cancellationToken))
            .Where(unit => unit.UsesCapacity)
            .ToArray();
        var wanted = Enumerable.Repeat(demand.ChargedUserId, demand.NewUnits)
            .Concat(demand.ReopenedUnitOwners)
            .GroupBy(owner => owner);
        foreach (var group in wanted)
        {
            var limit = (await AllowanceOfAsync(group.Key)).Outstanding;
            var used = counted.Count(unit => unit.OwnerUserId == group.Key);
            if (!limit.HasRoomFor(used, group.Count()))
            {
                return AcquisitionRestriction.UserOutstanding(limit, used, group.Key == viewerUserId);
            }
        }

        return limits.GlobalOutstanding.HasRoomFor(counted.Length, demand.TotalUnits)
            ? null
            : AcquisitionRestriction.GlobalOutstanding();
    }

    private async Task<CapacitySnapshot> LoadCapacityAsync(CancellationToken cancellationToken)
    {
        var limits = (await ReadControlsAsync(cancellationToken)).Limits;
        var overrides = (await store.ListAllowancesAsync(cancellationToken)).ToDictionary(allowance => allowance.UserId);
        return new CapacitySnapshot(limits, overrides, await store.ListOpenAcquisitionsAsync(cancellationToken));
    }

    private async Task<AcquisitionControlSettings> ReadControlsAsync(CancellationToken cancellationToken) =>
        await store.ReadSettingsAsync(cancellationToken) ?? new AcquisitionControlSettings(clock.UtcNow);

    /// <summary>A zone this host no longer knows (a restored or moved database) counts in UTC rather than stopping admission.</summary>
    private static TimeZoneInfo Zone(string timeZoneId) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var zone) ? zone : TimeZoneInfo.Utc;

    private sealed record CapacitySnapshot(
        AcquisitionLimitValues Limits,
        IReadOnlyDictionary<Guid, UserAcquisitionAllowance> Overrides,
        IReadOnlyList<OpenAcquisition> Open)
    {
        public bool CanResume(Guid requestFormatId)
        {
            var unit = Open.FirstOrDefault(candidate => candidate.RequestFormatId == requestFormatId);
            if (unit is null)
            {
                return false;
            }

            var counted = Open.Where(candidate => candidate.UsesCapacity).ToArray();
            var owner = unit.OwnerUserId;
            var allowance = EffectiveAllowance.Resolve(Limits, Overrides.GetValueOrDefault(owner));
            return allowance.Outstanding.HasRoomFor(counted.Count(candidate => candidate.OwnerUserId == owner), 1) &&
                Limits.GlobalOutstanding.HasRoomFor(counted.Length, 1);
        }
    }
}
