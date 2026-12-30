using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using FamilyLibrarian.Application.Providers;

namespace FamilyLibrarian.Infrastructure.Providers;

// Account information (protocol v2 §8d). Untrusted provider input shown to an administrator: only the named fields are
// read, a value of the wrong type or range is unknown (never zero), text that could carry an address or a sign-in is
// withheld, and anything left out of a list is counted rather than silently dropped. The body is never logged.
public sealed partial class ExternalProviderClient
{
    internal const int MaxAccounts = 50;
    internal const int MaxAccountSources = 5;
    internal const int MaxAccountWarnings = 5;
    private const int MaxAccountLabelLength = 80;
    private const int MaxAccountSourceLength = 120;
    private const int MaxAccountWarningLength = 300;

    public async Task<ProviderAccountList> GetAccountsAsync(
        string baseUrl, string? apiKey, CancellationToken cancellationToken)
    {
        using var client = CreateClient(baseUrl, apiKey);
        using var response = await client.GetAsync("accounts", cancellationToken);
        response.EnsureSuccessStatusCode();
        return ParseAccounts(await response.Content.ReadAsStringAsync(cancellationToken))
            ?? throw new ExternalProviderProtocolException("The account response could not be read.");
    }

    /// <summary>Null when the answer is not an account list at all.</summary>
    internal static ProviderAccountList? ParseAccounts(string body)
    {
        try
        {
            if (JsonNode.Parse(body) is not JsonObject root || root["accounts"] is not JsonArray items)
            {
                return null;
            }

            var accounts = new List<ProviderAccount>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (accounts.Count < MaxAccounts && ParseAccount(item) is { } account && ids.Add(account.AccountId))
                {
                    accounts.Add(account);
                }
            }

            // Looked for across every row sent, including any past the number kept.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var repeated = items
                .Select(item => ReadIdentifier((item as JsonObject)?["accountId"], MaxApprovalIdLength))
                .OfType<string>()
                .Where(id => !seen.Add(id))
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            var total = ReadCount(root["total"]) is { } stated && stated >= items.Count ? stated : (long?)null;
            var notShown = (total ?? items.Count) - accounts.Count;
            return new ProviderAccountList(accounts, (int)Math.Min(notShown, int.MaxValue), total is not null, repeated);
        }
        // A repeated property name surfaces only when the object is read.
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static ProviderAccount? ParseAccount(JsonNode? node)
    {
        if (node is not JsonObject account || ReadIdentifier(account["accountId"], MaxApprovalIdLength) is not { } id)
        {
            return null;
        }

        var observation = ParseAccountObservation(account["observation"]);
        var (sources, sourcesNotShown, sourcesVerified) = ParseBoundedList(
            account["sources"], account["sourceCount"], MaxAccountSources,
            entry => ReadDisplayText(entry, MaxAccountSourceLength));

        return new ProviderAccount(
            id,
            ReadDisplayText(account["label"], MaxAccountLabelLength),
            sources ?? [],
            sourcesNotShown,
            sources is not null && sourcesVerified,
            observation,
            observation.State is ProviderAccountObservationState.Current or ProviderAccountObservationState.Stale
                ? ParseAccountFacts(account["facts"] as JsonObject)
                : null,
            ParseAccountCapacity(account["capacity"]));
    }

    private static ProviderAccountObservation ParseAccountObservation(JsonNode? node)
    {
        if (node is not JsonObject observation)
        {
            return new ProviderAccountObservation(ProviderAccountObservationState.Unavailable);
        }

        return new ProviderAccountObservation(
            ReadText(observation["state"]) switch
            {
                "current" => ProviderAccountObservationState.Current,
                "stale" => ProviderAccountObservationState.Stale,
                "not-configured" => ProviderAccountObservationState.NotConfigured,
                _ => ProviderAccountObservationState.Unavailable
            },
            ReadTime(observation["observedAt"]),
            ReadTime(observation["lastAttemptAt"]),
            ReadTime(observation["nextRefreshAt"]),
            ReadIdentifier(observation["lastErrorCode"], MaxActionIdLength),
            ReadAmount(observation["staleAfterSeconds"], minimum: 1),
            ReadIdentifier(observation["provenance"], MaxActionIdLength));
    }

