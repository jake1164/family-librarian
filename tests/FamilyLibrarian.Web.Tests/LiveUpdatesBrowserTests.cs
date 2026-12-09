using System.Collections.Concurrent;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Notifications;
using FamilyLibrarian.Domain.Delivery;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Contracts.Realtime;
using Microsoft.EntityFrameworkCore;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Infrastructure.Gutenberg;
using FamilyLibrarian.Web.Realtime;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Playwright;

namespace FamilyLibrarian.Web.Tests;

// Release tier: needs Chromium (and, for the queue E2E, a deployed Compose
// stack), so checkin CI excludes it and .github/workflows/release-tests.yml
// runs it before a release.
[TestClass]
[TestCategory("Release")]
public sealed class LiveUpdatesBrowserTests
{
    [TestMethod]
    public async Task GutenbergRefreshShowsQueuedDownloadBytesAndLivePhasesAfterReturningToSources()
    {
        if (Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_LIVE_BROWSER_TESTS") != "1")
            Assert.Inconclusive("Set FAMILY_LIBRARIAN_LIVE_BROWSER_TESTS=1 for the isolated Sources progress regression.");
        await using var fixture = await WebTestFixture.CreateAsync();
        var available = WebTestFixture.Require(fixture);
        await using var original = new FamilyLibrarianAppFactory(available.ConnectionString);
        await using var factory = original.WithWebHostBuilder(builder => builder.UseStaticWebAssets());
        factory.UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));
        using var client = factory.CreateClient();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Add(new GutenbergCatalogSyncStateEntity
            {
                Status = "Completed", ActiveGenerationId = Guid.NewGuid(), BookCount = 1000, FormatCount = 2000,
                LastSuccessfulSyncUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = true, ExecutablePath = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_E2E_CHROMIUM_EXECUTABLE")
        });
        var page = await browser.NewPageAsync();
        var errors = new ConcurrentQueue<string>();
        page.PageError += (_, error) => errors.Enqueue(error);
        await LoginAsync(page, client.BaseAddress!, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        await page.GotoAsync(new Uri(client.BaseAddress!, "/settings/sources").ToString());
        await page.GetByRole(AriaRole.Button, new() { Name = "Refresh now", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByText("Queued", new() { Exact = true })).ToBeVisibleAsync();

        async Task PhaseAsync(string phase)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var state = await db.Set<GutenbergCatalogSyncStateEntity>().SingleAsync();
            state.Status = phase;
            state.ProgressMessage = null;
            state.SourceHost = "fallback.example";
            state.DownloadedBytes = 52_428_800;
            state.LastArchiveSizeBytes = 104_857_600;
            state.InProgressBookCount = 250;
            state.InProgressFormatCount = 1000;
            state.LastProgressUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        await PhaseAsync("Downloading");
        await Assertions.Expect(page.GetByText("Downloaded 50.0 MiB of 100.0 MiB.", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Progressbar)).ToHaveAttributeAsync("aria-valuenow", "50");
        await Assertions.Expect(page.GetByText("Source: fallback.example.", new() { Exact = true })).ToBeVisibleAsync();
        await page.GotoAsync(new Uri(client.BaseAddress!, "/").ToString());
        await page.GotoAsync(new Uri(client.BaseAddress!, "/settings/sources").ToString());
        await Assertions.Expect(page.GetByText("Downloaded 50.0 MiB of 100.0 MiB.", new() { Exact = true })).ToBeVisibleAsync();
        await page.SetViewportSizeAsync(390, 844);
        Assert.IsTrue(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth + 1"), "Sources must fit a phone viewport.");
        await PhaseAsync("Decompressing");
        await Assertions.Expect(page.GetByText("Decompressing", new() { Exact = true })).ToBeVisibleAsync();
        await PhaseAsync("Importing");
        await Assertions.Expect(page.GetByText("Imported so far: 250 books · 1,000 formats.", new() { Exact = true })).ToBeVisibleAsync();
        await PhaseAsync("Completed");
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Refresh now", Exact = true })).ToBeEnabledAsync();
        await PhaseAsync("SourceNotUpdated");
        await Assertions.Expect(page.GetByText("Source not updated", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("No newer catalogue is available. The existing local snapshot remains searchable.", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Refresh now", Exact = true })).ToBeEnabledAsync();
        await Assertions.Expect(page.GetByText("Latest refresh failed", new() { Exact = true })).ToHaveCountAsync(0);
        Assert.IsTrue(errors.IsEmpty, string.Join(Environment.NewLine, errors));
    }

    [TestMethod]
    public async Task DashboardSourcesShowLiveConcurrentWorkAndReturnToIdle()
    {
        if (Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_LIVE_BROWSER_TESTS") != "1")
            Assert.Inconclusive("Set FAMILY_LIBRARIAN_LIVE_BROWSER_TESTS=1 to run the isolated Chromium source activity regression.");
        await using var fixture = await WebTestFixture.CreateAsync();
        var available = WebTestFixture.Require(fixture);
        await using var original = new FamilyLibrarianAppFactory(available.ConnectionString,
            services => services.AddHostedService<SourceActivityUpdatesHostedService>());
        await using var factory = original.WithWebHostBuilder(builder => builder.UseStaticWebAssets());
        factory.UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));
        using var client = factory.CreateClient();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var source = new ExternalProvider("live-activity", "Live activity source", "http://provider.test", DateTimeOffset.UtcNow);
            source.SetEnabled(true, null, DateTimeOffset.UtcNow);
            source.RecordHealthCheck(true, "Reachable", "Healthy", "Available", "Available", DateTimeOffset.UtcNow);
            db.ExternalProviders.Add(source);
            await db.SaveChangesAsync();
        }
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = true,
            ExecutablePath = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_E2E_CHROMIUM_EXECUTABLE")
        });
        await using var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 1280, Height = 900 } });
        var page = await context.NewPageAsync();
        await LoginAsync(page, client.BaseAddress!, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        // Do not wait for a particular response here: the page open after sign-in may still be
        // loading, and this navigation cancels its requests. A wait can match one of those, and
        // FinishedAsync on a cancelled response never returns. Wait for what the new page shows.
        await page.GotoAsync(new Uri(client.BaseAddress!, "/admin/tasks").ToString());
        var panel = page.Locator("#tasks-sources-now");
        var summary = page.GetByRole(AriaRole.Button, new() { Name = "Jump to Source status", Exact = true });
        await Assertions.Expect(summary).ToBeVisibleAsync();
        await Assertions.Expect(summary).ToContainTextAsync("0 active");
        await WaitForConnectionsAsync(factory.Services.GetRequiredService<LiveConnections>(), 1);
        await AssertCompactSummaryAsync(page, columns: 6, maximumHeight: 112);
        await page.SetViewportSizeAsync(900, 900);
        await AssertCompactSummaryAsync(page, columns: 3, maximumHeight: 216);
        await page.SetViewportSizeAsync(1280, 900);
        Assert.IsTrue(await page.EvaluateAsync<bool>("Boolean(document.querySelector('#tasks-requests').compareDocumentPosition(document.querySelector('#tasks-sources-now')) & Node.DOCUMENT_POSITION_FOLLOWING)"));
        (string Label, string Target)[] jumps =
        [
            ("Active requests", "tasks-requests"), ("Needs attention", "tasks-attention"),
            ("In security pipeline", "tasks-security"), ("Source attention", "tasks-source"),
            ("Publishing attention", "tasks-publishing"), ("Source status", "tasks-sources-now")
        ];
        foreach (var (label, target) in jumps)
        {
            await page.GetByRole(AriaRole.Button, new() { Name = $"Jump to {label}", Exact = true }).ClickAsync();
            await Assertions.Expect(page.Locator($"#{target}")).ToBeInViewportAsync();
            // The jump scrolls smoothly, so the target shows before the scroll ends. The next click has to scroll back up,
            // and a smooth scroll started while another is still running can be dropped by the browser.
            await WaitForScrollToSettleAsync(page);
            await Assertions.Expect(page.Locator($"#{target}")).ToBeInViewportAsync();
        }
        await summary.ClickAsync();
        await Assertions.Expect(panel).ToBeInViewportAsync();
        await summary.FocusAsync();
        await summary.PressAsync("Enter");
        await Assertions.Expect(panel).ToBeInViewportAsync();
        var row = panel.Locator(".mud-list-item").Filter(new() { HasText = "Live activity source" });
        await Assertions.Expect(row.GetByText("Idle", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(row.GetByText("No request activity recorded yet", new() { Exact = false })).ToBeVisibleAsync();
        await Assertions.Expect(row.GetByText("Downloads received: 0", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(row.GetByText("Searches since app start: 0", new() { Exact = true })).ToBeVisibleAsync();
        var searches = factory.Services.GetRequiredService<SourceSearchTracker>();
        using (searches.Begin("live-activity"))
        {
            await Assertions.Expect(row.GetByText("Searching · 1", new() { Exact = true })).ToBeVisibleAsync();
            await Assertions.Expect(summary).ToContainTextAsync("1 active");
            using (searches.Begin("live-activity"))
            {
                await Assertions.Expect(row.GetByText("Searching · 2", new() { Exact = true })).ToBeVisibleAsync();
                await Assertions.Expect(row.GetByText("Searches since app start: 2", new() { Exact = true })).ToBeVisibleAsync();
            }
            await Assertions.Expect(row.GetByText("Searching · 1", new() { Exact = true })).ToBeVisibleAsync();
            using (factory.Services.GetRequiredService<ActiveAcquisitionTracker>()
                .Begin(Guid.NewGuid(), Guid.NewGuid(), "live-activity", "Downloading"))
            {
                await Assertions.Expect(row.GetByText("Downloading · 1", new() { Exact = true })).ToBeVisibleAsync();
                await Assertions.Expect(row.GetByText("Searching · 1", new() { Exact = true })).ToBeVisibleAsync();
                await page.SetViewportSizeAsync(390, 844);
                await AssertCompactSummaryAsync(page, columns: 2, maximumHeight: 336);
                await Assertions.Expect(row).ToBeVisibleAsync();
                Assert.IsTrue(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"));
            }
        }
        await Assertions.Expect(row.GetByText("Idle", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(row.GetByText("Downloading · 1", new() { Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(row.GetByText("Searching · 1", new() { Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(row.GetByText("Searches since app start: 2", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(summary).ToContainTextAsync("0 active");
    }

    /// <summary>Waits until the page has not scrolled for several animation frames.</summary>
    private static async Task WaitForScrollToSettleAsync(IPage page) => await page.EvaluateAsync("""
        () => new Promise(resolve => {
            let last = window.scrollY, still = 0;
            const check = () => {
                still = window.scrollY === last ? still + 1 : 0;
                last = window.scrollY;
                if (still >= 10) resolve(); else requestAnimationFrame(check);
            };
            requestAnimationFrame(check);
        })
        """);

    private static async Task AssertCompactSummaryAsync(IPage page, int columns, int maximumHeight)
    {
        var inspectLayout = $$"""
            cards => {
                const actualColumns = cards.filter(card => Math.abs(card.getBoundingClientRect().top - cards[0].getBoundingClientRect().top) < 1).length;
                const height = cards[0]?.closest('.tasks-summary-strip').getBoundingClientRect().height;
                const overflowing = cards.filter(card => card.scrollHeight > card.clientHeight + 1 || card.scrollWidth > card.clientWidth + 1)
                    .map(card => ({ text: card.innerText, width: card.clientWidth, scrollWidth: card.scrollWidth,
                        height: card.clientHeight, scrollHeight: card.scrollHeight }));
                return cards.length === 6 && actualColumns === {{columns}} && overflowing.length === 0 && height <= {{maximumHeight}}
                    ? '' : JSON.stringify({ count: cards.length, columns: actualColumns, height, overflowing });
            }
            """;
        try
        {
            // Resizing also updates the responsive navigation asynchronously.
            // Keep every geometry requirement while allowing the layout to settle.
            await page.WaitForFunctionAsync(
                $$"""() => ({{inspectLayout}})(Array.from(document.querySelectorAll('.tasks-summary-strip .task-summary-metric'))) === ''""",
                options: new() { Timeout = 5000 });
        }
        catch (TimeoutException)
        {
            var layoutFailure = await page.Locator(".tasks-summary-strip .task-summary-metric")
                .EvaluateAllAsync<string>(inspectLayout);
            Assert.Fail($"Summary strip should have {columns} columns, fit within {maximumHeight}px, and show all content. Actual: {layoutFailure}");
        }
    }

    [TestMethod]
    public async Task KindleHistoryAndAdminReceiptUpdateAcrossTabsAndPublishingDraftSurvivesRefresh()
    {
        if (Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_LIVE_BROWSER_TESTS") != "1")
            Assert.Inconclusive("Set FAMILY_LIBRARIAN_LIVE_BROWSER_TESTS=1 to run the isolated Chromium live-update regression.");
        await using var fixture = await WebTestFixture.CreateAsync();
        var available = WebTestFixture.Require(fixture);
        await using var original = new FamilyLibrarianAppFactory(available.ConnectionString);
        await using var factory = original.WithWebHostBuilder(builder => builder.UseStaticWebAssets());
        factory.UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));
        using var client = factory.CreateClient();
        Guid firstId;
        Guid ownerId;
        Guid targetId;
        var now = DateTimeOffset.UtcNow;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            ownerId = (await db.Users.SingleAsync(user => user.Email == WebTestFixture.UserEmail)).Id;
            var target = new DeliveryTarget(ownerId, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "owner@kindle.com", now);
            var attempt = new DeliveryAttempt(null, ownerId, target.Id, "cwa", "42", "epub", false, 1, now, "Browser Kindle book");
            db.DeliveryTargets.Add(target);
            db.DeliveryAttempts.Add(attempt);
            await db.SaveChangesAsync();
            firstId = attempt.Id;
            targetId = target.Id;
        }
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = true,
            ExecutablePath = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_E2E_CHROMIUM_EXECUTABLE")
        });
        await using var ownerContext = await browser.NewContextAsync();
        await using var adminContext = await browser.NewContextAsync();
        var owner = await ownerContext.NewPageAsync();
        var admin = await adminContext.NewPageAsync();
        var errors = new ConcurrentQueue<string>();
        owner.PageError += (_, error) => errors.Enqueue(error);
        admin.PageError += (_, error) => errors.Enqueue(error);
        await LoginAsync(owner, client.BaseAddress!, WebTestFixture.UserEmail, WebTestFixture.UserPassword);
        await LoginAsync(admin, client.BaseAddress!, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        await owner.GotoAsync(new Uri(client.BaseAddress!, "/deliveries").ToString());
        await admin.GotoAsync(new Uri(client.BaseAddress!, "/admin/publishing").ToString());
        await WaitForConnectionsAsync(factory.Services.GetRequiredService<LiveConnections>(), 2);
        await Assertions.Expect(owner.GetByText("Waiting to send", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(admin.GetByText("Waiting to send", new() { Exact = true })).ToBeVisibleAsync();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var attempt = await db.DeliveryAttempts.SingleAsync(row => row.Id == firstId);
            attempt.TransitionTo(DeliveryAttemptStatus.Submitting, now);
            attempt.TransitionTo(DeliveryAttemptStatus.Failed, now, "offline", retryable: true);
            await db.SaveChangesAsync();
        }
        await Assertions.Expect(owner.GetByText("Delivery failed", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(admin.GetByText("Delivery failed", new() { Exact = true })).ToBeVisibleAsync();
        Guid sentId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var sent = new DeliveryAttempt(null, ownerId, targetId, "cwa", "42", "epub", false, 2, now,
                "Browser Kindle book", firstId);
            sent.TransitionTo(DeliveryAttemptStatus.Submitting, now);
            sent.TransitionTo(DeliveryAttemptStatus.Submitted, now);
            db.DeliveryAttempts.Add(sent);
            db.NotificationEvents.Add(new NotificationEvent(NotificationAudience.SingleUser, ownerId,
                "delivery.kindle_confirmation_requested", NotificationSeverity.Info, "Did Browser Kindle book arrive?",
                null, "delivery_attempt", sent.Id.ToString(), now));
            await db.SaveChangesAsync();
            sentId = sent.Id;
        }
        var ownerSent = owner.Locator($"[data-attempt-id='{sentId}']");
        var adminSent = admin.Locator($"[data-attempt-id='{sentId}']");
        await Assertions.Expect(ownerSent.GetByText("Sent — receipt unconfirmed", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(adminSent.GetByText("Sent — receipt unconfirmed", new() { Exact = true })).ToBeVisibleAsync();
        await adminSent.GetByRole(AriaRole.Button, new() { Name = "Resend to Kindle", Exact = true }).ClickAsync();
        await Assertions.Expect(adminSent.GetByRole(AriaRole.Button, new() { Name = "Confirm resend", Exact = true })).ToBeVisibleAsync();
        await adminSent.GetByRole(AriaRole.Button, new() { Name = "Cancel", Exact = true }).ClickAsync();
        await Assertions.Expect(adminSent.GetByRole(AriaRole.Button, new() { Name = "Confirm resend", Exact = true })).ToHaveCountAsync(0);
        await admin.SetViewportSizeAsync(390, 844);
        var historyToggle = adminSent.Locator("summary");
        await historyToggle.ClickAsync();
        await Assertions.Expect(adminSent.Locator("[data-history-attempt-id]")).ToHaveCountAsync(2);
        await Assertions.Expect(adminSent.GetByText("offline", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(adminSent.GetByText("Current saved Kindle address:", new() { Exact = false })).ToBeVisibleAsync();
        Assert.IsTrue(await admin.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth + 1"),
            "Kindle history must fit a phone viewport.");
        await historyToggle.ClickAsync();
        await Assertions.Expect(adminSent.Locator("[data-history-attempt-id]").First).ToBeHiddenAsync();
        await admin.SetViewportSizeAsync(1280, 900);
        await ownerSent.GetByRole(AriaRole.Button, new() { Name = "Not received", Exact = true }).ClickAsync();
        await Assertions.Expect(adminSent.GetByText("Sent, but not received", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(adminSent.GetByRole(AriaRole.Button, new() { Name = "Retry", Exact = true })).ToBeVisibleAsync();
        await ownerSent.GetByRole(AriaRole.Button, new() { Name = "Received", Exact = true }).ClickAsync();
        await Assertions.Expect(adminSent.GetByText("Received", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(adminSent.GetByRole(AriaRole.Button, new() { Name = "Retry", Exact = true })).ToHaveCountAsync(0);
        await owner.GetByLabel("Notifications", new() { Exact = true }).ClickAsync();
        await owner.Locator($"a[href='deliveries/{sentId}']").Last.ClickAsync();
        await owner.WaitForURLAsync(url => new Uri(url).AbsolutePath == $"/deliveries/{sentId}");
        await Assertions.Expect(owner.Locator("[data-attempt-id]")).ToHaveCountAsync(1);

        await admin.GotoAsync(new Uri(client.BaseAddress!, "/settings/publishing").ToString());
        await admin.GetByRole(AriaRole.Button, new() { Name = "Set up Kindle delivery", Exact = true }).ClickAsync();
        var username = admin.GetByLabel("Service account username", new() { Exact = true });
        var password = admin.GetByLabel("Service account password", new() { Exact = true });
        await username.FillAsync("unsaved-kindle-service");
        await password.FillAsync("unsaved-test-password");
        await admin.RunAndWaitForResponseAsync(async () =>
            await factory.Services.GetRequiredService<LiveUpdatesPublisher>().PublishAsync(
                new LiveChanges { AdminTopics = LiveUpdateTopics.Publishing }),
            response => response.Url.Contains("/api/v1/admin/publishing/cwa", StringComparison.Ordinal) && response.Request.Method == "GET");
        await Assertions.Expect(username).ToHaveValueAsync("unsaved-kindle-service");
        await Assertions.Expect(password).ToHaveValueAsync("unsaved-test-password");
        Assert.IsTrue(errors.IsEmpty, string.Join(Environment.NewLine, errors));
    }

    private static async Task WaitForConnectionsAsync(LiveConnections connections, int count)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (connections.Snapshot().Length != count && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(50);
        Assert.HasCount(count, connections.Snapshot());
    }

    private static async Task LoginAsync(IPage page, Uri baseAddress, string email, string password)
    {
        await page.GotoAsync(new Uri(baseAddress, "/login").ToString());
        await page.GetByLabel("Email", new() { Exact = true }).FillAsync(email);
        await page.GetByLabel("Password", new() { Exact = true }).FillAsync(password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in", Exact = true }).ClickAsync();
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/");

    }

    [TestMethod]
    public async Task NavigationSharesOneSocketAndReconnectRestoresMissedNotifications()
    {
        if (Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_LIVE_BROWSER_TESTS") != "1")
            Assert.Inconclusive("Set FAMILY_LIBRARIAN_LIVE_BROWSER_TESTS=1 to run the isolated Chromium live-update regression.");

        await using var fixture = await WebTestFixture.CreateAsync();
        var available = WebTestFixture.Require(fixture);
        await using var original = new FamilyLibrarianAppFactory(available.ConnectionString);
        await using var factory = original.WithWebHostBuilder(builder => builder.UseStaticWebAssets());
        factory.UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));
        using var client = factory.CreateClient();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = true,
            ExecutablePath = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_E2E_CHROMIUM_EXECUTABLE")
        });
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var pageErrors = new ConcurrentQueue<string>();
        page.PageError += (_, error) => pageErrors.Enqueue(error);
        await page.GotoAsync(new Uri(client.BaseAddress!, "/login").ToString());
        await page.GetByLabel("Email", new() { Exact = true }).FillAsync(FamilyLibrarianAppFactory.AdminEmail);
        await page.GetByLabel("Password", new() { Exact = true }).FillAsync(FamilyLibrarianAppFactory.AdminPassword);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in", Exact = true }).ClickAsync();
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/");


        await WaitForConnectionsAsync(factory.Services.GetRequiredService<LiveConnections>(), 1);
        var extraSockets = 0;
        page.WebSocket += (_, socket) =>
        {
            if (socket.Url.Contains("/api/v1/live", StringComparison.Ordinal)) Interlocked.Increment(ref extraSockets);
        };
        await page.GetByLabel("Open navigation", new() { Exact = true }).ClickAsync();
        foreach (var path in new[] { "admin/security", "admin/tasks", "requests", "admin/publishing" })
        {
            await page.Locator($"a[href='{path}']").First.ClickAsync();
            await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/" + path);

        }
        Assert.AreEqual(0, extraSockets, "SPA navigation must reuse the tab's existing socket.");
        var connections = factory.Services.GetRequiredService<LiveConnections>();
        Assert.HasCount(1, connections.Snapshot());

        await context.SetOfflineAsync(true);
        connections.Snapshot().Single().Context.Abort();
        await Assertions.Expect(page.GetByText("Reconnecting — displayed data may be out of date", new() { Exact = true }))
            .ToBeVisibleAsync(new() { Timeout = 45_000 });
        var title = "Missed live notification " + Guid.NewGuid().ToString("N");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            database.NotificationEvents.Add(new NotificationEvent(NotificationAudience.AdminBroadcast, null,
                "test", NotificationSeverity.Info, title, null, null, null, DateTimeOffset.UtcNow));
            await database.SaveChangesAsync();
        }
        await context.SetOfflineAsync(false);
        await WaitForConnectionsAsync(connections, 1);
        await page.GetByLabel("Notifications", new() { Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByText(title, new() { Exact = true })).ToBeVisibleAsync();
        Assert.HasCount(1, connections.Snapshot());
        Assert.IsTrue(pageErrors.IsEmpty, string.Join(Environment.NewLine, pageErrors));
    }

    /// <summary>
    /// Regression for the External Providers admin panel's health/search/acquire
    /// chips only ever refreshing on an explicit "Test Connection" click: an
    /// out-of-band write to an <see cref="ExternalProvider"/> row -- exactly
    /// what ExternalProviderRecheckService's own scheduled probe does -- must
    /// push the updated chips to an already-open admin tab without a reload or
    /// a button press.
    /// </summary>
    [TestMethod]
    public async Task ExternalProviderHealthChipsUpdateLiveWithoutPressingTestConnection()
    {
        if (Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_LIVE_BROWSER_TESTS") != "1")
            Assert.Inconclusive("Set FAMILY_LIBRARIAN_LIVE_BROWSER_TESTS=1 to run the isolated Chromium live-update regression.");

        await using var fixture = await WebTestFixture.CreateAsync();
        var available = WebTestFixture.Require(fixture);
        await using var original = new FamilyLibrarianAppFactory(available.ConnectionString, services =>
        {
            services.RemoveAll<IExternalProviderClient>();
            services.AddSingleton<IExternalProviderClient>(new WaitingRecheckClient { ManifestInstanceId = "instance-1" });
        });
        await using var factory = original.WithWebHostBuilder(builder => builder.UseStaticWebAssets());
        factory.UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));
        using var client = factory.CreateClient();

        Guid providerId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var provider = new ExternalProvider(
                "browser-live-chips", "Browser Live Chips Provider", "http://provider.test", DateTimeOffset.UtcNow);
            provider.SetEnabled(true, actorUserId: null, DateTimeOffset.UtcNow);
            provider.RecordTestResult(
                succeeded: true,
                message: "Reached Browser Live Chips Provider (protocol v2).",
                protocolVersion: "2",
                capabilities: "operations:search,acquire",
                actorUserId: null,
                testedAtUtc: DateTimeOffset.UtcNow,
                instanceId: "instance-1",
                healthStatus: "Healthy",
                searchOperationStatus: "Available",
                acquireOperationStatus: "Available",
                manifestReached: true);
            db.ExternalProviders.Add(provider);
            await db.SaveChangesAsync();
            providerId = provider.Id;
        }

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = true,
            ExecutablePath = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_E2E_CHROMIUM_EXECUTABLE")
        });
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var pageErrors = new ConcurrentQueue<string>();
        page.PageError += (_, error) => pageErrors.Enqueue(error);
        await LoginAsync(page, client.BaseAddress!, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        // Opening Sources probes saved settings. Finish that healthy probe before
        // simulating the later scheduled result, so it cannot overwrite the update.
        var initialHealthCheck = await page.RunAndWaitForResponseAsync(
            () => page.GotoAsync(new Uri(client.BaseAddress!, "/settings/sources").ToString()),
            response => response.Url.EndsWith($"/{providerId}/health-check", StringComparison.Ordinal));
        Assert.IsTrue(initialHealthCheck.Ok);
        await WaitForConnectionsAsync(factory.Services.GetRequiredService<LiveConnections>(), 1);

        await Assertions.Expect(page.GetByText("Health: Healthy", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Search: Available", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Acquire: Available", new() { Exact = true })).ToBeVisibleAsync();

        // Simulates ExternalProviderRecheckService's own scheduled /health probe
        // finding the provider degraded -- not a click on "Test connection".
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var provider = await db.ExternalProviders.SingleAsync(p => p.Id == providerId);
            provider.RecordHealthCheck(
                succeeded: false,
                message: "The manifest was reachable, but Browser Live Chips Provider reported its search or acquire capability as unavailable.",
                healthStatus: "Degraded",
                searchOperationStatus: "Unavailable",
                acquireOperationStatus: "Available",
                checkedAtUtc: DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }

        await Assertions.Expect(page.GetByText("Health: Degraded", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Search: Unavailable", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Acquire: Available", new() { Exact = true })).ToBeVisibleAsync();
        await page.SetViewportSizeAsync(390, 844);
        Assert.IsTrue(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth + 1"),
            "Sources with a registered external provider must fit a phone viewport.");
        Assert.IsTrue(pageErrors.IsEmpty, string.Join(Environment.NewLine, pageErrors));
    }
}
