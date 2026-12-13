using System.Net.Http.Json;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FamilyLibrarian.Web.Tests;

internal sealed class ReviewRecheckClock : FamilyLibrarian.Application.Abstractions.IClock
{
    public DateTimeOffset UtcNow { get; } = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);
}

[TestClass]
public sealed class ExternalProviderWaitingVariantCycleEndpointTests
{
    [TestMethod]
    public async Task VariantsRunOnceInARecheckAndRunAgainOnTheNextScheduledRecheck()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var request = await harness.RequestHobbitAsync();

        await harness.RecheckAsync();
        Assert.AreEqual(4, harness.Client.SearchCount);
        var first = await harness.ReadAsync(database => database.SearchVariantAttempts.AsNoTracking()
            .Where(row => row.RequestFormatId == request.Formats.Single().FormatId).ToArrayAsync());
        Assert.HasCount(4, first);
        Assert.IsTrue(first.All(row => row.TimesTried == 1));

        await harness.RecheckAsync();
        Assert.AreEqual(4, harness.Client.SearchCount, "No variant is searched again inside the same scheduled cycle.");

        await harness.MakeEverythingDueAsync();
        await harness.RecheckAsync();
        Assert.AreEqual(8, harness.Client.SearchCount);
        var second = await harness.ReadAsync(database => database.SearchVariantAttempts.AsNoTracking()
            .Where(row => row.RequestFormatId == request.Formats.Single().FormatId).ToArrayAsync());
        Assert.HasCount(4, second);
        Assert.IsTrue(second.All(row => row.TimesTried == 2), "Every variant runs again in the next cycle.");
    }
}

// AUTOFIND 2c. A request waiting on a person (a preference review, an admin review after the attempt budget is spent) or
// with results but no acceptable copy keeps being rechecked on the AF-10 sliding scale; a recheck that finds a copy needing
// no answer withdraws the question; a spent budget still allows one extra, capped attempt for a new strong candidate; and the
// batch no longer starves requests beyond the 20 oldest. One class per scenario, each with its own database (the recheck
// considers every provider and request in the database).

internal sealed class WaitingRecheckClient : IExternalProviderClient
{
    private readonly object _gate = new();

    /// <summary>The next search's answer. Set by the test between passes.</summary>
    public Func<ExternalProviderSearchRequest, IReadOnlyList<ExternalProviderCandidate>> Script { get; set; } = _ => [];

    /// <summary>What the source says about itself right now.</summary>
    public Func<ExternalProviderHealth> Health { get; set; } = () => new ExternalProviderHealth(
        ProviderHealthStatus.Healthy, ProviderOperationalStatus.Available, ProviderOperationalStatus.Available);

    /// <summary>While true, submitted jobs report that they are still running.</summary>
    public bool KeepJobsRunning { get; set; }

    /// <summary>When set, what every job reports instead of the behavior below.</summary>
    public Func<string, ExternalProviderJobStatus>? StatusOverride { get; set; }

    /// <summary>Candidate references whose job reports Failed instead of Completed.</summary>
    public HashSet<string> FailingReferences { get; } = [];

    public int SearchCount { get; private set; }

    /// <summary>Every ebook search received, in order.</summary>
    public List<ExternalProviderSearchRequest> Searches { get; } = [];

    /// <summary>When set, answers a search by the address it was sent to, so two sources can answer differently.</summary>
    public Func<string, ExternalProviderSearchRequest, IReadOnlyList<ExternalProviderCandidate>>? ScriptFor { get; set; }

    /// <summary>The address and flag of every ebook search received, in order.</summary>
    public List<(string BaseUrl, bool Fallback)> SearchLog { get; } = [];

    /// <summary>Runs before a search is answered, so a test can make one slow or hold it until told.</summary>
    public Func<string, ExternalProviderSearchRequest, CancellationToken, Task>? BeforeSearch { get; set; }

    /// <summary>What the manifest declares.</summary>
    public IReadOnlyList<string> Features { get; set; } = [];

    /// <summary>The instance id the live manifest declares; null is a source that declares none.</summary>
    public string? ManifestInstanceId { get; set; }

    public List<string> SubmittedCandidates { get; } = [];

    /// <summary>The state a newly submitted job is created in: running, or waiting where a copy needs approval.</summary>
    public ProviderAcquisitionJobLifecycleState SubmitState { get; set; } = ProviderAcquisitionJobLifecycleState.Running;

    /// <summary>Every approval the source was asked for, in order.</summary>
    public List<ProviderApprovalRequest> Approvals { get; } = [];

    public int CheckCalls { get; private set; }

