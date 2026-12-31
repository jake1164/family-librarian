using FamilyLibrarian.Application.Communications;

namespace FamilyLibrarian.Application.Conversation;

/// <summary>
/// Runs one inbound Matrix message through the conversation engine in a scope of its own. The scope matters: the principal is
/// established from the stored link for this one message and disappears with it, so concurrent messages from different people
/// can never see each other's identity.
/// </summary>
public interface IConversationTurnExecutor
{
    /// <summary>
    /// Authenticates the sender against the verified link and current account, then handles the message. Null means the
    /// message was not handled at all (not authenticated, no event id, or the feature is off): say nothing.
    /// </summary>
    Task<ConversationTurnResult?> RunMatrixTurnAsync(MatrixInboundMessage message, string text, CancellationToken cancellationToken);

    /// <summary>
    /// The same for a photo of a book cover. <paramref name="fetch"/> is called only once the sender is authenticated, the message is
    /// new and photos can be read, so a replayed or refused photo is neither downloaded nor shown to a model.
    /// </summary>
    Task<ConversationTurnResult?> RunMatrixPhotoAsync(
        MatrixInboundMessage message, Func<CancellationToken, Task<byte[]?>> fetch, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the message's room link and sender are still verified and the linked account can still use chat, read now and in a
    /// scope of its own. The adapter asks it after a turn and before sending, because a turn can take as long as a catalog source
    /// does; a reply is not sent into a room whose link or account changed while it was being prepared.
    /// </summary>
    Task<bool> StillAuthorizedAsync(MatrixInboundMessage message, CancellationToken cancellationToken);

    /// <summary>Records that a turn's reply was delivered, so a replay of the same event does not send it again.</summary>
    Task MarkDeliveredAsync(ConversationEventKey key, CancellationToken cancellationToken);
}
