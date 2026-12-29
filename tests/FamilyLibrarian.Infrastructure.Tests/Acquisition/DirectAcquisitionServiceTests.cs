using System.Text;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Application.Security;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Infrastructure.Tests.Acquisition;

[TestClass]
public sealed class DirectAcquisitionServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task AnUnknownRequestIsRejected()
    {
        var context = new TestContext();

        var result = await context.Service.AcquireAsync(
            Guid.NewGuid(), Guid.NewGuid(), "gutendex", "1234", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task AnUnknownProviderIsRejected()
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "not-a-real-provider", "1234", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task AStaleProviderResultIdIsRejected()
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        context.Provider.Matches = false;

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, context.StagingStore.WriteCount);
    }

    [TestMethod]
    public async Task ASuccessfulFetchStagesAJobWithTheProviderIdAndCandidateMetadata()
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.Success, result.Outcome);
        var job = context.Repository.Jobs.Single();
        Assert.AreEqual("gutendex", job.ProviderId);
        var candidate = job.Candidates.Single();
        Assert.AreEqual("The Hobbit", candidate.Title);
        Assert.AreEqual("J. R. R. Tolkien", candidate.Author);
    }

    [TestMethod]
    public async Task ABuiltInProviderFetchIsExplicitlyAttestedAsBefore()
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.Success, result.Outcome);
        Assert.IsTrue(context.Repository.Assets.Single().IdentityPreConfirmed,
            "Built-in source attestation is now passed explicitly; the observable result is unchanged.");
    }

    [TestMethod]
    public async Task AnExternalProviderBroadTitleAuthorMatchRequiresConfirmationBeforeFetching()
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates =
        [
            ExternalProviderCandidate.FromSimple("ref-1", "The Hobbit: A Novel", "J. R. R. Tolkien", "epub", 500_000)
        ];

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.LowConfidenceMatchConfirmationRequired, result.Outcome);
        Assert.AreEqual(0, context.StagingStore.WriteCount);

        var confirmed = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None, confirmLowConfidenceMatch: true);

        // Protocol v2: the external-provider path now submits a durable job
        // rather than blocking on the fetch — see DirectAcquisitionService.
        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, confirmed.Outcome);
        Assert.AreEqual(1, context.ProviderAcquisitionJobs.Jobs.Count);
    }

    [TestMethod]
    public async Task AnExternalProviderStrictTitleAuthorMatchProceedsWithoutConfirmation()
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates =
        [
            new ExternalProviderCandidate(
                "ref-1",
                new ExternalProviderWorkEvidence(
                    "The Hobbit", null, [new BookAuthor("J. R. R. Tolkien", "author")], [], []),
                Release: new ExternalProviderReleaseEvidence(
                    "The-Hobbit.epub", "epub", 500_000, false, 1, false, null, null, [], null,
                    ExternalProviderDrmStatus.None))
        ];

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, result.Outcome);
        Assert.AreEqual(1, context.ProviderAcquisitionJobs.Jobs.Count);
    }

    [TestMethod]
    public async Task UnknownDrmRequiresTheInternalDownloadTimeValidationPath()
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates =
        [
            ExternalProviderCandidate.FromSimple("ref-1", "The Hobbit", "J. R. R. Tolkien", "epub", 500_000)
        ];

        var ordinary = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None);
        Assert.AreEqual(ManualImportOutcome.ReleaseConfirmationRequired, ordinary.Outcome);

        var scheduled = await context.Service.AcquireAsync(
            request.Id,
            format.Id,
            "custom-source",
            "ref-1",
            CancellationToken.None,
            allowDownloadTimeDrmValidation: true);
        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, scheduled.Outcome);
        Assert.AreEqual(1, context.ProviderAcquisitionJobs.Jobs.Count);
    }

    [TestMethod]
    public async Task AnExternalProviderIsbnCorroboratedMatchProceedsWithoutConfirmation()
    {
        var context = new TestContext();
        context.WorkLookup.Isbn13s = ["9780618260300"];
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates =
        [
            CandidateWithIsbn("ref-1", "The Hobbit", "J. R. R. Tolkien", "9780618260300")
        ];

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, result.Outcome);
        Assert.AreEqual(1, context.ProviderAcquisitionJobs.Jobs.Count);
        Assert.AreEqual("ref-1", context.ProviderAcquisitionJobs.Jobs[0].CandidateReference);
    }

    [TestMethod]
    public async Task AnIsbnCorroboratedMatchThatIsACollectionStillRequiresConfirmation()
    {
        var context = new TestContext();
        context.WorkLookup.Isbn13s = ["9780618260300"];
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates =
        [
            new ExternalProviderCandidate(
                "ref-1",
                new ExternalProviderWorkEvidence(
                    "The Hobbit", null, [new BookAuthor("J. R. R. Tolkien", "author")], [], []),
                new ExternalProviderEditionEvidence(
                    "en", null, null, [new BookIdentifier("isbn13", "9780618260300")]),
                Release: new ExternalProviderReleaseEvidence(
                    "The-Middle-Earth-Omnibus", "epub", 500_000, IsCollection: true, PartCount: 4,
                    IsSample: false, IsAbridged: null, IsUnabridged: null, QualityTags: [], AgeDays: null))
        ];

        // A verified identifier match alone is not enough -- the release
        // itself is a collection, so this must still require confirmation,
        // never proceed straight to AcquisitionInProgress.
        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.ReleaseConfirmationRequired, result.Outcome);
        Assert.AreEqual(0, context.ProviderAcquisitionJobs.Jobs.Count);

        var confirmed = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None, confirmLowConfidenceMatch: true);

        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, confirmed.Outcome);
    }

    [TestMethod]
    public async Task AnExternalProviderPlausibleButWrongTitleIsNeverFetchedWithoutConfirmation()
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates =
        [
            ExternalProviderCandidate.FromSimple("ref-1", "Dim Sum of Fears", "Some Other Author", "epub", 500_000)
        ];

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.LowConfidenceMatchConfirmationRequired, result.Outcome);
        Assert.AreEqual(0, context.StagingStore.WriteCount);
    }

    [TestMethod]
    public async Task ADuplicateChecksumIsDetectedThroughTheSharedStagingPath()
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        context.Repository.ExistingChecksums.Add((format.Id, context.StagingStore.NextSha256));

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.DuplicateDetected, result.Outcome);
        Assert.AreEqual(0, context.Repository.Assets.Count);
        Assert.AreEqual(1, context.StagingStore.DeleteCount);
    }

    private static readonly string[] SetMembers = ["part-1", "part-2"];

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RacingAutomaticAndManualSubmissionsReuseOneExternalJob(bool automaticFirst)
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates =
            [CandidateWithIsbn("ref-1", "The Hobbit", "J. R. R. Tolkien", "9780618260300")];
        context.WorkLookup.Isbn13s = ["9780618260300"];

        var results = await Task.WhenAll(
            context.Service.AcquireAsync(request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
                isAutomaticAcquisition: automaticFirst),
            context.Service.AcquireAsync(request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
                isAutomaticAcquisition: !automaticFirst));

        Assert.IsTrue(results.All(result => result.Outcome == ManualImportOutcome.AcquisitionInProgress));
        Assert.AreEqual(1, context.ProviderAcquisitionJobs.Jobs.Count, "One request must not create duplicate provider jobs.");
        Assert.AreEqual(1, context.ExternalProviderClient.SubmitCount);
        Assert.AreEqual(results[0].ProviderAcquisitionJobId, results[1].ProviderAcquisitionJobId);
    }

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Queued, ManualImportOutcome.Invalid, 1)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Running, ManualImportOutcome.Invalid, 1)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Waiting, ManualImportOutcome.AcquisitionInProgress, 2)]
    public async Task ACompetingCandidateWaitsForDownloadsButNotForHumanInteraction(
        ProviderAcquisitionJobLifecycleState state, ManualImportOutcome expected, int submissions)
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates =
        [
            CandidateWithIsbn("ref-1", "The Hobbit", "J. R. R. Tolkien", "9780618260300"),
            CandidateWithIsbn("ref-2", "The Hobbit", "J. R. R. Tolkien", "9780618260300")
        ];
        context.WorkLookup.Isbn13s = ["9780618260300"];

        await context.Service.AcquireAsync(request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
            confirmLowConfidenceMatch: true);
        context.ProviderAcquisitionJobs.Jobs.Single().RecordSubmission("fake-job-1", state, Now.AddSeconds(2), Now);
        var result = await context.Service.AcquireAsync(request.Id, format.Id, "custom-source", "ref-2", CancellationToken.None,
            confirmLowConfidenceMatch: true);

        Assert.AreEqual(expected, result.Outcome);
        Assert.AreEqual(submissions, context.ExternalProviderClient.SubmitCount);
    }

    [TestMethod]
    public async Task AReceivedArtifactPreventsALateCompetingSubmission()
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates =
            [CandidateWithIsbn("ref-1", "The Hobbit", "J. R. R. Tolkien", "9780618260300")];
        context.WorkLookup.Isbn13s = ["9780618260300"];
        context.RequestRepository.HasArtifact = true;

        var result = await context.Service.AcquireAsync(request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, context.ExternalProviderClient.SubmitCount);
    }

    [TestMethod]
    public async Task AFailedJobDoesNotPreventARetry()
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates =
            [CandidateWithIsbn("ref-1", "The Hobbit", "J. R. R. Tolkien", "9780618260300")];
        context.WorkLookup.Isbn13s = ["9780618260300"];
        await context.Service.AcquireAsync(request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
            confirmLowConfidenceMatch: true);
        context.ProviderAcquisitionJobs.Jobs.Single().RecordFailure("FAILED", "No output", false, null, null, Now);

        var retry = await context.Service.AcquireAsync(request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
            confirmLowConfidenceMatch: true);

        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, retry.Outcome);
        Assert.AreEqual(2, context.ExternalProviderClient.SubmitCount);
    }

    [TestMethod]
    public async Task DistinctMembersOfTheSameSetProceedButTheSameMemberIsNotSubmittedTwice()
    {
        var (context, request, format) = AudiobookSetContext(
            PartCandidate("part-1", 1, 2), PartCandidate("part-2", 2, 2));
        var setId = Guid.NewGuid();
        var first = await context.Service.AcquireAsync(request.Id, format.Id, "custom-source", "part-1", CancellationToken.None,
            isAutomaticAcquisition: true, partSet: new AudiobookPartSetMember(setId, 1, 2, SetMembers));
        var second = await context.Service.AcquireAsync(request.Id, format.Id, "custom-source", "part-2", CancellationToken.None,
            isAutomaticAcquisition: true, partSet: new AudiobookPartSetMember(setId, 2, 2, SetMembers));
        var repeated = await context.Service.AcquireAsync(request.Id, format.Id, "custom-source", "part-1", CancellationToken.None,
            isAutomaticAcquisition: true, partSet: new AudiobookPartSetMember(setId, 1, 2, SetMembers));

        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, second.Outcome);
        Assert.AreEqual(first.ProviderAcquisitionJobId, repeated.ProviderAcquisitionJobId);
        Assert.AreEqual(2, context.ProviderAcquisitionJobs.Jobs.Count);
        Assert.AreEqual(2, context.ExternalProviderClient.SubmitCount);
    }

    private static ExternalProviderCandidate PartCandidate(string reference, int number, int total) =>
        new(
            reference,
            new ExternalProviderWorkEvidence(
                "The Hobbit", null, [new BookAuthor("J. R. R. Tolkien", "author")], [], []),
            Release: new ExternalProviderReleaseEvidence(
                $"The.Hobbit.{number}.of.{total}", "m4b", 500_000, false, 1, false, null, null, [], null,
                ExternalProviderDrmStatus.None));

    private static (TestContext Context, BookRequest Request, RequestFormat Format) AudiobookSetContext(
        params ExternalProviderCandidate[] candidates)
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Audiobook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates = candidates;
        return (context, request, format);
    }

    [TestMethod]
    public async Task AFragmentOnItsOwnStillNeedsReleaseConfirmation()
    {
        var (context, request, format) = AudiobookSetContext(
            PartCandidate("part-1", 1, 2), PartCandidate("part-2", 2, 2));

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "part-1", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.ReleaseConfirmationRequired, result.Outcome);
        Assert.AreEqual(0, context.ProviderAcquisitionJobs.Jobs.Count);
    }

    [TestMethod]
    public async Task AMemberOfACompleteSetIsSubmittedAsAJobOfThatSet()
    {
        var (context, request, format) = AudiobookSetContext(
            PartCandidate("part-1", 1, 2), PartCandidate("part-2", 2, 2));
        var setId = Guid.NewGuid();

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "part-2", CancellationToken.None,
            isAutomaticAcquisition: true, partSet: new AudiobookPartSetMember(setId, 2, 2, SetMembers));

        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, result.Outcome);
        var job = context.ProviderAcquisitionJobs.Jobs.Single();
        Assert.AreEqual(setId, job.PartSetId);
        Assert.AreEqual(2, job.PartNumber);
        Assert.AreEqual(2, job.PartTotal);
        Assert.IsTrue(job.IsAutomaticAcquisition);
        // A part is matched on its release name alone, so the downloaded
        // file's own tags must still prove which book it is.
        Assert.IsFalse(job.IdentityPreConfirmed);
    }

    [TestMethod]
    public async Task ASetThatNoLongerHasEveryPartIsRefusedBeforeAnyJobExists()
    {
        var (context, request, format) = AudiobookSetContext(PartCandidate("part-1", 1, 2));

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "part-1", CancellationToken.None,
            isAutomaticAcquisition: true, partSet: new AudiobookPartSetMember(Guid.NewGuid(), 1, 2, SetMembers));

        Assert.AreEqual(ManualImportOutcome.Invalid, result.Outcome);
        StringAssert.Contains(result.Error, "complete set");
        Assert.AreEqual(0, context.ProviderAcquisitionJobs.Jobs.Count);
    }

    [TestMethod]
    public async Task AClaimedMemberListThatDiffersFromTheProvidersAnswerIsRefused()
    {
        var (context, request, format) = AudiobookSetContext(
            PartCandidate("part-1", 1, 2), PartCandidate("part-2", 2, 2));

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "part-1", CancellationToken.None,
            isAutomaticAcquisition: true,
            partSet: new AudiobookPartSetMember(Guid.NewGuid(), 1, 2, ["part-1", "someone-elses-part"]));

        Assert.AreEqual(ManualImportOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, context.ProviderAcquisitionJobs.Jobs.Count);
    }

    [TestMethod]
    public async Task APartClaimingTheWrongPositionIsRefused()
    {
        var (context, request, format) = AudiobookSetContext(
            PartCandidate("part-1", 1, 2), PartCandidate("part-2", 2, 2));

        // part-2 presented as part 1 would let a file be published in the wrong order.
        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "part-2", CancellationToken.None,
            isAutomaticAcquisition: true, partSet: new AudiobookPartSetMember(Guid.NewGuid(), 1, 2, SetMembers));

        Assert.AreEqual(ManualImportOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, context.ProviderAcquisitionJobs.Jobs.Count);
    }
    // -- approval holds (docs/04 §8c) ---------------------------------------

    [TestMethod]
    [DataRow("custom-source", "ref-2", DisplayName = "external source")]
    [DataRow("gutendex", "1234", DisplayName = "built-in source")]
    public async Task AnApprovedJobDefersEveryAutomaticDownloadOfItsFormat(string providerId, string resultId)
    {
        var (context, request, format) = await WaitingApprovalContextAsync();
        context.ProviderAcquisitionJobs.Jobs.Single()
            .RecordFormatHold(ProviderJobFormatHold.Approved, Now.AddHours(1), Now);

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, providerId, resultId, CancellationToken.None,
            confirmLowConfidenceMatch: true, isAutomaticAcquisition: true);

        Assert.AreEqual(ManualImportOutcome.Deferred, result.Outcome);
        Assert.AreEqual(1, context.ExternalProviderClient.SubmitCount);
        Assert.AreEqual(0, context.StagingStore.WriteCount);
    }

    [TestMethod]
    public async Task ARequesterConfirmationIsDeferredToo()
    {
        var (context, request, format) = await WaitingApprovalContextAsync();
        context.ProviderAcquisitionJobs.Jobs.Single()
            .RecordFormatHold(ProviderJobFormatHold.Unconfirmed, null, Now);

        // Not flagged automatic and not the administrator: an answer to a product question looks like this.
        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None, confirmLowConfidenceMatch: true);

        Assert.AreEqual(ManualImportOutcome.Deferred, result.Outcome);
    }

    [TestMethod]
    public async Task ALapsedApprovalDefersNothing()
    {
        var (context, request, format) = await WaitingApprovalContextAsync();
        context.ProviderAcquisitionJobs.Jobs.Single()
            .RecordFormatHold(ProviderJobFormatHold.Approved, Now.AddSeconds(-1), Now.AddHours(-1));

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None);

        Assert.AreEqual(ManualImportOutcome.Success, result.Outcome);
    }

    [TestMethod]
    public async Task AnAdministratorIsAskedBeforeStartingBesideAnApprovalAndMayThenProceed()
    {
        var (context, request, format) = await WaitingApprovalContextAsync();
        context.ExternalProviderClient.Status = ReportedStatus(ProviderAuthorizationState.Active);
        context.ProviderAcquisitionJobs.Jobs.Single()
            .RecordFormatHold(ProviderJobFormatHold.Approved, Now.AddHours(1), Now);

        var asked = await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None, administratorInitiated: true);

        Assert.AreEqual(ManualImportOutcome.CompetingDownloadAcknowledgementRequired, asked.Outcome);
        Assert.AreEqual(0, context.StagingStore.WriteCount);

        var proceeded = await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None,
            administratorInitiated: true, acknowledgeCompetingDownload: true);

        Assert.AreEqual(ManualImportOutcome.Success, proceeded.Outcome);
        Assert.AreEqual(1, context.Audit.Entries.Count(entry =>
            entry.Action == AuditActions.ProviderApprovalHoldOverridden));
    }

    [TestMethod]
    public async Task AWithdrawalRecordedDuringCandidateSearchBlocksAnAcknowledgedCompetingCopy()
    {
        var (context, request, format) = await WaitingApprovalContextAsync(supportsApproval: true);
        var heldJob = context.ProviderAcquisitionJobs.Jobs.Single();
        heldJob.RecordFormatHold(ProviderJobFormatHold.Approved, Now.AddHours(1), Now);
        context.ExternalProviderClient.Status = ReportedStatus(ProviderAuthorizationState.Active);
        context.ExternalProviderClient.OnSearch = () =>
            heldJob.RequestWithdrawal(ProviderJobWithdrawalReason.AdministratorCancelled, Now);

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-2", CancellationToken.None,
            confirmLowConfidenceMatch: true, administratorInitiated: true, acknowledgeCompetingDownload: true);

        Assert.AreEqual(ManualImportOutcome.Deferred, result.Outcome);
        Assert.AreEqual(1, context.ExternalProviderClient.SubmitCount);
        Assert.IsFalse(context.Audit.Entries.Any(entry => entry.Action == AuditActions.ProviderApprovalHoldOverridden));
    }

    [TestMethod]
    public async Task AnAcknowledgementCountsOnlyWhenAnAdministratorStartedTheDownload()
    {
        var (context, request, format) = await WaitingApprovalContextAsync();
        context.ProviderAcquisitionJobs.Jobs.Single()
            .RecordFormatHold(ProviderJobFormatHold.Approved, Now.AddHours(1), Now);

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None,
            isAutomaticAcquisition: true, acknowledgeCompetingDownload: true);

        Assert.AreEqual(ManualImportOutcome.Deferred, result.Outcome);
    }

    [TestMethod]
    public async Task AskingAgainForTheApprovedCopyReturnsItsOwnJob()
    {
        var (context, request, format) = await WaitingApprovalContextAsync();
        var job = context.ProviderAcquisitionJobs.Jobs.Single();
        job.RecordFormatHold(ProviderJobFormatHold.Approved, Now.AddHours(1), Now);

        var again = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None, confirmLowConfidenceMatch: true);

        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, again.Outcome);
        Assert.AreEqual(job.Id, again.ProviderAcquisitionJobId);
        Assert.AreEqual(1, context.ExternalProviderClient.SubmitCount);
    }

    [TestMethod]
    public async Task AnApprovalRecordedWhileTheSourceIsBeingSearchedStillStopsTheSubmission()
    {
        var (context, request, format) = await WaitingApprovalContextAsync();
        context.ExternalProviderClient.OnSearch = () => context.ProviderAcquisitionJobs.Jobs.Single()
            .RecordFormatHold(ProviderJobFormatHold.Approved, Now.AddHours(1), Now);

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-2", CancellationToken.None,
            confirmLowConfidenceMatch: true, isAutomaticAcquisition: true);

        Assert.AreEqual(ManualImportOutcome.Deferred, result.Outcome);
        Assert.AreEqual(1, context.ExternalProviderClient.SubmitCount);
    }

    [TestMethod]
    public async Task AnApprovalGivenAtTheProviderIsSeenBeforeACompetingDownloadStarts()
    {
        var (context, request, format) = await WaitingApprovalContextAsync(supportsApproval: true);
        context.ExternalProviderClient.Status = ReportedStatus(ProviderAuthorizationState.Active);

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None, isAutomaticAcquisition: true);

        Assert.AreEqual(ManualImportOutcome.Deferred, result.Outcome);
        Assert.AreEqual(1, context.ExternalProviderClient.StatusCalls);
        // Reading only: the poller is the one writer of what the provider reports.
        Assert.AreEqual(ProviderJobFormatHold.None, context.ProviderAcquisitionJobs.Jobs.Single().FormatHold);
    }

    [TestMethod]
    public async Task AJobStillAwaitingApprovalDoesNotStopNormalAcquisition()
    {
        var (context, request, format) = await WaitingApprovalContextAsync(supportsApproval: true);
        context.ExternalProviderClient.Status = ReportedStatus(ProviderAuthorizationState.None);

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None, isAutomaticAcquisition: true);

        Assert.AreEqual(ManualImportOutcome.Success, result.Outcome);
    }

    [TestMethod]
    public async Task AnUnreachableProviderDoesNotStopNormalAcquisition()
    {
        var (context, request, format) = await WaitingApprovalContextAsync(supportsApproval: true);
        context.ExternalProviderClient.StatusFailure = new HttpRequestException("unreachable");

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None, isAutomaticAcquisition: true);

        Assert.AreEqual(ManualImportOutcome.Success, result.Outcome);
        Assert.AreEqual(1, context.ExternalProviderClient.StatusCalls);
    }

    [TestMethod]
    public async Task AProviderWithoutApprovalControlIsNotAskedAboutItsWaitingJobs()
    {
        var (context, request, format) = await WaitingApprovalContextAsync(supportsApproval: false);

        await context.Service.AcquireAsync(
            request.Id, format.Id, "gutendex", "1234", CancellationToken.None, isAutomaticAcquisition: true);

        Assert.AreEqual(0, context.ExternalProviderClient.StatusCalls);
    }

    [TestMethod]
    [DataRow(true, false, DisplayName = "automatic")]
    [DataRow(false, true, DisplayName = "a requester's or reviewer's confirmation")]
    public async Task ACopyRequiringApprovalIsStartedByNothingButAnAdministrator(bool automatic, bool confirmed)
    {
        var (context, request, format) = ApprovalCandidateContext();

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
            confirmLowConfidenceMatch: confirmed, isAutomaticAcquisition: automatic);

        Assert.AreEqual(ManualImportOutcome.Invalid, result.Outcome);
        StringAssert.Contains(result.Error, "administrator");
        Assert.AreEqual(0, context.ExternalProviderClient.SubmitCount);
    }

    [TestMethod]
    public async Task AnAdministratorMayRequestACopyRequiringApproval()
    {
        var (context, request, format) = ApprovalCandidateContext();

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
            confirmLowConfidenceMatch: true, administratorInitiated: true);

        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, result.Outcome);
        Assert.IsFalse(context.ProviderAcquisitionJobs.Jobs.Single().IsAutomaticAcquisition);
    }

    // A source's `availability: blocked` is enforced here, not by a disabled button: whoever asks, however the page was
    // reached, nothing is saved and the provider is never sent an acquisition.
    [TestMethod]
    [DataRow(true, false, false, true, DisplayName = "automatic")]
    [DataRow(false, true, false, true, DisplayName = "a requester's or reviewer's confirmation")]
    [DataRow(false, false, true, true, DisplayName = "an administrator")]
    [DataRow(false, true, true, true, DisplayName = "a confirmed administrator")]
    [DataRow(false, true, true, false, DisplayName = "an administrator, source says no approval is needed")]
    public async Task ABlockedCopyIsRefusedBeforeAnythingIsSentWhoeverAsks(
        bool automatic, bool confirmed, bool administrator, bool requiresApproval)
    {
        var (context, request, format) = CandidateContext(
            new ProviderCandidateAcquisition(requiresApproval, ProviderCandidateAvailability.Blocked, "Excluded by source policy."));

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
            confirmLowConfidenceMatch: confirmed, isAutomaticAcquisition: automatic, administratorInitiated: administrator);

        Assert.AreEqual(ManualImportOutcome.PolicyBlocked, result.Outcome);
        StringAssert.Contains(result.Error, "Excluded by source policy");
        Assert.AreEqual(0, context.ExternalProviderClient.SubmitCount, "the provider must not be asked to acquire it");
        Assert.AreEqual(0, context.ProviderAcquisitionJobs.Jobs.Count, "no job may be saved for it");
    }

    [TestMethod]
    public async Task ABlockedCopyWithNoReasonStillGetsAnExplanation()
    {
        var (context, request, format) = CandidateContext(
            new ProviderCandidateAcquisition(true, ProviderCandidateAvailability.Blocked));

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
            confirmLowConfidenceMatch: true, administratorInitiated: true);

        Assert.AreEqual(ManualImportOutcome.PolicyBlocked, result.Outcome);
        StringAssert.Contains(result.Error, "policy");
        Assert.AreEqual(0, context.ExternalProviderClient.SubmitCount);
    }

    // The same policy refusal, discovered a moment later: the candidate was not blocked when Family Librarian checked it,
    // but the provider's policy changed before POST /acquire. The intent already saved must be settled there and then, or
    // the poller repeats the same refused submission indefinitely.
    [TestMethod]
    public async Task AProviderPolicyRefusalAtSubmitSettlesTheSavedIntentAndIsNotAFailure()
    {
        var (context, request, format) = CandidateContext(
            new ProviderCandidateAcquisition(true, ProviderCandidateAvailability.Conditional));
        context.ExternalProviderClient.SubmitResult = ExternalProviderAcquireSubmission.PolicyBlocked(
            "Excluded by this source's policy: the title ends with a marker it never downloads.");

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
            confirmLowConfidenceMatch: true, administratorInitiated: true);

        Assert.AreEqual(ManualImportOutcome.PolicyBlocked, result.Outcome);
        StringAssert.Contains(result.Error, "Excluded by this source's policy");
        Assert.AreEqual(1, context.ExternalProviderClient.SubmitCount);
        var job = context.ProviderAcquisitionJobs.Jobs.Single();
        Assert.IsNull(job.ProviderJobId, "The provider created no job.");
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.AreEqual("POLICY_BLOCKED", job.ErrorCode);
        Assert.IsNull(job.NextPollAtUtc, "A settled intent is never polled or resubmitted.");
        Assert.IsEmpty(
            await context.ProviderAcquisitionJobs.ListActiveForFormatAsync(format.Id, CancellationToken.None),
            "A settled intent holds nothing.");
    }

    [TestMethod]
    public async Task AProviderPolicyRefusalWithoutAReasonStillExplainsItself()
    {
        var (context, request, format) = CandidateContext(
            new ProviderCandidateAcquisition(true, ProviderCandidateAvailability.Conditional));
        context.ExternalProviderClient.SubmitResult = ExternalProviderAcquireSubmission.PolicyBlocked(null);

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
            confirmLowConfidenceMatch: true, administratorInitiated: true);

        Assert.AreEqual(ManualImportOutcome.PolicyBlocked, result.Outcome);
        StringAssert.Contains(result.Error!.ToLowerInvariant(), "policy");
        Assert.IsEmpty(
            await context.ProviderAcquisitionJobs.ListActiveForFormatAsync(format.Id, CancellationToken.None));
    }

    // A transport failure may have reached the provider. It stays an unconfirmed submission to replay, never a refusal.
    [TestMethod]
    public async Task ATransportFailureAtSubmitIsStillReplayedRatherThanSettled()
    {
        var (context, request, format) = CandidateContext(
            new ProviderCandidateAcquisition(true, ProviderCandidateAvailability.Conditional));
        context.ExternalProviderClient.SubmitFailure = new HttpRequestException("The connection was reset.");

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
            confirmLowConfidenceMatch: true, administratorInitiated: true);

        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, result.Outcome);
        var job = context.ProviderAcquisitionJobs.Jobs.Single();
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Queued, job.LifecycleState);
        Assert.IsNotNull(job.NextPollAtUtc);
        Assert.IsNull(job.ProviderJobId);
    }

    [TestMethod]
    [DataRow(ProviderCandidateAvailability.Available, false)]
    [DataRow(ProviderCandidateAvailability.Unknown, true)]
    [DataRow(ProviderCandidateAvailability.Conditional, true)]
    public async Task ACopyThatIsNotBlockedStillStartsAsBefore(ProviderCandidateAvailability availability, bool requiresApproval)
    {
        var (context, request, format) = CandidateContext(new ProviderCandidateAcquisition(requiresApproval, availability));

        var result = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None,
            confirmLowConfidenceMatch: true, administratorInitiated: true);

        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, result.Outcome);
        Assert.AreEqual(1, context.ExternalProviderClient.SubmitCount);
        Assert.AreEqual(1, context.ProviderAcquisitionJobs.Jobs.Count);
    }

    private static (TestContext Context, BookRequest Request, RequestFormat Format) CandidateContext(
        ProviderCandidateAcquisition acquisition)
    {
        var (context, request, format) = ApprovalCandidateContext();
        context.ExternalProviderClient.Candidates =
        [
            CandidateWithIsbn("ref-1", "The Hobbit", "J. R. R. Tolkien", "9780618260300") with { Acquisition = acquisition }
        ];
        return (context, request, format);
    }

    /// <summary>One job for "ref-1", waiting at the provider, with a second copy and the built-in source on offer.</summary>
    private static async Task<(TestContext Context, BookRequest Request, RequestFormat Format)> WaitingApprovalContextAsync(
        bool supportsApproval = false)
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        if (supportsApproval)
        {
            provider.RecordTestResult(
                true, null, "2", "features:approval-control", null, Now, manifestReached: true,
                healthStatus: "healthy", searchOperationStatus: "available", acquireOperationStatus: "available");
        }

        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates =
        [
            CandidateWithIsbn("ref-1", "The Hobbit", "J. R. R. Tolkien", "9780618260300"),
            CandidateWithIsbn("ref-2", "The Hobbit", "J. R. R. Tolkien", "9780618260300")
        ];
        context.WorkLookup.Isbn13s = ["9780618260300"];

        var first = await context.Service.AcquireAsync(
            request.Id, format.Id, "custom-source", "ref-1", CancellationToken.None, confirmLowConfidenceMatch: true);
        Assert.AreEqual(ManualImportOutcome.AcquisitionInProgress, first.Outcome);
        context.ProviderAcquisitionJobs.Jobs.Single()
            .RecordSubmission("fake-job-1", ProviderAcquisitionJobLifecycleState.Waiting, Now.AddSeconds(60), Now);
        return (context, request, format);
    }

    private static (TestContext Context, BookRequest Request, RequestFormat Format) ApprovalCandidateContext()
    {
        var context = new TestContext();
        var (request, format) = context.SeedRequest(RequestMediaType.Ebook);
        var provider = new ExternalProvider("custom-source", "Custom Source", "https://example.test", Now);
        provider.SetEnabled(true, null, Now);
        context.ExternalProviderStore.Add(provider);
        context.ExternalProviderClient.Candidates =
        [
            CandidateWithIsbn("ref-1", "The Hobbit", "J. R. R. Tolkien", "9780618260300") with
            {
                Acquisition = new ProviderCandidateAcquisition(true, ProviderCandidateAvailability.Conditional)
            }
        ];
        context.WorkLookup.Isbn13s = ["9780618260300"];
        return (context, request, format);
    }

    private static ExternalProviderJobStatus ReportedStatus(ProviderAuthorizationState state) => new(
        "fake-job-1", ProviderAcquisitionJobLifecycleState.Waiting, null, null, null, null, null,
        new ProviderAuthorization(state, ExpiresAtUtc: Now.AddHours(1)));

    private static ExternalProviderCandidate CandidateWithIsbn(
        string providerReference, string title, string author, string isbn13) =>
        new(
            providerReference,
            new ExternalProviderWorkEvidence(
                title, null, [new BookAuthor(author, "author")], [], []),
            new ExternalProviderEditionEvidence(
                "en", null, null, [new BookIdentifier("isbn13", isbn13)]),
            new ExternalProviderReleaseEvidence(
                null, "epub", 500_000, false, 1, false, null, null, [], null,
                ExternalProviderDrmStatus.None));

    private sealed class TestContext
    {
        public TestContext()
        {
            Repository = new FakeAcquisitionRepository();
            RequestRepository = new FakeRequestRepository();
            StagingStore = new FakeStagingStore();
            Audit = new RecordingAuditWriter();
            Provider = new FakeDirectAcquisitionProvider();
            WorkLookup = new FakeWorkLookup();
            ExternalProviderStore = new FakeExternalProviderStore();
            ExternalProviderClient = new FakeExternalProviderClient();
            ProviderAcquisitionJobs = new FakeProviderAcquisitionJobStore();

            var staging = new AcquisitionStagingService(
                Repository,
                StagingStore,
                new AlwaysHealthyBoundaryGuard(),
                new ManualImportPolicy(),
                Audit,
                new FixedClock());

            var checker = new ExternalCandidateAvailabilityChecker(
                ExternalProviderStore,
                ExternalProviderClient,
                                new ExternalProviderMatchVerifier(
                    new BookMatchService(new DeterministicBookMatcher(), new NoOpAmbiguityResolver()),
                    new DeterministicBookMatcher()),
                new NoOpCredentialProtector());

            // No external providers are registered by default — only the
            // DI-registered (Gutendex-style) provider path is under test in
            // the cases above; ExternalProviderStore/ExternalProviderClient
            // are populated per-test below for the external-provider gate
            // cases, and ExternalProviderClientTests/ExternalProviderEndpointTests
            // cover the wire client itself.
            var limits = new Admission.FakeAcquisitionLimitStore();
            Service = new DirectAcquisitionService(
                RequestRepository,
                [Provider],
                ExternalProviderStore,
                ExternalProviderClient,
                ProviderAcquisitionJobs,
                checker,
                                new NoOpCredentialProtector(),
                WorkLookup,
                staging,
                new FixedClock(),
                new ActiveAcquisitionTracker(),
                new FamilyLibrarian.Application.Admission.AcquisitionWorkflowGate(
                    new FamilyLibrarian.Application.Admission.AcquisitionWorkflowSlots(), limits),
                new FamilyLibrarian.Application.Admission.AcquisitionAdmissionService(limits, new FixedClock()),
                Audit);
        }

        public FakeProviderAcquisitionJobStore ProviderAcquisitionJobs { get; }

        public FakeAcquisitionRepository Repository { get; }

        public FakeRequestRepository RequestRepository { get; }

        public FakeStagingStore StagingStore { get; }

        public RecordingAuditWriter Audit { get; }

        public FakeDirectAcquisitionProvider Provider { get; }

        public FakeWorkLookup WorkLookup { get; }

        public FakeExternalProviderStore ExternalProviderStore { get; }

        public FakeExternalProviderClient ExternalProviderClient { get; }

        public DirectAcquisitionService Service { get; }

        public (BookRequest Request, RequestFormat Format) SeedRequest(RequestMediaType mediaType)
        {
            var request = new BookRequest(Guid.NewGuid(), Guid.NewGuid(), [mediaType], null, Now);
            RequestRepository.Requests[request.Id] = request;
            return (request, request.Formats.Single());
        }
    }

    private sealed class FakeRequestRepository : IRequestRepository
    {
        public bool HasArtifact { get; set; }
        public Task<bool> HasAcquiredArtifactAsync(Guid requestFormatId, CancellationToken cancellationToken) =>
            Task.FromResult(HasArtifact);

        public Dictionary<Guid, BookRequest> Requests { get; } = [];

        public Task<bool> WorkExistsAsync(Guid workId, CancellationToken cancellationToken) =>
            Task.FromResult(true);

        public Task<IReadOnlyList<BookRequest>> GetActiveRequestsForWorkAsync(
            Guid userId, Guid workId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<BookRequest?> FindOwnedRequestAsync(
            Guid requestId, Guid userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<BookRequestView>> ListForUserAsync(
            Guid userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<BookRequestView?> FindViewAsync(
            Guid requestId, Guid userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<AdminBookRequestView>> ListForAdminAsync(
            RequestStatus? status, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<BookRequest?> FindRequestForAdminAsync(
            Guid requestId, CancellationToken cancellationToken) =>
            Task.FromResult(Requests.GetValueOrDefault(requestId));

        public Task<AdminBookRequestView?> FindAdminViewAsync(
            Guid requestId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void AddRequest(BookRequest request) => throw new NotSupportedException();

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TResult> InCreateRequestScopeAsync<TResult>(
            Guid userId,
            Guid workId,
            Func<CancellationToken, Task<TResult>> operation,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeAcquisitionRepository : IAcquisitionRepository
    {
        public List<AcquisitionJob> Jobs { get; } = [];

        public List<MediaAsset> Assets { get; } = [];

        public HashSet<(Guid FormatId, string Sha256)> ExistingChecksums { get; } = [];

        public Task<bool> ExistsAssetWithChecksumForFormatAsync(
            Guid requestFormatId, string sha256, CancellationToken cancellationToken) =>
            Task.FromResult(ExistingChecksums.Contains((requestFormatId, sha256)));

        public Task<IReadOnlyList<MediaAssetAdminView>> ListActiveAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MediaAssetAdminView>> ListRecentAsync(
            int maximumCount,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void AddJob(AcquisitionJob job) => Jobs.Add(job);

        public void AddAsset(MediaAsset asset) => Assets.Add(asset);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeStagingStore : IAssetStagingStore
    {
        public int WriteCount { get; private set; }

        public int DeleteCount { get; private set; }

        public string NextSha256 { get; } = new string('a', 64);

        public string NextDetectedMimeType { get; set; } = "application/epub+zip";

        public Task<StagedFile> WriteToQuarantineAsync(
            Stream content, string originalFilename, long maxSizeBytes, CancellationToken cancellationToken)
        {
            WriteCount++;
            return Task.FromResult(new StagedFile(
                $"{Guid.NewGuid():N}{Path.GetExtension(originalFilename)}",
                SizeBytes: 1024,
                NextSha256,
                NextDetectedMimeType));
        }

        public Task<Stream> OpenAsync(
            MediaAssetStorageState zone, string storedFilename, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task MoveAsync(
            MediaAssetStorageState fromZone,
            MediaAssetStorageState toZone,
            string storedFilename,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task DeleteAsync(
            MediaAssetStorageState zone,
            string storedFilename,
            CancellationToken cancellationToken)
        {
            Assert.AreEqual(MediaAssetStorageState.Quarantine, zone);
            DeleteCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class AlwaysHealthyBoundaryGuard : IAcquisitionBoundaryGuard
    {
        public Task<bool> CanAcceptNewArtifactAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class FakeProviderAcquisitionJobStore : IProviderAcquisitionJobStore
    {
        public Task<bool> ReloadAsync(ProviderAcquisitionJob job, CancellationToken cancellationToken) =>
            Task.FromResult(Jobs.Contains(job));

        public async Task<IReadOnlyList<ProviderAcquisitionJob>> ListActiveForFormatAsync(
            Guid requestFormatId, CancellationToken cancellationToken)
        {
            var snapshot = Jobs.Where(job => job.RequestFormatId == requestFormatId &&
                job.LifecycleState is ProviderAcquisitionJobLifecycleState.Queued or
                    ProviderAcquisitionJobLifecycleState.Running or ProviderAcquisitionJobLifecycleState.Waiting).ToArray();
            // A real database read yields. Preserve that interleaving so removing
            // the reservation lock reproduces two callers observing an empty queue.
            await Task.Yield();
            return snapshot;
        }

        public List<ProviderAcquisitionJob> Jobs { get; } = [];

        public Task<ProviderAcquisitionJob?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Jobs.FirstOrDefault(job => job.Id == id));

        public Task<ProviderAcquisitionJob?> FindByIdempotencyKeyAsync(
            Guid externalProviderId, string idempotencyKey, CancellationToken cancellationToken) =>
            Task.FromResult(Jobs.FirstOrDefault(
                job => job.ExternalProviderId == externalProviderId && job.IdempotencyKey == idempotencyKey));

        public Task<IReadOnlyList<ProviderAcquisitionJob>> ListDueForPollAsync(
            DateTimeOffset asOfUtc, int maximumCount, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderAcquisitionJob>>(
                Jobs.Where(job => job.NextPollAtUtc is not null && job.NextPollAtUtc <= asOfUtc).ToArray());

        public Task<IReadOnlyList<ProviderAcquisitionJob>> ListWaitingForInteractionAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderAcquisitionJob>>(
                Jobs.Where(job => job.LifecycleState == ProviderAcquisitionJobLifecycleState.Waiting &&
                    job.InteractionType is not null).ToArray());

        public Task<bool> HasLeftWaitingSinceAsync(
            Guid externalProviderId, DateTimeOffset sinceUtc, CancellationToken cancellationToken) =>
            Task.FromResult(Jobs.Any(job => job.ExternalProviderId == externalProviderId &&
                job.LeftWaitingAtUtc is not null && job.LeftWaitingAtUtc >= sinceUtc));

        public Task<IReadOnlyList<ProviderAcquisitionJob>> ListByPartSetAsync(
            Guid partSetId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderAcquisitionJob>>(
                Jobs.Where(job => job.PartSetId == partSetId).OrderBy(job => job.PartNumber).ToArray());

        public void Add(ProviderAcquisitionJob job) => Jobs.Add(job);

        public Task<bool> TrySettleWithdrawalWithoutReceiptAsync(
            ProviderAcquisitionJob job, uint providerVersion, string evidence, DateTimeOffset atUtc, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecordingAuditWriter : IAuditWriter
    {
        public List<(string Action, string SubjectType, string? SubjectId, object? Detail)> Entries { get; } = [];

        public Task WriteAsync(
            string action, string subjectType, string? subjectId, object? detail, CancellationToken cancellationToken)
        {
            Entries.Add((action, subjectType, subjectId, detail));
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class FakeDirectAcquisitionProvider : IDirectAcquisitionProvider
    {
        public bool Matches { get; set; } = true;

        public string Id => "gutendex";

        public Task<IReadOnlyList<FulfillmentOption>> FindDirectAcquisitionsAsync(
            Guid workId, RequestMediaType mediaType, CancellationToken cancellationToken)
        {
            if (!Matches)
            {
                return Task.FromResult<IReadOnlyList<FulfillmentOption>>([]);
            }

            IReadOnlyList<FulfillmentOption> options =
            [
                new FulfillmentOption(
                    ProviderId: Id,
                    ProviderResultId: "1234",
                    WorkId: workId,
                    EditionId: null,
                    MediaType: mediaType,
                    OptionKind: OptionKind.DirectAcquisition,
                    AcquisitionMethod: AcquisitionMethod.DirectDownload,
                    Format: "epub",
                    Language: null,
                    Quality: null,
                    Availability: null,
                    Cost: 0m,
                    Currency: null,
                    LicenseOrUsageStatus: "Public domain",
                    DrmStatus: null,
                    ExternalActionUri: null,
                    ProviderData: "https://example.test/book.epub")
            ];
            return Task.FromResult(options);
        }

        public Task<IReadOnlyList<FulfillmentOption>> FindDirectAcquisitionsAsync(
            BookIdentity identity, RequestMediaType mediaType, CancellationToken cancellationToken) =>
            FindDirectAcquisitionsAsync(Guid.Empty, mediaType, cancellationToken);

        public Task<IReadOnlyList<DirectAcquisitionFile>> FetchAsync(
            FulfillmentOption fulfillmentOption, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DirectAcquisitionFile>>(
            [
                new DirectAcquisitionFile(new MemoryStream(Encoding.UTF8.GetBytes("epub bytes")), "book.epub")
            ]);
    }

    private sealed class FakeWorkLookup : IWorkLookup
    {
        public IReadOnlyList<string> Isbn13s { get; set; } = [];

        public Task<WorkSummary?> FindAsync(Guid workId, CancellationToken cancellationToken) =>
            Task.FromResult<WorkSummary?>(new WorkSummary(workId, "The Hobbit", "J. R. R. Tolkien", Isbn13s));
    }

    private sealed class FakeExternalProviderStore : IExternalProviderStore
    {
        public List<ExternalProvider> Providers { get; } = [];

        public Task<IReadOnlyList<ExternalProvider>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExternalProvider>>(Providers);

        public Task<IReadOnlyList<ExternalProvider>> ListEnabledAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExternalProvider>>(Providers.Where(provider => provider.IsEnabled).ToArray());

        public Task<ExternalProvider?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Providers.FirstOrDefault(provider => provider.Id == id));

        public Task<ExternalProvider?> FindByProviderIdAsync(string providerId, CancellationToken cancellationToken) =>
            Task.FromResult(Providers.FirstOrDefault(provider => provider.ProviderId == providerId));

        public void Add(ExternalProvider provider) => Providers.Add(provider);

        public void Remove(ExternalProvider provider) => Providers.Remove(provider);

        public Task<ExternalProviderUsage> GetUsageAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(ExternalProviderUsage.None);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeExternalProviderClient : IExternalProviderClient
    {
        public int SubmitCount { get; private set; }
        public int StatusCalls { get; private set; }
        public ExternalProviderJobStatus? Status { get; set; }
        public Exception? StatusFailure { get; set; }
        public Action? OnSearch { get; set; }
        public IReadOnlyList<ExternalProviderCandidate> Candidates { get; set; } = [];

        /// <summary>What the provider answers the submission with, or null for the ordinary acceptance.</summary>
        public ExternalProviderAcquireSubmission? SubmitResult { get; set; }

        /// <summary>When set, the submission gets no usable answer at all, as when the response is lost.</summary>
        public Exception? SubmitFailure { get; set; }

        /// <summary>Every idempotency key sent, so a replay is visible as the same key.</summary>
        public List<string> SubmittedKeys { get; } = [];

        public Task<ExternalProviderManifest> GetManifestAsync(
            string baseUrl, string? apiKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ExternalProviderHealth> GetHealthAsync(
            string baseUrl, string? apiKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ExternalProviderCandidate>> SearchAsync(
            string baseUrl, string? apiKey, ExternalProviderSearchRequest request,
            CancellationToken cancellationToken)
        {
            OnSearch?.Invoke();
            return Task.FromResult(Candidates);
        }

        public Task<ExternalProviderArtifact> AcquireAsync(
            string baseUrl, string? apiKey, string candidateReference, RequestMediaType mediaType,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ExternalProviderArtifact(new MemoryStream(Encoding.UTF8.GetBytes("epub bytes")), "book.epub"));

        public Task<ExternalProviderAcquireSubmission> SubmitAcquireAsync(
            string baseUrl, string? apiKey, ExternalAcquireRequest request, string idempotencyKey,
            CancellationToken cancellationToken)
        {
            SubmitCount++;
            SubmittedKeys.Add(idempotencyKey);
            if (SubmitFailure is not null)
            {
                return Task.FromException<ExternalProviderAcquireSubmission>(SubmitFailure);
            }

            return Task.FromResult(SubmitResult ?? ExternalProviderAcquireSubmission.Accepted(
                $"fake-job-{SubmitCount}", ProviderAcquisitionJobLifecycleState.Queued, phase: null, pollAfterSeconds: null));
        }

        public Task<ExternalProviderJobStatus> GetAcquireStatusAsync(
            string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken)
        {
            StatusCalls++;
            if (StatusFailure is not null)
            {
                return Task.FromException<ExternalProviderJobStatus>(StatusFailure);
            }

            return Status is { } status ? Task.FromResult(status) : throw new NotSupportedException();
        }

        public Task<IReadOnlyList<ExternalProviderOutput>> ListOutputsAsync(
            string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ExternalProviderArtifact> GetOutputAsync(
            string baseUrl, string? apiKey, string jobId, string outputId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task CancelAcquireAsync(
            string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task DeleteAcquireAsync(
            string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class NoOpCredentialProtector : ICredentialProtector
    {
        public int FormatVersion => 1;

        public string Protect(string providerId, string plaintext) => plaintext;

        public string? Unprotect(string providerId, string protectedValue, int formatVersion) => protectedValue;
    }
}
