namespace FamilyLibrarian.Application.Conversation;

/// <summary>Names of the transports that can carry a conversation. A transport only translates identity and text.</summary>
public static class ConversationTransports
{
    public const string Matrix = "matrix";
    public const string Web = "web";

    public static bool IsKnown(string? transport) => transport is Matrix or Web;
}

/// <summary>
/// One user message, already tied to a transport. <paramref name="ScopeKey"/> is the Matrix room or the web channel the
/// conversation lives in; <paramref name="EventId"/> is the transport's id for this message (the Matrix event id, or a
/// client-generated id on the web) and is what makes a replayed message harmless. It is never an identity.
/// <paramref name="ListId"/> is set only by a button on an earlier reply: it names the list that button was drawn for, so a press that
/// arrives after a newer list replaced it is recognised as stale and does nothing. Typed text never carries one.
/// <paramref name="Photo"/> makes this a photo of a book cover; <paramref name="Text"/> is then what was written with it.
/// </summary>
public sealed record ConversationTurn(
    string Transport, string ScopeKey, string? EventId, string Text, string? ListId = null, ConversationPhotoSource? Photo = null);

/// <summary>Opens the photo of a turn. Called at most once, and only when the turn is new and allowed.</summary>
public delegate Task<ConversationPhoto> ConversationPhotoSource(CancellationToken cancellationToken);

/// <param name="Bytes">The unchecked picture, or null when it could not be fetched.</param>
/// <param name="Supported">False when no model may read photos here, so none was fetched.</param>
public sealed record ConversationPhoto(byte[]? Bytes, bool Supported = true);

public enum ConversationReplyKind
{
    Text,
    Help,
    Choices,
    Details,
    AskFormat,
    RequestCreated,
    RequestExists,
    Library,
    Status,
    Cancelled,
    OutOfDomain,
    NotUnderstood,
    Unauthenticated,
    Throttled,

    /// <summary>Too many messages too quickly (or a turn still running); a transport may answer 429.</summary>
    RateLimited,
    TooLong,
    Disabled,
    Unavailable,

    /// <summary>A bibliographic answer from the shared catalog-answer service: entries, groups and the checked scope.</summary>
    Answer,

    /// <summary>The edition titles one source states for a selected record.</summary>
    Editions,

    /// <summary>A selection is needed before the question can be answered (a series, an author or an ordering).</summary>
    Clarification
}

/// <summary>A numbered option the user can pick by number. Display text only; the real reference stays in server-side state.</summary>
public sealed record ConversationChoice(int Number, string Title, string Authors, string? Detail);

/// <summary>One line of an answer card: a record with the facts that line rests on. Every string is built on the server.</summary>
public sealed record ConversationAnswerCardLine(string Title, string? Authors, IReadOnlyList<string> Facts, string? Href);

/// <summary>A named group of records that is not the answer itself (undated, other classes, unverified credits, ...).</summary>
public sealed record ConversationAnswerCardGroup(string Heading, IReadOnlyList<ConversationAnswerCardLine> Lines);

/// <summary>
/// A structured answer for the page that can render more than plain text. It states the same facts as the text, and its links are
/// built only from validated application references (a saved catalog id), never from a provider string.
/// </summary>
public sealed record ConversationAnswerCard(
    string Kind,
    string Heading,
    IReadOnlyList<ConversationAnswerCardLine> Lines,
    IReadOnlyList<ConversationAnswerCardGroup> Groups,
    IReadOnlyList<string> Notes,
    string? Href = null);

/// <summary>A request as the requester may see it. No other user's data and no internal ids beyond the request's own.</summary>
public sealed record ConversationRequestSummary(Guid RequestId, string Title, string Authors, string Status, IReadOnlyList<string> Formats);

/// <summary>
/// What the conversation says back. Plain text is always present so any transport can show it; the structured parts let a
/// richer transport (the web page) offer cards and buttons that only ever send ordinary messages back.
/// </summary>
public sealed record ConversationReply(
    ConversationReplyKind Kind,
    string Text,
    IReadOnlyList<ConversationChoice> Choices,
    IReadOnlyList<ConversationRequestSummary> Requests,
    IReadOnlyList<string> SuggestedReplies,
    Guid? RequestId = null,
    IReadOnlyList<ConversationAnswerCard>? Answers = null,
    string? ListId = null,
    string? Lead = null)
{
    /// <summary>Opens the reply with a sentence of its own. It is in the text too, so a transport without cards needs nothing else.</summary>
    public ConversationReply After(string lead) => this with { Lead = lead, Text = $"{lead}\n{Text}" };

    public static ConversationReply Of(ConversationReplyKind kind, string text, params string[] suggestedReplies) =>
        new(kind, text, [], [], suggestedReplies);
}

/// <summary>The outcome of handling one turn, including whether it was a replay and whether its reply still needs delivering.</summary>
/// <param name="DeliveryPending">
/// For a replayed turn: the original reply was recorded but never confirmed as delivered, so the adapter should send it
/// again. Always true for a first-time turn until the adapter reports delivery.
/// </param>
public sealed record ConversationTurnResult(ConversationReply Reply, bool Replayed, bool DeliveryPending, ConversationEventKey? EventKey);

/// <summary>Identifies a recorded turn so an adapter can report that its reply was delivered.</summary>
public sealed record ConversationEventKey(string Transport, string ScopeKey, string EventId);
