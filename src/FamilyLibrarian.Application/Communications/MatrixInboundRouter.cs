using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Conversation;
using FamilyLibrarian.Application.Delivery;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Communications;

namespace FamilyLibrarian.Application.Communications;

/// <summary>
/// Handles one inbound Matrix DM (COMM-1 §D): a reply to a pending verification
/// code, a response to the linked user's most recent promptable ask, or an
/// administrator's FALLBACK reply to an exact provider alert event. Everything
/// else gets a generic reply pointing to the web app; this is a fixed command
/// set, not a general parser.
/// </summary>
public sealed class MatrixInboundRouter(
    IUserMatrixDestinationStore destinationStore,
    IOutboundCommunicationStore communicationStore,
    DeliveryAttemptService deliveryAttempts,
    IMatrixSettingsStore settingsStore,
    ICredentialProtector protector,
    IMatrixClient matrixClient,
    IClock clock,
    IAuditWriter audit,
    ProviderInteractionLinkService? providerInteractions = null,
    IConversationTurnExecutor? conversation = null,
    IConversationAvailability? conversationAvailability = null,
    IAcquisitionQuestionMatrixAnswers? acquisitionQuestions = null,
    ProviderInteractionAlertOptions? interactionOptions = null)
{
    private static readonly string[] AffirmativeReplies = ["yes", "yep", "y"];
    private static readonly string[] NegativeReplies = ["no", "nope", "n"];

    public async Task HandleMessageAsync(MatrixInboundMessage message, CancellationToken cancellationToken)
    {
        var destination = await destinationStore.FindByRoomIdAsync(message.RoomId, cancellationToken);
        if (destination is null)
        {
            // An unknown room: not a linked household member's DM. Never a valid target to reply into blind.
            return;
        }

        var settings = await settingsStore.FindAsync(cancellationToken);
        if (settings is not { IsEnabled: true, HasAccessToken: true })
        {
            return;
        }

        var accessToken = protector.Unprotect(
            CommunicationSecretPurposes.MatrixAccessToken, settings.ProtectedAccessToken!, settings.AccessTokenFormatVersion);
        if (accessToken is null)
        {
            return;
        }

        var body = CommandBody(message);
        var conversationOn = conversation is not null && conversationAvailability is not null &&
            (await conversationAvailability.GetAsync(cancellationToken)).Matrix;

        if (message.IsEncrypted)
        {
            await HandleEncryptedAsync(destination, message, conversationOn, settings, accessToken, cancellationToken);
            return;
        }

        // A photo is handled before every command, so what is written with it can never be taken as a code, a yes or a no.
        if (message.Image is { } image)
        {
            if (destination.IsVerified && IsLinkedSender(destination, message))
            {
                await HandlePhotoAsync(destination, message, image, conversationOn, settings, accessToken, cancellationToken);
            }

            return;
        }

        if (!destination.IsVerified)
        {
            // Only the Matrix account the link was requested for may answer its verification code.
            if (!IsLinkedSender(destination, message))
            {
                return;
            }

            await HandleVerificationReplyAsync(destination, body, settings, accessToken, cancellationToken);
            return;
        }

        if (string.Equals(body, "fallback", StringComparison.OrdinalIgnoreCase))
        {
            await HandleProviderFallbackReplyAsync(
                destination, message, settings, accessToken, cancellationToken);
            return;
        }

        // Everything below acts for the linked member, so the sender must be that member's Matrix account.
        if (!IsLinkedSender(destination, message))
        {
            return;
        }

        if (!IsYesNo(body) && acquisitionQuestions is not null &&
            await acquisitionQuestions.AnswerAsync(message, body, cancellationToken) is { } questionReply)
        {
            await ReplyAsync(settings, accessToken, destination.RoomId!, questionReply, cancellationToken);
            return;
        }

        // Existing commands keep priority: yes/no still answer the delivery confirmation exactly as before. Only text that
        // is not one of them can start or continue a conversation, and only when the feature is switched on.
        if (conversationOn && !IsYesNo(body) && !AcquisitionQuestionAnswerGrammar.IsKeyword(body))
        {
            await HandleConversationAsync(destination, message, body, settings, accessToken, cancellationToken);
            return;
        }

        await HandlePromptableReplyAsync(destination, body, settings, accessToken, cancellationToken);
    }

    private static bool IsLinkedSender(UserMatrixDestination destination, MatrixInboundMessage message) =>
        string.Equals(destination.MatrixUserId, message.SenderUserId, StringComparison.Ordinal);

    private static bool IsYesNo(string body) =>
        AffirmativeReplies.Contains(body, StringComparer.OrdinalIgnoreCase) || NegativeReplies.Contains(body, StringComparer.OrdinalIgnoreCase);

    private async Task HandlePhotoAsync(
        UserMatrixDestination destination, MatrixInboundMessage message, MatrixInboundImage image, bool conversationOn,
        MatrixSettings settings, string accessToken, CancellationToken cancellationToken)
    {
        if (!conversationOn)
        {
            await ReplyAsync(settings, accessToken, destination.RoomId!,
                "I can't look up photos here. Open Family Librarian to search for the book.", cancellationToken);
            return;
        }

        await AnswerAsync(
            destination, message,
            token => conversation!.RunMatrixPhotoAsync(
                message, fetch => MatrixPhotoFetcher.FetchAsync(matrixClient, settings, accessToken, image, fetch), token),
            settings, accessToken, cancellationToken);
    }

    private Task HandleConversationAsync(
        UserMatrixDestination destination, MatrixInboundMessage message, string body, MatrixSettings settings, string accessToken,
        CancellationToken cancellationToken) =>
        AnswerAsync(
            destination, message, token => conversation!.RunMatrixTurnAsync(message, body, token), settings, accessToken, cancellationToken);

    private async Task AnswerAsync(
        UserMatrixDestination destination, MatrixInboundMessage message, Func<CancellationToken, Task<ConversationTurnResult?>> run,
        MatrixSettings settings, string accessToken, CancellationToken cancellationToken)
    {
        // A slow answer (a hung catalog source) would otherwise leave the person looking at nothing. The indicator stays on
        // until the reply has been sent (or the turn has failed), then is cleared.
        await SetTypingAsync(settings, accessToken, destination.RoomId!, typing: true, cancellationToken);
        try
        {
            var result = await run(cancellationToken);
            if (result is null || (result.Replayed && !result.DeliveryPending))
            {
                return;
            }

            // The turn may have taken as long as a catalog source did. The room link, the sender and the account are checked again
            // now: a reply for a link that was removed or an account that was withdrawn in the meantime is neither sent nor marked
            // delivered, so nothing reaches the room and a replay of the event is judged on the then-current state.
            if (!await conversation!.StillAuthorizedAsync(message, cancellationToken))
            {
                return;
            }

            var sent = await ReplyAsync(settings, accessToken, destination.RoomId!, MatrixReplyFormatter.ToText(result.Reply, interactionOptions?.PublicOrigin), cancellationToken);
            if (sent.Succeeded && result.EventKey is not null)
            {
                await conversation.MarkDeliveredAsync(result.EventKey, cancellationToken);
            }
        }
        finally
        {
            await SetTypingAsync(settings, accessToken, destination.RoomId!, typing: false, CancellationToken.None);
        }
    }

    /// <summary>Cosmetic "typing..." indicator. Brief, best effort, and never allowed to affect the answer.</summary>
    private async Task SetTypingAsync(MatrixSettings settings, string accessToken, string roomId, bool typing, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await matrixClient.SetTypingAsync(settings, accessToken, roomId, typing, limit.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Encrypted rooms are unsupported (alpha.6 D-1). Say so to the linked member, and only when chat is on.</summary>
    private async Task HandleEncryptedAsync(
        UserMatrixDestination destination, MatrixInboundMessage message, bool conversationOn, MatrixSettings settings, string accessToken,
        CancellationToken cancellationToken)
    {
        // Someone still connecting hears this even with chat off: otherwise their code is silently never read.
        if (!IsLinkedSender(destination, message) || (destination.IsVerified && !conversationOn))
        {
            return;
        }

        await ReplyAsync(settings, accessToken, destination.RoomId!,
            "I can't read encrypted messages. Please chat with me in an unencrypted direct message, or use the Family Librarian web app.",
            cancellationToken);
    }

    private async Task HandleProviderFallbackReplyAsync(
        UserMatrixDestination destination, MatrixInboundMessage message, MatrixSettings settings,
        string accessToken, CancellationToken cancellationToken)
    {
        if (!string.Equals(destination.MatrixUserId, message.SenderUserId, StringComparison.Ordinal))
        {
            await ReplyAsync(settings, accessToken, destination.RoomId!,
                "Only the connected account can choose a provider fallback.", cancellationToken);
            return;
        }

        if (providerInteractions is null)
        {
            await ReplyAsync(settings, accessToken, destination.RoomId!,
                "Provider fallback replies are not available right now. Open Family Librarian's provider interactions page.",
                cancellationToken);
            return;
        }

        var result = await providerInteractions.UseFallbackFromMatrixReplyAsync(
            destination.UserId, message.RoomId, message.ReplyToEventId, cancellationToken);
        var reply = result.Kind switch
        {
            InteractionLinkClaimOutcomeKind.Claimed when !result.ProviderUnavailable =>
                $"The provider fallback was selected for {Quote(result.WorkTitle)}. The request will continue if the provider can fulfill it.",
            InteractionLinkClaimOutcomeKind.Claimed =>
                $"The fallback action was sent for {Quote(result.WorkTitle)}, but the provider could not confirm it. Open Family Librarian's provider interactions page to check the request.",
            InteractionLinkClaimOutcomeKind.ClaimedByOther =>
                $"Another administrator is handling this provider interaction ({result.ClaimedByDisplayName}).",
            InteractionLinkClaimOutcomeKind.NothingWaiting or InteractionLinkClaimOutcomeKind.Done =>
                "That provider interaction is no longer waiting for an action.",
            InteractionLinkClaimOutcomeKind.Expired =>
                "That provider alert has expired. Open Family Librarian to review the current request.",
            _ => "I couldn't match that reply to an active provider alert. Reply FALLBACK to the current alert message, or open Family Librarian's provider interactions page."
        };
        await ReplyAsync(settings, accessToken, destination.RoomId!, reply, cancellationToken);
    }

    private async Task HandleVerificationReplyAsync(
        UserMatrixDestination destination, string body, MatrixSettings settings, string accessToken,
        CancellationToken cancellationToken)
    {
        if (destination.VerificationCode is null ||
            !string.Equals(body, destination.VerificationCode, StringComparison.OrdinalIgnoreCase))
        {
            await ReplyAsync(settings, accessToken, destination.RoomId!,
                "That code didn't match. Send a new one from Message the Librarian in Family Librarian.", cancellationToken);
            return;
        }

        destination.Verify(clock.UtcNow);
        await destinationStore.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(
            AuditActions.MatrixIdentityLinkVerified, AuditSubjectTypes.MatrixIdentityLink, destination.UserId.ToString(),
            new { destination.UserId }, cancellationToken);

        await ReplyAsync(settings, accessToken, destination.RoomId!,
            "You're connected! The Librarian will message you here.", cancellationToken);
    }

    private async Task HandlePromptableReplyAsync(
        UserMatrixDestination destination, string body, MatrixSettings settings, string accessToken,
        CancellationToken cancellationToken)
    {
        var isAffirmative = AffirmativeReplies.Contains(body, StringComparer.OrdinalIgnoreCase);
        var isNegative = !isAffirmative && NegativeReplies.Contains(body, StringComparer.OrdinalIgnoreCase);
        if (!isAffirmative && !isNegative)
        {
            await ReplyAsync(settings, accessToken, destination.RoomId!,
                "I didn't understand that. Open Family Librarian's Requests page for the full picture.", cancellationToken);
            return;
        }

        var ask = await communicationStore.FindMostRecentByTypeAsync(
            destination.UserId, OutboundCommunicationTypes.KindleDeliveryConfirmationRequested, cancellationToken);
        if (ask?.RelatedEntityId is not { } attemptId)
        {
            await ReplyAsync(settings, accessToken, destination.RoomId!,
                "There's nothing waiting on a confirmation right now. Open Family Librarian's Requests page for the full picture.",
                cancellationToken);
            return;
        }

        var result = isAffirmative
            ? await deliveryAttempts.ConfirmReceivedAsync(attemptId, destination.UserId, cancellationToken)
            : await deliveryAttempts.ReportMissingAsync(attemptId, destination.UserId, cancellationToken);

        var reply = result.Outcome switch
        {
            ConfirmDeliveryOutcome.Success when isAffirmative => "Thanks, marked as delivered!",
            ConfirmDeliveryOutcome.Success => "Thanks -- we'll take a look and retry.",
            _ => "That's already been handled. Open Family Librarian's Requests page for the full picture.",
        };
        await ReplyAsync(settings, accessToken, destination.RoomId!, reply, cancellationToken);
    }

    private Task<SendResult> ReplyAsync(
        MatrixSettings settings, string accessToken, string roomId, string text, CancellationToken cancellationToken) =>
        matrixClient.SendMessageAsync(settings, accessToken, roomId, text, cancellationToken);

    private static string Quote(string? title) =>
        string.IsNullOrWhiteSpace(title) ? "the waiting request" : $"\"{title}\"";

    private static string CommandBody(MatrixInboundMessage message)
    {
        var body = message.Body.Trim();
        if (string.IsNullOrWhiteSpace(message.ReplyToEventId)) return body;

        // Matrix clients commonly prepend the quoted alert to m.text when
        // replying. Parse the text after that quote so a normal one-word reply
        // still works; the event relation remains the actual authorization
        // binding, never the quoted body itself.
        var separator = body.IndexOf("\n\n", StringComparison.Ordinal);
        if (separator <= 0) return body;
        var quote = body[..separator].Split('\n');
        return quote.All(line => line.TrimStart().StartsWith('>'))
            ? body[(separator + 2)..].Trim()
            : body;
    }
}
