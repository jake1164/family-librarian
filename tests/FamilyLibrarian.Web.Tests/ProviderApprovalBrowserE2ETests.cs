using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FamilyLibrarian.Contracts.Authentication;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Contracts.Publishing;
using Microsoft.Playwright;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// The supervised approval workflow in a real browser, against a deployed Compose stack and the repository's own sample
/// provider with its supervised fixtures switched on (docs/04 §8c). It follows what an administrator does: find the copy that
/// needs approval, review it, request its choices, reopen the page onto the same waiting job, approve it, let the source end
/// it, approve it again, have the source withdraw it, and cancel it. It then checks that a family member cannot reach any of it. Nothing here knows what a source's terms mean: the offer,
/// its statements and its history are the sample provider's own words.
/// </summary>
/// <remarks>
/// Opt in with the variables of <see cref="BrowserRequestQueueE2ETests"/> and:
/// <c>FAMILY_LIBRARIAN_E2E_SUPERVISED_PROVIDER_URL</c> (the sample provider as the application reaches it, for example
/// <c>http://sample-provider:8080</c>) and <c>FAMILY_LIBRARIAN_E2E_SUPERVISED_CONTROL_URL</c> (the same provider as this process
/// reaches it, for its <c>/test/supervised</c> routes). Start the sample provider with
/// <c>SAMPLE_PROVIDER_SUPERVISED_FIXTURES=1</c> and an approval window of about thirty seconds
/// (<c>SampleProvider__ApprovalWindowMilliseconds=30000</c>), on a clean stack: the book is requested once.
/// </remarks>
[TestClass]
[TestCategory("Release")]
public sealed partial class ProviderApprovalBrowserE2ETests
{
    private const string BaseUrlVariable = "FAMILY_LIBRARIAN_E2E_BASE_URL";
    private const string AdminEmailVariable = "FAMILY_LIBRARIAN_E2E_ADMIN_EMAIL";
    private const string AdminPasswordVariable = "FAMILY_LIBRARIAN_E2E_ADMIN_PASSWORD";
    private const string ProviderUrlVariable = "FAMILY_LIBRARIAN_E2E_SUPERVISED_PROVIDER_URL";
    private const string ControlUrlVariable = "FAMILY_LIBRARIAN_E2E_SUPERVISED_CONTROL_URL";
    private const string OpdsStubUrl = "http://opds-stub";
    private const string BookTitle = "The Salt Orchard";
    private const string Confirmation = "I have checked that my account can take this download now.";
    private const string MemberPassword = "Browser-E2E!2026";

