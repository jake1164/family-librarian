namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// Reads the negotiated protocol-v2 feature strings (docs/04 §4/§8) off a
/// provider's cached manifest capabilities. Shared by
/// <see cref="ProviderInteractionService"/> and
/// <see cref="ProviderRemoteViewBrokerService"/> so the two control-plane and
/// view-plane checks can't quietly drift apart.
/// </summary>
internal static class ProviderInteractionFeatures
{
    private const string InteractionControlFeature = "waiting-interaction-control";
    private const string InteractionViewFeature = "interaction-view";
    private const string FallbackSearchFeature = "fallback-search";
    private const string ApprovalControlFeature = "approval-control";
    private const string AcquireWithdrawalFeature = "acquire-withdrawal";
    private const string PersistentApprovalFeature = "persistent-approval";
    private const string AccountReadinessFeature = "account-readiness";

    /// <summary>docs/04 §6: <c>fallback</c> may be sent only to a provider that declares this.</summary>
    public static bool SupportsFallbackSearch(Domain.Providers.ExternalProvider provider) =>
        HasFeature(provider, FallbackSearchFeature);

    /// <summary>docs/04 §8c: approve and check exist only on a provider that declares this.</summary>
    public static bool SupportsApprovalControl(Domain.Providers.ExternalProvider provider) =>
        HasFeature(provider, ApprovalControlFeature);

    /// <summary>
    /// Withdrawal of a lost acquisition without creating one exists only on a provider that declares this. A submission
    /// to such a provider announces <c>Family-Librarian-Features: acquire-withdrawal</c> so the provider keeps a receipt
    /// of which job accepted the key. Without it, Family Librarian never re-sends a saved request for a copy nobody needs.
    /// </summary>
    public static bool SupportsAcquireWithdrawal(Domain.Providers.ExternalProvider provider) =>
        HasFeature(provider, AcquireWithdrawalFeature);

    /// <summary>The same feature, read from a manifest just fetched rather than from what was cached at the last test.</summary>
    public static bool SupportsAcquireWithdrawal(IReadOnlyList<string> manifestFeatures) =>
        manifestFeatures.Any(feature => string.Equals(feature?.Trim(), AcquireWithdrawalFeature, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Approvals that stay until used or withdrawn. Asked for only together with <c>acquire-withdrawal</c>, since such an
    /// approval has no expiry to fall back on.
    /// </summary>
    public static bool SupportsPersistentApproval(Domain.Providers.ExternalProvider provider) =>
        HasFeature(provider, PersistentApprovalFeature);

    /// <summary>docs/04 §8d: <c>GET /accounts</c> is called only on a provider that declares this.</summary>
    public static bool SupportsAccountReadiness(Domain.Providers.ExternalProvider provider) =>
        HasFeature(provider, AccountReadinessFeature);

    public static bool SupportsInteractionControl(Domain.Providers.ExternalProvider provider) =>
        HasFeature(provider, InteractionControlFeature);

    /// <summary>
    /// docs/04 §4: a provider must not declare <c>interaction-view</c>
    /// without <c>waiting-interaction-control</c>, so this checks both --
    /// deliberately tolerant of a provider that gets that ordering wrong
    /// rather than trusting its self-declaration alone.
    /// </summary>
    public static bool SupportsInteractionView(Domain.Providers.ExternalProvider provider) =>
        HasFeature(provider, InteractionControlFeature) && HasFeature(provider, InteractionViewFeature);

    private static bool HasFeature(Domain.Providers.ExternalProvider provider, string feature)
    {
        var features = provider.CachedCapabilities?
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(section => section.StartsWith("features:", StringComparison.Ordinal));

        return features is not null &&
            features["features:".Length..]
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Any(candidate => string.Equals(candidate.Trim(), feature, StringComparison.OrdinalIgnoreCase));
    }
}
