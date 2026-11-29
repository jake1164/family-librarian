using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Setup;
using FamilyLibrarian.Contracts.Authentication;
using FamilyLibrarian.Contracts.Setup;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FamilyLibrarian.Web.Tests;

[TestClass]
public sealed class AudiobookSetupEndpointTests
{
    private const string Mine = "/api/v1/me/setup/";
    private const string PublicUrl = "https://audio.example.org/books";

    [TestMethod]
    public async Task TheRealCapabilityProbeCanBeBuiltWithScopeValidation()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var original = new FamilyLibrarianAppFactory(fixture.ConnectionString);
        await using var factory = original.WithWebHostBuilder(builder => builder.UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = true;
            options.ValidateOnBuild = true;
        }));
        Assert.IsNotNull(factory.Services.GetRequiredService<IAudiobookshelfAuthenticationProbe>());
        Assert.ThrowsExactly<InvalidOperationException>(() => { _ = factory.Services.GetRequiredService<IClock>(); },
            "The test must actually enforce scopes, regardless of the factory's Testing environment.");
    }

    [TestMethod]
    public async Task AnExistingPublicHttpsApiAddressIsReusedWithoutAnotherSetting()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var factory = Factory(fixture, new Probe());
        using var user = await SignInAsync(factory);
        await ConfigureAsync(factory, publicUrl: null, baseUrl: PublicUrl);
        var setup = (await user.GetFromJsonAsync<UserSetupResponse>(Mine))!;
        Assert.AreEqual(PublicUrl, setup.Audiobooks!.ServerUrl);
    }

    [TestMethod]
    public async Task ReadyIntegrationOffersTheGuideWithoutCreatingOrLinkingAccounts()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var probe = new Probe();
        await using var factory = Factory(fixture, probe);
        using var user = await SignInAsync(factory);
        await ConfigureAsync(factory);
        int accountCount;
        await using (var scope = factory.Services.CreateAsyncScope())
            accountCount = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.CountAsync();

        var raw = await user.GetStringAsync(Mine);
        var overview = (await user.GetFromJsonAsync<UserSetupResponse>(Mine))!;
        Assert.IsTrue(overview.Steps.Single(s => s.Step == SetupStepNames.Audiobooks).IsAvailable);
        Assert.IsTrue(overview.ShouldOpenWizard);
        CollectionAssert.Contains(overview.ReminderSteps.ToArray(), SetupStepNames.Audiobooks);
        Assert.AreEqual(PublicUrl, overview.Audiobooks!.ServerUrl);
        Assert.AreEqual("Family login", overview.Audiobooks.OpenIdButtonText);
        Assert.IsTrue(overview.Audiobooks.OpenIdEnabled);
        Assert.AreEqual("http://abs-internal:80", probe.LastUrl);
        Assert.IsFalse(raw.Contains("abs-internal", StringComparison.Ordinal));
        Assert.IsFalse(raw.Contains("secret-token", StringComparison.Ordinal));
        Assert.IsFalse(raw.Contains("library-private-id", StringComparison.Ordinal));

        user.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(user));
        Assert.AreEqual(HttpStatusCode.NoContent,
            (await user.PostAsJsonAsync(Mine + "skipped", new SkipSetupStepsRequest([SetupStepNames.Audiobooks]))).StatusCode);
        var skipped = (await user.GetFromJsonAsync<UserSetupResponse>(Mine))!;
        Assert.IsTrue(skipped.Steps.Single(s => s.Step == SetupStepNames.Audiobooks).IsSkipped);
        Assert.IsFalse(skipped.ReminderSteps.Contains(SetupStepNames.Audiobooks));
        Assert.IsNotNull(skipped.Audiobooks, "Skipping leaves instructions available on revisit.");
        Assert.AreEqual(HttpStatusCode.NoContent, (await user.PostAsync(Mine + "steps/audiobooks/completed", null)).StatusCode);
        var done = (await user.GetFromJsonAsync<UserSetupResponse>(Mine))!;
        var step = done.Steps.Single(s => s.Step == SetupStepNames.Audiobooks);
        Assert.IsTrue(step.IsCompleted);
        Assert.IsFalse(step.IsSkipped);
        await using var finalScope = factory.Services.CreateAsyncScope();
        Assert.AreEqual(accountCount, await finalScope.ServiceProvider.GetRequiredService<AppDbContext>().Users.CountAsync());
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("javascript:alert(1)")]
    [DataRow("https://user:password@audio.example.org")]
    [DataRow("https://audio.example.org/?token=private")]
    [DataRow("https://audio.example.org/#token")]
    [DataRow("http://localhost:13378")]
    public async Task MissingOrUnsafePublicUrlsNeverExposeTheInternalFallback(string? publicUrl)
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var probe = new Probe();
        await using var factory = Factory(fixture, probe);
        using var user = await SignInAsync(factory);
        await ConfigureAsync(factory, publicUrl);
        var setup = (await user.GetFromJsonAsync<UserSetupResponse>(Mine))!;
        Assert.IsNull(setup.Audiobooks);
        Assert.IsFalse(setup.Steps.Single(s => s.Step == SetupStepNames.Audiobooks).IsAvailable);
        Assert.AreEqual(0, probe.Calls);
    }

    [TestMethod]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, false)]
    public async Task DisabledUntestedOrUnreachableIntegrationOffersNoStep(bool enabled, bool tested, bool reachable)
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var probe = new Probe { Reachable = reachable };
        await using var factory = Factory(fixture, probe);
        using var user = await SignInAsync(factory);
        await ConfigureAsync(factory, enabled: enabled, tested: tested);
        var setup = (await user.GetFromJsonAsync<UserSetupResponse>(Mine))!;
        Assert.IsNull(setup.Audiobooks);
        Assert.IsFalse(setup.Steps.Single(s => s.Step == SetupStepNames.Audiobooks).IsAvailable);
        Assert.AreEqual(enabled && tested ? 1 : 0, probe.Calls);
    }

    [TestMethod]
    public async Task GuideNeedsSignInAndProgressNeedsAntiforgery()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var anonymous = fixture.CreateAnonymousClient();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Mine)).StatusCode);
        using var user = await fixture.CreateUserClientAsync();
        Assert.AreEqual(HttpStatusCode.BadRequest, (await user.PostAsync(Mine + "steps/audiobooks/completed", null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await user.GetAsync("/api/v1/admin/publishing/audiobookshelf/")).StatusCode);
    }

    private static FamilyLibrarianAppFactory Factory(WebTestFixture fixture, Probe probe) => new(fixture.ConnectionString, services =>
    {
        services.RemoveAll<IAudiobookshelfAuthenticationProbe>();
        services.AddSingleton<IAudiobookshelfAuthenticationProbe>(probe);
    });

    private static async Task<HttpClient> SignInAsync(FamilyLibrarianAppFactory factory)
    {
        var client = factory.CreateClient();
        Assert.AreEqual(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Email = WebTestFixture.UserEmail, Password = WebTestFixture.UserPassword })).StatusCode);
        return client;
    }

    private static async Task ConfigureAsync(
        FamilyLibrarianAppFactory factory, string? publicUrl = PublicUrl, bool enabled = true, bool tested = true,
        string baseUrl = "http://abs-internal:80")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var settings = new AudiobookshelfSettings(DateTimeOffset.UtcNow);
        settings.SetSettings(baseUrl, publicUrl, "library-private-id", null, null, DateTimeOffset.UtcNow);
        settings.SetApiToken("secret-token", 1, null, null, DateTimeOffset.UtcNow);
        settings.SetEnabled(enabled, null, DateTimeOffset.UtcNow);
        settings.RecordTestResult(tested, null, null, DateTimeOffset.UtcNow);
        database.AudiobookshelfSettings.Add(settings);
        await database.SaveChangesAsync();
    }

    private sealed class Probe : IAudiobookshelfAuthenticationProbe
    {
        public bool Reachable { get; init; } = true;
        public int Calls { get; private set; }
        public string? LastUrl { get; private set; }

        public Task<AudiobookshelfAuthentication?> GetAsync(string baseUrl, CancellationToken cancellationToken)
        {
            Calls++;
            LastUrl = baseUrl;
            return Task.FromResult(Reachable ? new AudiobookshelfAuthentication(true, true, "Family login") : null);
        }
    }
}
