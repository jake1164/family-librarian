using System.Collections.Concurrent;
using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// The request page's provider activity in a real browser against local fixtures only (77-12 / FL-77-02): compact latest
/// rows that filters never touch, a collapsed history that filters, pages and folds repeats, and state that survives an
/// action on the page. Nothing here contacts a provider; the ledger rows are seeded directly.
/// </summary>
[TestClass]
[TestCategory("Release")]
public sealed class ProviderActivityBrowserTests
{
    [TestMethod]
    public async Task LatestRowsStayPutWhileTheCollapsedHistoryFiltersPagesAndKeepsItsState()
    {
        if (Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_PROVIDER_ACTIVITY_BROWSER_TESTS") != "1")
            Assert.Inconclusive("Set FAMILY_LIBRARIAN_PROVIDER_ACTIVITY_BROWSER_TESTS=1 for the isolated provider activity browser regression.");
        var shots = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_PROVIDER_ACTIVITY_SCREENSHOT_DIR");

        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var original = new FamilyLibrarianAppFactory(fixture.ConnectionString);
        await using var factory = original.WithWebHostBuilder(builder => builder.UseStaticWebAssets());
        factory.UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));
        using var api = factory.CreateClient();
        await api.PostAsJsonAsync("/api/auth/login", new FamilyLibrarian.Contracts.Authentication.LoginRequest
        {
            Email = FamilyLibrarianAppFactory.AdminEmail,
            Password = FamilyLibrarianAppFactory.AdminPassword
        });
        api.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(api));
        var resolve = await api.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        var created = await api.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(work!.Id, ["Ebook", "Audiobook"], null, false, false));
        var request = (await created.Content.ReadFromJsonAsync<BookRequestResponse>())!;
        var ebook = request.Formats.Single(format => format.MediaType == "Ebook").FormatId;
        var audiobook = request.Formats.Single(format => format.MediaType == "Audiobook").FormatId;

        var start = DateTimeOffset.UtcNow.AddDays(-2);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var source = new ExternalProvider("example-source", "Example Source", "https://source.example", start);
            source.SetEnabled(true, null, start);
            database.ExternalProviders.Add(source);
            // Sixty identical conclusive lookups (three pages of a repeat group), thirty different failures, then a final
            // failure with a stored next check.
            for (var index = 0; index < 60; index++)
            {
                database.ProviderAttempts.Add(new ProviderAttempt(request.Id, ebook, "example-source", ProviderAttemptOutcome.NoMatch,
                    "Nothing eligible was found.", start.AddMinutes(index), null).AsConclusivelyEmpty());
            }

            for (var index = 0; index < 30; index++)
            {
                database.ProviderAttempts.Add(new ProviderAttempt(request.Id, ebook, "example-source", ProviderAttemptOutcome.Failed,
                    $"The source refused attempt {index}.", start.AddHours(1).AddMinutes(index), null));
            }

            database.ProviderAttempts.Add(new ProviderAttempt(request.Id, ebook, "example-source", ProviderAttemptOutcome.Failed,
                "The source timed out.", start.AddHours(3), DateTimeOffset.UtcNow.AddHours(5)));
            database.ProviderAttempts.Add(new ProviderAttempt(request.Id, ebook, "gutendex", ProviderAttemptOutcome.NoMatch,
                "No high-confidence automatic copy was found.", start.AddHours(2), null));
            database.ProviderAttempts.Add(new ProviderAttempt(request.Id, audiobook, "example-source", ProviderAttemptOutcome.CandidatesFound,
                "One copy was offered.", start.AddHours(2), null));
            var asked = (await database.BookRequests.FindAsync(request.Id))!.RequestedAtUtc;
            var supervised = new SupervisedSearch(request.Id, ebook, source.Id, "example-source", asked, start);
            supervised.Complete("[{}]", 2, start.AddHours(4));
            database.SupervisedSearches.Add(supervised);
            await database.SaveChangesAsync();
        }

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = true,
            ExecutablePath = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_E2E_CHROMIUM_EXECUTABLE")
        });
        var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1280, Height = 900 } });
        page.SetDefaultTimeout(15000);
        var errors = new ConcurrentQueue<string>();
        page.PageError += (_, error) => errors.Enqueue(error);
        var entryReads = new ConcurrentQueue<string>();
        page.Request += (_, read) =>
        {
            if (read.Url.Contains("/provider-activity/groups/", StringComparison.Ordinal))
                entryReads.Enqueue(read.Url);
        };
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

        async Task ChooseAsync(string label, string option)
        {
            await page.GetByRole(AriaRole.Combobox, new() { Name = label, Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Option, new() { Name = option, Exact = true }).ClickAsync();
        }

        var latest = page.Locator("[data-latest-row]");
        var summary = page.Locator("[data-history-summary]");
        var details = page.Locator("[data-provider-history-details]");

        await page.GotoAsync(new Uri(baseAddress, $"/admin/requests/{request.Id}").ToString());
        await Assertions.Expect(latest).ToHaveCountAsync(4);
        await Assertions.Expect(page.GetByText("Where each source stands")).ToBeVisibleAsync();
        Assert.IsFalse(await details.EvaluateAsync<bool>("element => element.open"), "The history starts collapsed.");
        var failed = latest.Filter(new() { HasTextString = "The source timed out." });
        await Assertions.Expect(failed).ToContainTextAsync("Last attempt");
        await Assertions.Expect(failed).ToContainTextAsync("last complete answer");
        await Assertions.Expect(failed).ToContainTextAsync("Earliest next check");
        await Assertions.Expect(latest.Filter(new() { HasTextString = "Approval source" })).ToContainTextAsync("2 copies were found.");
        await ShotAsync("request-collapsed");

        // The latest rows and the collapsed history under them come before the request's other actions; diagnostics are last.
        static async Task<double> TopAsync(ILocator locator) =>
            await locator.First.EvaluateAsync<double>("element => element.getBoundingClientRect().top + window.scrollY");
        var tops = new[]
        {
            await TopAsync(page.Locator("#provider-latest-heading")),
            await TopAsync(details),
            await TopAsync(page.GetByText("Review action", new() { Exact = true })),
            await TopAsync(page.Locator("[data-advanced-diagnostics]"))
        };
        CollectionAssert.AreEqual(tops.Order().ToArray(), tops, "Latest rows, Provider history, Review action, Advanced diagnostics: top to bottom.");
        Assert.IsFalse(await page.Locator("[data-advanced-diagnostics]").EvaluateAsync<bool>("element => element.open"), "Diagnostics start collapsed.");

        await page.Locator("[data-provider-history-details] > summary").ClickAsync();
        await Assertions.Expect(summary).ToContainTextAsync("Showing 1–25 of 34 lines (93 lookups).");
        await Assertions.Expect(page.Locator("[data-history-group]")).ToHaveCountAsync(25);
        await ShotAsync("history-open");

        // Page 2 holds the oldest line: the sixty repeated lookups, one line. None of them has been read yet.
        await page.GetByRole(AriaRole.Button, new() { Name = "Page 2", Exact = true }).ClickAsync();
        await Assertions.Expect(summary).ToContainTextAsync("Showing 26–34 of 34 lines");
        var repeated = page.Locator("[data-history-group][data-count='60']");
        await Assertions.Expect(repeated).ToContainTextAsync("repeated 60 times");
        await Assertions.Expect(repeated.Locator("[data-history-entry]")).ToHaveCountAsync(0);
        Assert.IsTrue(entryReads.IsEmpty, "No lookup of a repeat group is read before the line is opened.");

        // Opening it reads one page of 25; paging reads the next page and nothing else.
        await repeated.Locator("[data-group-toggle]").ClickAsync();
        await Assertions.Expect(repeated.Locator("[data-history-entry]")).ToHaveCountAsync(25);
        await Assertions.Expect(repeated.Locator("[data-entries-summary]")).ToContainTextAsync("Showing 1–25 of 60 lookups, newest first.");
        Assert.AreEqual(1, entryReads.Count, "One read for the first page.");
        await ShotAsync("history-group-open");
        await repeated.GetByRole(AriaRole.Button, new() { Name = "Page 2", Exact = true }).ClickAsync();
        await Assertions.Expect(repeated.Locator("[data-entries-summary]")).ToContainTextAsync("Showing 26–50 of 60 lookups");
        await repeated.GetByRole(AriaRole.Button, new() { Name = "Page 3", Exact = true }).ClickAsync();
        await Assertions.Expect(repeated.Locator("[data-entries-summary]")).ToContainTextAsync("Showing 51–60 of 60 lookups");
        await Assertions.Expect(repeated.Locator("[data-history-entry]")).ToHaveCountAsync(10);
        Assert.AreEqual(3, entryReads.Count, "One read per page looked at.");
        Assert.IsTrue(entryReads.All(read => read.Contains("pageSize=25", StringComparison.Ordinal)));

        // A filter returns to page 1 and never touches the latest rows.
        await ChooseAsync("Outcome", "Failed");
        await Assertions.Expect(summary).ToContainTextAsync("Showing 1–25 of 31 lines (31 lookups matching these filters).");
        await Assertions.Expect(latest).ToHaveCountAsync(4);
        await ChooseAsync("Source", "Project Gutenberg");
        await Assertions.Expect(page.GetByText("Nothing in the history matches these filters.")).ToBeVisibleAsync();
        await Assertions.Expect(latest).ToHaveCountAsync(4);
        await Assertions.Expect(failed).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Clear filters", Exact = true }).ClickAsync();
        await Assertions.Expect(summary).ToContainTextAsync("of 34 lines (93 lookups).");
        await ChooseAsync("Per page", "50");
        await Assertions.Expect(page.Locator("[data-history-group]")).ToHaveCountAsync(34);
        Assert.AreEqual(0, await page.GetByRole(AriaRole.Navigation, new() { Name = "Provider history pages" }).CountAsync(), "One page needs no pager.");

        // An action on the page refreshes it in place: the open history and its filter survive.
        await ChooseAsync("Outcome", "Nothing found");
        await Assertions.Expect(summary).ToContainTextAsync("61 lookups matching these filters");
        // The line the administrator opened is still open (its state follows its id) and reads its first page again.
        await Assertions.Expect(repeated.Locator("[data-history-entry]")).ToHaveCountAsync(25);
        await page.GetByLabel("Visible to the requester").FillAsync("Looked at the history.");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save note", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByLabel("Visible to the requester")).ToHaveValueAsync("Looked at the history.");
        await Task.Delay(500);
        Assert.IsTrue(await details.EvaluateAsync<bool>("element => element.open"), "Saving a note must not collapse the history.");
        await Assertions.Expect(summary).ToContainTextAsync("61 lookups matching these filters");
        await Assertions.Expect(repeated.Locator("[data-history-entry]")).ToHaveCountAsync(25);
        await Assertions.Expect(repeated.Locator("[data-entries-summary]")).ToContainTextAsync("Showing 1–25 of 60 lookups");
        await Assertions.Expect(latest).ToHaveCountAsync(4);

        // Phone width: no horizontal overflow, with the history open, filtered and a repeat expanded.
        await page.SetViewportSizeAsync(390, 844);
        await page.GotoAsync(new Uri(baseAddress, $"/admin/requests/{request.Id}").ToString());
        await Assertions.Expect(latest).ToHaveCountAsync(4);
        await page.Locator("[data-provider-history-details] > summary").ClickAsync();
        await ChooseAsync("Outcome", "Nothing found");
        await repeated.Locator("[data-group-toggle]").ClickAsync();
        await Assertions.Expect(repeated.Locator("[data-history-entry]")).ToHaveCountAsync(25);
        await repeated.GetByRole(AriaRole.Button, new() { Name = "Page 2", Exact = true }).ClickAsync();
        await Assertions.Expect(repeated.Locator("[data-entries-summary]")).ToContainTextAsync("Showing 26–50 of 60 lookups");
        Assert.IsTrue(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth + 1"),
            "The request page must fit a phone viewport.");
        await ShotAsync("request-phone");
        Assert.IsTrue(errors.IsEmpty, string.Join(Environment.NewLine, errors));
    }
}
