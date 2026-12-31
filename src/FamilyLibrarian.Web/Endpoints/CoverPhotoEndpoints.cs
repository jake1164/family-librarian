using System.Security.Claims;
using FamilyLibrarian.Application.Conversation;
using FamilyLibrarian.Application.ModelGateway;
using FamilyLibrarian.Contracts.Catalog;

namespace FamilyLibrarian.Web.Endpoints;

/// <summary>Turns a member's photo of a book cover into a catalog search. Any signed-in member may use it while the vision role is usable.</summary>
internal static class CoverPhotoEndpoints
{
    public const string RateLimitPolicy = "cover-photos";
    public const int PhotosPerMinute = 10;

    public static void MapCoverPhotoEndpoints(this IEndpointRouteBuilder app)
    {
        var photos = app.MapGroup("/api/v1/catalog/cover-photo")
            .RequireAuthorization()
            .AddEndpointFilter<AntiforgeryEndpointFilter>();

        photos.MapGet("/", GetStatusAsync);
        photos.MapPost("/", IdentifyAsync).RequireRateLimiting(RateLimitPolicy);
    }

    private static async Task<IResult> GetStatusAsync(CoverPhotoAvailability availability, CancellationToken cancellationToken) =>
        Results.Ok(new CoverPhotoStatusResponse(await availability.IsAvailableAsync(cancellationToken)));

    private static async Task<IResult> IdentifyAsync(
        HttpRequest request,
        ClaimsPrincipal principal,
        CoverPhotoAvailability availability,
        CoverIdentificationService covers,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            return Results.Unauthorized();
        }

        // A feature that is off does not exist: same answer as an unknown route.
        if (!await availability.IsAvailableAsync(cancellationToken))
        {
            return Results.NotFound();
        }

        var image = await ReadBoundedAsync(request.Body, cancellationToken);
        var result = await covers.IdentifyAsync(userId, image, request.ContentType, cancellationToken);
        var response = new CoverPhotoResponse(result.Query, result.Reason);
        return result.Status switch
        {
            CoverIdentificationStatus.InvalidImage => Results.Json(response, statusCode: StatusCodes.Status400BadRequest),
            CoverIdentificationStatus.Unavailable => Results.Json(response, statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => Results.Ok(response)
        };
    }

    /// <summary>
    /// The picture is the raw request body, not a form file: a form file over 64 KB is buffered to a temporary file, and a
    /// member's photo must never be written to disk. One byte over the limit is enough for the inspector to refuse it.
    /// </summary>
    private static async Task<byte[]> ReadBoundedAsync(Stream body, CancellationToken cancellationToken)
    {
        const int limit = ModelExecutionPolicy.MaxImageBytes + 1;
        using var buffer = new MemoryStream();
        var chunk = new byte[81_920];
        while (buffer.Length < limit)
        {
            var read = await body.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, limit - buffer.Length)), cancellationToken);
            if (read == 0)
            {
                break;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
