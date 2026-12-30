using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Infrastructure.Publishing;

/// <summary>
/// A thin client over Audiobookshelf's <c>/api/upload</c> and library-items
/// endpoints, confirmed real (not folder-scan-only) via the public API
/// reference and a production third-party integration (Libation) that uses
/// the same endpoint.
/// </summary>
/// <remarks>
/// Response parsing is deliberately defensive (<see cref="JsonNode"/> rather
/// than a strict DTO): the exact field names for a library item's title and
/// author were not independently verified against a live instance while this
/// was written, so a shape mismatch degrades to "not found" rather than an
/// exception — the same "not found is a normal outcome" posture used
/// throughout this pipeline. Revisit against a real Audiobookshelf instance
/// if matching proves unreliable in practice.
/// </remarks>
public sealed class AudiobookshelfApiClient(
    IHttpClientFactory httpClientFactory,
    IAudiobookshelfSettingsStore settingsStore,
    ICredentialProtector protector,
    IBookMatchService matchService) : IAudiobookshelfApiClient
{
    public async Task<BookMatchResult> FindExistingItemIdAsync(
        string title, string? author, CancellationToken cancellationToken, string? acceptedLanguage = null)
    {
        var settings = await settingsStore.FindAsync(cancellationToken);
        if (settings is null || string.IsNullOrWhiteSpace(settings.BaseUrl) ||
            string.IsNullOrWhiteSpace(settings.LibraryId) || !settings.HasApiToken)
        {
            return BookMatchResult.NoMatchResult;
        }

        var token = await ResolveTokenAsync(settings.ProtectedApiToken!, settings.ApiTokenFormatVersion);
        if (token is null)
        {
            return BookMatchResult.NoMatchResult;
        }

        using var client = CreateClient(token);
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"{settings.BaseUrl.TrimEnd('/')}/api/libraries/{settings.LibraryId}/items");

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return BookMatchResult.NoMatchResult;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return await matchService.MatchByTitleAuthorAsync(
            title, author, ExtractCandidates(body, title), cancellationToken, acceptedLanguage);
    }

    public async Task<bool> CanDeleteAsync(CancellationToken cancellationToken)
    {
        var (client, baseUrl) = await TryCreateAuthorizedClientAsync(cancellationToken);
        if (client is null) return false;
        using (client)
        {
            using var response = await client.GetAsync($"{baseUrl}/api/me", cancellationToken);
            if (!response.IsSuccessStatusCode) return false;
            var me = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            // Audiobookshelf enforces the delete flag for every account type, including an admin one whose flag was switched off.
            // The account type only decides it when the server did not say.
            if (me?["permissions"]?["delete"] is JsonValue flag && flag.TryGetValue<bool>(out var canDelete)) return canDelete;
            return me?["type"]?.GetValue<string>() is "root" or "admin";
        }
    }

    public async Task<string?> FindItemIdByExactTitleAsync(string exactTitle, CancellationToken cancellationToken)
    {
        var settings = await settingsStore.FindAsync(cancellationToken);
        var (client, baseUrl) = await TryCreateAuthorizedClientAsync(cancellationToken);
        if (client is null || settings is null) return null;
        using (client)
        {
            using var response = await client.GetAsync($"{baseUrl}/api/libraries/{settings.LibraryId}/items", cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            var results = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))?["results"]?.AsArray();
            // Audiobookshelf names an item from the audio files' own tags when they have any, not from the upload, so the title alone
            // would miss most real audiobooks. The item's folder (the last part of relPath) is named from the title it was uploaded under
            // and never changes, even after a rename, so it recognises our own upload either way.
            var matches = results?.Where(item => item?["media"]?["metadata"]?["title"]?.GetValue<string>() == exactTitle ||
                UploadFolderIsTheRequestedTitle(item?["relPath"]?.GetValue<string>(), exactTitle)).ToArray() ?? [];
            return matches.Length == 1 ? matches[0]!["id"]?.GetValue<string>() : null;
        }
    }

    public async Task<AudiobookshelfUploadTarget?> GetUploadTargetAsync(CancellationToken cancellationToken)
    {
        var settings = await settingsStore.FindAsync(cancellationToken);
        return settings is null ? null : TargetOf(settings);
    }

    private static AudiobookshelfUploadTarget? TargetOf(AudiobookshelfSettings settings) =>
        string.IsNullOrWhiteSpace(settings.BaseUrl) || string.IsNullOrWhiteSpace(settings.LibraryId) || string.IsNullOrWhiteSpace(settings.FolderId)
            ? null
            : new AudiobookshelfUploadTarget(
                AudiobookshelfUploadPath.NormalizeDestination(settings.BaseUrl), settings.LibraryId, settings.FolderId);

    public async Task<CandidateBook?> FindRecoveryItemAsync(
        AudiobookshelfUploadTarget target, string itemId, CancellationToken cancellationToken)
    {
        var settings = await settingsStore.FindAsync(cancellationToken);
        if (settings is not { IsEnabled: true, HasApiToken: true, BaseUrl: { } baseUrl } ||
            TargetOf(settings)?.Destination != target.Destination)
            return null;

        var token = await ResolveTokenAsync(settings.ProtectedApiToken!, settings.ApiTokenFormatVersion);
        if (token is null) return null;

        var address = new Uri($"{baseUrl.TrimEnd('/')}/api/items/{Uri.EscapeDataString(itemId)}?expanded=1");
        using var client = CreateClient(token);
        client.Timeout = TimeSpan.FromSeconds(30);
        using var response = await client.GetAsync(address, cancellationToken);
        if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri != address)
            return null;

        var item = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken)) as JsonObject;
        if (item is null || ReadItemText(item["id"]) != itemId || ReadItemText(item["libraryId"]) != target.LibraryId ||
            ReadItemText(item["folderId"]) != target.FolderId || ReadItemText(item["mediaType"]) != "book" ||
            !IsFalse(item["isMissing"]) || !IsFalse(item["isInvalid"]) ||
            item["media"] is not JsonObject media || media["audioFiles"] is not JsonArray { Count: > 0 } ||
            media["tracks"] is not JsonArray { Count: > 0 } || media["metadata"] is not JsonObject metadata || ReadItemText(metadata["title"]) is not { } title)
        {
            return null;
        }

        var author = ReadItemText(metadata["authorName"]);
        if (author is null && metadata["authors"] is JsonArray { Count: 1 } authors && authors[0] is JsonObject singleAuthor)
            author = ReadItemText(singleAuthor["name"]);
        return new CandidateBook(itemId, title, author, ReadItemText(metadata["language"]));
    }

    private static string? ReadItemText(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    private static bool IsFalse(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<bool>(out var flag) && !flag;

    public async Task<UploadedItemLookup> FindUploadedItemAsync(AudiobookshelfUploadIdentity identity, CancellationToken cancellationToken)
    {
        // Anything short of a clean, complete, readable listing is "undeterminable" or throws, never "none": an unreadable library
        // says nothing about whether the upload landed, and "none" is what allows a confirmed retry to upload again.
        var settings = await settingsStore.FindAsync(cancellationToken);
        var (client, baseUrl) = await TryCreateAuthorizedClientAsync(cancellationToken);
        if (client is null || settings is null)
        {
            throw new InvalidOperationException("Audiobookshelf is not fully configured.");
        }

        using (client)
        {
            if (TargetOf(settings)?.Destination != identity.Target.Destination)
            {
                return UploadedItemLookup.Undeterminable(
                    "The Audiobookshelf server address was changed after this upload was sent, and the configured credentials belong to the new address.");
            }

            var expected = AudiobookshelfUploadPath.TryPredict(identity.Title, identity.Author, out var exactPrediction);
            if (expected is null)
            {
                return UploadedItemLookup.Undeterminable(
                    "The title or author contains characters Audiobookshelf may rewrite in a folder name (or is very long), so the folder it created cannot be worked out reliably.");
            }

            using var response = await client.GetAsync(
                $"{baseUrl}/api/libraries/{Uri.EscapeDataString(identity.Target.LibraryId)}/items", cancellationToken);
            response.EnsureSuccessStatusCode();
            var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var results = root?["results"]?.AsArray()
                ?? throw new InvalidOperationException("Audiobookshelf returned a library listing that could not be read.");

            if (root?["total"] is JsonValue total && total.TryGetValue<int>(out var totalCount) && totalCount > results.Count)
            {
                return UploadedItemLookup.Undeterminable(
                    $"Audiobookshelf listed {results.Count} of {totalCount} items, so the rest could not be checked.");
            }

            return Classify(results, identity.Target, expected, exactPrediction);
        }
    }

    /// <summary>
    /// Decides from a complete library listing. An item is ours only when it is in this upload's own library and folder and its
    /// folder path is exactly the predicted one. Anything that merely looks similar, or lacks the fields that identify an item,
    /// blocks an "absent" answer instead of being guessed at.
    /// </summary>
    private static UploadedItemLookup Classify(
        JsonArray items, AudiobookshelfUploadTarget target, IReadOnlyList<IReadOnlyList<string>> expected, bool exactPrediction)
    {
        var found = new List<string>();
        var near = 0;
        var unreadable = 0;
        foreach (var item in items)
        {
            var id = item?["id"]?.GetValue<string>();
            var relPath = item?["relPath"]?.GetValue<string>();
            if (item is null || string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(relPath))
            {
                unreadable++;
                continue;
            }

            var segments = relPath.Replace('\\', '/').Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            var folderId = item["folderId"]?.GetValue<string>();
            var libraryId = item["libraryId"]?.GetValue<string>();
            var sameFolder = string.IsNullOrWhiteSpace(folderId) ? (bool?)null : string.Equals(folderId, target.FolderId, StringComparison.Ordinal);
            var sameLibrary = string.IsNullOrWhiteSpace(libraryId) ? (bool?)null : string.Equals(libraryId, target.LibraryId, StringComparison.Ordinal);
            if (sameFolder == false || sameLibrary == false)
            {
                // Another library or upload folder: its paths say nothing about this upload.
                continue;
            }

            if (expected.Any(path => segments.SequenceEqual(path, StringComparer.Ordinal)))
            {
                if (sameFolder is null || sameLibrary is null)
                {
                    // The right path, but nothing says it is in the right library and folder: the same path under another
                    // folder is a different item, so this is not evidence either way.
                    unreadable++;
                    continue;
                }

                found.Add(id);
            }
            else if (expected.Any(path => segments.Length == path.Count && SameNameDifferingOnlyInCaseOrForm(segments, path)))
            {
                near++;
            }
        }

        if (found.Count == 1 && near == 0)
        {
            return UploadedItemLookup.Found(found[0]);
        }

        if (found.Count > 0 || near > 0)
        {
            return UploadedItemLookup.Ambiguous(
                $"{found.Count} item(s) stored exactly there and {near} stored under a name that differs only in letter case or Unicode form.");
        }

        if (unreadable > 0)
        {
            return UploadedItemLookup.Undeterminable(
                $"{unreadable} library item(s) did not report their folder, library or path, so the listing cannot rule this upload out.");
        }

        return exactPrediction
            ? UploadedItemLookup.NotFound()
            : UploadedItemLookup.Undeterminable(
                "The folder name contains a colon, which Audiobookshelf rewrites in a way that is not documented in detail, so an absent folder does not prove the upload did not land.");
    }

    private static bool SameNameDifferingOnlyInCaseOrForm(string[] actual, IReadOnlyList<string> expected)
    {
        for (var index = 0; index < actual.Length; index++)
        {
            if (!string.Equals(
                    actual[index].Normalize(System.Text.NormalizationForm.FormC),
                    expected[index].Normalize(System.Text.NormalizationForm.FormC),
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static string Truncate(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength];

    public async Task<bool> DeleteItemHardAsync(string itemId, CancellationToken cancellationToken)
    {
        var (client, baseUrl) = await TryCreateAuthorizedClientAsync(cancellationToken);
        if (client is null) return false;
        using (client)
        {
            using var response = await client.DeleteAsync($"{baseUrl}/api/items/{Uri.EscapeDataString(itemId)}?hard=1", cancellationToken);
            if (response.IsSuccessStatusCode) return true;
            // "Not found" is also what a wrong address or a proxy answers, so it only counts as "already deleted" (an upgrade resuming
            // after an interruption) when the library's own listing loads and no longer contains the item.
            return response.StatusCode == System.Net.HttpStatusCode.NotFound && await IsAbsentFromLibraryAsync(client, baseUrl, itemId, cancellationToken);
        }
    }

    private async Task<bool> IsAbsentFromLibraryAsync(HttpClient client, string baseUrl, string itemId, CancellationToken cancellationToken)
    {
        var settings = await settingsStore.FindAsync(cancellationToken);
        if (settings is null) return false;
        using var response = await client.GetAsync($"{baseUrl}/api/libraries/{settings.LibraryId}/items", cancellationToken);
        if (!response.IsSuccessStatusCode) return false;
        var results = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))?["results"]?.AsArray();
        return results is not null && results.All(item => item?["id"]?.GetValue<string>() != itemId);
    }

    public async Task<bool> RenameItemAsync(string itemId, string title, CancellationToken cancellationToken)
    {
        var (client, baseUrl) = await TryCreateAuthorizedClientAsync(cancellationToken);
        if (client is null) return false;
        using (client)
        {
            var body = new JsonObject { ["metadata"] = new JsonObject { ["title"] = title } }.ToJsonString();
            using var request = new HttpRequestMessage(HttpMethod.Patch, $"{baseUrl}/api/items/{Uri.EscapeDataString(itemId)}/media")
            { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
            using var response = await client.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode;
        }
    }

    private async Task<(HttpClient? Client, string BaseUrl)> TryCreateAuthorizedClientAsync(CancellationToken cancellationToken)
    {
        var settings = await settingsStore.FindAsync(cancellationToken);
        if (settings is null || string.IsNullOrWhiteSpace(settings.BaseUrl) || string.IsNullOrWhiteSpace(settings.LibraryId) || !settings.HasApiToken)
            return (null, string.Empty);
        var token = await ResolveTokenAsync(settings.ProtectedApiToken!, settings.ApiTokenFormatVersion);
        return token is null ? (null, string.Empty) : (CreateClient(token), settings.BaseUrl.TrimEnd('/'));
    }

    public Task<AudiobookshelfUploadResult> UploadAsync(
        Stream content,
        string filename,
        string title,
        string? author,
        CancellationToken cancellationToken) =>
        UploadAsync([(content, filename)], title, author, expectedTarget: null, cancellationToken);

    public Task<AudiobookshelfUploadResult> UploadBundleAsync(
        IReadOnlyList<(Stream Content, string Filename)> tracks,
        string title,
        string? author,
        CancellationToken cancellationToken) =>
        UploadAsync(tracks, title, author, expectedTarget: null, cancellationToken);

    public Task<AudiobookshelfUploadResult> UploadToTargetAsync(
        Stream content, string filename, AudiobookshelfUploadIdentity identity, CancellationToken cancellationToken) =>
        UploadAsync([(content, filename)], identity.Title, identity.Author, identity.Target, cancellationToken);

    public Task<AudiobookshelfUploadResult> UploadBundleToTargetAsync(
        IReadOnlyList<(Stream Content, string Filename)> tracks, AudiobookshelfUploadIdentity identity, CancellationToken cancellationToken) =>
        UploadAsync(tracks, identity.Title, identity.Author, identity.Target, cancellationToken);

    private async Task<AudiobookshelfUploadResult> UploadAsync(
        IReadOnlyList<(Stream Content, string Filename)> tracks,
        string title,
        string? author,
        AudiobookshelfUploadTarget? expectedTarget,
        CancellationToken cancellationToken)
    {
        var settings = await settingsStore.FindAsync(cancellationToken);
        if (settings is null || string.IsNullOrWhiteSpace(settings.BaseUrl) ||
            string.IsNullOrWhiteSpace(settings.LibraryId) || string.IsNullOrWhiteSpace(settings.FolderId) ||
            !settings.HasApiToken)
        {
            return new AudiobookshelfUploadResult(false, null, "Audiobookshelf is not fully configured.");
        }

        // The destination was recorded before this was sent. If the settings moved in between, nothing is sent: an upload that
        // was recorded for one library must never land in another.
        if (expectedTarget is not null && TargetOf(settings) != expectedTarget)
        {
            return new AudiobookshelfUploadResult(
                false, null, "The Audiobookshelf destination changed before the upload was sent, so nothing was uploaded.");
        }

        var token = await ResolveTokenAsync(settings.ProtectedApiToken!, settings.ApiTokenFormatVersion);
        if (token is null)
        {
            return new AudiobookshelfUploadResult(false, null, "The stored Audiobookshelf API token could not be decrypted.");
        }

        using var client = CreateClient(token);
        using var form = new MultipartFormDataContent
        {
            { new StringContent(settings.LibraryId), "library" },
            { new StringContent(settings.FolderId), "folder" },
            { new StringContent(title), "title" }
        };

        if (!string.IsNullOrWhiteSpace(author))
        {
            form.Add(new StringContent(author), "author");
        }

        // Audiobookshelf expects every uploaded file under its zero-based
        // numeric field name ("0", "1", ...), rather than a repeated
        // generic field. This is how its upload handler retains every track
        // in a multipart audiobook bundle.
        for (var index = 0; index < tracks.Count; index++)
        {
            var (content, filename) = tracks[index];
            var fileContent = new StreamContent(content);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(fileContent, index.ToString(CultureInfo.InvariantCulture), filename);
        }

        using var response = await client.PostAsync($"{settings.BaseUrl.TrimEnd('/')}/api/upload", form, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // The status and Audiobookshelf's own words are kept apart from the summary so the caller can tell a permission
            // refusal (403) from a server error (5xx) and explain each; the body is only ever shown sanitized and truncated.
            return new AudiobookshelfUploadResult(
                false, null, $"Upload failed with status {(int)response.StatusCode}.", (int)response.StatusCode, Truncate(body, 500));
        }

        return new AudiobookshelfUploadResult(true, ExtractItemId(body), null);
    }

    private async Task<string?> ResolveTokenAsync(string protectedValue, int formatVersion) =>
        await Task.FromResult(
            protector.Unprotect(PublishingSecretPurposes.AudiobookshelfApiToken, protectedValue, formatVersion));

    private HttpClient CreateClient(string token)
    {
        var client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromMinutes(10);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>
    /// Every library item, normalized to a <see cref="CandidateBook"/>.
    /// Filtering (title/author matching, uniqueness) is delegated to
    /// <see cref="IBookMatchService"/> rather than done here — deliberately
    /// collects every item rather than stopping at the first title/author
    /// match, so an ambiguous library (two items matching this title) is
    /// reported as such instead of the first one silently winning.
    /// </summary>
    /// <remarks>
    /// Audiobookshelf prefers the audio file's own tags over the upload folder when naming an item, so an accepted
    /// collection or other variant is listed under its tagged title even though it was uploaded as the requested
    /// book. When the item's folder (the last segment of <c>relPath</c>, named from the title we uploaded under) is the
    /// requested title, that title is used so we recognise our own upload.
    /// </remarks>
    private static List<CandidateBook> ExtractCandidates(string listResponseJson, string requestedTitle)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(listResponseJson);
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }

        var items = root?["results"]?.AsArray() ?? root?["items"]?.AsArray();
        if (items is null)
        {
            return [];
        }

        var candidates = new List<CandidateBook>();
        foreach (var item in items)
        {
            var metadata = item?["media"]?["metadata"];
            var itemTitle = metadata?["title"]?.GetValue<string>();
            var id = item?["id"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(itemTitle) || string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            if (UploadFolderIsTheRequestedTitle(item?["relPath"]?.GetValue<string>(), requestedTitle))
            {
                itemTitle = requestedTitle;
            }

            var itemAuthor = metadata?["authorName"]?.GetValue<string>();
            var itemLanguage = metadata?["language"]?.GetValue<string>();
            candidates.Add(new CandidateBook(id, itemTitle, itemAuthor, itemLanguage));
        }

        return candidates;
    }

    private static bool UploadFolderIsTheRequestedTitle(string? relPath, string requestedTitle)
    {
        if (string.IsNullOrWhiteSpace(relPath))
        {
            return false;
        }

        var folder = relPath.Replace('\\', '/').TrimEnd('/').Split('/')[^1];
        // Audiobookshelf strips characters a path cannot hold, so compare letters and digits only.
        return FoldToLettersAndDigits(folder) is { Length: > 0 } folded && folded == FoldToLettersAndDigits(requestedTitle);
    }

    private static string FoldToLettersAndDigits(string value) =>
        string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static string? ExtractItemId(string uploadResponseJson)
    {
        try
        {
            var root = JsonNode.Parse(uploadResponseJson);
            return root?["id"]?.GetValue<string>() ?? root?["libraryItem"]?["id"]?.GetValue<string>();
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