    [TestMethod]
    public async Task AnAdministratorApprovesAnApprovalThatEndsThenOneTheSourceWithdrawsAndAMemberCannotReachAny()
    {
        var settings = ReadSettings();
        await using var admin = await AdminClient.StartAsync(settings);
        await admin.EnableAnEbookDestinationAsync();
        var providerId = await admin.RegisterSupervisedProviderAsync(settings.ProviderUrl);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            ExecutablePath = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_E2E_CHROMIUM_EXECUTABLE")
        });
        var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1280, Height = 1000 } });
        var clientErrors = new List<string>();
        page.PageError += (_, message) => clientErrors.Add($"pageerror: {message}");
        await SignInAsync(page, settings.BaseUri, settings.AdminEmail, settings.AdminPassword);

        // The request: the metadata fixture turns the searched text into one work with exactly that title.
        await page.GotoAsync(new Uri(settings.BaseUri, "/search").ToString());
        await page.GetByLabel("Title, author, or ISBN", new() { Exact = true }).FillAsync(BookTitle);
        await page.GetByLabel("Title, author, or ISBN", new() { Exact = true }).PressAsync("Enter");
        await page.Locator("a.search-result-title").Filter(new() { HasText = BookTitle }).First.ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Request this book", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByText("Your interest is saved.", new() { Exact = false })).ToBeVisibleAsync();

        await page.GotoAsync(new Uri(settings.BaseUri, "/admin/requests").ToString());
        await page.Locator(".mud-card").Filter(new() { HasText = BookTitle })
            .GetByRole(AriaRole.Link, new() { Name = "Review request", Exact = true }).ClickAsync();
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath.StartsWith("/admin/requests/", StringComparison.Ordinal));
        var requestUrl = page.Url;
        var requestId = requestUrl[(requestUrl.LastIndexOf('/') + 1)..];

        // Finding the copy downloads nothing, and the source's own description is shown to the administrator only.
        var copies = page.Locator(".mud-paper").Filter(new() { HasText = "Copies that need your approval" }).Last;
        await Assertions.Expect(copies).ToBeVisibleAsync(new() { Timeout = 30_000 });
        // With nothing else to try, the next background pass may already have searched; if not, an administrator asks.
        if (!await copies.GetByText(BookTitle).First.IsVisibleAsync())
        {
            await copies.GetByRole(AriaRole.Button, new() { NameRegex = SearchButton() }).ClickAsync();
        }

        await Assertions.Expect(copies.GetByText(BookTitle).First).ToBeVisibleAsync(new() { Timeout = 30_000 });
        Assert.IsFalse(await page.GetByRole(AriaRole.Heading, new() { Name = "Acquisition and approval", Exact = true }).IsVisibleAsync(),
            "Nothing is offered for approval until an administrator asks for the copy.");

        // Reviewing the copy and closing it again asks the source for nothing.
        var approvalHeading = page.GetByRole(AriaRole.Heading, new() { Name = "Acquisition and approval", Exact = true });
        await copies.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^(Request this copy|Request and wait)$") }).ClickAsync();
        await Assertions.Expect(page.GetByText("That approves nothing and downloads nothing", new() { Exact = false }))
            .ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Close", Exact = true }).ClickAsync();
        await Assertions.Expect(approvalHeading).ToBeHiddenAsync();

        // A result can disappear between the search and the click. The recovery link should return to the same format.
        const string directAcquisition = "**/direct-acquisitions/**";
        await page.RouteAsync(directAcquisition, route => route.FulfillAsync(new()
        {
            Status = (int)HttpStatusCode.Conflict,
            ContentType = "application/json",
            Body = """{"message":"The selected result has changed.","searchAgain":true}"""
        }));
        await copies.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^(Request this copy|Request and wait)$") }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Get approval choices" }).ClickAsync();
        await Assertions.Expect(page.GetByText("The selected result has changed.")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Go to search results" }).ClickAsync();
        await Assertions.Expect(page.Locator("[id^=supervised-]").Filter(new() { HasText = BookTitle }).Last)
            .ToBeInViewportAsync();
        await page.UnrouteAsync(directAcquisition);
        await page.GetByRole(AriaRole.Button, new() { Name = "Close", Exact = true }).ClickAsync();

        // 1. Ask for its choices, close them, and reopen the page: the same job is waiting and nothing is approved.
        await RequestChoicesAsync(page, copies);
        var card = page.Locator("[data-copy-card]");
        var jobId = await card.GetAttributeAsync("data-copy-card");
        await page.GetByRole(AriaRole.Button, new() { Name = "Close without approving" }).ClickAsync();
        await page.ReloadAsync();
        await Assertions.Expect(card).ToHaveCountAsync(1);
        await Assertions.Expect(card).ToHaveAttributeAsync("data-copy-card", jobId!);
        await Assertions.Expect(card).ToHaveAttributeAsync("data-copy-stage", "AwaitingApproval");

        // Approve the free-only choice. Nothing is approved by choosing it: the confirmation comes first.
        await ApproveAsync(page);
        await Assertions.Expect(page.GetByText("Approved. The source has not yet handed it on.")).ToBeVisibleAsync();
        await Assertions.Expect(card).ToHaveAttributeAsync("data-copy-card", jobId!);
        await Assertions.Expect(card).ToHaveAttributeAsync("data-copy-stage", "ApprovedWaiting");
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Withdraw approval" })).ToBeVisibleAsync();

        // 2. The source ends it (a thirty-second window, as started). This is not a failed download: the copy stays on
        //    offer, the request stays in the queue, and the history says what the source said.
        await WaitForTextAsync(page, "The approval expired.", 150_000);
        await page.Locator("summary").Filter(new() { HasText = "Provider history" }).ClickAsync();
        await Assertions.Expect(page.Locator(".mud-chip-content").GetByText("Approval ended", new() { Exact = true }).First).ToBeVisibleAsync();
        await Assertions.Expect(copies.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^(Request this copy|Request and wait)$") })).ToBeEnabledAsync();
        Assert.IsFalse(await page.GetByText("Failed", new() { Exact = true }).IsVisibleAsync(),
            "An approval that ends before anything downloads is not shown as a failure.");

        // 3. Approve it again, and have the source withdraw it: the offer comes back, nothing downloaded.
        await RequestChoicesAsync(page, copies);
        await ApproveAsync(page);
        await Assertions.Expect(page.GetByText("Approved. The source has not yet handed it on.")).ToBeVisibleAsync();
        await AdminClient.ControlAsync(settings.ControlUrl, "/test/supervised/invalidate");
        await WaitForTextAsync(page, "The approval is no longer permitted.", 90_000);
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Approve when eligible" })).ToBeVisibleAsync();

        // 4. Once the source confirms the cancellation, the same copy can be offered again.
        await page.GetByRole(AriaRole.Button, new() { Name = "Cancel this copy" }).ClickAsync();
        await Assertions.Expect(page.GetByText("Cancellation pending. Waiting for the source to confirm.")).ToBeVisibleAsync();
        await WaitForTextAsync(page, "The source confirmed the withdrawal.", 90_000);
        await Assertions.Expect(card).ToHaveAttributeAsync("data-copy-stage", "Withdrawn");
        await Assertions.Expect(copies.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^(Request this copy|Request and wait)$") }))
            .ToBeEnabledAsync(new() { Timeout = 30_000 });

        // 5. A family member can reach none of it, and the page says nothing about it.
        var memberEmail = $"approval-e2e-{Guid.NewGuid():N}@family-librarian.example";
        await page.GotoAsync(new Uri(settings.BaseUri, "/admin/accounts").ToString());
        await page.GetByLabel("Email address", new() { Exact = true }).FillAsync(memberEmail);
        await page.GetByRole(AriaRole.Button, new() { Name = "Create invite link", Exact = true }).ClickAsync();
        var invitationUrl = await page.GetByLabel("Invitation link", new() { Exact = true }).InputValueAsync();
        await using var memberContext = await browser.NewContextAsync();
        var member = await memberContext.NewPageAsync();
        await member.GotoAsync(invitationUrl);
        await member.GetByLabel("Your name", new() { Exact = true }).FillAsync("Approval E2E Member");
        await member.GetByLabel("Password", new() { Exact = true }).FillAsync(MemberPassword);
        await member.GetByLabel("Confirm password", new() { Exact = true }).FillAsync(MemberPassword);
        await member.GetByRole(AriaRole.Button, new() { Name = "Create my account", Exact = true }).ClickAsync();
        await Assertions.Expect(member.GetByText("Your account is ready.", new() { Exact = false })).ToBeVisibleAsync();
        await SignInAsync(member, settings.BaseUri, memberEmail, MemberPassword);
        var status = await member.EvaluateAsync<int>(
            "async id => (await fetch(`/api/v1/admin/requests/${id}/approvals`)).status", requestId);
        Assert.AreEqual((int)HttpStatusCode.Forbidden, status, "A member cannot read the approvals of a request.");
        await member.GotoAsync(requestUrl);
        Assert.IsFalse((await member.Locator("body").InnerTextAsync()).Contains("Copies that need your approval", StringComparison.Ordinal),
            "A member is not shown supervised copies.");

        Assert.AreEqual(0, clientErrors.Count, string.Join(Environment.NewLine, clientErrors));
        Assert.IsFalse(string.IsNullOrEmpty(providerId));
    }

    [GeneratedRegex("^Search")]
    private static partial Regex SearchButton();

    private static async Task RequestChoicesAsync(IPage page, ILocator copies)
    {
        await copies.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^(Request this copy|Request and wait)$") }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Get approval choices" }).ClickAsync();
        var anyway = page.GetByRole(AriaRole.Button, new() { Name = "Request anyway" });
        var choices = page.GetByRole(AriaRole.Button, new() { Name = "Approve when eligible" });
        await Assertions.Expect(anyway.Or(choices)).ToBeVisibleAsync(new() { Timeout = 30_000 });
        if (await anyway.IsVisibleAsync())
        {
            await anyway.ClickAsync();
        }

        await Assertions.Expect(choices).ToBeVisibleAsync(new() { Timeout = 30_000 });
    }

    private static async Task ApproveAsync(IPage page)
    {
        var approve = page.GetByRole(AriaRole.Button, new() { Name = "Approve when eligible" });
        await Assertions.Expect(approve).ToBeDisabledAsync();
        await page.GetByLabel(Confirmation, new() { Exact = true }).CheckAsync();
        await Assertions.Expect(approve).ToBeEnabledAsync();
        await approve.ClickAsync();
    }

    /// <summary>The page loads an approval when it opens, so a change at the source shows after a reload.</summary>
    private static async Task WaitForTextAsync(IPage page, string text, int timeoutMilliseconds)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
        while (DateTime.UtcNow < deadline)
        {
            await page.ReloadAsync();
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            if (await page.GetByText(text, new() { Exact = false }).First.IsVisibleAsync())
            {
                return;
            }

            await Task.Delay(4_000);
        }

        Assert.Fail($"\"{text}\" never appeared. The page said: {await page.Locator("body").InnerTextAsync()}");
    }

    private static async Task SignInAsync(IPage page, Uri baseUri, string email, string password)
    {
        await page.GotoAsync(new Uri(baseUri, "/login").ToString());
        await page.GetByLabel("Email", new() { Exact = true }).FillAsync(email);
        await page.GetByLabel("Password", new() { Exact = true }).FillAsync(password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in", Exact = true }).ClickAsync();
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/", new() { Timeout = 15_000 });
        await Assertions.Expect(page.GetByLabel("Account menu", new() { Exact = true })).ToBeVisibleAsync();
    }

    private static Settings ReadSettings()
    {
        var values = new[] { BaseUrlVariable, AdminEmailVariable, AdminPasswordVariable, ProviderUrlVariable, ControlUrlVariable }
            .ToDictionary(name => name, name => Environment.GetEnvironmentVariable(name));
        if (values.Values.Any(string.IsNullOrWhiteSpace))
        {
            Assert.Inconclusive(
                "The approval browser E2E is opt-in. Start a clean stack with the sample provider's supervised fixtures and set " +
                string.Join(", ", values.Keys) + ".");
        }

        return new Settings(
            new Uri(values[BaseUrlVariable]!), values[AdminEmailVariable]!, values[AdminPasswordVariable]!,
            values[ProviderUrlVariable]!, new Uri(values[ControlUrlVariable]!));
    }

    private sealed record Settings(Uri BaseUri, string AdminEmail, string AdminPassword, string ProviderUrl, Uri ControlUrl);

    /// <summary>The administrator's own API session, for the setup a person would do in Settings first.</summary>
    private sealed class AdminClient : IAsyncDisposable
    {
        private readonly HttpClient _client;
        private readonly HttpClientHandler _handler;

        private AdminClient(HttpClientHandler handler, HttpClient client)
        {
            _handler = handler;
            _client = client;
        }

        public static async Task<AdminClient> StartAsync(Settings settings)
        {
            var handler = new HttpClientHandler { CookieContainer = new CookieContainer() };
            var client = new HttpClient(handler) { BaseAddress = settings.BaseUri };
            (await client.PostAsJsonAsync("/api/auth/login",
                new LoginRequest { Email = settings.AdminEmail, Password = settings.AdminPassword })).EnsureSuccessStatusCode();
            var token = await client.GetFromJsonAsync<AntiforgeryTokenResponse>("/api/v1/antiforgery/token");
            client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, token!.Token);
            return new AdminClient(handler, client);
        }

        public async Task EnableAnEbookDestinationAsync()
        {
            (await _client.PutAsJsonAsync("/api/v1/admin/publishing/cwa",
                new SetCwaSettingsRequest("Local", "/tmp", null, null, null, null, "PrivateKey", OpdsStubUrl, null, null, null)))
                .EnsureSuccessStatusCode();
            (await _client.PostAsync("/api/v1/admin/publishing/cwa/test", content: null)).EnsureSuccessStatusCode();
            (await _client.PutAsJsonAsync("/api/v1/admin/publishing/cwa/enabled", new SetPublishingEnabledRequest(true)))
                .EnsureSuccessStatusCode();
        }

        public async Task<string> RegisterSupervisedProviderAsync(string baseUrl)
        {
            var created = await _client.PostAsJsonAsync(
                "/api/v1/admin/external-providers/",
                new CreateExternalProviderRequest("sample-supervised", "Sample supervised source", baseUrl));
            created.EnsureSuccessStatusCode();
            var provider = (await created.Content.ReadFromJsonAsync<ExternalProviderResponse>())!;
            (await _client.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/enabled", new SetExternalProviderEnabledRequest(true)))
                .EnsureSuccessStatusCode();
            (await _client.PostAsync($"/api/v1/admin/external-providers/{provider.Id}/test", content: null)).EnsureSuccessStatusCode();
            var tested = (await _client.GetFromJsonAsync<ExternalProviderResponse[]>("/api/v1/admin/external-providers/"))!
                .Single(candidate => candidate.Id == provider.Id);
            Assert.IsTrue(tested.SupportsFallbackSearch, "The sample provider did not declare the supervised features.");
            (await _client.PutAsJsonAsync(
                $"/api/v1/admin/external-providers/{provider.Id}/fallback-search",
                new SetExternalProviderFallbackSearchRequest(true, 0))).EnsureSuccessStatusCode();
            return provider.ProviderId;
        }

        public static async Task ControlAsync(Uri controlBase, string path)
        {
            using var control = new HttpClient { BaseAddress = controlBase };
            (await control.PostAsync(path, content: null)).EnsureSuccessStatusCode();
        }

        public ValueTask DisposeAsync()
        {
            _client.Dispose();
            _handler.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
