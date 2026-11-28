namespace FamilyLibrarian.Domain.Acquisition;

/// <summary>The calendar period a request quota is counted over.</summary>
public enum QuotaPeriod
{
    Daily = 1,
    Weekly = 2,
    Monthly = 3
}

/// <summary>Whether one account allowance follows the default, has its own value, or has no limit.</summary>
public enum AllowanceMode
{
    Inherit = 1,
    Custom = 2,
    Unlimited = 3
}

/// <summary>
/// How many new acquisitions may be accepted per <see cref="Period"/>. "No limit" is the explicit <see cref="Unlimited"/>
/// flag, never a special number: a <see cref="Limit"/> of zero means no new acquisitions at all.
/// </summary>
public sealed record AcquisitionQuota(bool Unlimited, int Limit, QuotaPeriod Period)
{
    public static AcquisitionQuota Of(int limit, QuotaPeriod period) => new(false, limit, period);

    public static AcquisitionQuota NoLimit(QuotaPeriod period = QuotaPeriod.Daily) => new(true, 0, period);
}

/// <summary>How many acquisitions may be outstanding at once, with the same explicit "no limit" flag as <see cref="AcquisitionQuota"/>.</summary>
public sealed record CapacityLimit(bool Unlimited, int Limit)
{
    public static CapacityLimit Of(int limit) => new(false, limit);

    public static readonly CapacityLimit NoLimit = new(true, 0);

    /// <summary>Whether <paramref name="additional"/> more units fit beside the <paramref name="used"/> ones.</summary>
    public bool HasRoomFor(int used, int additional) => Unlimited || used + (long)additional <= Limit;
}

/// <summary>The system-wide limits and the default allowance of every account without its own.</summary>
public sealed record AcquisitionLimitValues(
    AcquisitionQuota GlobalQuota,
    CapacityLimit GlobalOutstanding,
    int MaxConcurrentWorkflows,
    AcquisitionQuota UserQuota,
    CapacityLimit UserOutstanding)
{
    public const int MaxQuota = 100_000;
    public const int MaxOutstanding = 10_000;
    public const int MinConcurrency = 1;
    public const int MaxConcurrency = 50;

    /// <summary>The product defaults. They are starting points, not measured capacity recommendations.</summary>
    public static readonly AcquisitionLimitValues FactoryDefaults = new(
        AcquisitionQuota.Of(200, QuotaPeriod.Daily),
        CapacityLimit.Of(100),
        5,
        AcquisitionQuota.Of(50, QuotaPeriod.Daily),
        CapacityLimit.Of(50));

    /// <summary>Every value outside its limits, by name, for a message an administrator can act on.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        CheckQuota(problems, "Global request quota", GlobalQuota);
        CheckCapacity(problems, "Global outstanding limit", GlobalOutstanding);
        if (MaxConcurrentWorkflows is < MinConcurrency or > MaxConcurrency)
        {
            problems.Add($"Concurrent acquisition workflows must be between {MinConcurrency} and {MaxConcurrency}.");
        }

        CheckQuota(problems, "Default user request quota", UserQuota);
        CheckCapacity(problems, "Default user outstanding limit", UserOutstanding);
        return problems;
    }

    internal static void CheckQuota(List<string> problems, string label, AcquisitionQuota quota)
    {
        if (!Enum.IsDefined(quota.Period))
        {
            problems.Add($"{label} needs a period of day, week or month.");
        }

        if (!quota.Unlimited && quota.Limit is < 0 or > MaxQuota)
        {
            problems.Add($"{label} must be between 0 and {MaxQuota}, or unlimited.");
        }
    }

    internal static void CheckCapacity(List<string> problems, string label, CapacityLimit limit)
    {
        if (!limit.Unlimited && limit.Limit is < 0 or > MaxOutstanding)
        {
            problems.Add($"{label} must be between 0 and {MaxOutstanding}, or unlimited.");
        }
    }
}

/// <summary>
/// The administrator's saved acquisition controls: one row under a fixed key, created the first time anything is saved.
/// While <see cref="LimitsCustomized"/> is false the stored limit columns are ignored and the factory defaults apply, so
/// pausing the queue never freezes the defaults of the release that happened to create the row.
/// </summary>
public sealed class AcquisitionControlSettings
{
    public static readonly Guid SingletonId = new("7c4d1e9a-2b3f-4a6c-8d15-9e0f2a7b4c31");

