using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Infrastructure.Acquisition;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// Proves the actual payoff of M13's design: an enabled external provider's
/// search results appear through the *existing* fulfillment-options endpoint,
/// and acquiring through it stages a <see cref="MediaAsset"/> through the
/// *existing* direct-acquisitions endpoint — zero endpoint changes needed for
/// either, only where the options came from server-side.
/// </summary>
[TestClass]
public sealed class ExternalProviderAcquisitionEndpointTests
{
    private static WebTestFixture? _fixture;

    [ClassInitialize]
    public static async Task InitializeAsync(TestContext testContext)
    {
        ArgumentNullException.ThrowIfNull(testContext);
        _fixture = await WebTestFixture.CreateAsync();
    }

    [ClassCleanup]
    public static async Task CleanupAsync()
    {
        if (_fixture is not null)
        {
            await _fixture.DisposeAsync();
        }
    }

    [TestMethod]
    [DataRow("accepted")]
    [DataRow("lost-response")]
    [DataRow("changed")]
    [DataRow("overlap")]
    public async Task RecoveryRechecksAJobLoadedBeforeTheInitialSubmissionFinished(string initialOutcome)
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var submitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishSubmission = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dueLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returnDueJobs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var submissions = new List<(Guid RequestId, string Key)>();
        var providerClient = new FakeExternalProviderClient
        {
            Submit = async (body, key, token) =>
            {
                submissions.Add((body.RequestId, key));
                Assert.IsTrue(submissions.Count == 1 || finishSubmission.Task.IsCompleted,
                    "Recovery must wait while the original provider submission is in flight.");
                if (submissions.Count == 1)
                {
                    submitted.SetResult();
                    await finishSubmission.Task.WaitAsync(token);
                    if (initialOutcome == "lost-response") throw new HttpRequestException("Response lost after acceptance.");
                    if (initialOutcome == "changed") return ExternalProviderAcquireSubmission.CandidateChanged;
                }
                return ExternalProviderAcquireSubmission.Accepted(
                    "same-provider-job", ProviderAcquisitionJobLifecycleState.Running, null, 0);
            }
        };
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IExternalProviderClient>();
            services.AddSingleton<IExternalProviderClient>(providerClient);
            services.RemoveAll<IProviderAcquisitionJobStore>();
            services.AddScoped<ProviderAcquisitionJobStore>();
            services.AddScoped<IProviderAcquisitionJobStore>(scope =>
            {
                var store = DispatchProxy.Create<IProviderAcquisitionJobStore, DueQueryStore>();
                var observer = (DueQueryStore)(object)store;
                observer.Inner = scope.GetRequiredService<ProviderAcquisitionJobStore>();
                observer.Loaded = dueLoaded;
                observer.Continue = returnDueJobs;
                return store;
            });
        });
        using var admin = factory.CreateClient();
        await SignInAsync(admin, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        admin.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(admin));
        var provider = await admin.PostAsJsonAsync("/api/v1/admin/external-providers/",
            new CreateExternalProviderRequest("fake-external", "Test source", "http://fake-external.test"));
        var registered = await provider.Content.ReadFromJsonAsync<ExternalProviderResponse>();
        Assert.IsNotNull(registered);
        (await admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{registered.Id}/enabled",
            new SetExternalProviderEnabledRequest(true))).EnsureSuccessStatusCode();
        var resolve = await admin.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", null);
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);
        var created = await admin.PostAsJsonAsync("/api/v1/requests/",
            new CreateBookRequestRequest(work.Id, ["Ebook"], null, false, false));
        var request = await created.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(request);
        var formatId = request.Formats.Single().FormatId;
        await using var submitScope = factory.Services.CreateAsyncScope();
        await using var pollScope = factory.Services.CreateAsyncScope();
        var acquisition = submitScope.ServiceProvider.GetRequiredService<DirectAcquisitionService>().AcquireAsync(
            request.Id, formatId, "fake-external", "fake-hobbit-1", CancellationToken.None, confirmLowConfidenceMatch: true);
        Task<int>? polling = null;
        try
        {
            await submitted.Task.WaitAsync(TimeSpan.FromSeconds(15));
            polling = pollScope.ServiceProvider.GetRequiredService<AcquisitionJobPollingService>().ProcessDueAsync(CancellationToken.None);
            await dueLoaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
            if (initialOutcome == "overlap")
            {
                returnDueJobs.SetResult();
                await Task.Delay(100);
            }
            // The poller has loaded the pending row and its old concurrency token.
            finishSubmission.SetResult();
            await acquisition;
            returnDueJobs.TrySetResult();
            Assert.AreEqual(1, await polling.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.HasCount(1, submissions, "A stale due-work snapshot must not replay an already handled submission.");
        }
        finally
        {
            finishSubmission.TrySetResult();
            returnDueJobs.TrySetResult();
            await acquisition;
            if (polling is not null) await polling;
        }

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var database = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var job = await database.ProviderAcquisitionJobs.SingleAsync();
        if (initialOutcome == "lost-response")
        {
            Assert.IsNull(job.ProviderJobId);
            Assert.IsTrue(job.NextPollAtUtc > DateTimeOffset.UtcNow, "Honor the initial worker's retry delay.");
            job.Reschedule(DateTimeOffset.UtcNow.AddSeconds(-1), DateTimeOffset.UtcNow);
            await database.SaveChangesAsync();
            // A fresh scope stands in for a worker after restart. Recovery remains due and uses the same identity.
            await using var recoveryScope = factory.Services.CreateAsyncScope();
            await recoveryScope.ServiceProvider.GetRequiredService<AcquisitionJobPollingService>().ProcessDueAsync(CancellationToken.None);
            Assert.HasCount(2, submissions);
            Assert.AreEqual(submissions[0], submissions[1]);
            await database.Entry(job).ReloadAsync();
        }
        Assert.AreEqual(initialOutcome == "changed" ? null : "same-provider-job", job.ProviderJobId);
        Assert.AreEqual(initialOutcome == "changed" ? ProviderAcquisitionJobLifecycleState.Failed : ProviderAcquisitionJobLifecycleState.Running,
            job.LifecycleState);
    }

    public class DueQueryStore : DispatchProxy
    {
        public IProviderAcquisitionJobStore Inner { get; set; } = null!;
        public TaskCompletionSource Loaded { get; set; } = null!;
        public TaskCompletionSource Continue { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IProviderAcquisitionJobStore.ListDueForPollAsync)
                ? ObserveDueAsync((DateTimeOffset)args![0]!, (int)args[1]!, (CancellationToken)args[2]!)
                : targetMethod!.Invoke(Inner, args);

        private async Task<IReadOnlyList<ProviderAcquisitionJob>> ObserveDueAsync(DateTimeOffset asOfUtc, int count, CancellationToken token)
        {
            var due = await Inner.ListDueForPollAsync(asOfUtc, count, token);
            Loaded.TrySetResult();
            await Continue.Task.WaitAsync(token);
            return due;
        }
    }

    [TestMethod]
    public async Task AnEnabledExternalProvidersResultAppearsAndCanBeAcquired()
    {
        var fixture = WebTestFixture.Require(_fixture);
        var providerClient = new FakeExternalProviderClient { SubmissionState = ProviderAcquisitionJobLifecycleState.Queued };
        await using var factory = new FamilyLibrarianAppFactory(
            fixture.ConnectionString,
            services =>
            {
                services.RemoveAll<IExternalProviderClient>();
                services.AddSingleton<IExternalProviderClient>(providerClient);
            });

        using var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(admin, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        var token = await WebTestFixture.GetAntiforgeryTokenAsync(admin);
        admin.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, token);

        var create = await admin.PostAsJsonAsync(
            "/api/v1/admin/external-providers/",
            new CreateExternalProviderRequest("fake-external", "Fake External", "http://fake-external.test"));
        create.EnsureSuccessStatusCode();
        var provider = await create.Content.ReadFromJsonAsync<ExternalProviderResponse>();
        Assert.IsNotNull(provider);

        var enable = await admin.PutAsJsonAsync(
            $"/api/v1/admin/external-providers/{provider.Id}/enabled", new SetExternalProviderEnabledRequest(true));
        enable.EnsureSuccessStatusCode();

        var resolve = await admin.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        resolve.EnsureSuccessStatusCode();
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);

        var created = await admin.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(await WebTestFixture.Require(_fixture).CopyWorkForTestAsync(work.Id), ["Ebook"], null, false, false));
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var request = await created.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(request);
        var format = request.Formats.Single(candidate => candidate.MediaType == "Ebook");

        var fulfillment = await admin.GetFromJsonAsync<WorkFulfillmentOptionsResponse>(
            $"/api/v1/catalog/works/{work.Id}/fulfillment-options");
        Assert.IsNotNull(fulfillment);
        var option = fulfillment.Ebook.SingleOrDefault(candidate => candidate.ProviderId == "fake-external");
        Assert.IsNotNull(option, "The fake external provider's search result should appear in fulfillment options.");

        // "the-hobbit" is the shared canonical Work every test in this class
        // resolves to, so whether IWorkLookup already has an ISBN for it
        // (from an earlier test's own acquisition) depends on execution
        // order -- MatchBasis can legitimately be Identifier or TitleAuthor
        // here. Always confirming is safe either way (a no-op for an
        // Identifier-tier match); APlausibleButWrongTitleRequiresConfirmationBeforeFetching
        // below is what actually proves the confidence gate itself.
        // A worker scope and the real admin endpoint can overlap. Neither may
        // submit a second job for the copy already being acquired by the other.
        await using var automaticScope = factory.Services.CreateAsyncScope();
        var automatic = automaticScope.ServiceProvider.GetRequiredService<DirectAcquisitionService>().AcquireAsync(
            request.Id, format.FormatId, "fake-external", option.ProviderResultId, CancellationToken.None,
            confirmLowConfidenceMatch: true, isAutomaticAcquisition: true);
        var acquire = await admin.PostAsync(
            $"/api/v1/admin/requests/{request.Id}/formats/{format.FormatId}/direct-acquisitions/fake-external/{option.ProviderResultId}" +
            "?confirmLowConfidenceMatch=true",
            content: null);
        // Protocol v2: the provider accepts a durable job rather than
        // returning bytes synchronously -- see DirectAcquisitionService.
        Assert.AreEqual(HttpStatusCode.Accepted, acquire.StatusCode);
        var result = await acquire.Content.ReadFromJsonAsync<ManualAcquisitionInProgressResponse>();
        Assert.IsNotNull(result);
        var automaticResult = await automatic;
        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, automaticResult.Outcome);
        Assert.AreEqual(automaticResult.ProviderAcquisitionJobId, result.ProviderAcquisitionJobId);
        Assert.AreEqual(1, providerClient.SubmitCount);

        await using (var pollScope = factory.Services.CreateAsyncScope())
        {
            var polling = pollScope.ServiceProvider.GetRequiredService<AcquisitionJobPollingService>();
            Assert.AreEqual(1, await polling.ProcessDueAsync(CancellationToken.None));
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.AreEqual(1, await database.ProviderAcquisitionJobs.CountAsync(candidate => candidate.RequestFormatId == format.FormatId));
        var job = await database.ProviderAcquisitionJobs.SingleAsync(
            acquisitionJob => acquisitionJob.Id == result.ProviderAcquisitionJobId);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Completed, job.LifecycleState);
        Assert.AreEqual("fake-external", job.ProviderId);

        var asset = await database.MediaAssets.SingleAsync(
            mediaAsset => mediaAsset.AssociatedRequestFormatId == format.FormatId);
        Assert.AreEqual(MediaAssetStorageState.Trusted, asset.StorageState);
        Assert.AreEqual(1, await database.SecurityEvaluations.CountAsync(
            evaluation => evaluation.AssetId == asset.Id));

        var acquisitionJob = await database.AcquisitionJobs.SingleAsync(
            acquisitionJob => acquisitionJob.RequestId == request.Id);
        Assert.AreEqual("fake-external", acquisitionJob.ProviderId);
    }

    [TestMethod]
    public async Task AFinishedDownloadThatCannotBeCollectedSaysWhyAndArrivesOnceItCan()
    {
        var fixture = WebTestFixture.Require(_fixture);
        var providerClient = new FakeExternalProviderClient("fake-uncollected")
        {
            SubmissionState = ProviderAcquisitionJobLifecycleState.Queued,
            OutputError = HttpStatusCode.InternalServerError
        };
        await using var factory = new FamilyLibrarianAppFactory(
            fixture.ConnectionString,
            services =>
            {
                services.RemoveAll<IExternalProviderClient>();
                services.AddSingleton<IExternalProviderClient>(providerClient);
            });

        using var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(admin, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        var token = await WebTestFixture.GetAntiforgeryTokenAsync(admin);
        admin.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, token);

        var create = await admin.PostAsJsonAsync(
            "/api/v1/admin/external-providers/",
            new CreateExternalProviderRequest("fake-uncollected", "Uncollected source", "http://fake-uncollected.test"));
        create.EnsureSuccessStatusCode();
        var provider = await create.Content.ReadFromJsonAsync<ExternalProviderResponse>();
        Assert.IsNotNull(provider);

        var enable = await admin.PutAsJsonAsync(
            $"/api/v1/admin/external-providers/{provider.Id}/enabled", new SetExternalProviderEnabledRequest(true));
        enable.EnsureSuccessStatusCode();

        var resolve = await admin.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        resolve.EnsureSuccessStatusCode();
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);

        var created = await admin.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(await WebTestFixture.Require(_fixture).CopyWorkForTestAsync(work.Id), ["Ebook"], null, false, false));
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var request = await created.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(request);
        var format = request.Formats.Single(candidate => candidate.MediaType == "Ebook");

        var fulfillment = await admin.GetFromJsonAsync<WorkFulfillmentOptionsResponse>(
            $"/api/v1/catalog/works/{work.Id}/fulfillment-options");
        Assert.IsNotNull(fulfillment);
        var option = fulfillment.Ebook.SingleOrDefault(candidate => candidate.ProviderId == "fake-uncollected");
        Assert.IsNotNull(option, "The fake external provider's search result should appear in fulfillment options.");

        var acquire = await admin.PostAsync(
            $"/api/v1/admin/requests/{request.Id}/formats/{format.FormatId}/direct-acquisitions/fake-uncollected/{option.ProviderResultId}" +
            "?confirmLowConfidenceMatch=true",
            content: null);
        Assert.AreEqual(HttpStatusCode.Accepted, acquire.StatusCode);
        var result = await acquire.Content.ReadFromJsonAsync<ManualAcquisitionInProgressResponse>();
        Assert.IsNotNull(result);

        await using (var pollScope = factory.Services.CreateAsyncScope())
        {
            await pollScope.ServiceProvider.GetRequiredService<AcquisitionJobPollingService>()
                .ProcessDueAsync(CancellationToken.None);
        }

        var approvals = await admin.GetFromJsonAsync<ProviderApprovalsResponse>(
            $"/api/v1/admin/requests/{request.Id}/approvals");
        var card = approvals!.Copies!.Single(copy => copy.JobId == result.ProviderAcquisitionJobId);
        Assert.AreEqual("NotCollected", card.Stage);
        StringAssert.Contains(card.Explanation, "error 500");

        // The source sends the file now; the next check collects it.
        providerClient.OutputError = null;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await database.ProviderAcquisitionJobs.Where(job => job.Id == result.ProviderAcquisitionJobId)
                .ExecuteUpdateAsync(set => set.SetProperty(job => job.NextPollAtUtc, DateTimeOffset.UtcNow.AddSeconds(-1)));
            await scope.ServiceProvider.GetRequiredService<AcquisitionJobPollingService>()
                .ProcessDueAsync(CancellationToken.None);
        }

        await using var verify = factory.Services.CreateAsyncScope();
        var stored = await verify.ServiceProvider.GetRequiredService<AppDbContext>().ProviderAcquisitionJobs
            .SingleAsync(job => job.Id == result.ProviderAcquisitionJobId);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Completed, stored.LifecycleState);
        // The database is shared by this class: leave no extra source switched on.
        (await admin.PutAsJsonAsync(
            $"/api/v1/admin/external-providers/{provider.Id}/enabled", new SetExternalProviderEnabledRequest(false)))
            .EnsureSuccessStatusCode();
    }

    [TestMethod]
    public async Task ADisabledExternalProviderIsRefused()
    {
        var fixture = WebTestFixture.Require(_fixture);
        await using var factory = new FamilyLibrarianAppFactory(
            fixture.ConnectionString,
            services =>
            {
                services.RemoveAll<IExternalProviderClient>();
                services.AddSingleton<IExternalProviderClient>(new FakeExternalProviderClient());
            });

        using var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(admin, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        var token = await WebTestFixture.GetAntiforgeryTokenAsync(admin);
        admin.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, token);

        // Registered but never enabled.
        var create = await admin.PostAsJsonAsync(
            "/api/v1/admin/external-providers/",
            new CreateExternalProviderRequest("disabled-external", "Disabled External", "http://fake-external.test"));
        create.EnsureSuccessStatusCode();

        var resolve = await admin.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);
        var created = await admin.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(await WebTestFixture.Require(_fixture).CopyWorkForTestAsync(work.Id), ["Ebook"], null, false, false));
        var request = await created.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(request);
        var format = request.Formats.Single(candidate => candidate.MediaType == "Ebook");

        var acquire = await admin.PostAsync(
            $"/api/v1/admin/requests/{request.Id}/formats/{format.FormatId}/direct-acquisitions/disabled-external/anything",
            content: null);

        Assert.AreEqual(HttpStatusCode.BadRequest, acquire.StatusCode);
    }

    [TestMethod]
    public async Task AScheduledExternalLookupCreatesAnAdminVisibleReviewRecordWithoutDownloading()
    {
        // Other tests register enabled sources; Daily defaults make them due too. Isolate this review scenario.
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var clock = new ReviewRecheckClock();
        await using var factory = new FamilyLibrarianAppFactory(
            fixture.ConnectionString,
            services =>
            {
                services.RemoveAll<FamilyLibrarian.Application.Abstractions.IClock>();
                services.AddSingleton<FamilyLibrarian.Application.Abstractions.IClock>(clock);
                services.RemoveAll<IExternalProviderClient>();
                services.AddSingleton<IExternalProviderClient>(new FakeExternalProviderClient(withAuthor: false));
            });

        using var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(admin, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        var token = await WebTestFixture.GetAntiforgeryTokenAsync(admin);
        admin.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, token);

        var create = await admin.PostAsJsonAsync(
            "/api/v1/admin/external-providers/",
            new CreateExternalProviderRequest("scheduled-external", "Scheduled External", "http://fake-external.test"));
        var provider = await create.Content.ReadFromJsonAsync<ExternalProviderResponse>();
        Assert.IsNotNull(provider);
        (await admin.PutAsJsonAsync(
            $"/api/v1/admin/external-providers/{provider.Id}/enabled", new SetExternalProviderEnabledRequest(true)))
            .EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync(
            $"/api/v1/admin/external-providers/{provider.Id}/recheck-schedule",
            new SetExternalProviderRecheckScheduleRequest("Daily")))
            .EnsureSuccessStatusCode();

        var resolve = await admin.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);
        var created = await admin.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(await fixture.CopyWorkForTestAsync(work.Id), ["Ebook"], null, false, false));
        var request = await created.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(request);

        var format = request.Formats.Single(candidate => candidate.MediaType == "Ebook");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var rechecks = scope.ServiceProvider.GetRequiredService<ExternalProviderRecheckService>();
            // The shared integration database may also contain another pending
            // request while the suite runs in parallel. This test's assertions
            // below remain scoped to the request it created.
            Assert.IsTrue(await rechecks.ProcessDueAsync(CancellationToken.None) >= 1);
        }

        var attempts = await admin.GetFromJsonAsync<ProviderAttemptResponse[]>(
            $"/api/v1/admin/requests/{request.Id}/provider-attempts");
        Assert.IsNotNull(attempts);
        var attempt = attempts.Single();
        Assert.AreEqual("scheduled-external", attempt.ProviderId);
        Assert.AreEqual("CandidatesFound", attempt.Outcome);
        Assert.AreEqual(clock.UtcNow.AddDays(1), attempt.NextEligibleCheckAtUtc);

        await using var verificationScope = factory.Services.CreateAsyncScope();
        var database = verificationScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var persisted = await database.BookRequests.SingleAsync(bookRequest => bookRequest.Id == request.Id);
        Assert.AreEqual(RequestStatus.NeedsReview, persisted.Status);
        Assert.AreEqual(0, await database.MediaAssets.CountAsync(
            asset => asset.AssociatedRequestFormatId == format.FormatId));
    }

    [TestMethod]
    public async Task APlausibleButWrongTitleRequiresConfirmationBeforeFetching()
    {
        var fixture = WebTestFixture.Require(_fixture);
        await using var factory = new FamilyLibrarianAppFactory(
            fixture.ConnectionString,
            services =>
            {
                services.RemoveAll<IExternalProviderClient>();
                services.AddSingleton<IExternalProviderClient>(new WrongTitleExternalProviderClient());
            });

        using var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(admin, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        var token = await WebTestFixture.GetAntiforgeryTokenAsync(admin);
        admin.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, token);

        var create = await admin.PostAsJsonAsync(
            "/api/v1/admin/external-providers/",
            new CreateExternalProviderRequest("wrong-title-external", "Wrong Title External", "http://fake-external.test"));
        create.EnsureSuccessStatusCode();
        var provider = await create.Content.ReadFromJsonAsync<ExternalProviderResponse>();
        Assert.IsNotNull(provider);

        var enable = await admin.PutAsJsonAsync(
            $"/api/v1/admin/external-providers/{provider.Id}/enabled", new SetExternalProviderEnabledRequest(true));
        enable.EnsureSuccessStatusCode();

        var resolve = await admin.PostAsync("/api/v1/catalog/candidates/demo/a-wrinkle-in-time/resolve", content: null);
        resolve.EnsureSuccessStatusCode();
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);

        var created = await admin.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(await WebTestFixture.Require(_fixture).CopyWorkForTestAsync(work.Id), ["Ebook"], null, false, false));
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var request = await created.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(request);
        var format = request.Formats.Single(candidate => candidate.MediaType == "Ebook");

        var fulfillment = await admin.GetFromJsonAsync<WorkFulfillmentOptionsResponse>(
            $"/api/v1/catalog/works/{work.Id}/fulfillment-options");
        Assert.IsNotNull(fulfillment);
        var option = fulfillment.Ebook.SingleOrDefault(candidate => candidate.ProviderId == "wrong-title-external");
        Assert.IsNotNull(option, "The wrong-title external provider's search result should still appear as an option.");

        var acquire = await admin.PostAsync(
            $"/api/v1/admin/requests/{request.Id}/formats/{format.FormatId}/direct-acquisitions/wrong-title-external/{option.ProviderResultId}",
            content: null);
        Assert.AreEqual(HttpStatusCode.Conflict, acquire.StatusCode, "An unverified title/author match must never be fetched silently.");

        // Asking for confirmation is a question, not a failed acquisition: no source activity is recorded for it.
        var afterQuestion = await admin.GetFromJsonAsync<ProviderAttemptResponse[]>(
            $"/api/v1/admin/requests/{request.Id}/provider-attempts");
        Assert.IsNotNull(afterQuestion);
        Assert.IsFalse(afterQuestion.Any(attempt => attempt.ProviderId == "wrong-title-external" && attempt.Outcome == "Failed"),
            "A confirmation prompt must not be recorded as a failed acquisition.");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.AreEqual(0, await database.MediaAssets.CountAsync(
                asset => asset.AssociatedRequestFormatId == format.FormatId));
        }

        var confirmed = await admin.PostAsync(
            $"/api/v1/admin/requests/{request.Id}/formats/{format.FormatId}/direct-acquisitions/wrong-title-external/{option.ProviderResultId}" +
            "?confirmLowConfidenceMatch=true",
            content: null);
        Assert.AreEqual(
            HttpStatusCode.Accepted, confirmed.StatusCode, "Confirming the low-confidence match should let it proceed.");
        var confirmedResult = await confirmed.Content.ReadFromJsonAsync<ManualAcquisitionInProgressResponse>();
        Assert.IsNotNull(confirmedResult);

        var afterConfirmation = await admin.GetFromJsonAsync<ProviderAttemptResponse[]>(
            $"/api/v1/admin/requests/{request.Id}/provider-attempts");
        Assert.IsNotNull(afterConfirmation);
        Assert.AreEqual("Submitted", afterConfirmation.Single(attempt => attempt.ProviderId == "wrong-title-external").Outcome);
    }

    [TestMethod]
    public async Task ABlockedCandidateIsRefusedByTheServerWithoutAFailureOrAProviderCall()
    {
        var fixture = WebTestFixture.Require(_fixture);
        var client = new FakeExternalProviderClient(
            acquisition: new ProviderCandidateAcquisition(
                RequiresApproval: false, ProviderCandidateAvailability.Blocked, "Excluded by source policy."));
        await using var factory = new FamilyLibrarianAppFactory(
            fixture.ConnectionString,
            services =>
            {
                services.RemoveAll<IExternalProviderClient>();
                services.AddSingleton<IExternalProviderClient>(client);
            });

        using var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(admin, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        admin.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(admin));

        var create = await admin.PostAsJsonAsync(
            "/api/v1/admin/external-providers/",
            new CreateExternalProviderRequest("blocked-external", "Blocked External", "http://fake-external.test"));
        create.EnsureSuccessStatusCode();
        var provider = await create.Content.ReadFromJsonAsync<ExternalProviderResponse>();
        Assert.IsNotNull(provider);
        (await admin.PutAsJsonAsync(
            $"/api/v1/admin/external-providers/{provider.Id}/enabled", new SetExternalProviderEnabledRequest(true)))
            .EnsureSuccessStatusCode();

        var resolve = await admin.PostAsync("/api/v1/catalog/candidates/demo/a-wrinkle-in-time/resolve", content: null);
        resolve.EnsureSuccessStatusCode();
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);
        var created = await admin.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(await fixture.CopyWorkForTestAsync(work.Id), ["Ebook"], null, false, false));
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var request = await created.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(request);
        var format = request.Formats.Single(candidate => candidate.MediaType == "Ebook");

        var fulfillment = await admin.GetFromJsonAsync<WorkFulfillmentOptionsResponse>(
            $"/api/v1/catalog/works/{work.Id}/fulfillment-options");
        Assert.IsNotNull(fulfillment);
        var option = fulfillment.Ebook.SingleOrDefault(candidate => candidate.ProviderId == "blocked-external");
        Assert.IsNotNull(option, "The blocked candidate is still listed; only acquiring it is refused.");

        // Confirmed by an administrator: even then the server refuses it, whatever the page offered.
        var acquire = await admin.PostAsync(
            $"/api/v1/admin/requests/{request.Id}/formats/{format.FormatId}/direct-acquisitions/blocked-external/{option.ProviderResultId}" +
            "?confirmLowConfidenceMatch=true",
            content: null);

        Assert.AreEqual(HttpStatusCode.Conflict, acquire.StatusCode);
        StringAssert.Contains(await acquire.Content.ReadAsStringAsync(), "Excluded by source policy");
        Assert.AreEqual(0, client.SubmitCount, "The provider must never be asked to acquire a blocked candidate.");

        var attempts = await admin.GetFromJsonAsync<ProviderAttemptResponse[]>(
            $"/api/v1/admin/requests/{request.Id}/provider-attempts");
        Assert.IsNotNull(attempts);
        Assert.IsFalse(attempts.Any(attempt => attempt.ProviderId == "blocked-external" &&
            attempt.Outcome is "Failed" or "Blocked" or "Submitted"), "A refused selection is not source activity or a failure.");

        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.AreEqual(0, await database.ProviderAcquisitionJobs.CountAsync(job => job.RequestFormatId == format.FormatId));
    }

    [TestMethod]
    public async Task ProviderPauseAppearsOnlyForAdminsAndHistoryRecordsTransitionsOnce()
    {
        var fixture = WebTestFixture.Require(_fixture);
        var fake = new FakeExternalProviderClient("pause-external")
        {
            Status = new ExternalProviderJobStatus("fake-job-1", ProviderAcquisitionJobLifecycleState.Running,
                "paused-disk-space", null, new ProviderProgress(97, null, null,
                    "Downloader paused: insufficient disk space. 0.39 GiB available; minimum 500 MiB."), null, 0)
        };
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IExternalProviderClient>();
            services.AddSingleton<IExternalProviderClient>(fake);
        });
        using var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(admin, FamilyLibrarianAppFactory.AdminEmail, FamilyLibrarianAppFactory.AdminPassword);
        admin.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(admin));
        var create = await admin.PostAsJsonAsync("/api/v1/admin/external-providers/",
            new CreateExternalProviderRequest("pause-external", "Pause External", "http://pause-external.test"));
        create.EnsureSuccessStatusCode();
        var provider = await create.Content.ReadFromJsonAsync<ExternalProviderResponse>();
        Assert.IsNotNull(provider);
        var enable = await admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/enabled",
            new SetExternalProviderEnabledRequest(true));
        enable.EnsureSuccessStatusCode();
        var resolve = await admin.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", null);
        resolve.EnsureSuccessStatusCode();
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);
        var created = await admin.PostAsJsonAsync("/api/v1/requests/",
            new CreateBookRequestRequest(await fixture.CopyWorkForTestAsync(work.Id), ["Ebook"], null, false, false));
        created.EnsureSuccessStatusCode();
        var request = await created.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(request);
        var format = request.Formats.Single();
        var acquire = await admin.PostAsync(
            $"/api/v1/admin/requests/{request.Id}/formats/{format.FormatId}/direct-acquisitions/pause-external/fake-hobbit-1?confirmLowConfidenceMatch=true", null);
        Assert.AreEqual(HttpStatusCode.Accepted, acquire.StatusCode);
        var acquisition = await acquire.Content.ReadFromJsonAsync<ManualAcquisitionInProgressResponse>();
        Assert.IsNotNull(acquisition);

        async Task PollAsync()
        {
            await using var pollScope = factory.Services.CreateAsyncScope();
            var db = pollScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tracked = await db.ProviderAcquisitionJobs.SingleAsync(j => j.Id == acquisition.ProviderAcquisitionJobId);
            tracked.Reschedule(DateTimeOffset.UtcNow.AddSeconds(-1), DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
            await pollScope.ServiceProvider.GetRequiredService<AcquisitionJobPollingService>().ProcessDueAsync(CancellationToken.None);
        }
        await PollAsync();
        await PollAsync();
        var detail = await admin.GetFromJsonAsync<AdminBookRequestResponse>($"/api/v1/admin/requests/{request.Id}");
        Assert.IsNotNull(detail);
        Assert.AreEqual("AcquisitionPaused", detail.Request.Formats.Single().ProgressCode);
        Assert.IsNotNull(detail.ProviderJobs);
        Assert.Contains("minimum 500 MiB", detail.ProviderJobs.Single().Message!);
        // The requester's own projection. There is no GET /api/v1/requests/{id};
        // asking for it used to return the SPA shell, which can never contain
        // these strings, so the privacy check passed without testing anything.
        var familyJson = await admin.GetStringAsync("/api/v1/me/requests");
        StringAssert.Contains(familyJson, request.Id.ToString());
        Assert.DoesNotContain("minimum 500 MiB", familyJson);
        Assert.DoesNotContain("providerJobs", familyJson, StringComparison.OrdinalIgnoreCase);

        fake.Status = fake.Status with { Phase = "downloading", Progress = new ProviderProgress(98, null, null, null) };
        await PollAsync();
        await PollAsync();
        detail = await admin.GetFromJsonAsync<AdminBookRequestResponse>($"/api/v1/admin/requests/{request.Id}");
        Assert.IsNotNull(detail);
        Assert.AreEqual("AcquisitionInProgress", detail.Request.Formats.Single().ProgressCode);
        Assert.IsNotNull(detail.ProviderJobs);
        Assert.IsNull(detail.ProviderJobs.Single().Message);
        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var events = await database.ProviderAttempts.Where(a => a.RequestId == request.Id).ToArrayAsync();
        Assert.AreEqual(1, events.Count(a => a.Outcome == ProviderAttemptOutcome.Paused));
        Assert.AreEqual(1, events.Count(a => a.Outcome == ProviderAttemptOutcome.Resumed));
        Assert.Contains("insufficient disk space", events.Single(a => a.Outcome == ProviderAttemptOutcome.Paused).Summary);
    }

    private static async Task SignInAsync(HttpClient client, string email, string password)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login", new FamilyLibrarian.Contracts.Authentication.LoginRequest { Email = email, Password = password });
        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode);
    }

    /// <summary>Always finds "the-hobbit"-matching searches and fetches a real, minimal, valid EPUB.</summary>
    private sealed class FakeExternalProviderClient(
        string providerId = "fake-external", bool withAuthor = true, ProviderCandidateAcquisition? acquisition = null) : IExternalProviderClient
    {
        private int submitCount;
        public int SubmitCount => submitCount;
        public ProviderAcquisitionJobLifecycleState? SubmissionState { get; init; }
        public ExternalProviderJobStatus? Status { get; set; }
        public HttpStatusCode? OutputError { get; set; }
        public Func<ExternalAcquireRequest, string, CancellationToken, Task<ExternalProviderAcquireSubmission>>? Submit { get; init; }
        public Task<ExternalProviderManifest> GetManifestAsync(
            string baseUrl, string? apiKey, CancellationToken cancellationToken) =>
            Task.FromResult(new ExternalProviderManifest(
                ["2"], "2", null, providerId, "Fake External", "1.0.0",
                new ProviderCapabilities(["ebook"], ["search", "acquire"], []), null, null, null));

        public Task<ExternalProviderHealth> GetHealthAsync(
            string baseUrl, string? apiKey, CancellationToken cancellationToken) =>
            Task.FromResult(new ExternalProviderHealth(
                ProviderHealthStatus.Healthy, ProviderOperationalStatus.Available, ProviderOperationalStatus.Available));

        public Task<IReadOnlyList<ExternalProviderCandidate>> SearchAsync(
            string baseUrl, string? apiKey, ExternalProviderSearchRequest request,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<ExternalProviderCandidate> candidates = request.MediaType == RequestMediaType.Ebook
                ? [ExternalProviderCandidate.FromSimple("fake-hobbit-1", "The Hobbit", withAuthor ? "J. R. R. Tolkien" : null, "epub", null) with
                    { Acquisition = acquisition }]
                : [];
            return Task.FromResult(candidates);
        }

        public Task<ExternalProviderArtifact> AcquireAsync(
            string baseUrl, string? apiKey, string candidateReference, RequestMediaType mediaType,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ExternalProviderArtifact(
                new MemoryStream(EpubTestFixture.BuildMinimalEpubBytes()),
                "the-hobbit.epub"));

        public Task<ExternalProviderAcquireSubmission> SubmitAcquireAsync(
            string baseUrl, string? apiKey, ExternalAcquireRequest request, string idempotencyKey,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref submitCount);
            if (Submit is not null) return Submit(request, idempotencyKey, cancellationToken);
            return Task.FromResult(ExternalProviderAcquireSubmission.Accepted(
                "fake-job-1", SubmissionState ?? Status?.State ?? ProviderAcquisitionJobLifecycleState.Completed,
                phase: null, pollAfterSeconds: 0));
        }

        public Task<ExternalProviderJobStatus> GetAcquireStatusAsync(
            string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
            Task.FromResult(Status ?? new ExternalProviderJobStatus(
                jobId, ProviderAcquisitionJobLifecycleState.Completed, Phase: null, Interaction: null, Progress: null,
                Error: null, PollAfterSeconds: null));

        public Task<IReadOnlyList<ExternalProviderOutput>> ListOutputsAsync(
            string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExternalProviderOutput>>(
            [
                new ExternalProviderOutput(
                    "primary", ProviderOutputKind.File, "primary", "the-hobbit.epub", "application/epub+zip",
                    null, null, null, null, null)
            ]);

        public Task<ExternalProviderArtifact> GetOutputAsync(
            string baseUrl, string? apiKey, string jobId, string outputId,
            CancellationToken cancellationToken) =>
            OutputError is { } error
                ? Task.FromException<ExternalProviderArtifact>(new HttpRequestException("failed", null, error))
                : Task.FromResult(new ExternalProviderArtifact(
                    new MemoryStream(EpubTestFixture.BuildMinimalEpubBytes()), "the-hobbit.epub"));

        public Task CancelAcquireAsync(
            string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task DeleteAcquireAsync(
            string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    /// <summary>
    /// Always returns a plausible-looking but unrelated title/author, no
    /// matter what it was actually searched for -- the exact shape PROVIDER-1
    /// §F2 exists to catch (e.g. a loosely-indexed source matched by
    /// keyword). Reproduces exit criterion 5a: FL must never fetch this
    /// without explicit confirmation, regardless of the request's own ISBN.
    /// </summary>
    private sealed class WrongTitleExternalProviderClient : IExternalProviderClient
    {
        public Task<ExternalProviderManifest> GetManifestAsync(
            string baseUrl, string? apiKey, CancellationToken cancellationToken) =>
            Task.FromResult(new ExternalProviderManifest(
                ["2"], "2", null, "wrong-title-external", "Wrong Title External", "1.0.0",
                new ProviderCapabilities(["ebook"], ["search", "acquire"], []), null, null, null));

        public Task<ExternalProviderHealth> GetHealthAsync(
            string baseUrl, string? apiKey, CancellationToken cancellationToken) =>
            Task.FromResult(new ExternalProviderHealth(
                ProviderHealthStatus.Healthy, ProviderOperationalStatus.Available, ProviderOperationalStatus.Available));

        public Task<IReadOnlyList<ExternalProviderCandidate>> SearchAsync(
            string baseUrl, string? apiKey, ExternalProviderSearchRequest request,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<ExternalProviderCandidate> candidates = request.MediaType == RequestMediaType.Ebook
                ? [ExternalProviderCandidate.FromSimple("wrong-title-1", "Dim Sum of Fears", "Someone Unrelated", "epub", null)]
                : [];
            return Task.FromResult(candidates);
        }

        public Task<ExternalProviderArtifact> AcquireAsync(
            string baseUrl, string? apiKey, string candidateReference, RequestMediaType mediaType,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ExternalProviderArtifact(
                new MemoryStream(EpubTestFixture.BuildMinimalEpubBytes()),
                "wrong-title.epub"));

        public Task<ExternalProviderAcquireSubmission> SubmitAcquireAsync(
            string baseUrl, string? apiKey, ExternalAcquireRequest request, string idempotencyKey,
            CancellationToken cancellationToken) =>
            Task.FromResult(ExternalProviderAcquireSubmission.Accepted(
                "fake-job-1", ProviderAcquisitionJobLifecycleState.Completed, phase: null, pollAfterSeconds: 0));

        public Task<ExternalProviderJobStatus> GetAcquireStatusAsync(
            string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
            Task.FromResult(new ExternalProviderJobStatus(
                jobId, ProviderAcquisitionJobLifecycleState.Completed, Phase: null, Interaction: null, Progress: null,
                Error: null, PollAfterSeconds: null));

        public Task<IReadOnlyList<ExternalProviderOutput>> ListOutputsAsync(
            string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExternalProviderOutput>>(
            [
                new ExternalProviderOutput(
                    "primary", ProviderOutputKind.File, "primary", "wrong-title.epub", "application/epub+zip",
                    null, null, null, null, null)
            ]);

        public Task<ExternalProviderArtifact> GetOutputAsync(
            string baseUrl, string? apiKey, string jobId, string outputId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ExternalProviderArtifact(
                new MemoryStream(EpubTestFixture.BuildMinimalEpubBytes()), "wrong-title.epub"));

        public Task CancelAcquireAsync(
            string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task DeleteAcquireAsync(
            string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
