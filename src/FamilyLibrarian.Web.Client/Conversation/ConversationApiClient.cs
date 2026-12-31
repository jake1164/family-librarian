using System.Net;
using FamilyLibrarian.Contracts.Conversation;
using FamilyLibrarian.Web.Client.Authentication;

namespace FamilyLibrarian.Web.Client.Conversation;

/// <summary>Typed client for the web chat. Every call is the signed-in member's own; the host never trusts anything but the cookie.</summary>
public sealed class ConversationApiClient(HttpClient httpClient, AntiforgeryTokenProvider antiforgery)
{
    private const string BasePath = "api/v1/conversation";

    public async Task<ConversationStatusResponse> GetStatusAsync(CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<ConversationStatusResponse>($"{BasePath}/status", cancellationToken)
        ?? new ConversationStatusResponse(false, 0);

    /// <summary>
    /// Sends one message. <paramref name="messageId"/> makes a retry of the same message harmless. Null when the chat is
    /// switched off or the member is no longer signed in. <paramref name="listId"/> is the list a button was drawn for; the host
    /// ignores a press for any list but the current one.
    /// </summary>
    public Task<ConversationReplyResponse?> SendAsync(
        string text, string messageId, string? listId = null, CancellationToken cancellationToken = default) =>
        PostAsync("messages", new ConversationMessageRequest(text, messageId, listId), cancellationToken);

    /// <summary>Sends a photo of a book cover, with what was written about it.</summary>
    public Task<ConversationReplyResponse?> SendPhotoAsync(
        byte[] photo, string text, string messageId, CancellationToken cancellationToken = default) =>
        PostAsync("photos", new ConversationPhotoRequest(photo, text, messageId), cancellationToken);

    private async Task<ConversationReplyResponse?> PostAsync<T>(string path, T body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BasePath}/{path}") { Content = JsonContent.Create(body) };
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized)
        {
            return null;
        }

        // The photo limit is the host's own and has no reply in it.
        if (response.StatusCode == HttpStatusCode.TooManyRequests && response.Content.Headers.ContentType?.MediaType != "application/json")
        {
            return new ConversationReplyResponse("RateLimited", "That's a lot at once. Wait a minute and try again.", [], [], [], null, false, []);
        }

        if (response.StatusCode != HttpStatusCode.TooManyRequests) response.EnsureSuccessStatusCode();

        // 429 carries the same body shape (a "slow down" reply), so the page can show it like any other answer.
        return await response.Content.ReadFromJsonAsync<ConversationReplyResponse>(cancellationToken);
    }
}
