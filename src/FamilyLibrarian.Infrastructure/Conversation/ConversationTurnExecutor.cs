using FamilyLibrarian.Application.Communications;
using FamilyLibrarian.Application.Conversation;
using FamilyLibrarian.Application.ModelGateway;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FamilyLibrarian.Infrastructure.Conversation;

public sealed partial class ConversationTurnExecutor(
    IServiceScopeFactory scopes, ILogger<ConversationTurnExecutor> logger) : IConversationTurnExecutor
{
    public Task<ConversationTurnResult?> RunMatrixTurnAsync(MatrixInboundMessage message, string text, CancellationToken cancellationToken) =>
        RunAsync(message, text, fetch: null, cancellationToken);

    public Task<ConversationTurnResult?> RunMatrixPhotoAsync(
        MatrixInboundMessage message, Func<CancellationToken, Task<byte[]?>> fetch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(fetch);
        return RunAsync(message, message.Body, fetch, cancellationToken);
    }

    private async Task<ConversationTurnResult?> RunAsync(
        MatrixInboundMessage message, string text, Func<CancellationToken, Task<byte[]?>>? fetch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        // No event id means no way to make a replay harmless; real Matrix events always have one.
        if (string.IsNullOrWhiteSpace(message.EventId))
        {
            return null;
        }

        try
        {
            // A scope per message: the principal lives and dies with it.
            await using var scope = scopes.CreateAsyncScope();
            var availability = await scope.ServiceProvider.GetRequiredService<IConversationAvailability>().GetAsync(cancellationToken);
            if (!availability.Matrix)
            {
                return null;
            }

            var authenticated = await scope.ServiceProvider.GetRequiredService<MatrixPrincipalAuthenticator>()
                .AuthenticateAsync(message, cancellationToken);
            if (!authenticated.IsAuthenticated)
            {
                LogNotAuthenticated(authenticated.Outcome);
                return null;
            }

            ConversationPhotoSource? photo = null;
            if (fetch is not null)
            {
                var photos = scope.ServiceProvider.GetRequiredService<CoverPhotoAvailability>();
                photo = async token => await photos.IsAvailableAsync(token)
                    ? new ConversationPhoto(await fetch(token))
                    : new ConversationPhoto(null, Supported: false);
            }

            return await scope.ServiceProvider.GetRequiredService<IConversationService>().HandleAsync(
                new ConversationTurn(ConversationTransports.Matrix, message.RoomId, message.EventId, text, Photo: photo), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // One bad message must never wedge the sync loop. Nothing was recorded, so a retry by the user runs normally.
            LogTurnFailed(exception);
            return new ConversationTurnResult(
                ConversationReply.Of(ConversationReplyKind.Unavailable, "Something went wrong on my side. Please try that again in a moment."),
                Replayed: false, DeliveryPending: false, EventKey: null);
        }
    }

    public async Task<bool> StillAuthorizedAsync(MatrixInboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<MatrixPrincipalAuthenticator>()
                .StillAuthorizedAsync(message, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // When it cannot be confirmed it is not assumed: the reply is held back and a replay of the event offers it again.
            LogTurnFailed(exception);
            return false;
        }
    }

    public async Task MarkDeliveredAsync(ConversationEventKey key, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IConversationService>().MarkDeliveredAsync(key, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Worst case the reply is offered again on a replay of the same event.
            LogTurnFailed(exception);
        }
    }

    [LoggerMessage(EventId = 2101, Level = LogLevel.Information, Message = "Matrix conversation message was not authenticated ({Outcome}).")]
    private partial void LogNotAuthenticated(MatrixAuthenticationOutcome outcome);

    [LoggerMessage(EventId = 2102, Level = LogLevel.Warning, Message = "Matrix conversation turn failed.")]
    private partial void LogTurnFailed(Exception exception);
}
