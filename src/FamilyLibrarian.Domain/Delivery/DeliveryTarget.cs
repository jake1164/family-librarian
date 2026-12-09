namespace FamilyLibrarian.Domain.Delivery;

/// <summary>
/// A user's configured destination for receiving an owned ebook -- for
/// example, their Kindle's Send-to-Kindle email address.
/// </summary>
/// <remarks>
/// A target is independent of any one request. <c>RequestParticipant.DeliveryTargets</c>
/// references them to capture per-request delivery intent, snapshotted at
/// request/join time -- see docs/01-product-architecture-spec.md §15 and the
/// kindle delivery beta plan's "Shape reconciliation" addendum for why intent
/// lives there rather than on this type.
/// </remarks>
public sealed class DeliveryTarget
{
    public const int MaxNameLength = 128;
    public const int MaxAddressLength = 320;

    private DeliveryTarget()
    {
    }

    public DeliveryTarget(
        Guid userId,
        DeliveryTargetProvider provider,
        string name,
        string address,
        DateTimeOffset createdAtUtc)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A user ID is required.", nameof(userId));
        }

        if (!Enum.IsDefined(provider))
        {
            throw new ArgumentException("An unknown provider was given.", nameof(provider));
        }

        Id = Guid.NewGuid();
        UserId = userId;
        Provider = provider;
        SetName(name);
        SetAddress(address);
        IsEnabled = true;
        SendByDefault = true;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid UserId { get; private set; }

    public DeliveryTargetProvider Provider { get; private set; }

    public string Name { get; private set; } = null!;

    public string Address { get; private set; } = null!;

    public bool IsEnabled { get; private set; }

    /// <summary>
    /// Whether a new ebook request should propose sending to this target by
    /// default. A user may mark several. Only ever consulted to seed a request-creation checkbox's
    /// initial state -- the checkbox itself always wins, and each request
    /// snapshots its own choice at creation time (see <c>RequestParticipant.DeliveryTargets</c>);
    /// changing this preference never alters an existing request.
    /// </summary>
    public bool SendByDefault { get; private set; }

    /// <summary>
    /// Set once the user deletes this Kindle. The row stays so past deliveries
    /// can still name it, but the address is erased and nothing is sent to it again.
    /// </summary>
    public DateTimeOffset? DeletedAtUtc { get; private set; }

    public bool IsDeleted => DeletedAtUtc is not null;

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public uint Version { get; private set; }

    public void UpdateAddress(string address, DateTimeOffset atUtc)
    {
        ThrowIfDeleted();
        SetAddress(address);
        UpdatedAtUtc = atUtc;
    }

    public void Rename(string name, DateTimeOffset atUtc)
    {
        SetName(name);
        UpdatedAtUtc = atUtc;
    }

    public void SetEnabled(bool enabled, DateTimeOffset atUtc)
    {
        ThrowIfDeleted();
        IsEnabled = enabled;
        UpdatedAtUtc = atUtc;
    }

    public void SetSendByDefault(bool sendByDefault, DateTimeOffset atUtc)
    {
        ThrowIfDeleted();
        SendByDefault = sendByDefault;
        UpdatedAtUtc = atUtc;
    }

    public void Delete(DateTimeOffset atUtc)
    {
        ThrowIfDeleted();
        Address = string.Empty;
        IsEnabled = false;
        SendByDefault = false;
        DeletedAtUtc = atUtc;
        UpdatedAtUtc = atUtc;
    }

    private void ThrowIfDeleted()
    {
        if (IsDeleted)
        {
            throw new InvalidOperationException("A deleted delivery target cannot be changed.");
        }
    }

    private void SetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A name is required.", nameof(name));
        }

        var trimmed = name.Trim();
        if (trimmed.Length > MaxNameLength)
        {
            throw new ArgumentException($"The name may not exceed {MaxNameLength} characters.", nameof(name));
        }

        Name = trimmed;
    }

    private void SetAddress(string address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            throw new ArgumentException("An address is required.", nameof(address));
        }

        var trimmed = address.Trim();
        if (trimmed.Length > MaxAddressLength)
        {
            throw new ArgumentException($"The address may not exceed {MaxAddressLength} characters.", nameof(address));
        }

        Address = trimmed;
    }
}