    public int AccountCalls { get; private set; }

    /// <summary>What the source reports about its accounts, or the failure reading them ends in.</summary>
    public Func<ProviderAccountList> Accounts { get; set; } = () => new ProviderAccountList([], 0, true);

    /// <summary>Every address asked for its accounts, in order.</summary>
    public List<string> AccountReads { get; } = [];

    public Task<ProviderAccountList> GetAccountsAsync(string baseUrl, string? apiKey, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            AccountCalls++;
            AccountReads.Add(baseUrl);
        }

        return Task.FromResult(Accounts());
    }

    /// <summary>What the source answers an approval with. Unset, it applies it and changes nothing else.</summary>
    public Func<ProviderApprovalRequest, ProviderApprovalResult>? OnApprove { get; set; }

    /// <summary>What the source answers a check with.</summary>
    public Func<ProviderApprovalResult>? OnCheck { get; set; }

    /// <summary>When set, the approval never gets an answer: it fails as a lost connection does.</summary>
    public Exception? ApproveFailure { get; set; }

    /// <summary>What a submission is answered with, or null for the ordinary acceptance below.</summary>
    public Func<ExternalAcquireRequest, string, ExternalProviderAcquireSubmission>? SubmitOverride { get; set; }

    /// <summary>When set, the submission gets no usable answer, as when the response is lost.</summary>
    public Exception? SubmitFailure { get; set; }

    /// <summary>Every idempotency key sent, in order, so a replay is visible as the same key.</summary>
    public List<string> SubmittedKeys { get; } = [];

    /// <summary>The job each idempotency key created: a replay returns the same one, as the protocol requires.</summary>
    private readonly Dictionary<string, string> _jobsByKey = [];

    /// <summary>Runs while an approval is being sent, after the source has it and before it answers.</summary>
    public Func<Task>? DuringApprove { get; set; }

    public Task<ProviderApprovalResult> ApproveAcquireAsync(
        string baseUrl, string? apiKey, string jobId, ProviderApprovalRequest approval, CancellationToken cancellationToken) =>
        ApproveAsync(approval);

    private async Task<ProviderApprovalResult> ApproveAsync(ProviderApprovalRequest approval)
    {
        lock (_gate)
        {
            Approvals.Add(approval);
        }

        if (DuringApprove is { } during)
        {
            await during();
        }

        if (ApproveFailure is { } failure)
        {
            throw failure;
        }

        return OnApprove?.Invoke(approval) ?? new ProviderApprovalResult(ProviderApprovalResultKind.Applied);
    }

    /// <summary>Runs while a check is being sent, after the source has it and before it answers.</summary>
    public Func<Task>? DuringCheck { get; set; }

    public async Task<ProviderApprovalResult> CheckAcquireAsync(
        string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            CheckCalls++;
        }

        if (DuringCheck is { } during)
        {
            await during();
        }

        return OnCheck?.Invoke() ?? new ProviderApprovalResult(ProviderApprovalResultKind.Applied);
    }

    /// <summary>The bytes every finished job delivers: a sound copy of the requested book unless a test says otherwise.</summary>
    public Func<byte[]> Output { get; set; } = () => EpubTestFixture.BuildMinimalEpubBytes();

    private readonly Dictionary<string, string> _jobs = [];

    public static ExternalProviderCandidate Candidate(
        string reference, string releaseName, long size, bool withAuthor = true, bool collection = false,
        IReadOnlyList<BookIdentifier>? identifiers = null) =>
        new(reference,
            new ExternalProviderWorkEvidence(
                "The Hobbit", null, withAuthor ? [new BookAuthor("J. R. R. Tolkien", "author")] : [], [], []),
            new ExternalProviderEditionEvidence("en", null, null, identifiers ?? []),
            new ExternalProviderReleaseEvidence(
                releaseName, "epub", size, collection, 1, false, null, null, [], null, ExternalProviderDrmStatus.None));

    public static ExternalProviderCandidate Identifier(string reference, ExternalProviderSearchRequest request, string? releaseName = null, long size = 1_100_000) =>
        Candidate(reference, releaseName ?? $"Tolkien - The Hobbit ({reference}) (epub)", size, identifiers: request.Edition?.Identifiers);

    public static ExternalProviderCandidate Collection(string reference) =>
        Candidate(reference, $"Tolkien - The Hobbit and more ({reference}) (epub)", 2_000_000, collection: true);

    public Task<ExternalProviderManifest> GetManifestAsync(string baseUrl, string? apiKey, CancellationToken cancellationToken) =>
        Task.FromResult(new ExternalProviderManifest(
            ["2"], "2", ManifestInstanceId, "waiting-source", "Waiting Source", "1.0.0",
            new ProviderCapabilities(["ebook"], ["search", "acquire"], Features), null, null, null));

    public Task<ExternalProviderHealth> GetHealthAsync(string baseUrl, string? apiKey, CancellationToken cancellationToken) =>
        Task.FromResult(Health());

    public async Task<IReadOnlyList<ExternalProviderCandidate>> SearchAsync(
        string baseUrl, string? apiKey, ExternalProviderSearchRequest request, CancellationToken cancellationToken)
    {
        if (request.MediaType != RequestMediaType.Ebook)
        {
            return [];
        }

        lock (_gate)
        {
            SearchCount++;
            Searches.Add(request);
            SearchLog.Add((baseUrl, request.Fallback));
        }

        if (BeforeSearch is { } before)
        {
            await before(baseUrl, request, cancellationToken);
        }

        return ScriptFor is { } byAddress ? byAddress(baseUrl, request) : Script(request);
    }

    public Task<ExternalProviderArtifact> AcquireAsync(
        string baseUrl, string? apiKey, string candidateReference, RequestMediaType mediaType, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ExternalProviderAcquireSubmission> SubmitAcquireAsync(
        string baseUrl, string? apiKey, ExternalAcquireRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            SubmittedCandidates.Add(request.CandidateReference);
            SubmittedKeys.Add(idempotencyKey);
            SubmittedWithWithdrawalOptIn[idempotencyKey] = request.AcquireWithdrawal;
            Submissions.Add(request);
            if (ClosedKeys.Contains(idempotencyKey))
            {
                // A key the source closed during recovery can never create a job, however late the request arrives.
                LateSubmissionsRefused.Add(idempotencyKey);
                return Task.FromException<ExternalProviderAcquireSubmission>(
                    new ExternalProviderSubmissionConflictException("The key was closed by recovery."));
            }

            if (SubmitFailure is not null)
            {
                return Task.FromException<ExternalProviderAcquireSubmission>(SubmitFailure);
            }

            if (SubmitOverride is { } answer)
            {
                return Task.FromResult(answer(request, idempotencyKey));
            }

            // A key already accepted returns the same job, never a second one.
            if (!_jobsByKey.TryGetValue(idempotencyKey, out var jobId))
            {
                jobId = $"waiting-job-{_jobs.Count + 1}";
                _jobsByKey[idempotencyKey] = jobId;
                _jobs[jobId] = request.CandidateReference;
            }

            return Task.FromResult(ExternalProviderAcquireSubmission.Accepted(
                jobId, SubmitState, phase: null, pollAfterSeconds: 0));
        }
    }

    /// <summary>Every submission as it was sent, in order, with the options it announced.</summary>
    public List<ExternalAcquireRequest> Submissions { get; } = [];

    /// <summary>Whether the latest submission under each key announced <c>acquire-withdrawal</c>.</summary>
    public Dictionary<string, bool> SubmittedWithWithdrawalOptIn { get; } = [];

    /// <summary>Every key the application asked the source to withdraw, in order.</summary>
    public List<string> WithdrawalRequests { get; } = [];

    /// <summary>Keys the source closed on withdrawal: nothing submitted with one afterwards creates a job.</summary>
    public HashSet<string> ClosedKeys { get; } = [];

    public List<string> LateSubmissionsRefused { get; } = [];

    /// <summary>When set, what withdrawal answers instead of the behavior below.</summary>
    public Func<string, ExternalProviderAcquireWithdrawal>? WithdrawalOverride { get; set; }

    public Func<CancellationToken, Task>? BeforeWithdrawalResponse { get; set; }

    /// <summary>When set, withdrawal fails as an unreachable, timed-out or unreadable source does.</summary>
    public Exception? WithdrawalFailure { get; set; }

    /// <summary>How many jobs the source has ever created.</summary>
    public int JobCount
    {
        get { lock (_gate) { return _jobs.Count; } }
    }

    /// <summary>The original request was accepted at the source but its response never reached the application.</summary>
    public string AcceptOriginal(string idempotencyKey, string candidateReference)
    {
        lock (_gate)
        {
            var jobId = $"waiting-job-{_jobs.Count + 1}";
            _jobsByKey[idempotencyKey] = jobId;
            _jobs[jobId] = candidateReference;
            return jobId;
        }
    }

    public async Task<ExternalProviderAcquireWithdrawal> WithdrawAcquireAsync(
        string baseUrl, string? apiKey, string idempotencyKey, CancellationToken cancellationToken)
    {
        if (BeforeWithdrawalResponse is { } beforeResponse)
        {
            await beforeResponse(cancellationToken);
        }

        lock (_gate)
        {
            WithdrawalRequests.Add(idempotencyKey);
            if (WithdrawalFailure is { } failure)
            {
                throw failure;
            }

            if (WithdrawalOverride is { } answer)
            {
                return answer(idempotencyKey);
            }

            if (_jobsByKey.TryGetValue(idempotencyKey, out var jobId))
            {
                return new ExternalProviderAcquireWithdrawal(jobId);
            }

            // No job: close the key so a late original cannot create one, and say so.
            ClosedKeys.Add(idempotencyKey);
            return new ExternalProviderAcquireWithdrawal(null);
        }
    }

    public Task<ExternalProviderJobStatus> GetAcquireStatusAsync(
        string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken)
    {
        if (StatusFailure is { } failure)
        {
            return Task.FromException<ExternalProviderJobStatus>(failure);
        }

        if (StatusOverride is { } report)
        {
            return Task.FromResult(report(jobId));
        }

        // A source that honors a cancellation reports the job cancelled once asked.
        if (HonorCancel && CancelledJobs.Contains(jobId))
        {
            return Task.FromResult(new ExternalProviderJobStatus(
                jobId, ProviderAcquisitionJobLifecycleState.Cancelled, null, null, null, null, null,
                Authorization: new ProviderAuthorization(ProviderAuthorizationState.Ended)));
        }

        if (KeepJobsRunning)
        {
            return Task.FromResult(new ExternalProviderJobStatus(
                jobId, ProviderAcquisitionJobLifecycleState.Running, null, null, null, null, 0));
        }

        var failing = FailingReferences.Contains(_jobs[jobId]);
        return Task.FromResult(failing
            ? new ExternalProviderJobStatus(
                jobId, ProviderAcquisitionJobLifecycleState.Failed, null, null, null,
                new ProviderJobError("TRANSFER_FAILED", "The source could not deliver this copy.", false, null, null), null)
            : new ExternalProviderJobStatus(
                jobId, ProviderAcquisitionJobLifecycleState.Completed, null, null, null, null, null));
    }

    public Task<IReadOnlyList<ExternalProviderOutput>> ListOutputsAsync(
        string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ExternalProviderOutput>>(
            [new ExternalProviderOutput("primary", ProviderOutputKind.File, "primary", "the-hobbit.epub", "application/epub+zip", null, null, null, null, null)]);

    public Task<ExternalProviderArtifact> GetOutputAsync(
        string baseUrl, string? apiKey, string jobId, string outputId, CancellationToken cancellationToken) =>
        Task.FromResult(new ExternalProviderArtifact(new MemoryStream(Output()), "the-hobbit.epub"));

    /// <summary>Every job the application asked the source to cancel, in order (a repeat is a repeat request).</summary>
    public List<string> CancelRequests { get; } = [];

    /// <summary>The jobs a cancellation was asked for; with <see cref="HonorCancel"/> they then report cancelled.</summary>
    public HashSet<string> CancelledJobs { get; } = [];

    /// <summary>When true, a job that was asked to cancel reports itself cancelled.</summary>
    public bool HonorCancel { get; set; }

    /// <summary>When set, a cancellation request fails as an unreachable or timed-out source does.</summary>
    public Exception? CancelFailure { get; set; }

    /// <summary>When set, reading a job's status fails as an unreachable or timed-out source does.</summary>
    public Exception? StatusFailure { get; set; }

    public Task CancelAcquireAsync(string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            CancelRequests.Add(jobId);
            if (CancelFailure is { } failure)
            {
                return Task.FromException(failure);
            }

            CancelledJobs.Add(jobId);
        }

        return Task.CompletedTask;
    }

    /// <summary>Jobs the application asked the source to delete (release at the source).</summary>
    public List<string> DeletedJobs { get; } = [];

    public Task DeleteAcquireAsync(string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            DeletedJobs.Add(jobId);
        }

        return Task.CompletedTask;
    }
}

