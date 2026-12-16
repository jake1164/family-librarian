using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FamilyLibrarian.Application.Providers;

namespace FamilyLibrarian.Infrastructure.Providers;

// Supervised acquisition (protocol v2 §8c). Everything parsed here is untrusted provider input that an administrator
// will act on, so each reading fails towards less permission: unknown cost, approval required, a hold kept, or an
// action not offered. Parsing never throws.
public sealed partial class ExternalProviderClient
{
    internal const int MaxApprovalActions = 5;
    internal const int MaxApprovalWarnings = 5;
    internal const int MaxApprovalIdLength = 128;
    internal const int MaxActionIdLength = 64;
    internal const int MaxActionLabelLength = 80;
    internal const int MaxApprovalNoteLength = 300;
    internal const int MaxConsentTextLength = 500;
    internal const int MaxJobEvents = 100;
    private const int MaxActionLinkLength = 2000;

    public async Task<ProviderApprovalResult> ApproveAcquireAsync(
        string baseUrl, string? apiKey, string jobId, ProviderApprovalRequest approval,
        CancellationToken cancellationToken)
    {
        var payload = new JsonObject
        {
            ["offerId"] = approval.OfferId,
            ["actionId"] = approval.ActionId,
            ["confirmed"] = approval.Confirmed,
            ["acknowledged"] = approval.Acknowledged
        };

        return await PostApprovalCommandAsync(
            baseUrl, apiKey, jobId, "approve", JsonContent.Create(payload), cancellationToken);
    }

