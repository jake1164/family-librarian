using Bunit;
using FamilyLibrarian.Contracts.Publishing;
using FamilyLibrarian.Web.Client.Delivery;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

[TestClass]
public sealed class KindleAttemptHistoryRenderTests
{
    [TestMethod]
    public async Task SupportHistoryShowsPriorFailureAndExplainsTheLimitsOfTheHandoffAndAddressEvidence()
    {
        var latest = Attempt(3, true, "Submitted", null);
        var old = Attempt(2, false, "Failed", "Please configure the SMTP mail settings first...");
        var html = await RenderAsync([old, latest]);

        StringAssert.Contains(html, "Send details and attempt history (2)");
        Assert.IsTrue(html.IndexOf("Attempt 3", StringComparison.Ordinal) < html.IndexOf("Attempt 2", StringComparison.Ordinal));
        StringAssert.Contains(html, "(superseded)");
        StringAssert.Contains(html, "Please configure the SMTP mail settings first...");
        StringAssert.Contains(html, "Started");
        StringAssert.Contains(html, "Handoff completed");
        StringAssert.Contains(html, "epub");
        StringAssert.Contains(html, "Conversion requested: No");
        StringAssert.Contains(html, "current@kindle.com");
        StringAssert.Contains(html, "past attempts was not recorded");
        StringAssert.Contains(html, "cannot see the later SMTP task result");
        StringAssert.Contains(html, "Amazon acceptance");
        StringAssert.Contains(html, "Book 2811");
        StringAssert.Contains(html, latest.Id.ToString());
    }

    [TestMethod]
    public async Task MissingEvidenceIsExplicitAndFailureTextIsEncoded()
    {
        var row = Attempt(1, true, "Failed", "<script>alert('mail error')</script>") with
        {
            StartedAtUtc = null, CompletedAtUtc = null, CurrentTargetAddress = null, CurrentTargetEnabled = null
        };
        var html = await RenderAsync([row]);

        StringAssert.Contains(html, "No saved target");
        StringAssert.Contains(html, "disabled or unavailable");
        StringAssert.Contains(html, "Not recorded");
        Assert.IsFalse(html.Contains("<script>", StringComparison.Ordinal));
        StringAssert.Contains(html, "&lt;script&gt;");
    }

    private static DeliveryAttemptResponse Attempt(int number, bool latest, string status, string? failure) =>
        new(Guid.NewGuid(), null, null, "Book", "Reader", "reader@example.test", "2811", status, number,
            failure, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, Guid.NewGuid(), "Unconfirmed", null,
            latest, latest, null, false, false, "cwa", "epub", false, DateTimeOffset.UtcNow, "current@kindle.com", true);

    private static async Task<string> RenderAsync(IReadOnlyList<DeliveryAttemptResponse> attempts)
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var cut = context.Render<KindleAttemptHistory>(parameters => parameters.Add(c => c.Attempts, attempts));
        return cut.Markup;
    }
}