internal sealed class WaitingHarness : IAsyncDisposable
{
    private WaitingHarness(FamilyLibrarianAppFactory factory, HttpClient admin, WaitingRecheckClient client, WebTestFixture fixture)
    {
        Factory = factory;
        Admin = admin;
        Client = client;
        Fixture = fixture;
    }

    public FamilyLibrarianAppFactory Factory { get; }

    public HttpClient Admin { get; }

    public WaitingRecheckClient Client { get; }

    public WebTestFixture Fixture { get; }

    public static async Task<WaitingHarness> CreateAsync(WebTestFixture fixture, int attemptLimit = 3, Action<IServiceCollection>? configure = null)
    {
        var client = new WaitingRecheckClient();
        var factory = new FamilyLibrarianAppFactory(
            fixture.ConnectionString,
            services =>
            {
                services.RemoveAll<IExternalProviderClient>();
                services.AddSingleton<IExternalProviderClient>(client);
                configure?.Invoke(services);
            });
        var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await admin.PostAsJsonAsync(
            "/api/auth/login",
            new FamilyLibrarian.Contracts.Authentication.LoginRequest
            {
                Email = FamilyLibrarianAppFactory.AdminEmail,
                Password = FamilyLibrarianAppFactory.AdminPassword
            });
        Assert.AreEqual(System.Net.HttpStatusCode.NoContent, login.StatusCode);
        admin.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(admin));