    private static ProviderAccountFacts ParseAccountFacts(JsonObject? facts)
    {
        if (facts is null)
        {
            return new ProviderAccountFacts();
        }

        double? ratio = facts["ratio"] is JsonValue number && number.TryGetValue<double>(out var value) &&
            double.IsFinite(value) && value >= 0
                ? value
                : null;
        var unbounded = ReadFlag(facts["ratioUnbounded"]) == true;
        // Unbounded and a number at once says nothing.
        if (unbounded && facts["ratio"] is not null)
        {
            (ratio, unbounded) = (null, false);
        }

        var obligations = facts["obligations"] as JsonObject;
        var (warnings, warningsNotShown, warningsVerified) = ParseBoundedList(
            facts["warnings"], facts["warningCount"], MaxAccountWarnings, ReadAccountWarning);

        return new ProviderAccountFacts(
            ReadCount(facts["uploadedBytes"]),
            ReadCount(facts["downloadedBytes"]),
            ratio,
            unbounded,
            ReadCount(facts["bonusPoints"]),
            ReadCount(facts["freeDownloadAllowances"]),
            ReadCount(obligations?["openCount"]),
            ReadCount(obligations?["limit"]),
            ReadText(facts["connectable"]) switch { "yes" => true, "no" => false, _ => null },
            ReadText(facts["session"]) switch { "valid" => true, "invalid" => false, _ => null },
            warnings,
            warningsNotShown,
            warningsVerified,
            ReadTime(obligations?["observedAt"]),
            ReadPublicAddress(facts["homeAddress"]),
            ReadVip(facts["vip"]));
    }

    private static ProviderAccountVip? ReadVip(JsonNode? node) =>
        node is JsonObject vip && ReadFlag(vip["active"]) is { } active
            ? new ProviderAccountVip(active, ReadTime(vip["until"]))
            : null;

    /// <summary>One public IP address written in its usual form, or nothing. It can open links, so it is read strictly.</summary>
    private static string? ReadPublicAddress(JsonNode? node)
    {
        if (ReadText(node) is not { } text || !IPAddress.TryParse(text, out var address) ||
            !string.Equals(address.ToString(), text, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var bytes = address.GetAddressBytes();
        var isPublic = address.AddressFamily == AddressFamily.InterNetwork
            ? bytes[0] is > 0 and < 224 and not 10 and not 127 &&
              !(bytes[0] == 100 && bytes[1] is >= 64 and < 128) &&
              !(bytes[0] == 169 && bytes[1] == 254) &&
              !(bytes[0] == 172 && bytes[1] is >= 16 and < 32) &&
              !(bytes[0] == 192 && bytes[1] == 168)
            // Global unicast only.
            : (bytes[0] & 0xE0) == 0x20;
        return isPublic ? address.ToString() : null;
    }

    private static ProviderAccountWarning? ReadAccountWarning(JsonNode? node)
    {
        if (node is not JsonObject warning)
        {
            return null;
        }

        var code = ReadIdentifier(warning["code"], MaxActionIdLength);
        var message = ReadDisplayText(warning["message"], MaxAccountWarningLength);
        // A message that was sent but had to be withheld must not pass for a bare code.
        return message is null && (warning["message"] is not null || code is null)
            ? null
            : new ProviderAccountWarning(code, message);
    }

    private static ProviderAccountCapacity? ParseAccountCapacity(JsonNode? node) =>
        node is JsonObject capacity
            ? new ProviderAccountCapacity(
                ReadCount(capacity["pendingApprovals"]),
                ReadCount(capacity["pendingApprovalLimit"]),
                ReadCount(capacity["uncertainSubmissions"]),
                ReadTime(capacity["observedAt"]))
            : null;

    /// <summary>
    /// A list the provider may have shortened, with its own count of all entries. Items is null when no list or count
    /// was sent; Verified is false when how much is missing cannot be trusted.
    /// </summary>
    private static (IReadOnlyList<T>? Items, int NotShown, bool Verified) ParseBoundedList<T>(
        JsonNode? list, JsonNode? count, int maximum, Func<JsonNode?, T?> read) where T : class
    {
        var entries = list as JsonArray;
        if (entries is null && count is null)
        {
            return (null, 0, list is null);
        }

        var sent = entries?.Count ?? 0;
        var items = entries?.Take(maximum).Select(read).OfType<T>().ToArray() ?? [];
        var stated = ReadCount(count) is { } value && value >= sent ? value : (long?)null;
        var notShown = (stated ?? sent) - items.Length;
        var verified = entries is not null && (count is null || stated is not null);
        return (items, (int)Math.Min(notShown, int.MaxValue), verified);
    }

    private static long? ReadCount(JsonNode? node) => ReadAmount(node, minimum: 0);

    /// <summary>Plain display text, or nothing when it looks like it carries an address or a sign-in.</summary>
    private static string? ReadDisplayText(JsonNode? node, int maxLength) =>
        ReadText(node) is { } raw && !raw.Contains("://", StringComparison.Ordinal) && !raw.Contains('@') &&
        !raw.Contains("www.", StringComparison.OrdinalIgnoreCase)
            ? SanitizeText(raw, maxLength)
            : null;
}
