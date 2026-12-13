namespace FamilyLibrarian.Contracts.Policy;

public sealed record PolicyProfileResponse(string Id, string DisplayName, string Description);

/// <param name="AskWhenRestrictedCopyExists">
/// When on, an ordinary download waits while a usable restricted copy exists so an administrator chooses; when off,
/// the ordinary copy downloads automatically and the restricted copy is only shown.
/// </param>
public sealed record AcquisitionPolicySettingsResponse(
    string DefaultProfileId, DateTimeOffset? UpdatedAtUtc, bool AskWhenRestrictedCopyExists = true);

public sealed record SetAskWhenRestrictedCopyExistsRequest(bool Ask);

public sealed record SetDefaultPolicyProfileRequest(string ProfileId);

public sealed record RecommendationResponse(string ProviderId, string ProviderResultId, string ProfileId, string Reason);
