using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using FamilyLibrarian.Application.Communications;
using FamilyLibrarian.Application.ModelGateway;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Communications;

namespace FamilyLibrarian.Infrastructure.Communications;

/// <summary>
/// A thin client over the Matrix Client-Server API v3, the same
/// raw-<see cref="IHttpClientFactory"/> style as <c>CwaCatalogClient</c>/
/// <c>AudiobookshelfApiClient</c> rather than a third-party Matrix SDK -- no
/// such SDK exists in this codebase's dependency set, and every other
/// admin-configured external service here is integrated the same way.
/// Response parsing is deliberately defensive (<see cref="JsonNode"/> rather
/// than a strict DTO), matching <c>AudiobookshelfApiClient</c>'s own
/// documented rationale: a shape mismatch degrades to a failure result, not
/// an exception. Not yet live-verified against a real homeserver -- same
/// disclosed gap as every other admin-configured HTTP integration in this
/// codebase before its first live pass.
/// </summary>
public sealed class HttpMatrixClient(IHttpClientFactory httpClientFactory) : IMatrixClient
{
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(20);

    public async Task<ConnectionTestOutcome> TestConnectionAsync(
        MatrixSettings settings, string accessToken, CancellationToken cancellationToken)
    {
        try
        {
            using var client = CreateClient(settings, accessToken);
            using var response = await client.GetAsync("_matrix/client/v3/account/whoami", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new ConnectionTestOutcome(false, await DescribeErrorAsync(response, cancellationToken));
            }

            var body = await ReadJsonAsync(response, cancellationToken);
            var userId = body?["user_id"]?.GetValue<string>();
            return new ConnectionTestOutcome(
                true, userId is null ? "Connected." : $"Connected as {userId}.");
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return new ConnectionTestOutcome(false, $"Could not reach the Matrix homeserver: {exception.Message}");
        }
    }

    public async Task<MatrixRoomResult> GetOrCreateDirectRoomAsync(
        MatrixSettings settings, string accessToken, string matrixUserId, CancellationToken cancellationToken)
    {
        try
        {
            using var client = CreateClient(settings, accessToken);
            var payload = new JsonObject
            {
                ["invite"] = new JsonArray(matrixUserId),
                ["is_direct"] = true,
                ["preset"] = "trusted_private_chat",
            };

            using var response = await client.PostAsJsonAsync("_matrix/client/v3/createRoom", payload, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return MatrixRoomResult.Failure(await DescribeErrorAsync(response, cancellationToken));
            }

            var body = await ReadJsonAsync(response, cancellationToken);
            var roomId = body?["room_id"]?.GetValue<string>();
            return roomId is null
                ? MatrixRoomResult.Failure("The homeserver did not return a room id.")
                : MatrixRoomResult.Success(roomId);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return MatrixRoomResult.Failure($"Could not reach the Matrix homeserver: {exception.Message}");
        }
    }