        var created = await admin.PostAsJsonAsync(
            "/api/v1/admin/external-providers/",
            new CreateExternalProviderRequest("waiting-source", "Waiting Source", "http://fake-waiting.test"));
        var provider = await created.Content.ReadFromJsonAsync<ExternalProviderResponse>();
        Assert.IsNotNull(provider);
        (await admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/enabled", new SetExternalProviderEnabledRequest(true)))
            .EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync(
            $"/api/v1/admin/external-providers/{provider.Id}/recheck-schedule", new SetExternalProviderRecheckScheduleRequest("Daily")))
            .EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync(
            $"/api/v1/admin/external-providers/{provider.Id}/automatic-attempt-limit",
            new SetExternalProviderAutomaticAttemptLimitRequest(attemptLimit))).EnsureSuccessStatusCode();
        return new WaitingHarness(factory, admin, client, fixture);
    }

    /// <summary>
    /// Registers another source, switched on. A restricted one is also allowed supervised searches and left off the
    /// ordinary schedule, so it is only ever asked for restricted copies.
    /// </summary>
    public async Task<ExternalProviderResponse> AddSourceAsync(
        string providerId, string baseUrl, bool restricted, string schedule = "Daily", int attemptLimit = 3)
    {
        var created = await Admin.PostAsJsonAsync(
            "/api/v1/admin/external-providers/", new CreateExternalProviderRequest(providerId, providerId, baseUrl));
        var provider = (await created.Content.ReadFromJsonAsync<ExternalProviderResponse>())!;
        (await Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/enabled", new SetExternalProviderEnabledRequest(true)))
            .EnsureSuccessStatusCode();
        (await Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/recheck-schedule",
            new SetExternalProviderRecheckScheduleRequest(restricted ? "Manual" : schedule))).EnsureSuccessStatusCode();
        (await Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/automatic-attempt-limit",
            new SetExternalProviderAutomaticAttemptLimitRequest(attemptLimit))).EnsureSuccessStatusCode();
        if (restricted)
        {
            await SupervisedSetup.DeclareAsync(this, provider.Id);
            (await Admin.PutAsJsonAsync($"/api/v1/admin/external-providers/{provider.Id}/fallback-search",
                new SetExternalProviderFallbackSearchRequest(true, 60))).EnsureSuccessStatusCode();
        }

        return provider;
    }

    public async Task<BookRequestResponse> RequestHobbitAsync(bool copyOfWork = false)
    {
        var resolve = await Admin.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);
        var workId = copyOfWork ? await Fixture.CopyWorkForTestAsync(work.Id) : work.Id;
        var request = await (await Admin.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(workId, ["Ebook"], null, false, false)))
            .Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(request);
        return request;
    }

    public async Task RecheckAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ExternalProviderRecheckService>().ProcessDueAsync(CancellationToken.None);
    }

    public async Task PollAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AcquisitionJobPollingService>().ProcessDueAsync(CancellationToken.None);
    }

    /// <summary>Makes every lookup due again, as if its wait had elapsed.</summary>
    public async Task MakeEverythingDueAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(
            "UPDATE acquisition.provider_attempts SET next_eligible_check_at_utc = now() - interval '1 minute'");
    }

    public async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public Task<ProviderAttemptResponse[]> AttemptsAsync(Guid requestId) =>
        Admin.GetFromJsonAsync<ProviderAttemptResponse[]>($"/api/v1/admin/requests/{requestId}/provider-attempts")!;

    public async ValueTask DisposeAsync()
    {
        Admin.Dispose();
        await Factory.DisposeAsync();
    }
}

