using System.Net;
using System.Text;

namespace FamilyLibrarian.Web.Tests.Harness;

/// <summary>LibriVox is on by default and its health check runs when the Sources page opens, so the host answers it here.</summary>
internal sealed class AnsweringLibriVoxHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"books\":[]}", Encoding.UTF8, "application/json")
        });
}
