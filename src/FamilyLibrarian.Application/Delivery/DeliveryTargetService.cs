using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Delivery;

namespace FamilyLibrarian.Application.Delivery;

/// <summary>
/// The commands and queries behind a user's Kindle delivery settings page.
/// </summary>
/// <remarks>
/// Ownership is enforced here, not at the endpoint, mirroring <c>UserWorkFeedbackService</c>:
/// every method resolves the caller from <see cref="ICurrentUser"/>, and a row
/// that belongs to someone else is never reachable through this service at all.
/// The <c>Admin*</c> methods are the deliberate exception -- they take an
/// explicit <c>userId</c> instead of consulting <see cref="ICurrentUser"/>, the
/// same pattern as <c>DeliveryAttemptService.AdminRetryAsync</c>; the endpoints
/// calling them are already <c>RequireAuthorization("Admin")</c>, so ownership
/// is deliberately not re-checked here.
/// <para>
/// A user may have several Kindles. Deleting one keeps an erased row for
/// delivery history; deleted rows are not reachable through this service.
/// </para>
/// </remarks>
public sealed class DeliveryTargetService(
    IDeliveryTargetRepository repository,
    IEnumerable<IEbookDeliveryProvider> deliveryProviders,
    ICurrentUser currentUser,
    IAuditWriter audit,
    IClock clock)
{
    private const string CwaProviderId = "cwa";

    public const int MaxKindlesPerUser = 10;

    /// <summary>The name of a Kindle saved without one.</summary>
    public const string DefaultName = "Kindle";

    /// <summary>Shown to any signed-in user, so it names who can fix it rather than which settings are missing.</summary>
    public const string DeliveryUnavailableMessage =
        "Kindle delivery isn't available yet. An administrator needs to set up the delivery service.";

    /// <summary>
    /// Whether the shared delivery service has enough saved configuration to
    /// send a book. It says nothing about whether the saved sign-in works, and
    /// exposes no configuration detail, so any signed-in user may ask.
    /// </summary>
    public async Task<bool> IsKindleDeliveryAvailableAsync(CancellationToken cancellationToken) =>
        FindDeliveryProvider() is { } provider && await provider.CanDeliverAsync(cancellationToken);

    public async Task<IReadOnlyList<DeliveryTarget>> ListMyKindlesAsync(CancellationToken cancellationToken) =>
        currentUser.UserId is { } userId
            ? await ListKindlesAsync(userId, cancellationToken)
            : [];

    /// <param name="name">Blank picks the next free "Kindle" name.</param>
    public async Task<SetKindleTargetResult> AddMyKindleAsync(
        string? name,
        string address,
        bool sendByDefault,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return SetKindleTargetResult.Unauthenticated();
        }

        // Only adding is refused. Saved Kindles stay editable if the service is
        // later removed, so their owner is never stuck with them.
        if (!await IsKindleDeliveryAvailableAsync(cancellationToken))
        {
            return SetKindleTargetResult.Invalid(DeliveryUnavailableMessage);
        }

        return await AddAsync(userId, name, address, _ => sendByDefault, cancellationToken);
    }

    /// <param name="expectedVersion">
    /// The row's current <c>Version</c>, read from <see cref="ListMyKindlesAsync"/>.
    /// A stale value answers <see cref="SetKindleTargetOutcome.Conflict"/>
    /// rather than silently overwriting a change the caller has not seen.
    /// </param>
    public async Task<SetKindleTargetResult> UpdateMyKindleAsync(
        Guid targetId,
        string? name,
        string address,
        uint expectedVersion,
        CancellationToken cancellationToken) =>
        currentUser.UserId is { } userId
            ? await UpdateAsync(userId, targetId, name, address, expectedVersion, cancellationToken)
            : SetKindleTargetResult.Unauthenticated();

    public async Task<SetKindleTargetResult> SetMyKindleSendByDefaultAsync(
        Guid targetId,
        bool sendByDefault,
        uint expectedVersion,
        CancellationToken cancellationToken) =>
        currentUser.UserId is { } userId
            ? await ChangeAsync(userId, targetId, expectedVersion,
                target => target.SetSendByDefault(sendByDefault, clock.UtcNow), cancellationToken)
            : SetKindleTargetResult.Unauthenticated();

    public async Task<SetKindleTargetResult> SetMyKindleEnabledAsync(
        Guid targetId,
        bool enabled,
        uint expectedVersion,
        CancellationToken cancellationToken) =>
        currentUser.UserId is { } userId
            ? await ChangeAsync(userId, targetId, expectedVersion,
                target => target.SetEnabled(enabled, clock.UtcNow), cancellationToken)
            : SetKindleTargetResult.Unauthenticated();

    public async Task<SetKindleTargetResult> DeleteMyKindleAsync(
        Guid targetId,
        uint expectedVersion,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return SetKindleTargetResult.Unauthenticated();
        }

        var result = await ChangeAsync(userId, targetId, expectedVersion,
            target => target.Delete(clock.UtcNow), cancellationToken);
        if (result.Target is { } deleted)
        {
            await WriteAuditAsync(AuditActions.DeliveryTargetDeleted, deleted, cancellationToken);
        }

        return result;
    }

    /// <summary>
    /// A login/connectivity check against the shared admin-configured e-reader
    /// service account -- not a real book send (the destination's send route
    /// has no dry-run). Available to any signed-in user, not gated on the
    /// caller having their own Kindle address configured, since it validates
    /// the shared infrastructure rather than anything user-specific.
    /// </summary>
    public async Task<TestKindleDeliveryResult> TestKindleDeliveryAsync(CancellationToken cancellationToken)
    {
        if (currentUser.UserId is null)
        {
            return new TestKindleDeliveryResult(false, "Sign in and try again.");
        }

        var provider = FindDeliveryProvider();
        if (provider is null)
        {
            return new TestKindleDeliveryResult(false, "Kindle delivery is not available.");
        }

        var outcome = await provider.TestAsync(cancellationToken);
        return new TestKindleDeliveryResult(outcome.Succeeded, outcome.Message);
    }

    /// <summary>The admin accounts page's Kindle list: every user's Kindles, keyed by <see cref="DeliveryTarget.UserId"/>.</summary>
    public async Task<ILookup<Guid, DeliveryTarget>> AdminListKindleTargetsAsync(
        CancellationToken cancellationToken)
    {
        var all = await repository.ListAllAsync(cancellationToken);
        return all
            .Where(target => target.Provider == DeliveryTargetProvider.CwaKindleEmail)
            .ToLookup(target => target.UserId);
    }

    /// <summary>
    /// The admin accounts page's "add Kindle" action. The account's first Kindle
    /// is a default, as it would be if its owner added it; a further one is not,
    /// because choosing where books go is the owner's own preference.
    /// </summary>
    public async Task<SetKindleTargetResult> AdminAddKindleAsync(
        Guid userId,
        string? name,
        string address,
        CancellationToken cancellationToken)
    {
        var result = await AddAsync(userId, name, address, existing => existing == 0, cancellationToken);
        if (result.Target is { } created)
        {
            await WriteAuditAsync(AuditActions.DeliveryTargetAdminAddressChanged, created, cancellationToken);
        }

        return result;
    }

    /// <summary>Never touches <see cref="DeliveryTarget.SendByDefault"/>, which stays the account owner's choice.</summary>
    public async Task<SetKindleTargetResult> AdminUpdateKindleAsync(
        Guid userId,
        Guid targetId,
        string? name,
        string address,
        uint expectedVersion,
        CancellationToken cancellationToken)
    {
        var result = await UpdateAsync(userId, targetId, name, address, expectedVersion, cancellationToken);
        if (result.Target is { } updated)
        {
            await WriteAuditAsync(AuditActions.DeliveryTargetAdminAddressChanged, updated, cancellationToken);
        }

        return result;
    }

    /// <summary>The admin accounts page's enable/disable action. Mirrors <see cref="SetMyKindleEnabledAsync"/>.</summary>
    public async Task<SetKindleTargetResult> AdminSetKindleEnabledAsync(
        Guid userId,
        Guid targetId,
        bool enabled,
        uint expectedVersion,
        CancellationToken cancellationToken)
    {
        var result = await ChangeAsync(userId, targetId, expectedVersion,
            target => target.SetEnabled(enabled, clock.UtcNow), cancellationToken);
        if (result.Target is { } changed)
        {
            await WriteAuditAsync(AuditActions.DeliveryTargetAdminEnabledChanged, changed, cancellationToken);
        }

        return result;
    }

    public async Task<SetKindleTargetResult> AdminDeleteKindleAsync(
        Guid userId,
        Guid targetId,
        uint expectedVersion,
        CancellationToken cancellationToken)
    {
        var result = await ChangeAsync(userId, targetId, expectedVersion,
            target => target.Delete(clock.UtcNow), cancellationToken);
        if (result.Target is { } deleted)
        {
            await WriteAuditAsync(AuditActions.DeliveryTargetAdminDeleted, deleted, cancellationToken);
        }

        return result;
    }

    /// <summary>
    /// Never includes the address itself, mirroring <c>DeliveryAttemptService</c>'s
    /// audit entries -- the audit log records that a delivery target changed, not
    /// what the address was.
    /// </summary>
    private Task WriteAuditAsync(string action, DeliveryTarget target, CancellationToken cancellationToken) =>
        audit.WriteAsync(
            action,
            AuditSubjectTypes.DeliveryTarget,
            target.Id.ToString(),
            new { target.Id, target.UserId, target.IsEnabled },
            cancellationToken);

    private IEbookDeliveryProvider? FindDeliveryProvider() =>
        deliveryProviders.FirstOrDefault(candidate => candidate.Id == CwaProviderId);

    private async Task<IReadOnlyList<DeliveryTarget>> ListKindlesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var targets = await repository.ListForUserAsync(userId, cancellationToken);
        return targets.Where(target => target.Provider == DeliveryTargetProvider.CwaKindleEmail).ToArray();
    }

    private async Task<SetKindleTargetResult> AddAsync(
        Guid userId,
        string? name,
        string address,
        Func<int, bool> sendByDefault,
        CancellationToken cancellationToken)
    {
        if (!TryNormalizeEmail(address, out var normalized, out var error))
        {
            return SetKindleTargetResult.Invalid(error);
        }

        var existing = await ListKindlesAsync(userId, cancellationToken);
        if (existing.Count >= MaxKindlesPerUser)
        {
            return SetKindleTargetResult.Invalid(
                $"No more than {MaxKindlesPerUser} Kindles can be saved. Delete one you no longer use.");
        }

        var chosenName = string.IsNullOrWhiteSpace(name) ? NextFreeName(existing) : name.Trim();
        if (FindClash(existing, chosenName, normalized) is { } clash)
        {
            return SetKindleTargetResult.Invalid(clash);
        }

        var created = new DeliveryTarget(
            userId, DeliveryTargetProvider.CwaKindleEmail, chosenName, normalized, clock.UtcNow);
        created.SetSendByDefault(sendByDefault(existing.Count), clock.UtcNow);
        repository.Add(created);
        await repository.SaveChangesAsync(cancellationToken);
        return SetKindleTargetResult.Success(created);
    }

    private async Task<SetKindleTargetResult> UpdateAsync(
        Guid userId,
        Guid targetId,
        string? name,
        string address,
        uint expectedVersion,
        CancellationToken cancellationToken)
    {
        if (!TryNormalizeEmail(address, out var normalized, out var error))
        {
            return SetKindleTargetResult.Invalid(error);
        }

        var existing = await ListKindlesAsync(userId, cancellationToken);
        if (existing.FirstOrDefault(target => target.Id == targetId) is not { } current)
        {
            return SetKindleTargetResult.NotFound();
        }

        if (current.Version != expectedVersion)
        {
            return SetKindleTargetResult.Conflict();
        }

        var chosenName = string.IsNullOrWhiteSpace(name) ? current.Name : name.Trim();
        if (FindClash(existing.Where(target => target.Id != targetId), chosenName, normalized) is { } clash)
        {
            return SetKindleTargetResult.Invalid(clash);
        }

        current.Rename(chosenName, clock.UtcNow);
        current.UpdateAddress(normalized, clock.UtcNow);
        await repository.SaveChangesAsync(cancellationToken);
        return SetKindleTargetResult.Success(current);
    }

    private async Task<SetKindleTargetResult> ChangeAsync(
        Guid userId,
        Guid targetId,
        uint expectedVersion,
        Action<DeliveryTarget> change,
        CancellationToken cancellationToken)
    {
        var existing = await ListKindlesAsync(userId, cancellationToken);
        if (existing.FirstOrDefault(target => target.Id == targetId) is not { } current)
        {
            return SetKindleTargetResult.NotFound();
        }

        if (current.Version != expectedVersion)
        {
            return SetKindleTargetResult.Conflict();
        }

        change(current);
        await repository.SaveChangesAsync(cancellationToken);
        return SetKindleTargetResult.Success(current);
    }

    /// <summary>
    /// Two Kindles with one name cannot be told apart when choosing where to
    /// send; one address saved twice would send the same book twice.
    /// </summary>
    private static string? FindClash(IEnumerable<DeliveryTarget> others, string name, string address)
    {
        if (name.Length > DeliveryTarget.MaxNameLength)
        {
            return $"The name may not exceed {DeliveryTarget.MaxNameLength} characters.";
        }

        foreach (var other in others)
        {
            if (string.Equals(other.Address, address, StringComparison.OrdinalIgnoreCase))
            {
                return $"That address is already saved as \"{other.Name}\".";
            }

            if (string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return $"A Kindle named \"{other.Name}\" is already saved.";
            }
        }

        return null;
    }

    private static string NextFreeName(IReadOnlyList<DeliveryTarget> existing)
    {
        var name = DefaultName;
        for (var number = 2; existing.Any(target => string.Equals(target.Name, name, StringComparison.OrdinalIgnoreCase)); number++)
        {
            name = $"{DefaultName} {number}";
        }

        return name;
    }

    private static bool TryNormalizeEmail(string? address, out string normalized, out string? error)
    {
        normalized = string.Empty;

        if (string.IsNullOrWhiteSpace(address))
        {
            error = "Enter your Kindle email address.";
            return false;
        }

        try
        {
            normalized = new System.Net.Mail.MailAddress(address.Trim()).Address;
            error = null;
            return true;
        }
        catch (FormatException)
        {
            error = "Enter a valid email address.";
            return false;
        }
    }
}

public sealed record SetKindleTargetResult(SetKindleTargetOutcome Outcome, DeliveryTarget? Target, string? Error)
{
    public static SetKindleTargetResult Success(DeliveryTarget target) =>
        new(SetKindleTargetOutcome.Success, target, null);

    public static SetKindleTargetResult NotFound() =>
        new(SetKindleTargetOutcome.NotFound, null, null);

    public static SetKindleTargetResult Conflict() =>
        new(SetKindleTargetOutcome.Conflict, null, "This has changed since you loaded it. Reload and try again.");

    public static SetKindleTargetResult Invalid(string? error) =>
        new(SetKindleTargetOutcome.Invalid, null, error);

    public static SetKindleTargetResult Unauthenticated() =>
        new(SetKindleTargetOutcome.Unauthenticated, null, null);
}

public enum SetKindleTargetOutcome
{
    Success,
    NotFound,
    Conflict,
    Invalid,
    Unauthenticated
}

public sealed record TestKindleDeliveryResult(bool Succeeded, string Message);
