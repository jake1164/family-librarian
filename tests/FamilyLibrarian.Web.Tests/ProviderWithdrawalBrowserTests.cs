using System.Collections.Concurrent;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Playwright;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// 77-06 in a real browser against local fixtures only: a closed request whose provider has not yet confirmed the
/// cancellation shows the administrator what is waiting and the one action there is, at desktop and phone width. The
/// "source" is the in-process fake the endpoint tests use; no provider or acquisition service is contacted.
/// </summary>
[TestClass]
[TestCategory("Release")]
public sealed class ProviderWithdrawalBrowserTests
{
    [TestMethod]
    public async Task AClosedRequestWithAPendingWithdrawalShowsItAndItsRetryAtDesktopAndPhoneWidth()
    {
        if (Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_WITHDRAWAL_BROWSER_TESTS") != "1")
            Assert.Inconclusive("Set FAMILY_LIBRARIAN_WITHDRAWAL_BROWSER_TESTS=1 for the isolated withdrawal browser regression.");
        var shots = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_ATTENTION_SCREENSHOT_DIR");

        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var client = new WaitingRecheckClient { StatusFailure = new HttpRequestException("The source is unreachable.") };
        await using var original = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IExternalProviderClient>();
            services.AddSingleton<IExternalProviderClient>(client);
        });
        await using var factory = original.WithWebHostBuilder(builder => builder.UseStaticWebAssets());
        factory.UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));
        using var api = factory.CreateClient();
        await api.PostAsJsonAsync("/api/auth/login", new FamilyLibrarian.Contracts.Authentication.LoginRequest
        {
            Email = FamilyLibrarianAppFactory.AdminEmail,
            Password = FamilyLibrarianAppFactory.AdminPassword
        });
        api.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(api));

        var created = await api.PostAsJsonAsync(
            "/api/v1/admin/external-providers/",
            new CreateExternalProviderRequest("waiting-source", "Waiting Source", "http://fake-waiting.test"));
        var provider = await created.Content.ReadFromJsonAsync<ExternalProviderResponse>();
        (await api.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider!.Id}/enabled", new SetExternalProviderEnabledRequest(true)))
            .EnsureSuccessStatusCode();
        (await api.PostAsync($"/api/v1/admin/external-providers/{provider.Id}/test", null)).EnsureSuccessStatusCode();

        var resolve = await api.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        var response = await api.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(work!.Id, ["Ebook"], null, false, false));
        var request = (await response.Content.ReadFromJsonAsync<BookRequestResponse>())!;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var format = await database.RequestFormats.SingleAsync(entity => entity.RequestId == request.Id);
            var now = DateTimeOffset.UtcNow;
            var job = new ProviderAcquisitionJob(
                request.Id, format.Id, provider.Id, provider.ProviderId, null, $"seed-{Guid.NewGuid():N}",
                "candidate-1", null, null, now.AddMinutes(-5));
            job.RecordSubmission("job-ebook", ProviderAcquisitionJobLifecycleState.Running, now.AddHours(1), now);
            job.Reschedule(now.AddHours(1), now);
            database.ProviderAcquisitionJobs.Add(job);
            await database.SaveChangesAsync();
        }

        (await api.PostAsJsonAsync($"/api/v1/requests/{request.Id}/transitions", new ChangeBookRequestStatusRequest("Cancelled", null)))
            .EnsureSuccessStatusCode();
        for (var pass = 0; pass < 2; pass++)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AcquisitionJobPollingService>().ProcessDueAsync(CancellationToken.None);
        }

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = true,
            ExecutablePath = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_E2E_CHROMIUM_EXECUTABLE")
        });
        var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1280, Height = 900 } });
        var errors = new ConcurrentQueue<string>();
        page.PageError += (_, error) => errors.Enqueue(error);
        var baseAddress = api.BaseAddress!;
        await page.GotoAsync(new Uri(baseAddress, "/login").ToString());
        await page.GetByLabel("Email", new() { Exact = true }).FillAsync(FamilyLibrarianAppFactory.AdminEmail);
        await page.GetByLabel("Password", new() { Exact = true }).FillAsync(FamilyLibrarianAppFactory.AdminPassword);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in", Exact = true }).ClickAsync();
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/");

        async Task ShotAsync(string name)
        {
            if (!string.IsNullOrEmpty(shots))
                await page.ScreenshotAsync(new() { Path = Path.Combine(shots, name + ".png"), FullPage = true });
        }

        // Desktop: the copy's own card says so and carries the action (the request page does not repeat it as a
        // separate line), and a pending withdrawal is never an attention item.
        await page.GotoAsync(new Uri(baseAddress, $"/admin/requests/{request.Id}").ToString());
        var line = page.Locator("[data-copy-card]");
        await Assertions.Expect(line).ToBeVisibleAsync();
        await Assertions.Expect(line.GetByText("The source has not confirmed the withdrawal yet", new() { Exact = false })).ToBeVisibleAsync();
        await Assertions.Expect(line.GetByRole(AriaRole.Button, new() { Name = "Retry withdrawal now" })).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-attention-reason]")).ToHaveCountAsync(0);
        await ShotAsync("withdrawal");

        // Phone: nothing overflows and the action is still reachable.
        await page.SetViewportSizeAsync(390, 844);
        await page.GotoAsync(new Uri(baseAddress, $"/admin/requests/{request.Id}").ToString());
        await Assertions.Expect(page.Locator("[data-copy-card]")).ToBeVisibleAsync();
        Assert.IsTrue(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth + 1"),
            "The request page must fit a phone viewport.");
        await ShotAsync("withdrawal-phone");

        // The action asks the host and leaves the line in place while the source is still unreachable.
        await page.GetByRole(AriaRole.Button, new() { Name = "Retry withdrawal now" }).ClickAsync();
        await Assertions.Expect(page.Locator("[data-copy-card]")).ToBeVisibleAsync();
        Assert.IsTrue(errors.IsEmpty, string.Join(Environment.NewLine, errors));
    }
}
