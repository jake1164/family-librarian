using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Infrastructure.Publishing;

/// <summary>
/// Tests Audiobookshelf with read-only requests only, and reports what it learned as separate results: whether the
/// server was reached and accepted the token, whether the configured library can be opened, and whether the account is
/// allowed to upload. A passing read never implies upload permission; that comes only from the account's own
/// <c>permissions.upload</c> flag (<c>GET /api/me</c>), and is <see cref="PublishingCheckResult.Unverified"/> when
/// Audiobookshelf does not give a clear answer. Nothing is ever uploaded or created to find out.
/// </summary>
public sealed class AudiobookshelfConnectionTester(
    IHttpClientFactory httpClientFactory, ICredentialProtector protector) : IAudiobookshelfConnectionTester
{
    public async Task<ConnectionTestOutcome> TestAsync(AudiobookshelfSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (string.IsNullOrWhiteSpace(settings.BaseUrl))
        {
            return new ConnectionTestOutcome(false, "No base URL is configured.");
        }

        if (string.IsNullOrWhiteSpace(settings.LibraryId))
        {
            return new ConnectionTestOutcome(false, "No library ID is configured.");
        }

        if (!settings.HasApiToken)
        {
            return new ConnectionTestOutcome(false, "No API token is configured.");
        }

        var token = protector.Unprotect(
            PublishingSecretPurposes.AudiobookshelfApiToken, settings.ProtectedApiToken!, settings.ApiTokenFormatVersion);
        if (token is null)
        {
            return new ConnectionTestOutcome(false, "The stored API token could not be decrypted.");
        }

        var baseUrl = settings.BaseUrl.TrimEnd('/');
        try
        {
            using var client = httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(10);

            using var libraryRequest = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/libraries/{settings.LibraryId}");
            libraryRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var libraryResponse = await client.SendAsync(libraryRequest, cancellationToken);

            switch (libraryResponse.StatusCode)
            {
                case HttpStatusCode.OK:
                    break;
                case HttpStatusCode.Unauthorized:
                    return Stopped("The API token was rejected.", PublishingCheckResult.Failed, PublishingCheckResult.Unverified);
                case HttpStatusCode.Forbidden:
                    return Stopped(
                        "The API token's user is not allowed to open the configured library.",
                        PublishingCheckResult.Passed, PublishingCheckResult.Failed);
                case HttpStatusCode.NotFound:
                    return Stopped("The configured library ID was not found.", PublishingCheckResult.Passed, PublishingCheckResult.Failed);
                default:
                    return Stopped(
                        $"Audiobookshelf responded with status {(int)libraryResponse.StatusCode}.",
                        PublishingCheckResult.Failed, PublishingCheckResult.Unverified);
            }

            var (uploadResult, uploadDetail) = await ReadUploadPermissionAsync(client, baseUrl, token, cancellationToken);
            var message = uploadResult switch
            {
                PublishingCheckResult.Passed => $"Connected and found the configured library. Upload permission: allowed. {uploadDetail}",
                PublishingCheckResult.Failed => $"Connected and found the configured library, but uploads will be refused. {uploadDetail}",
                _ => $"Connected and found the configured library. Upload permission: unverified. {uploadDetail}"
            };

            return new ConnectionTestOutcome(
                true,
                message,
                Readiness: new PublishingReadiness(
                    PublishingCheckResult.Passed,
                    PublishingCheckResult.Passed,
                    uploadResult,
                    "Audiobookshelf answered and accepted the API token.",
                    "The configured library was found.",
                    uploadDetail));
        }
        catch (HttpRequestException exception)
        {
            return Stopped($"Audiobookshelf is unreachable: {exception.Message}", PublishingCheckResult.Failed, PublishingCheckResult.Unverified);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient.Timeout fires as a cancellation; the caller's own token has not been cancelled.
            return Stopped("Audiobookshelf did not answer within 10 seconds.", PublishingCheckResult.Failed, PublishingCheckResult.Unverified);
        }
    }

    /// <summary>
    /// What the read stopped on. <paramref name="connection"/> and <paramref name="library"/> are set apart so a rejected token,
    /// a missing library and an unreachable server read as different problems; the upload check could not run, so it is
    /// unverified rather than guessed.
    /// </summary>
    private static ConnectionTestOutcome Stopped(string message, PublishingCheckResult connection, PublishingCheckResult library)
    {
        var libraryReached = connection == PublishingCheckResult.Passed;
        return new ConnectionTestOutcome(
            false,
            message,
            Readiness: new PublishingReadiness(
                connection,
                libraryReached ? library : PublishingCheckResult.Unverified,
                PublishingCheckResult.Unverified,
                connection == PublishingCheckResult.Passed ? "Audiobookshelf answered and accepted the API token." : message,
                libraryReached ? message : "Not checked: Audiobookshelf could not be reached with this token.",
                "Not checked: the library could not be read."));
    }

    /// <summary>
    /// Reads the account's own upload permission. The answer is trusted only when Audiobookshelf states it as a boolean
    /// (<c>permissions.upload</c>) for an active account; anything else is unverified, because guessing "allowed" is what
    /// let a read-capable account with Can Upload disabled look ready.
    /// </summary>
    private static async Task<(PublishingCheckResult Result, string Detail)> ReadUploadPermissionAsync(
        HttpClient client, string baseUrl, string token, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/me");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return (PublishingCheckResult.Unverified,
                    $"Audiobookshelf would not describe this account's permissions (status {(int)response.StatusCode}); nothing was uploaded to find out.");
            }

            var me = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (me?["isActive"] is JsonValue active && active.TryGetValue<bool>(out var isActive) && !isActive)
            {
                return (PublishingCheckResult.Failed, "This Audiobookshelf account is not active, so it cannot upload.");
            }

            if (me?["permissions"]?["upload"] is JsonValue upload && upload.TryGetValue<bool>(out var canUpload))
            {
                return canUpload
                    ? (PublishingCheckResult.Passed, "Read from the account's permissions; nothing was uploaded.")
                    : (PublishingCheckResult.Failed,
                        "This account does not have the Can Upload permission. In Audiobookshelf, enable Can Upload for the user that owns the API token.");
            }

            return (PublishingCheckResult.Unverified,
                "Audiobookshelf did not report an upload permission for this account; nothing was uploaded to find out.");
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException
            || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return (PublishingCheckResult.Unverified,
                "The account's permissions could not be read; nothing was uploaded to find out.");
        }
    }
}
