using FamilyLibrarian.Application.Conversation;
using FamilyLibrarian.Application.ModelGateway;
using FamilyLibrarian.Contracts.Conversation;
using Microsoft.AspNetCore.Mvc;

namespace FamilyLibrarian.Web.Endpoints;

/// <summary>
/// The web chat (alpha.6 M3-3). The same <see cref="IConversationService"/> the Matrix adapter uses: this class only maps
/// HTTP to a turn and a reply back to JSON. Any signed-in member may chat; there is no administrative action in the engine,
/// and the caller's identity is the signed-in cookie principal, never anything in the body.
/// </summary>
internal static class ConversationEndpoints
{
    public const string RateLimitPolicy = "conversation-messages";
    public const string WebScopeKey = "web";
    private const int MaxMessageIdLength = 100;
    private const int MaxListIdLength = 40;

    /// <summary>The largest photo as base64 (a third larger), with room for the message.</summary>
    public const int MaxPhotoRequestBytes = ModelExecutionPolicy.MaxImageBytes / 3 * 4 + 64 * 1024;

    public static void MapConversationEndpoints(this IEndpointRouteBuilder app)
    {
        var conversation = app.MapGroup("/api/v1/conversation")
            .RequireAuthorization()
            .AddEndpointFilter<AntiforgeryEndpointFilter>();

        conversation.MapGet("/status", GetStatusAsync);
        conversation.MapPost("/messages", SendMessageAsync).RequireRateLimiting(RateLimitPolicy);

        // The same allowance as the Search page's photos: both spend the same model.
        conversation.MapPost("/photos", SendPhotoAsync)
            .RequireRateLimiting(CoverPhotoEndpoints.RateLimitPolicy)
            .WithMetadata(new RequestSizeLimitAttribute(MaxPhotoRequestBytes));
    }

    private static async Task<IResult> GetStatusAsync(
        ConversationOptions options, IConversationAvailability availability, CoverPhotoAvailability photos, CancellationToken cancellationToken)
    {
        var enabled = (await availability.GetAsync(cancellationToken)).Web;
        return Results.Ok(new ConversationStatusResponse(
            enabled, options.MaxInputCharacters, enabled && await photos.IsAvailableAsync(cancellationToken)));
    }

    private static async Task<IResult> SendMessageAsync(
        ConversationMessageRequest request,
        IConversationAvailability availability,
        IConversationService conversation,
        CancellationToken cancellationToken)
    {
        // A feature that is off does not exist: same answer as an unknown route.
        if (!(await availability.GetAsync(cancellationToken)).Web)
        {
            return Results.NotFound();
        }

        var messageId = string.IsNullOrWhiteSpace(request.MessageId) ? null : request.MessageId.Trim();
        if (messageId is { Length: > MaxMessageIdLength })
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["messageId"] = ["The message id is too long."] });
        }

        var listId = string.IsNullOrWhiteSpace(request.ListId) ? null : request.ListId.Trim();
        if (listId is { Length: > MaxListIdLength })
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["listId"] = ["The list id is too long."] });
        }

        var result = await conversation.HandleAsync(
            new ConversationTurn(ConversationTransports.Web, WebScopeKey, messageId, request.Text ?? string.Empty, listId), cancellationToken);

        return Answer(result);
    }

    private static async Task<IResult> SendPhotoAsync(
        ConversationPhotoRequest request,
        IConversationAvailability availability,
        CoverPhotoAvailability photos,
        IConversationService conversation,
        CancellationToken cancellationToken)
    {
        if (!(await availability.GetAsync(cancellationToken)).Web || !await photos.IsAvailableAsync(cancellationToken))
        {
            return Results.NotFound();
        }

        var messageId = string.IsNullOrWhiteSpace(request.MessageId) ? null : request.MessageId.Trim();
        if (messageId is { Length: > MaxMessageIdLength })
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["messageId"] = ["The message id is too long."] });
        }

        var photo = new ConversationPhoto(request.Photo ?? []);
        return Answer(await conversation.HandleAsync(
            new ConversationTurn(ConversationTransports.Web, WebScopeKey, messageId, request.Text ?? string.Empty, Photo: _ => Task.FromResult(photo)),
            cancellationToken));
    }

    private static IResult Answer(ConversationTurnResult result)
    {
        var response = ToResponse(result);
        return result.Reply.Kind switch
        {
            ConversationReplyKind.Unauthenticated => Results.Unauthorized(),
            ConversationReplyKind.RateLimited => Results.Json(response, statusCode: StatusCodes.Status429TooManyRequests),
            ConversationReplyKind.Disabled => Results.NotFound(),
            _ => Results.Ok(response)
        };
    }

    internal static ConversationReplyResponse ToResponse(ConversationTurnResult result) => new(
        result.Reply.Kind.ToString(),
        result.Reply.Text,
        result.Reply.Choices.Select(choice => new ConversationChoiceResponse(choice.Number, choice.Title, choice.Authors, choice.Detail)).ToArray(),
        result.Reply.Requests.Select(request => new ConversationRequestSummaryResponse(
            request.RequestId, request.Title, request.Authors, request.Status, request.Formats)).ToArray(),
        result.Reply.SuggestedReplies,
        result.Reply.RequestId,
        result.Replayed,
        (result.Reply.Answers ?? []).Select(card => new ConversationAnswerCardResponse(
            card.Kind,
            card.Heading,
            card.Lines.Select(line => new ConversationAnswerLineResponse(line.Title, line.Authors, line.Facts, line.Href)).ToArray(),
            card.Groups.Select(group => new ConversationAnswerGroupResponse(
                group.Heading,
                group.Lines.Select(line => new ConversationAnswerLineResponse(line.Title, line.Authors, line.Facts, line.Href)).ToArray())).ToArray(),
            card.Notes,
            card.Href)).ToArray(),
        result.Reply.ListId,
        result.Reply.Lead);
}