    public const string DefaultTimeZoneId = "UTC";
    public const int MaxTimeZoneIdLength = 64;

    private AcquisitionControlSettings()
    {
    }

    public AcquisitionControlSettings(DateTimeOffset createdAtUtc)
    {
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = createdAtUtc;
        Store(AcquisitionLimitValues.FactoryDefaults);
    }

    public Guid Id { get; private set; } = SingletonId;

    public bool AcceptNewRequests { get; private set; } = true;

    public bool ProcessQueue { get; private set; } = true;

    public bool LimitsCustomized { get; private set; }

    public bool GlobalQuotaUnlimited { get; private set; }

    public int GlobalQuotaLimit { get; private set; }

    public QuotaPeriod GlobalQuotaPeriod { get; private set; }

    public bool GlobalOutstandingUnlimited { get; private set; }

    public int GlobalOutstandingLimit { get; private set; }

    public int MaxConcurrentWorkflows { get; private set; }

    public bool UserQuotaUnlimited { get; private set; }

    public int UserQuotaLimit { get; private set; }

    public QuotaPeriod UserQuotaPeriod { get; private set; }

    public bool UserOutstandingUnlimited { get; private set; }

    public int UserOutstandingLimit { get; private set; }

    /// <summary>The time zone whose calendar days, weeks and months quotas are counted in.</summary>
    public string TimeZoneId { get; private set; } = DefaultTimeZoneId;

    public Guid? UpdatedByUserId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public uint Version { get; private set; }

    public AcquisitionLimitValues Limits => LimitsCustomized
        ? new AcquisitionLimitValues(
            new AcquisitionQuota(GlobalQuotaUnlimited, GlobalQuotaLimit, GlobalQuotaPeriod),
            new CapacityLimit(GlobalOutstandingUnlimited, GlobalOutstandingLimit),
            MaxConcurrentWorkflows,
            new AcquisitionQuota(UserQuotaUnlimited, UserQuotaLimit, UserQuotaPeriod),
            new CapacityLimit(UserOutstandingUnlimited, UserOutstandingLimit))
        : AcquisitionLimitValues.FactoryDefaults;

    /// <summary>Saves limits the caller has already validated. Saving exactly the factory defaults goes back to following them.</summary>
    public void SetLimits(AcquisitionLimitValues values, string timeZoneId, Guid? actorUserId, DateTimeOffset atUtc)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentException.ThrowIfNullOrWhiteSpace(timeZoneId);
        if (values.Problems().Count > 0)
        {
            throw new ArgumentException("The acquisition limits are not valid.", nameof(values));
        }

        Store(values);
        LimitsCustomized = values != AcquisitionLimitValues.FactoryDefaults;
        TimeZoneId = timeZoneId;
        Touch(actorUserId, atUtc);
    }

    public void SetAcceptNewRequests(bool accept, Guid? actorUserId, DateTimeOffset atUtc)
    {
        AcceptNewRequests = accept;
        Touch(actorUserId, atUtc);
    }

    public void SetProcessQueue(bool process, Guid? actorUserId, DateTimeOffset atUtc)
    {
        ProcessQueue = process;
        Touch(actorUserId, atUtc);
    }

    private void Store(AcquisitionLimitValues values)
    {
        GlobalQuotaUnlimited = values.GlobalQuota.Unlimited;
        GlobalQuotaLimit = values.GlobalQuota.Limit;
        GlobalQuotaPeriod = values.GlobalQuota.Period;
        GlobalOutstandingUnlimited = values.GlobalOutstanding.Unlimited;
        GlobalOutstandingLimit = values.GlobalOutstanding.Limit;
        MaxConcurrentWorkflows = values.MaxConcurrentWorkflows;
        UserQuotaUnlimited = values.UserQuota.Unlimited;
        UserQuotaLimit = values.UserQuota.Limit;
        UserQuotaPeriod = values.UserQuota.Period;
        UserOutstandingUnlimited = values.UserOutstanding.Unlimited;
        UserOutstandingLimit = values.UserOutstanding.Limit;
    }

    private void Touch(Guid? actorUserId, DateTimeOffset atUtc)
    {
        UpdatedByUserId = actorUserId;
        UpdatedAtUtc = atUtc;
    }
}

/// <summary>One account's own allowance. A row exists only while at least one value differs from "inherit".</summary>
public sealed class UserAcquisitionAllowance
{
    private UserAcquisitionAllowance()
    {
    }