/// <summary>A review keeps being rechecked; a copy needing no answer withdraws it and is fetched.</summary>
[TestClass]
public sealed class ExternalProviderWaitingReviewWithdrawnEndpointTests
{
    [TestMethod]
    [DataRow(false, DisplayName = "a review only a librarian could act on")]
    [DataRow(true, DisplayName = "a question put to the requester")]
    public async Task AReviewIsRecheckedAndWithdrawnWhenAnAutomaticCopyAppears(bool asked)
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var collection = WaitingRecheckClient.Collection("coll-1");
        // Naming the requested book among the contents makes it a question; otherwise it is a librarian's review.
        if (asked) collection = collection with { Work = collection.Work with { Title = "The Hobbit / Another Novel" } };
        harness.Client.Script = _ => [collection];
        var request = await harness.RequestHobbitAsync();

        await harness.RecheckAsync();
        var afterReview = await harness.ReadAsync(async database => (
            (await database.BookRequests.SingleAsync(item => item.Id == request.Id)).Status,
            await database.RequestReviewCandidates.CountAsync(item => item.RequestId == request.Id)));
        Assert.AreEqual(RequestStatus.NeedsReview, afterReview.Status);
        Assert.AreEqual(1, afterReview.Item2);
        Assert.AreEqual(asked ? 1 : 0, await harness.ReadAsync(database => database.NotificationEvents.CountAsync(item =>
            item.Category == "request.acquisition_question" || item.Category == "request.preference_ambiguity")),
            "The requester is only told about something they can answer.");
        var reviewAttempt = (await harness.AttemptsAsync(request.Id)).Single();
        Assert.AreEqual("CandidatesFound", reviewAttempt.Outcome);
        Assert.IsNotNull(reviewAttempt.NextEligibleCheckAtUtc, "A request waiting on a person keeps being rechecked.");