    public async Task<SendResult> SendMessageAsync(
        MatrixSettings settings, string accessToken, string roomId, string text, CancellationToken cancellationToken)
    {
        try
        {
            using var client = CreateClient(settings, accessToken);
            var payload = new JsonObject
            {
                ["msgtype"] = "m.text",
                ["body"] = text,
            };

            var transactionId = Guid.NewGuid().ToString("N");
            var requestUri = $"_matrix/client/v3/rooms/{Uri.EscapeDataString(roomId)}/send/m.room.message/{transactionId}";
            using var response = await client.PutAsJsonAsync(requestUri, payload, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return SendResult.Failure(await DescribeErrorAsync(response, cancellationToken));
            // The event id is optional metadata: a delivered message stays successful when the response has no readable id.
            try
            {
                if (JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken)) is JsonObject body &&
                    body["event_id"] is JsonValue value && value.TryGetValue<string>(out var eventId))
                    return SendResult.Success(eventId);
            }
            catch (Exception exception) when (exception is System.Text.Json.JsonException or HttpRequestException or OperationCanceledException)
            {
            }
            return SendResult.Success();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return SendResult.Failure($"Could not reach the Matrix homeserver: {exception.Message}");
        }
    }

    public async Task SetTypingAsync(
        MatrixSettings settings, string accessToken, string roomId, bool typing, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(settings.BotUserId))
        {
            return;
        }

        try
        {
            using var client = CreateClient(settings, accessToken);
            // The indicator expires by itself after the timeout, so a crash can never leave it on.
            var payload = typing
                ? new JsonObject { ["typing"] = true, ["timeout"] = 45_000 }
                : new JsonObject { ["typing"] = false };
            var requestUri = $"_matrix/client/v3/rooms/{Uri.EscapeDataString(roomId)}/typing/{Uri.EscapeDataString(settings.BotUserId)}";
            using var response = await client.PutAsJsonAsync(requestUri, payload, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            // Cosmetic only.
        }
    }

    public async Task<MatrixSendResult> SendRichMessageAsync(
        MatrixSettings settings, string accessToken, string roomId, string plainBody, string htmlBody,
        CancellationToken cancellationToken)
    {
        try
        {
            using var client = CreateClient(settings, accessToken);
            var payload = new JsonObject
            {
                ["msgtype"] = "m.text",
                ["body"] = plainBody,
                ["format"] = "org.matrix.custom.html",
                ["formatted_body"] = htmlBody,
            };

            var transactionId = Guid.NewGuid().ToString("N");
            var requestUri = $"_matrix/client/v3/rooms/{Uri.EscapeDataString(roomId)}/send/m.room.message/{transactionId}";
            using var response = await client.PutAsJsonAsync(requestUri, payload, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // DescribeErrorAsync only ever reads the response body, never the
                // request payload above -- the link lives in that payload and must
                // never reach a log or error string (HUMAN-ACQ-1).
                return MatrixSendResult.Failure(await DescribeErrorAsync(response, cancellationToken));
            }

            var body = await ReadJsonAsync(response, cancellationToken);
            return MatrixSendResult.Success(body?["event_id"]?.GetValue<string>());
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return MatrixSendResult.Failure($"Could not reach the Matrix homeserver: {exception.Message}");
        }
    }

    public async Task<SendResult> EditMessageAsync(
        MatrixSettings settings, string accessToken, string roomId, string eventId, string plainBody,
        string htmlBody, CancellationToken cancellationToken)
    {
        try
        {
            using var client = CreateClient(settings, accessToken);
            var newContent = new JsonObject
            {
                ["msgtype"] = "m.text",
                ["body"] = plainBody,
                ["format"] = "org.matrix.custom.html",
                ["formatted_body"] = htmlBody,
            };
            var payload = new JsonObject
            {
                ["msgtype"] = "m.text",
                ["body"] = $"* {plainBody}",
                ["format"] = "org.matrix.custom.html",
                ["formatted_body"] = $"* {htmlBody}",
                ["m.new_content"] = newContent,
                ["m.relates_to"] = new JsonObject
                {
                    ["rel_type"] = "m.replace",
                    ["event_id"] = eventId,
                },
            };

            var transactionId = Guid.NewGuid().ToString("N");
            var requestUri = $"_matrix/client/v3/rooms/{Uri.EscapeDataString(roomId)}/send/m.room.message/{transactionId}";
            using var response = await client.PutAsJsonAsync(requestUri, payload, cancellationToken);
            return response.IsSuccessStatusCode
                ? SendResult.Success()
                : SendResult.Failure(await DescribeErrorAsync(response, cancellationToken));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return SendResult.Failure($"Could not reach the Matrix homeserver: {exception.Message}");
        }
    }

    public async Task<MatrixSyncResult> SyncAsync(
        MatrixSettings settings, string accessToken, string? since, CancellationToken cancellationToken)
    {
        try
        {
            using var client = CreateClient(settings, accessToken);
            client.Timeout = TimeSpan.FromSeconds(40);

            var timeoutMs = since is null ? 0 : 25_000;
            var requestUri = $"_matrix/client/v3/sync?timeout={timeoutMs}"
                + (since is null ? "" : $"&since={Uri.EscapeDataString(since)}");
            using var response = await client.GetAsync(requestUri, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return MatrixSyncResult.Failure(await DescribeErrorAsync(response, cancellationToken));
            }

            var body = await ReadJsonAsync(response, cancellationToken);
            var nextBatch = Text(body, "next_batch");
            var botUserId = settings.BotUserId;
            var messages = new List<MatrixInboundMessage>();

            if (Member(Member(body, "rooms"), "join") is JsonObject joinedRooms)
            {
                foreach (var (roomId, room) in joinedRooms)
                {
                    if (Member(Member(room, "timeline"), "events") is not JsonArray events) continue;
                    messages.AddRange(events.Select(item => ReadMessage(roomId, item, botUserId)).OfType<MatrixInboundMessage>());
                }
            }

            return MatrixSyncResult.Success(nextBatch, messages);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return MatrixSyncResult.Failure($"Could not reach the Matrix homeserver: {exception.Message}");
        }
    }

    /// <summary>
    /// One timeline event as a message, or null when it is not one the bot acts on. Homeservers pass on whatever a sender wrote, so
    /// every field is read without assuming its type: an event that threw here would stop the bot at the same place on every poll.
    /// </summary>
    private static MatrixInboundMessage? ReadMessage(string roomId, JsonNode? item, string? botUserId)
    {
        var sender = Text(item, "sender");
        // Never react to the bot's own messages (verification codes, replies) echoed back through /sync.
        if (sender is null || string.Equals(sender, botUserId, StringComparison.Ordinal)) return null;

        var eventId = Text(item, "event_id");
        // Cannot be read (D-1: unencrypted rooms only); surfaced so the router can explain, never decrypted.
        var encrypted = new MatrixInboundMessage(roomId, sender, string.Empty, EventId: eventId, IsEncrypted: true);
        var type = Text(item, "type");
        if (type == "m.room.encrypted") return encrypted;
        if (type != "m.room.message") return null;

        var content = Member(item, "content");
        if (Text(content, "body") is not { } body) return null;
        var relation = Member(content, "m.relates_to");
        switch (Text(content, "msgtype"))
        {
            case "m.text":
                return new MatrixInboundMessage(roomId, sender, body, Text(Member(relation, "m.in_reply_to"), "event_id"), eventId);

            // An edited caption arrives as a new event with the same picture, which has already been answered.
            case "m.image" when Text(relation, "rel_type") != "m.replace":
                var address = Text(content, "url");
                if (address is null && Member(content, "file") is not null) return encrypted;
                // The body is a caption only when a different file name is given; otherwise it is the file name.
                var caption = Text(content, "filename") is { } fileName && fileName != body ? body : string.Empty;
                return new MatrixInboundMessage(
                    roomId, sender, caption, EventId: eventId, Image: new MatrixInboundImage(MatrixMediaUri.TryParse(address)));

            default:
                return null;
        }
    }

    private static JsonNode? Member(JsonNode? node, string name) => (node as JsonObject)?[name];

    private static string? Text(JsonNode? node, string name) =>
        Member(node, name) is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public async Task<byte[]?> DownloadImageAsync(
        MatrixSettings settings, string accessToken, MatrixMediaUri uri, bool scaled, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uri);
        try
        {
            using var client = CreateClient(settings, accessToken);
            client.Timeout = Timeout.InfiniteTimeSpan;
            // One limit for the headers and the body: the client's own timeout stops applying once the headers have arrived.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(DownloadTimeout);

            var address = $"{Uri.EscapeDataString(uri.ServerName)}/{uri.MediaId}";
            var requestUri = scaled
                ? $"_matrix/client/v1/media/thumbnail/{address}?width=1600&height=1600&method=scale&animated=false"
                : $"_matrix/client/v1/media/download/{address}";
            using var response = await client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode) return null;

            await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
            const int most = ModelExecutionPolicy.MaxImageBytes + 1;
            using var buffer = new MemoryStream();
            var chunk = new byte[81_920];
            int read;
            while (buffer.Length < most &&
                   (read = await body.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, most - buffer.Length)), limit.Token)) > 0)
            {
                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException ||
            (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    private HttpClient CreateClient(MatrixSettings settings, string accessToken)
    {
        var client = httpClientFactory.CreateClient();
        client.BaseAddress = new Uri($"{settings.HomeserverUrl!.TrimEnd('/')}/");
        client.Timeout = TimeSpan.FromSeconds(15);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private static async Task<JsonObject?> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return JsonNode.Parse(body) as JsonObject;
    }

    private static async Task<string> DescribeErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await ReadJsonAsync(response, cancellationToken);
            var errcode = body?["errcode"]?.GetValue<string>();
            var error = body?["error"]?.GetValue<string>();
            if (error is not null)
            {
                return errcode is null ? error : $"{errcode}: {error}";
            }
        }
        catch (Exception)
        {
            // Fall through to the generic status-based message below.
        }

        return $"The Matrix homeserver returned {(int)response.StatusCode} {response.ReasonPhrase}.";
    }
}
