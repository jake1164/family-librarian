using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Web.Endpoints;

/// <summary>Request-local projection of browser-link settings. The opening route loads them afresh.</summary>
internal sealed class ProviderBrowserLinks(AppDbContext database, IProviderRegistry builtIn, IHttpContextAccessor accessor)
{
    internal const string Unavailable = "External provider access is restricted to trusted networks to protect your account.";
    internal const string WithheldText = "See the request in Family Librarian for source details.";
    private Dictionary<string, Registration>? registrations;
    private bool trusted;

    private sealed record Registration(
        Guid Id, string ProviderId, bool Enabled, DateTimeOffset CreatedAtUtc, bool Restricted, string? InspectionBase);

    internal async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (registrations is not null) return;
        var entries = await (
            from provider in database.ExternalProviders.AsNoTracking()
            join rule in database.ProviderBrowserLinks.AsNoTracking()
                on provider.Id equals rule.RegistrationId into rules
            from rule in rules.DefaultIfEmpty()
            select new Registration(provider.Id, provider.ProviderId, provider.IsEnabled, provider.CreatedAtUtc,
                rule != null && rule.Restricted, rule == null ? null : rule.InspectionBase)).ToArrayAsync(cancellationToken);
        registrations = entries.ToDictionary(entry => entry.ProviderId, StringComparer.OrdinalIgnoreCase);

        if (accessor.HttpContext is not { } context) return;
        context.Response.Headers.CacheControl = "no-store";
        if (!entries.Any(entry => entry.Restricted)) return;

        var raw = await database.ProviderBrowserNetworks.Select(settings => settings.Networks)
            .SingleOrDefaultAsync(cancellationToken);
        trusted = ProviderBrowserNetwork.TryParseNetworks(raw, out var ranges) &&
                  ProviderBrowserNetwork.IsTrusted(context, ranges);
    }

    internal bool IsRestricted(string providerId) =>
        registrations!.TryGetValue(providerId, out var entry)
            ? entry.Restricted
            : builtIn.Find(providerId) is null;

    internal string? Project(
        string providerId, Guid? registrationId, string reference, string? destination, string? openingPath,
        DateTimeOffset? recordedAt = null)
    {
        if (!registrations!.TryGetValue(providerId, out var entry))
            return builtIn.Find(providerId) is null ? null : destination;
        if ((registrationId is { } id && entry.Id != id) ||
            (recordedAt is { } time && time < entry.CreatedAtUtc)) return null;
        if (!entry.Restricted) return destination;

        return openingPath is not null && Resolve(providerId, registrationId, reference, destination, recordedAt) is not null
            ? openingPath
            : null;
    }

    internal Uri? Resolve(
        string providerId, Guid? registrationId, string reference, string? destination, DateTimeOffset? recordedAt = null)
    {
        if (!trusted || !registrations!.TryGetValue(providerId, out var entry) || !entry.Enabled ||
            (registrationId is { } id && entry.Id != id) ||
            (registrationId is null && (recordedAt is null || recordedAt.Value < entry.CreatedAtUtc)) ||
            !entry.Restricted || entry.InspectionBase is not { } approved ||
            !TryNormalizeInspectionBase(approved, out var normalized) || normalized is null || !SafeSegment(reference))
        {
            return null;
        }

        var expected = normalized + reference;
        // Require the exact informational record path and result identifier. Reject query/fragment,
        // escaped path aliases, different ports, userinfo, and alternate destinations.
        return string.Equals(destination, expected, StringComparison.Ordinal) ? new Uri(expected) : null;
    }

    internal string? Text(string providerId, string? value, string? replacement = null) =>
        IsRestricted(providerId) ? SafeText(value, replacement) : value;

    internal static string? SafeText(string? value, string? replacement = null)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var decoded = value;
        for (var i = 0; i < 3; i++)
        {
            var next = Uri.UnescapeDataString(System.Net.WebUtility.HtmlDecode(decoded));
            if (next == decoded) break;
            decoded = next;
        }

        // Provider prose is informational and may be auto-linked in clients. Preserve ordinary
        // text, but never emit path/URL syntax from a restricted source.
        return decoded.Contains("://", StringComparison.Ordinal) ||
               decoded.Contains("//", StringComparison.Ordinal) ||
               decoded.Contains("www.", StringComparison.OrdinalIgnoreCase) ||
               decoded.Contains('\\')
            ? replacement
            : value;
    }

    internal static bool TryNormalizeInspectionBase(string? value, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        value = value.Trim();
        if (value.Length > 512 || value.Any(char.IsWhiteSpace) || value.IndexOfAny(['\\', '%', '?', '#', '@']) >= 0 ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var slash = value.IndexOf('/', value.IndexOf("://", StringComparison.Ordinal) + 3);
        if (slash < 0) return false;
        var path = value[slash..];
        if (!path.EndsWith('/') || path.Length <= 1 ||
            !path[1..^1].Split('/').All(InformationalSegment) || uri.AbsolutePath != path)
        {
            return false;
        }

        normalized = uri.GetLeftPart(UriPartial.Authority) + path;
        return true;
    }

    private static bool InformationalSegment(string value) =>
        SafeSegment(value) && value.ToLowerInvariant() is not
            ("download" or "downloads" or "redirect" or "redirector" or "login" or "signin" or "token" or "session");

    private static bool SafeSegment(string value) =>
        value is { Length: > 0 and <= 256 } && value is not ("." or "..") &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');
}