        if (!asked)
        {
            var candidateId = await harness.ReadAsync(database => database.RequestReviewCandidates
                .Where(item => item.RequestId == request.Id).Select(item => item.Id).SingleAsync());
            foreach (var choice in new Guid?[] { candidateId, null })
            {
                var refused = await harness.Admin.PostAsJsonAsync(
                    $"/api/v1/requests/{request.Id}/needs-review/resolve", new ResolveNeedsReviewRequest(choice));
                Assert.AreEqual(System.Net.HttpStatusCode.Conflict, refused.StatusCode,
                    "A source's copy that was never put to the requester is not theirs to accept or dismiss.");
            }
            Assert.IsEmpty(harness.Client.SubmittedCandidates);
        }

        // The wait elapses and the source now has a copy that needs no answer.
        harness.Client.Script = search => [WaitingRecheckClient.Identifier("ident-1", search)];
        await harness.MakeEverythingDueAsync();
        await harness.RecheckAsync();

        var after = await harness.ReadAsync(async database => (
            (await database.BookRequests.SingleAsync(item => item.Id == request.Id)).Status,
            await database.RequestReviewCandidates.CountAsync(item => item.RequestId == request.Id),
            await database.NotificationEvents.CountAsync(item => item.Category == "request.review_withdrawn")));
        Assert.AreNotEqual(RequestStatus.NeedsReview, after.Status);
        Assert.AreEqual(0, after.Item2, "The stored review is withdrawn.");
        Assert.AreEqual(asked ? 1 : 0, after.Item3, "Only somebody who was asked is told no answer is needed.");
        CollectionAssert.AreEqual(new List<string> { "ident-1" }, harness.Client.SubmittedCandidates);

        // Written after the status change, so the next pass does not search again at once.
        var searches = harness.Client.SearchCount;
        await harness.RecheckAsync();
        Assert.AreEqual(searches, harness.Client.SearchCount);
    }
}

/// <summary>Finding only the same weak candidates again changes nothing the person can see.</summary>
[TestClass]
public sealed class ExternalProviderWaitingReviewUnchangedEndpointTests
{
    [TestMethod]
    public async Task TheSameWeakCandidatesLeaveTheReviewAndTheNotificationsAlone()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.Script = _ => [WaitingRecheckClient.Collection("coll-1")];
        var request = await harness.RequestHobbitAsync();
        await harness.RecheckAsync();
        var before = await harness.ReadAsync(async database => (
            await database.RequestReviewCandidates.AsNoTracking().Where(item => item.RequestId == request.Id).Select(item => item.Id).ToListAsync(),
            await database.NotificationEvents.CountAsync()));

        await harness.MakeEverythingDueAsync();
        await harness.RecheckAsync();

