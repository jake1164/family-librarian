using Bunit;
using FamilyLibrarian.Contracts.Setup;
using FamilyLibrarian.Web.Client.Setup;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

[TestClass]
public sealed class AudiobookSetupGuideTests
{
    private static BunitContext Context()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        return context;
    }

    private static AudiobookGuidanceResponse Guidance(bool openId = true) =>
        new("https://audio.example.org/books", true, openId, "Login with Family SSO");

    [TestMethod]
    public async Task PlatformSelectionChangesTheAppStoreQrIconAndConnectionLabelsTogether()
    {
        await using var context = Context();
        var cut = context.Render<AudiobookSetupGuide>(p => p.Add(c => c.Guidance, Guidance()));
        Assert.AreEqual(AudiobookSetupGuide.AppleStoreUrl, cut.FindComponent<QrCodeImage>().Instance.Text);
        Assert.IsNotNull(cut.Find("img[alt='AudioBooth app icon'][src$='audiobooth.png']"));
        StringAssert.Contains(cut.Find("ol").TextContent, "Server URL");
        StringAssert.Contains(cut.Find("ol").TextContent, "Login with SSO");
        Assert.AreEqual("true", cut.Find("button[aria-pressed]").GetAttribute("aria-pressed"));

        await cut.FindAll("button[aria-pressed]")[1].ClickAsync(new());

        Assert.AreEqual(AudiobookSetupGuide.AndroidStoreUrl, cut.FindComponent<QrCodeImage>().Instance.Text);
        Assert.IsNotNull(cut.Find("img[alt='Absorb app icon'][src$='absorb.png']"));
        Assert.IsNotNull(cut.Find($"a[href='{AudiobookSetupGuide.AndroidStoreUrl}']"));
        Assert.IsEmpty(cut.FindAll($"a[href='{AudiobookSetupGuide.AppleStoreUrl}']"));
        StringAssert.Contains(cut.Find("ol").TextContent, "Server address");
        StringAssert.Contains(cut.Find("ol").TextContent, "Login with Family SSO");
        Assert.AreEqual("true", cut.FindAll("button[aria-pressed]")[1].GetAttribute("aria-pressed"));
    }

    [TestMethod]
    public async Task TheConfiguredAddressIsCopyableAndTheBrowserLinkUsesIt()
    {
        await using var context = Context();
        context.JSInterop.Setup<bool>("familyLibrarian.copyText", Guidance().ServerUrl).SetResult(true);
        var cut = context.Render<AudiobookSetupGuide>(p => p.Add(c => c.Guidance, Guidance()));

        Assert.AreEqual(Guidance().ServerUrl, cut.Find(".setup-copy-value").TextContent);
        await cut.Find("button[aria-label='Copy Audiobookshelf server address']").ClickAsync(new());
        Assert.AreEqual("Copied.", cut.Find("[role=status]").TextContent);
        Assert.IsNotNull(cut.Find("a[href='https://audio.example.org/books']"));
        Assert.IsTrue(cut.FindAll("a").All(a => a.GetAttribute("rel") == "noopener noreferrer"));
        StringAssert.Contains(cut.Markup, "If you do not have audiobook access");
    }

    [TestMethod]
    public async Task LocalOnlyUsesAudiobookshelfCredentialsAndNeverPromisesFamilySso()
    {
        await using var context = Context();
        var cut = context.Render<AudiobookSetupGuide>(p => p.Add(c => c.Guidance, Guidance(openId: false)));
        StringAssert.Contains(cut.Find("ol").TextContent, "Audiobookshelf username and password");
        Assert.IsFalse(cut.Find("ol").TextContent.Contains("SSO", StringComparison.Ordinal));
        StringAssert.Contains(cut.Markup, "may be different from your Family Librarian password");
        await cut.FindAll("button[aria-pressed]")[1].ClickAsync(new());
        StringAssert.Contains(cut.Find("ol").TextContent, "Sign In");
    }

    [TestMethod]
    public async Task InstalledAppCanGoStraightToConnectionInstructions()
    {
        await using var context = Context();
        var cut = context.Render<AudiobookSetupGuide>(p => p.Add(c => c.Guidance, Guidance()));
        await cut.FindAll("button").Single(b => b.TextContent.Contains("I already have", StringComparison.Ordinal)).ClickAsync(new());
        Assert.IsEmpty(cut.FindComponents<QrCodeImage>());
        Assert.IsNotNull(cut.Find(".setup-copy-value"));
        Assert.AreEqual("2", cut.Find("ol").GetAttribute("start"));
    }

    [TestMethod]
    [DataRow("android", "Absorb")]
    [DataRow("apple", "AudioBooth")]
    [DataRow(null, "AudioBooth")]
    public async Task PhoneDetectionSuggestsThePlatformAndManualChoiceStillWorks(string? platform, string expected)
    {
        await using var context = Context();
        var module = context.JSInterop.SetupModule("./js/audiobook-setup.js");
        module.Setup<string?>("getPhonePlatform").SetResult(platform);
        var cut = context.Render<AudiobookSetupGuide>(p => p.Add(c => c.Guidance, Guidance()));
        cut.WaitForAssertion(() => Assert.AreEqual(expected, cut.Find("h2").TextContent));
        await cut.FindAll("button[aria-pressed]")[1].ClickAsync(new());
        Assert.AreEqual("Absorb", cut.Find("h2").TextContent);
    }

    [TestMethod]
    public async Task AManualChoiceWinsWhenDeviceDetectionFinishesLater()
    {
        await using var context = Context();
        var module = context.JSInterop.SetupModule("./js/audiobook-setup.js");
        var detection = module.Setup<string?>("getPhonePlatform");
        var cut = context.Render<AudiobookSetupGuide>(p => p.Add(c => c.Guidance, Guidance()));
        await cut.FindAll("button[aria-pressed]")[1].ClickAsync(new());
        detection.SetResult("apple");
        cut.WaitForAssertion(() => Assert.AreEqual("Absorb", cut.Find("h2").TextContent));
    }

    [TestMethod]
    public async Task ServerSuppliedButtonTextIsEncoded()
    {
        await using var context = Context();
        var cut = context.Render<AudiobookSetupGuide>(p => p.Add(c => c.Guidance,
            Guidance() with { OpenIdButtonText = "<script>bad()</script>" }));
        await cut.FindAll("button[aria-pressed]")[1].ClickAsync(new());
        Assert.IsEmpty(cut.FindAll("script"));
        StringAssert.Contains(cut.Find("ol").TextContent, "<script>bad()</script>");
    }
}