    public UserAcquisitionAllowance(Guid userId, DateTimeOffset createdAtUtc)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A user ID is required.", nameof(userId));
        }

        UserId = userId;
        UpdatedAtUtc = createdAtUtc;
    }

    public Guid UserId { get; private set; }

    public AllowanceMode QuotaMode { get; private set; } = AllowanceMode.Inherit;

    public int QuotaLimit { get; private set; }

    public QuotaPeriod QuotaPeriod { get; private set; } = QuotaPeriod.Daily;

    public AllowanceMode OutstandingMode { get; private set; } = AllowanceMode.Inherit;

    public int OutstandingLimit { get; private set; }

    public Guid? UpdatedByUserId { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    /// <summary>This account's quota, or null when it inherits.</summary>
    public AcquisitionQuota? Quota => QuotaMode switch
    {
        AllowanceMode.Custom => AcquisitionQuota.Of(QuotaLimit, QuotaPeriod),
        AllowanceMode.Unlimited => AcquisitionQuota.NoLimit(QuotaPeriod),
        _ => null
    };

    /// <summary>This account's outstanding limit, or null when it inherits.</summary>
    public CapacityLimit? Outstanding => OutstandingMode switch
    {
        AllowanceMode.Custom => CapacityLimit.Of(OutstandingLimit),
        AllowanceMode.Unlimited => CapacityLimit.NoLimit,
        _ => null
    };

    public bool InheritsEverything => QuotaMode == AllowanceMode.Inherit && OutstandingMode == AllowanceMode.Inherit;

    public void Set(
        AllowanceMode quotaMode, int quotaLimit, QuotaPeriod quotaPeriod,
        AllowanceMode outstandingMode, int outstandingLimit, Guid? actorUserId, DateTimeOffset atUtc)
    {
        if (Problems(quotaMode, quotaLimit, quotaPeriod, outstandingMode, outstandingLimit).Count > 0)
        {
            throw new ArgumentException("The account allowance is not valid.", nameof(quotaMode));
        }

        QuotaMode = quotaMode;
        QuotaLimit = quotaMode == AllowanceMode.Custom ? quotaLimit : 0;
        QuotaPeriod = quotaMode == AllowanceMode.Custom ? quotaPeriod : QuotaPeriod.Daily;
        OutstandingMode = outstandingMode;
        OutstandingLimit = outstandingMode == AllowanceMode.Custom ? outstandingLimit : 0;
        UpdatedByUserId = actorUserId;
        UpdatedAtUtc = atUtc;
    }

    public static IReadOnlyList<string> Problems(
        AllowanceMode quotaMode, int quotaLimit, QuotaPeriod quotaPeriod, AllowanceMode outstandingMode, int outstandingLimit)
    {
        var problems = new List<string>();
        if (!Enum.IsDefined(quotaMode) || !Enum.IsDefined(outstandingMode))
        {
            problems.Add("Choose inherit, custom or unlimited.");
        }

        if (quotaMode == AllowanceMode.Custom)
        {
            AcquisitionLimitValues.CheckQuota(problems, "Request quota", AcquisitionQuota.Of(quotaLimit, quotaPeriod));
        }

        if (outstandingMode == AllowanceMode.Custom)
        {
            AcquisitionLimitValues.CheckCapacity(problems, "Outstanding limit", CapacityLimit.Of(outstandingLimit));
        }

        return problems;
    }
}

/// <summary>
/// One accepted acquisition: the quota ledger. There is at most one row per requested format, ever, so retries, provider
/// fallbacks, rechecks and reopened requests can never be counted twice. Rows are kept when a request is cancelled, and
/// carry no foreign key, so usage already consumed stays consumed.
/// </summary>
public sealed class AcquisitionCharge
{
    private AcquisitionCharge()
    {
    }

    public AcquisitionCharge(Guid requestFormatId, Guid requestId, Guid userId, DateTimeOffset chargedAtUtc)
    {
        RequestFormatId = requestFormatId;
        RequestId = requestId;
        UserId = userId;
        ChargedAtUtc = chargedAtUtc;
    }

    public Guid RequestFormatId { get; private set; }

    public Guid RequestId { get; private set; }

    public Guid UserId { get; private set; }

    public DateTimeOffset ChargedAtUtc { get; private set; }
}
