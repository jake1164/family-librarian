using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Playwright;

namespace FamilyLibrarian.Web.Tests;

[TestClass]
[TestCategory("Release")]
public sealed class PublishingSettingsBrowserTests
{
    [TestMethod]
    public async Task PublishingCapabilitiesHaveIndependentSetupSavesTestsAndKindleEnablement()
    {
        if (Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_SETTINGS_BROWSER_TESTS") != "1")
            Assert.Inconclusive("Set FAMILY_LIBRARIAN_SETTINGS_BROWSER_TESTS=1 for the publishing settings browser regression.");
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var session = new CwaCapabilityEndpointTests.SetupSessionClient();
        await using var original = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<ICwaEreaderSessionClient>();
            services.AddSingleton<ICwaEreaderSessionClient>(session);
        });
        await using var factory = original.WithWebHostBuilder(builder => builder.UseStaticWebAssets());
        factory.UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));
        using var client = factory.CreateClient();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = true,
            ExecutablePath = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_E2E_CHROMIUM_EXECUTABLE")
        });
        var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1280, Height = 900 } });
        page.SetDefaultTimeout(30000);
        await page.GotoAsync(new Uri(client.BaseAddress!, "/login").ToString());
        await page.GetByLabel("Email", new() { Exact = true }).FillAsync(FamilyLibrarianAppFactory.AdminEmail);
        await page.GetByLabel("Password", new() { Exact = true }).FillAsync(FamilyLibrarianAppFactory.AdminPassword);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in", Exact = true }).ClickAsync();
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/");
        await page.GotoAsync(new Uri(client.BaseAddress!, "/settings/publishing").ToString());
        var kindle = page.GetByLabel("Send to Kindle", new() { Exact = true });
        await Assertions.Expect(kindle).Not.ToBeCheckedAsync();
        await Assertions.Expect(page.GetByText("Kindle setup help for family members", new() { Exact = true })).ToHaveCountAsync(0);
        await kindle.ClickAsync();
        await Assertions.Expect(kindle).Not.ToBeCheckedAsync();
        await Assertions.Expect(page.GetByLabel("CWA site root URL", new() { Exact = true })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Configure ebook publishing", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Configure OPDS catalog", Exact = true }).ClickAsync();
        await page.GetByLabel("CWA site root URL", new() { Exact = true }).FillAsync("https://books.example.test");
        await page.GetByLabel("Local ingest directory", new() { Exact = true }).FillAsync("unsaved-ingest-path");
        await page.GetByLabel("OPDS username", new() { Exact = true }).FillAsync("catalog-service");
        await page.GetByLabel("OPDS password", new() { Exact = true }).FillAsync("catalog-password");
        await page.GetByLabel("Service account username", new() { Exact = true }).FillAsync("kindle-service");
        await page.GetByLabel("Service account password", new() { Exact = true }).FillAsync("kindle-password");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save CWA connection", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByText("CWA connection saved.", new() { Exact = true })).ToBeVisibleAsync();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().CwaSettings.AsNoTracking().SingleAsync();
            Assert.IsNull(row.LocalIngestPath);
            Assert.IsNull(row.OpdsUsername);
            Assert.IsNull(row.EreaderServiceAccountUsername);
            Assert.IsFalse(row.HasEreaderServiceAccountPassword);
        }
        await Assertions.Expect(page.GetByLabel("Service account password", new() { Exact = true })).ToHaveValueAsync("kindle-password");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save OPDS settings", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByText("OPDS settings saved.", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByLabel("Service account password", new() { Exact = true })).ToHaveValueAsync("kindle-password");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save Kindle service account", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByText("Kindle service account saved.", new() { Exact = true })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Test service sign-in", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator("#cwa-kindle .mud-chip-content")).ToHaveTextAsync("Off");
        await Assertions.Expect(page.Locator("#cwa-kindle")).ToContainTextAsync("Service sign-in passed.");
        await Assertions.Expect(page.Locator("#cwa-opds .mud-chip-content")).ToHaveTextAsync("Not checked");
        await kindle.ClickAsync();
        await Assertions.Expect(page.GetByText("Kindle delivery enabled. Verify a real book delivery next.", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(kindle).ToBeCheckedAsync();
        await Assertions.Expect(page.GetByLabel("CWA", new() { Exact = true })).Not.ToBeCheckedAsync();
        await Assertions.Expect(page.GetByLabel("Local ingest directory", new() { Exact = true })).ToHaveValueAsync("unsaved-ingest-path");
        await page.GetByRole(AriaRole.Button, new() { Name = "Test saved OPDS", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator("#cwa-opds .mud-chip-content")).ToHaveTextAsync("Catalog reachable");
        await Assertions.Expect(page.Locator("#cwa-kindle .mud-chip-content")).ToHaveTextAsync("Service sign-in passed");
        await page.GetByLabel("Kindle sender address", new() { Exact = true }).FillAsync("sender-draft@example.test");
        await page.GetByRole(AriaRole.Button, new() { Name = "Set up Kindle delivery", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Set up Kindle delivery", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByLabel("Kindle sender address", new() { Exact = true })).ToHaveValueAsync("sender-draft@example.test");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save Kindle help", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByText("Kindle setup help saved.", new() { Exact = true })).ToBeVisibleAsync();
        await page.SetViewportSizeAsync(390, 844);
        var screenshotDirectory = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_PUBLISHING_REVIEW_IMAGES");
        if (!string.IsNullOrWhiteSpace(screenshotDirectory))
        {
            Directory.CreateDirectory(screenshotDirectory);
            await page.ScreenshotAsync(new() { Path = Path.Combine(screenshotDirectory, "publishing-mobile.png"), FullPage = true });
        }
        var overflow = await page.EvaluateAsync<string>("JSON.stringify([...document.querySelectorAll('.mud-main-content *')].filter(e => e.getBoundingClientRect().right > innerWidth + 1).map(e => ({tag:e.tagName,cls:e.className,text:e.textContent.slice(0,80),right:e.getBoundingClientRect().right})).slice(-15))");
        Assert.IsTrue(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth + 1"), $"Publishing settings must fit a phone: {overflow}");
        if (!string.IsNullOrWhiteSpace(screenshotDirectory))
        {
            await page.SetViewportSizeAsync(1280, 900);
            await page.ScreenshotAsync(new() { Path = Path.Combine(screenshotDirectory, "publishing-desktop.png"), FullPage = true });
        }
        await kindle.ClickAsync();
        await Assertions.Expect(page.GetByText("Kindle delivery disabled.", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(kindle).Not.ToBeCheckedAsync();
        await Assertions.Expect(page.GetByText("Kindle setup help for family members", new() { Exact = true })).ToBeHiddenAsync();
        Assert.AreEqual(0, session.Sends);
    }
}