        var after = await harness.ReadAsync(async database => (
            await database.RequestReviewCandidates.AsNoTracking().Where(item => item.RequestId == request.Id).Select(item => item.Id).ToListAsync(),
            await database.NotificationEvents.CountAsync(),
            (await database.BookRequests.SingleAsync(item => item.Id == request.Id)).Status));
        CollectionAssert.AreEqual(before.Item1, after.Item1);
        Assert.AreEqual(before.Item2, after.Item2, "No new notification.");
        Assert.AreEqual(RequestStatus.NeedsReview, after.Item3);
        var attempts = await harness.AttemptsAsync(request.Id);
        Assert.HasCount(2, attempts, "The second look is recorded.");
        Assert.IsTrue(attempts.All(attempt => attempt.NextEligibleCheckAtUtc is not null));
    }
}

/// <summary>The batch of 20 no longer starves the requests after the 20 oldest.</summary>
[TestClass]
public sealed class ExternalProviderRecheckBatchFairnessEndpointTests
{
    [TestMethod]
    public async Task RequestsBeyondTheTwentyOldestAreSearchedWhenTheOldestAreNotDue()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var requests = new List<BookRequestResponse>();
        for (var index = 0; index < 25; index++)
        {
            requests.Add(await harness.RequestHobbitAsync(copyOfWork: true));
        }

        // The 20 oldest were looked at a moment ago and are not due for another day.
        await harness.ReadAsync(async database =>
        {
            foreach (var request in requests.Take(20))
            {
                database.ProviderAttempts.Add(new ProviderAttempt(
                    request.Id, request.Formats.Single().FormatId, "waiting-source", ProviderAttemptOutcome.NoMatch, "Nothing yet.",
                    DateTimeOffset.UtcNow.AddSeconds(30), DateTimeOffset.UtcNow.AddDays(1)));
            }

            await database.SaveChangesAsync();
            return 0;
        });

        await harness.RecheckAsync();

        Assert.IsGreaterThan(0, harness.Client.SearchCount, "The newest requests are searched in the first pass.");
        var searched = await harness.ReadAsync(database => database.ProviderAttempts.AsNoTracking()
            .Where(attempt => attempt.Summary != "Nothing yet.").Select(attempt => attempt.RequestId).Distinct().ToListAsync());
        CollectionAssert.AreEquivalent(requests.Skip(20).Select(request => request.Id).ToList(), searched);
    }
}

/// <summary>A request that must be handled by a person is never searched.</summary>
[TestClass]
public sealed class ExternalProviderManualFulfillmentNeverRecheckedEndpointTests
{
    [TestMethod]
    public async Task ARequestNeedingASpecificVersionIsNeverSearched()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.Script = search => [WaitingRecheckClient.Identifier("ident-1", search)];
        var request = await harness.RequestHobbitAsync();
        await harness.ReadAsync(async database =>
        {
            var tracked = await database.BookRequests.Include(item => item.Formats).Include(item => item.StatusHistory)
                .Include(item => item.Participants).SingleAsync(item => item.Id == request.Id);
            tracked.RequireVersionReview("Language", "Needs the German edition.", Guid.NewGuid(), DateTimeOffset.UtcNow);
            await database.SaveChangesAsync();
            return 0;
        });

        await harness.RecheckAsync();

        Assert.AreEqual(0, harness.Client.SearchCount);
        Assert.IsEmpty(await harness.AttemptsAsync(request.Id));
    }
}

/// <summary>
/// After the attempt budget is spent a recheck may still try a new, strong candidate once, capped at the attempt limit and one
/// per cycle; anything weaker, anything already failed or re-posted, and anything past the cap only waits.
/// </summary>
[TestClass]
public sealed class ExternalProviderExtraAttemptAfterSpentBudgetEndpointTests
{
    private const string FailedName = "Tolkien - The Hobbit (first) (epub)";

    private static async Task<(WaitingHarness Harness, BookRequestResponse Request)> SpendTheBudgetAsync(WebTestFixture fixture)
    {
        var harness = await WaitingHarness.CreateAsync(fixture, attemptLimit: 1);
        harness.Client.FailingReferences.Add("first");
        harness.Client.Script = search => [WaitingRecheckClient.Identifier("first", search, FailedName, 1_100_000)];
        var request = await harness.RequestHobbitAsync();
        await harness.RecheckAsync();
        await harness.PollAsync();

        var status = await harness.ReadAsync(async database => (await database.BookRequests.SingleAsync(item => item.Id == request.Id)).Status);
        Assert.AreEqual(RequestStatus.NeedsReview, status, "One failed copy spends a budget of one.");
        return (harness, request);
    }

    [TestMethod]
    public async Task ANewStrongCandidateIsDownloadedOnceWithTheReviewOpen()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var (harness, request) = await SpendTheBudgetAsync(fixture);
        await using var _ = harness;
        harness.Client.Script = search =>
        [
            WaitingRecheckClient.Identifier("first", search, FailedName, 1_100_000),
            WaitingRecheckClient.Identifier("second", search, "Tolkien - The Hobbit (second) (epub)", 1_300_000)
        ];