    public Task<ProviderApprovalResult> CheckAcquireAsync(
        string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
        PostApprovalCommandAsync(baseUrl, apiKey, jobId, "check", content: null, cancellationToken);

    private async Task<ProviderApprovalResult> PostApprovalCommandAsync(
        string baseUrl, string? apiKey, string jobId, string operation, HttpContent? content,
        CancellationToken cancellationToken)
    {
        using var client = CreateClient(baseUrl, apiKey);
        using var response = await client.PostAsync(
            $"acquire/{Uri.EscapeDataString(jobId)}/interaction/{operation}", content, cancellationToken);

        var status = (int)response.StatusCode;
        // A 4xx means the command was not applied. A request timeout is left unknown, as is every 5xx.
        if (status is >= 400 and < 500 && response.StatusCode != HttpStatusCode.RequestTimeout)
        {
            var problem = await ReadObjectAsync(response, cancellationToken);
            var retryAfter = response.Headers.RetryAfter;
            var wait = retryAfter?.Delta ?? (retryAfter?.Date - DateTimeOffset.UtcNow);

            return new ProviderApprovalResult(
                response.StatusCode == HttpStatusCode.TooManyRequests
                    ? ProviderApprovalResultKind.Throttled
                    : ProviderApprovalResultKind.Refused,
                Code: SanitizeText(ReadText(problem?["code"]), MaxHealthIssueCodeLength),
                Message: SanitizeText(ReadText(problem?["message"]), MaxApprovalNoteLength),
                RetryAfterSeconds: wait is { } span && span > TimeSpan.Zero ? (int)Math.Ceiling(span.TotalSeconds) : null);
        }

        response.EnsureSuccessStatusCode();
        var json = await ReadObjectAsync(response, cancellationToken)
            ?? throw new HttpRequestException("The approval response was not valid JSON.");

        return new ProviderApprovalResult(ProviderApprovalResultKind.Applied, ParseJobStatus(jobId, json, response));
    }

    private static async Task<JsonObject?> ReadObjectAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken)) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static ProviderCandidateAcquisition? ParseCandidateAcquisition(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is not JsonObject acquisition)
        {
            return new ProviderCandidateAcquisition(true, ProviderCandidateAvailability.Unknown);
        }

        return new ProviderCandidateAcquisition(
            ReadFlag(acquisition["requiresApproval"]) ?? true,
            ReadText(acquisition["availability"])?.ToLowerInvariant() switch
            {
                "available" => ProviderCandidateAvailability.Available,
                "conditional" => ProviderCandidateAvailability.Conditional,
                "blocked" => ProviderCandidateAvailability.Blocked,
                _ => ProviderCandidateAvailability.Unknown
            },
            SanitizeText(ReadText(acquisition["reason"]), MaxApprovalNoteLength),
            ParseCost(acquisition["cost"]),
            ReadFlag(acquisition["requiresVip"]) ?? false);
    }

    internal static ProviderCost? ParseCost(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is not JsonObject cost)
        {
            return new ProviderCost(ProviderCostState.Unknown);
        }

        var bytes = ReadAmount(cost["bytes"], minimum: 0);
        var state = ReadText(cost["state"])?.ToLowerInvariant() switch
        {
            "none" => ProviderCostState.None,
            "incurred" => ProviderCostState.Incurred,
            _ => ProviderCostState.Unknown
        };
        // An out-of-range number reads as infinity rather than failing, so finiteness is checked too.
        double? fraction = null;
        if (cost["countedFraction"] is { } counted)
        {
            if (counted is not JsonValue number || !number.TryGetValue<double>(out var share) ||
                !double.IsFinite(share) || share is < 0 or > 1)
            {
                return new ProviderCost(ProviderCostState.Unknown);
            }

            fraction = share;
        }

        // Evidence that contradicts itself says nothing; in particular it never says the download is free.
        if (state == ProviderCostState.None && (fraction > 0 || bytes > 0) ||
            state == ProviderCostState.Incurred && fraction == 0)
        {
            return new ProviderCost(ProviderCostState.Unknown);
        }

        return new ProviderCost(
            state,
            SanitizeText(ReadText(cost["summary"]), MaxApprovalNoteLength),
            bytes,
            ReadTime(cost["observedAt"]));
    }

    /// <summary>A byte count: a JSON integer in range, or nothing. Text, booleans and fractions are not amounts.</summary>
    private static long? ReadAmount(JsonNode? node, long minimum) =>
        node is JsonValue value && value.TryGetValue<long>(out var amount) && amount >= minimum ? amount : null;

    /// <summary>
    /// The offer in a waiting interaction, or null when nothing can safely be offered. A choice that cannot be shown
    /// in full is dropped, never trimmed: an administrator must see everything they are agreeing to.
    /// </summary>
    internal static ProviderApprovalOffer? ParseApprovalOffer(JsonObject interaction)
    {
        var offerId = ReadIdentifier(interaction["offerId"], MaxApprovalIdLength);
        if (offerId is null || interaction["actions"] is not JsonArray items ||
            !TryReadConsentText(interaction["confirmation"], out var confirmation))
        {
            return null;
        }

        var actions = new List<ProviderApprovalAction>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (actions.Count >= MaxApprovalActions)
            {
                break;
            }

            if (ParseApprovalAction(item) is not { } action)
            {
                continue;
            }

            // Two choices with one name: which the administrator picked could not be told apart.
            if (!ids.Add(action.Id))
            {
                return null;
            }

            actions.Add(action);
        }

        return actions.Count == 0 ? null : new ProviderApprovalOffer(offerId, actions, confirmation);
    }

    private static ProviderApprovalAction? ParseApprovalAction(JsonNode? node)
    {
        if (node is not JsonObject action)
        {
            return null;
        }

        var id = ReadIdentifier(action["id"], MaxActionIdLength);
        var label = SanitizeText(ReadText(action["label"]), MaxActionLabelLength);
        var allowsCost = ReadFlag(action["allowsCost"]);
        if (id is null || label is null || allowsCost is null ||
            !TryReadConsentText(action["acknowledgement"], out var acknowledgement))
        {
            return null;
        }

        var warnings = new List<string>();
        if (action["warnings"] is { } warningsNode)
        {
            if (warningsNode is not JsonArray entries || entries.Count > MaxApprovalWarnings)
            {
                return null;
            }

            foreach (var entry in entries)
            {
                if (!TryReadConsentText(entry, out var warning) || warning is null)
                {
                    return null;
                }

                warnings.Add(warning);
            }
        }

        // A confirmation of a hold that cannot be read must not be left looking like an ordinary approval.
        string? acknowledges = null;
        if (action["acknowledges"] is { } answered &&
            (acknowledges = ReadIdentifier(answered, MaxActionIdLength)) is null)
        {
            return null;
        }

        return new ProviderApprovalAction(
            id, label, allowsCost.Value, ParseCost(action["cost"]), warnings, acknowledgement,
            ReadAmount(action["maxCostBytes"], minimum: 1), acknowledges);
    }

    internal static ProviderActionLink? ParseActionLink(JsonNode? node)
    {
        if (node is not JsonObject link || ReadText(link["url"]) is not { Length: <= MaxActionLinkLength } value ||
            ParseInspectionUri(value) is not { } uri ||
            // A query or fragment is where a key or session would travel, so neither is accepted.
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return null;
        }

        return new ProviderActionLink(uri, SanitizeText(ReadText(link["label"]), MaxActionLabelLength));
    }

    internal static ProviderCheckOffer? ParseCheckOffer(JsonNode? node) =>
        node is JsonObject check
            ? new ProviderCheckOffer(
                ReadFlag(check["available"]) ?? false,
                ReadTime(check["availableAt"]),
                check["remaining"] is JsonValue left && left.TryGetValue<int>(out var remaining) && remaining >= 0
                    ? remaining
                    : null)
            : null;

    internal static ProviderAuthorization? ParseAuthorization(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is not JsonObject authorization)
        {
            return new ProviderAuthorization(ProviderAuthorizationState.Uncertain, Profile: ProviderApprovalProfile.Unreadable);
        }

        return new ProviderAuthorization(
            ReadText(authorization["state"])?.ToLowerInvariant() switch
            {
                "none" => ProviderAuthorizationState.None,
                "active" => ProviderAuthorizationState.Active,
                "submitted" => ProviderAuthorizationState.Submitted,
                "ended" => ProviderAuthorizationState.Ended,
                // Includes "uncertain" itself. Anything unreadable keeps competing downloads held.
                _ => ProviderAuthorizationState.Uncertain
            },
            ReadIdentifier(authorization["actionId"], MaxActionIdLength),
            ReadFlag(authorization["allowsCost"]),
            ReadTime(authorization["approvedAt"]),
            ReadTime(authorization["expiresAt"]),
            authorization["profile"] is not { } profile
                ? ProviderApprovalProfile.Finite
                : ReadText(profile) switch
                {
                    "finite" => ProviderApprovalProfile.Finite,
                    "persistent-approval" => ProviderApprovalProfile.Persistent,
                    _ => ProviderApprovalProfile.Unreadable
                },
            ReadAmount(authorization["maxCostBytes"], minimum: 1),
            ParseHold(authorization["hold"]));
    }

    private static ProviderAuthorizationHold? ParseHold(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is not JsonObject hold || ReadIdentifier(hold["code"], MaxActionIdLength) is not { } code ||
            ReadFlag(hold["automatic"]) is not { } automatic)
        {
            return new ProviderAuthorizationHold();
        }

        return new ProviderAuthorizationHold(
            code, SanitizeText(ReadText(hold["message"]), MaxApprovalNoteLength), automatic, ReadTime(hold["since"]));
    }

    internal static IReadOnlyList<ProviderJobEvent>? ParseJobEvents(JsonNode? node)
    {
        if (node is not JsonArray items)
        {
            return null;
        }

        var events = new List<ProviderJobEvent>();
        // Append-only and oldest first, so the newest are the ones worth keeping.
        foreach (var item in items.Skip(Math.Max(0, items.Count - MaxJobEvents)))
        {
            if (item is not JsonObject entry ||
                ReadIdentifier(entry["id"], MaxApprovalIdLength) is not { } id ||
                ReadTime(entry["at"]) is not { } at ||
                ReadIdentifier(entry["type"], MaxActionIdLength) is not { } type)
            {
                continue;
            }

            var warnings = entry["warnings"] is JsonArray recorded
                ? recorded.Take(MaxApprovalWarnings)
                    .Select(warning => SanitizeText(ReadText(warning), MaxConsentTextLength))
                    .OfType<string>()
                    .ToArray()
                : [];

            events.Add(new ProviderJobEvent(
                id, at, type,
                ReadIdentifier(entry["origin"], MaxActionIdLength),
                ReadIdentifier(entry["actionId"], MaxActionIdLength),
                ReadFlag(entry["allowsCost"]),
                ReadFlag(entry["acknowledged"]),
                ParseCost(entry["cost"]),
                ParseCost(entry["observedCost"]),
                SanitizeText(ReadText(entry["message"]), MaxApprovalNoteLength))
            {
                Warnings = warnings
            });
        }

        return events;
    }

    private static string? ReadText(JsonNode? node)
    {
        try
        {
            return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        }
        catch (InvalidOperationException)
        {
            // An unpaired-surrogate escape cannot be decoded to a string.
            return null;
        }
    }

    private static bool? ReadFlag(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    private static DateTimeOffset? ReadTime(JsonNode? node) =>
        DateTimeOffset.TryParse(
            ReadText(node), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time.ToUniversalTime()
            : null;

    /// <summary>An opaque name that is sent back to the provider, so it is accepted exactly or not at all.</summary>
    private static string? ReadIdentifier(JsonNode? node, int maxLength) =>
        ReadText(node) is { Length: > 0 } text && text.Length <= maxLength &&
        text.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or ':' or '-')
            ? text
            : null;

    /// <summary>
    /// Text an administrator agrees to. Absent is fine (<paramref name="text"/> is null); present but unreadable, empty
    /// or too long to show in full is not.
    /// </summary>
    private static bool TryReadConsentText(JsonNode? node, out string? text)
    {
        text = null;
        if (node is null)
        {
            return true;
        }

        // The raw bound keeps padding from being cleaned at length; cleaning is then uncapped so nothing is cut off.
        if (ReadText(node) is not { } raw || raw.Length > MaxConsentTextLength * 2 ||
            SanitizeText(raw, int.MaxValue) is not { } cleaned || cleaned.Length > MaxConsentTextLength)
        {
            return false;
        }

        text = cleaned;
        return true;
    }
}
