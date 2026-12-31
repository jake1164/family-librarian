using System.Net;
using System.Net.Http.Headers;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Web.Client.Authentication;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace FamilyLibrarian.Web.Client.Catalog;

/// <summary>
/// Sends a cover photo to the host. The browser redraws the photo as a smaller JPEG first, which brings phone photos under the
/// host's limits and leaves out embedded details such as location. The host checks whatever arrives regardless.
/// </summary>
/// <param name="shrink">Replaces the browser's own image conversion, which needs a real browser.</param>
public sealed class CoverPhotoApiClient(
    HttpClient httpClient, AntiforgeryTokenProvider antiforgery, Func<IBrowserFile, Task<IBrowserFile>>? shrink = null)
{
    private const string Path = "api/v1/catalog/cover-photo";
    private const string PhotoType = "image/jpeg";
    private const int MaxSide = 2_048;
    private const long MaxBytes = 4 * 1024 * 1024;

    // The browser never says that it cannot open a picture, so waiting is the only sign. Formats every browser opens get long
    // enough for a slow phone; others (an iPhone's HEIC, which only some browsers open) get an answer sooner.
    private static readonly TimeSpan CommonFormatWait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan OtherFormatWait = TimeSpan.FromSeconds(6);

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await httpClient.GetFromJsonAsync<CoverPhotoStatusResponse>(Path, cancellationToken) is { Available: true };
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    public async Task<CoverPhotoResponse> IdentifyAsync(IBrowserFile photo, CancellationToken cancellationToken = default)
    {
        byte[] bytes;
        try
        {
            var wait = photo.ContentType is "image/jpeg" or "image/png" or "image/webp" ? CommonFormatWait : OtherFormatWait;
            var shrinking = shrink is null ? photo.RequestImageFileAsync(PhotoType, MaxSide, MaxSide).AsTask() : shrink(photo);
            var smaller = await shrinking.WaitAsync(wait, cancellationToken);
            await using var stream = smaller.OpenReadStream(MaxBytes, cancellationToken);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            bytes = buffer.ToArray();
        }
        catch (Exception exception) when (exception is JSException or IOException or TimeoutException)
        {
            return new CoverPhotoResponse(null, "This browser couldn't open that picture. Try a JPEG or PNG photo.");
        }

        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(PhotoType);
        using var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = content };
        await antiforgery.AttachAsync(request, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return new CoverPhotoResponse(null, "That's a lot of photos at once. Wait a minute and try again.");
        }

        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest or HttpStatusCode.ServiceUnavailable &&
            response.Content.Headers.ContentType?.MediaType == "application/json" &&
            await response.Content.ReadFromJsonAsync<CoverPhotoResponse>(cancellationToken) is { } answer)
        {
            return answer;
        }

        return new CoverPhotoResponse(null, null);
    }
}
