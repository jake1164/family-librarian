using System.Text.Json;
using FamilyLibrarian.Application.Setup;

namespace FamilyLibrarian.Infrastructure.Setup;

/// <summary>
/// Reads /status without credentials. Only login methods and button text are kept, briefly cached for the setup
/// banner. Neither API credentials nor the full status document reach a member.
/// </summary>
public sealed class AudiobookshelfAuthenticationProbe(IHttpClientFactory clients, TimeProvider clock)
    : IAudiobookshelfAuthenticationProbe
{
    private CacheEntry? cached;

    public async Task<AudiobookshelfAuthentication?> GetAsync(string baseUrl, CancellationToken cancellationToken)
    {
        var endpoint = baseUrl.TrimEnd('/') + "/status";
        var previous = Volatile.Read(ref cached);
        if (previous is not null && previous.Endpoint == endpoint && previous.ExpiresAt > clock.GetUtcNow())
        {
            return previous.Authentication;
        }

        var authentication = await ReadAsync(endpoint, cancellationToken);
        Volatile.Write(ref cached, new CacheEntry(
            endpoint, clock.GetUtcNow().AddSeconds(authentication is null ? 5 : 30), authentication));
        return authentication;
    }

    private async Task<AudiobookshelfAuthentication?> ReadAsync(string endpoint, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0)
        {
            return null;
        }

        try
        {
            using var client = clients.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(3);
            client.MaxResponseContentBufferSize = 64 * 1024;
            using var response = await client.GetAsync(uri, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("isInit", out var initialized) || initialized.ValueKind != JsonValueKind.True ||
                !root.TryGetProperty("authMethods", out var methods) || methods.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var local = methods.EnumerateArray().Any(method => method.ValueKind == JsonValueKind.String && method.GetString() == "local");
            var openId = methods.EnumerateArray().Any(method => method.ValueKind == JsonValueKind.String && method.GetString() == "openid");
            if (!local && !openId)
            {
                return null;
            }

            var button = "Login with OpenId";
            if (openId && root.TryGetProperty("authFormData", out var form) && form.ValueKind == JsonValueKind.Object &&
                form.TryGetProperty("authOpenIDButtonText", out var label) && label.ValueKind == JsonValueKind.String &&
                label.GetString()?.Trim() is { Length: > 0 and <= 100 } text && !text.Any(char.IsControl))
            {
                button = text;
            }

            return new AudiobookshelfAuthentication(local, openId, button);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException ||
                                           exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private sealed record CacheEntry(string Endpoint, DateTimeOffset ExpiresAt, AudiobookshelfAuthentication? Authentication);
}