        await harness.MakeEverythingDueAsync();
        await harness.RecheckAsync();
        await harness.PollAsync();

        CollectionAssert.AreEqual(new List<string> { "first", "second" }, harness.Client.SubmittedCandidates);
        var attempts = await harness.AttemptsAsync(request.Id);
        Assert.IsTrue(attempts.Any(attempt => attempt.Summary.StartsWith("Found a stronger new copy after the attempt limit", StringComparison.Ordinal)));
        var state = await harness.ReadAsync(async database => (
            (await database.BookRequests.SingleAsync(item => item.Id == request.Id)).Status,
            await database.MediaAssets.CountAsync(asset => asset.StorageState == MediaAssetStorageState.Trusted)));
        Assert.AreEqual(1, state.Item2, "The new copy passed its checks and is trusted.");
    }

    [TestMethod]
    public async Task ANewCandidateThatFailsIsDeclinedTheReviewStaysAndTheCapStopsFurtherAttempts()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var (harness, request) = await SpendTheBudgetAsync(fixture);
        await using var _ = harness;
        harness.Client.FailingReferences.Add("second");
        harness.Client.Script = search =>
        [
            WaitingRecheckClient.Identifier("first", search, FailedName, 1_100_000),
            WaitingRecheckClient.Identifier("second", search, "Tolkien - The Hobbit (second) (epub)", 1_300_000)
        ];
        var notificationsBefore = await harness.ReadAsync(database => database.NotificationEvents.CountAsync());

        await harness.MakeEverythingDueAsync();
        await harness.RecheckAsync();
        await harness.PollAsync();

        var after = await harness.ReadAsync(async database => (
            (await database.BookRequests.SingleAsync(item => item.Id == request.Id)).Status,
            await database.DeclinedRequestCandidates.Where(item => item.RequestId == request.Id).Select(item => item.ProviderResultId).ToListAsync(),
            await database.NotificationEvents.CountAsync()));
        Assert.AreEqual(RequestStatus.NeedsReview, after.Item1);
        CollectionAssert.AreEquivalent(new List<string> { "first", "second" }, after.Item2);
        Assert.AreEqual(notificationsBefore, after.Item3, "No second review notification.");

        // A third strong candidate is past the cap (one extra for a limit of one): it is only recorded, never fetched; and
        // the declined one is never tried again.
        harness.Client.Script = search =>
        [
            WaitingRecheckClient.Identifier("second", search, "Tolkien - The Hobbit (second) (epub)", 1_300_000),
            WaitingRecheckClient.Identifier("third", search, "Tolkien - The Hobbit (third) (epub)", 1_500_000)
        ];
        await harness.MakeEverythingDueAsync();
        await harness.RecheckAsync();
        await harness.PollAsync();
        CollectionAssert.AreEqual(new List<string> { "first", "second" }, harness.Client.SubmittedCandidates);
    }

    [TestMethod]
    public async Task ARepostOfTheFailedReleaseIsNotDownloaded()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var (harness, _) = await SpendTheBudgetAsync(fixture);
        await using var _h = harness;
        harness.Client.Script = search =>
        [
            WaitingRecheckClient.Identifier("first", search, FailedName, 1_100_000),
            WaitingRecheckClient.Identifier("twin", search, "Tolkien.The.Hobbit.(first).(epub)", 1_100_000)
        ];

        await harness.MakeEverythingDueAsync();
        await harness.RecheckAsync();

        CollectionAssert.AreEqual(new List<string> { "first" }, harness.Client.SubmittedCandidates);
    }

    [TestMethod]
    public async Task ACloseCallIsNeverGivenAnExtraAttemptAndTheReviewIsUnchanged()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var (harness, request) = await SpendTheBudgetAsync(fixture);
        await using var _ = harness;
        // An exact title with no author evidence is not a strong candidate.
        harness.Client.Script = _ =>
            [WaitingRecheckClient.Candidate("close", "The Hobbit (close) (epub)", 900_000, withAuthor: false)];

        await harness.MakeEverythingDueAsync();
        await harness.RecheckAsync();

        CollectionAssert.AreEqual(new List<string> { "first" }, harness.Client.SubmittedCandidates);
        var status = await harness.ReadAsync(async database => (await database.BookRequests.SingleAsync(item => item.Id == request.Id)).Status);
        Assert.AreEqual(RequestStatus.NeedsReview, status);
    }
}
