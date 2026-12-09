using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// 77-06 / FL-77-03: when nothing needs a requested format any more, Family Librarian's claim on the provider job is
/// withdrawn durably, retried until the provider answers, and never recalls or hides an add that was already sent. On real
/// PostgreSQL, through the real background passes. An approval stays active until Family Librarian withdraws it:
/// nothing here is a lease, a heartbeat or an expiry.
/// </summary>
[TestClass]
public sealed class ProviderJobWithdrawalEndpointTests
{
    private static readonly string[] Ebook = ["Ebook"];

    private sealed record Seeded(Guid RequestId, Guid EbookFormatId, Guid? AudiobookFormatId);

    // ---- a source with downloads on record is switched off, not deleted --------------------------------------------------------

    [TestMethod]
    public async Task ASourceWithADownloadOnRecordIsNotRemovedAndTheAdministratorIsToldToSwitchItOff()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook");
        var provider = await harness.ReadAsync(database => database.ExternalProviders.AsNoTracking().SingleAsync());

        var removed = await harness.Admin.DeleteAsync($"/api/v1/admin/external-providers/{provider.Id}");

        Assert.AreEqual(HttpStatusCode.BadRequest, removed.StatusCode, "A refusal the page can show, not a server error.");
        var problem = await removed.Content.ReadAsStringAsync();
        StringAssert.Contains(problem, "cannot be removed");
        StringAssert.Contains(problem, "Switch it off");
        Assert.AreEqual(1, await harness.ReadAsync(database => database.ExternalProviders.CountAsync()));
        Assert.AreEqual(1, await harness.ReadAsync(database => database.ProviderAcquisitionJobs.CountAsync()));
        Assert.AreEqual(
            HttpStatusCode.OK,
            (await harness.Admin.PutAsJsonAsync(
                $"/api/v1/admin/external-providers/{provider.Id}/enabled", new SetExternalProviderEnabledRequest(false))).StatusCode,
            "Switching it off is the way out.");
    }

    // ---- who needs the format ------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task TheLastParticipantLeavingWithdrawsTheFormatsJobAndTheProviderConfirmsIt()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.HonorCancel = true;
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook");

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
        Assert.AreEqual(ProviderJobWithdrawalReason.RequestClosed, job.WithdrawalReason);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.AreEqual(ProviderAcquisitionJob.WithdrawnErrorCode, job.ErrorCode);
        Assert.AreEqual(ProviderJobFormatHold.None, job.FormatHold);
        Assert.IsNull(job.NextPollAtUtc);
        Assert.IsNotNull(job.WithdrawalRequestedAtUtc);
        Assert.IsNotNull(job.WithdrawalSettledAtUtc);
        CollectionAssert.AreEqual(new List<string> { "job-ebook" }, harness.Client.CancelRequests);
        Assert.AreEqual(1, await AuditCountAsync(harness, AuditActions.ProviderJobWithdrawalRecorded));
        Assert.AreEqual(1, await AuditCountAsync(harness, AuditActions.ProviderJobWithdrawalSettled));
    }

    [TestMethod]
    public async Task OneOfSeveralParticipantsLeavingWithdrawsNothingAndTheLastOneDoes()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.HonorCancel = true;
        using var reader = await ReaderAsync(harness);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await JoinAsync(reader, harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook");

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var stillWanted = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.None, stillWanted.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Running, stillWanted.LifecycleState);
        Assert.IsEmpty(harness.Client.CancelRequests);

        await CancelRequestAsync(reader, seeded.RequestId);
        await WorkAsync(harness);

        var withdrawn = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, withdrawn.WithdrawalState);
        CollectionAssert.AreEqual(new List<string> { "job-ebook" }, harness.Client.CancelRequests);
    }

    [TestMethod]
    public async Task AFormatNoParticipantWantsIsWithdrawnWhileTheOtherFormatStillWantedIsNot()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.HonorCancel = true;
        using var reader = await ReaderAsync(harness);

        // The librarian asked for both formats; the reader joins for the audiobook only. When the librarian leaves, the
        // ebook has no one left who wants it, and the audiobook still does. The request itself stays open.
        var seeded = await SeedRequestAsync(harness, ["Ebook", "Audiobook"]);
        await JoinAsync(reader, harness, ["Audiobook"]);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook");
        await SeedJobAsync(harness, seeded.RequestId, seeded.AudiobookFormatId!.Value, "job-audio");

        await LeaveRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        Assert.AreEqual(RequestStatus.PendingAcquisition, await RequestStatusAsync(harness, seeded.RequestId));
        var ebook = await JobAsync(harness, "job-ebook");
        var audiobook = await JobAsync(harness, "job-audio");
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, ebook.WithdrawalState);
        Assert.AreEqual(ProviderJobWithdrawalReason.NoRemainingDemand, ebook.WithdrawalReason);
        Assert.AreEqual(ProviderJobWithdrawalState.None, audiobook.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Running, audiobook.LifecycleState);
        CollectionAssert.AreEqual(new List<string> { "job-ebook" }, harness.Client.CancelRequests);
    }

    [TestMethod]
    public async Task AnotherSourceFulfillingTheFormatWithdrawsTheRivalButNotTheJobThatDelivered()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.HonorCancel = true;
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-rival");

        await using (var scope = harness.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<FulfilledFormatDownloadCancellation>()
                .CancelRemainingAsync(seeded.EbookFormatId, [], CancellationToken.None);
        }

        // Recorded at once and durably, but not ended: nothing is cancelled until the source says so.
        var recorded = await JobAsync(harness, "job-rival");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, recorded.WithdrawalState);
        Assert.AreEqual(ProviderJobWithdrawalReason.FormatFulfilled, recorded.WithdrawalReason);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Running, recorded.LifecycleState);

        await WorkAsync(harness);

        var settled = await JobAsync(harness, "job-rival");
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, settled.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, settled.LifecycleState);
    }

    [TestMethod]
    public async Task ARequestMarkedNotAvailableWithdrawsItsJobsToo()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.HonorCancel = true;
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook");

        var version = await RequestVersionAsync(harness, seeded.RequestId);
        var response = await harness.Admin.PostAsJsonAsync(
            $"/api/v1/admin/requests/{seeded.RequestId}/transitions",
            new ChangeBookRequestStatusRequest("NotAvailable", "Not obtainable.", version));
        response.EnsureSuccessStatusCode();
        await WorkAsync(harness);

        var job = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
        Assert.AreEqual(ProviderJobWithdrawalReason.RequestClosed, job.WithdrawalReason);
    }

    // ---- provider offline, timeout, restart --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task AnUnreachableProviderLeavesTheWithdrawalPendingAndItIsRetriedWithoutLosingAnything()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.HonorCancel = true;
        harness.Client.CancelFailure = new HttpRequestException("connection refused");
        harness.Client.StatusFailure = new HttpRequestException("connection refused");
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook", FormatHoldApproved);

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var pending = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, pending.WithdrawalState);
        Assert.AreEqual(1, pending.WithdrawalAttempts);
        Assert.IsNotNull(pending.WithdrawalEvidence);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Waiting, pending.LifecycleState, "Not ended on a request alone.");
        Assert.AreEqual(ProviderJobFormatHold.Approved, pending.FormatHold, "Nothing is released because a cancel was asked.");
        Assert.IsGreaterThan(DateTimeOffset.UtcNow, pending.NextPollAtUtc!.Value, "It is retried later, not dropped.");

        // A timeout, as HttpClient reports it, is the same.
        harness.Client.StatusFailure = new TaskCanceledException("timed out");
        await MakeDueAsync(harness);
        await harness.PollAsync();
        var again = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, again.WithdrawalState);
        Assert.AreEqual(2, again.WithdrawalAttempts);
        Assert.IsGreaterThan(pending.NextPollAtUtc!.Value, again.NextPollAtUtc!.Value, "Retries back off.");

        // The provider returns: the same withdrawal completes.
        harness.Client.CancelFailure = null;
        harness.Client.StatusFailure = null;
        await MakeDueAsync(harness);
        await harness.PollAsync();
        var settled = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, settled.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, settled.LifecycleState);
    }

    [TestMethod]
    public async Task AnApplicationRestartBetweenRecordingAndConfirmingLosesNothing()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var client = new WaitingRecheckClient { HonorCancel = true };
        var first = await WaitingHarness.CreateAsync(fixture);
        Guid requestId;
        try
        {
            first.Client.HonorCancel = true;
            first.Client.CancelFailure = new HttpRequestException("down");
            first.Client.StatusFailure = new HttpRequestException("down");
            var seeded = await SeedRequestAsync(first, Ebook);
            requestId = seeded.RequestId;
            await SeedJobAsync(first, seeded.RequestId, seeded.EbookFormatId, "job-ebook");
            await CancelRequestAsync(first.Admin, seeded.RequestId);
            await WorkAsync(first);
            Assert.AreEqual(ProviderJobWithdrawalState.Pending, (await JobAsync(first, "job-ebook")).WithdrawalState);
        }
        finally
        {
            await first.DisposeAsync();
        }

        // A new host over the same database, as after a Compose restart, with the provider reachable again.
        await using var second = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IExternalProviderClient>();
            services.AddSingleton<IExternalProviderClient>(client);
        });
        await using (var scope = second.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await database.Database.ExecuteSqlRawAsync(
                "UPDATE acquisition.provider_acquisition_jobs SET next_poll_at_utc = now() - interval '1 second'");
            await scope.ServiceProvider.GetRequiredService<AcquisitionJobPollingService>().ProcessDueAsync(CancellationToken.None);
        }

        await using var verify = second.Services.CreateAsyncScope();
        var job = await verify.ServiceProvider.GetRequiredService<AppDbContext>().ProviderAcquisitionJobs.AsNoTracking()
            .SingleAsync(item => item.RequestId == requestId);
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
        CollectionAssert.AreEqual(new List<string> { "job-ebook" }, client.CancelRequests);
    }

    // ---- a lost response is recovered, never replayed, once nothing needs the copy -----------------------------------------------

    [TestMethod]
    public async Task WhileDemandRemainsALostResponseIsStillReplayedWithTheSameKey()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true, optIn: true, instanceId: SourceInstance);
        await MakeDueAsync(harness);

        await harness.PollAsync();

        var job = await UnsubmittedJobAsync(harness);
        Assert.IsNotNull(job.ProviderJobId, "Ordinary replay is unchanged: the key is replayed and the job found.");
        Assert.AreEqual(1, harness.Client.SubmittedKeys.Distinct().Count());
        Assert.IsEmpty(harness.Client.WithdrawalRequests);
        Assert.IsTrue(harness.Client.SubmittedWithWithdrawalOptIn[job.IdempotencyKey], "The replay repeats the saved opt-in.");
        Assert.AreEqual(ProviderJobWithdrawalState.None, job.WithdrawalState);
    }

    [TestMethod]
    public async Task WithdrawalAfterTheOriginalRequestNeverArrivedClosesTheKeyAndCreatesNoJob()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true, optIn: true, instanceId: SourceInstance);

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.IsEmpty(harness.Client.SubmittedKeys, "The create-capable request is never replayed for a copy nobody needs.");
        CollectionAssert.AreEqual(new List<string> { job.IdempotencyKey }, harness.Client.WithdrawalRequests);
        Assert.AreEqual(0, harness.Client.JobCount);

        // The original request, delayed in the network, finally arrives: the closed key refuses it and no job exists.
        await Assert.ThrowsAsync<ExternalProviderSubmissionConflictException>(() => harness.Client.SubmitAcquireAsync(
            "http://fake-waiting.test", null,
            new ExternalAcquireRequest(Guid.NewGuid(), "candidate-unused", null, "token", RequestMediaType.Ebook),
            job.IdempotencyKey, CancellationToken.None));
        Assert.AreEqual(0, harness.Client.JobCount, "A late original cannot create work.");
        Assert.IsFalse(await IsHeldAsync(harness, seeded.EbookFormatId));
    }

    [TestMethod]
    public async Task WhenTheOriginalWasAcceptedRecoveryFindsThatSameJobAndWithdrawsIt()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness);
        harness.Client.HonorCancel = true;
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true, optIn: true, instanceId: SourceInstance);
        var key = (await UnsubmittedJobAsync(harness)).IdempotencyKey;
        var providerJobId = harness.Client.AcceptOriginal(key, "candidate-unused");

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(providerJobId, job.ProviderJobId);
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
        CollectionAssert.AreEqual(new List<string> { providerJobId }, harness.Client.CancelRequests);
        Assert.IsEmpty(harness.Client.SubmittedKeys);
        Assert.AreEqual(1, harness.Client.JobCount, "No second job was ever created.");
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task ARecoveredReceiptWaitsForStatusAndCanSettleAnOrdinaryCancellationAfterRestart(
        bool outageBeforeReceipt, bool legacyPrecaution)
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused",
            hold: legacyPrecaution ? FormatHoldUnconfirmed : FormatHoldNone,
            unsubmitted: true, optIn: true, instanceId: SourceInstance);
        var key = (await UnsubmittedJobAsync(harness)).IdempotencyKey;
        var providerJobId = harness.Client.AcceptOriginal(key, "candidate-unused");
        await CancelRequestAsync(harness.Admin, seeded.RequestId);

        if (outageBeforeReceipt)
        {
            harness.Client.WithdrawalFailure = new HttpRequestException("temporarily unavailable");
            await WorkAsync(harness);
            Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
            harness.Client.WithdrawalFailure = null;
            await MakeDueAsync(harness);
        }

        harness.Client.StatusFailure = new HttpRequestException("Job unavailable", null, HttpStatusCode.NotFound);
        await WorkAsync(harness);
        var pending = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(providerJobId, pending.ProviderJobId);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, pending.WithdrawalState);
        Assert.AreEqual(ProviderJobFormatHold.None, pending.FormatHold);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
        StringAssert.Contains(pending.WithdrawalEvidence, "404");

        await using var restarted = Restart(harness);
        await MakeDueAsync(harness);
        await PollAsync(restarted);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, (await UnsubmittedJobAsync(harness)).WithdrawalState);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));

        harness.Client.StatusFailure = null;
        harness.Client.StatusOverride = jobId => Report(jobId, ProviderAcquisitionJobLifecycleState.Cancelled, null);
        await MakeDueAsync(harness);
        await PollAsync(restarted);
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, (await UnsubmittedJobAsync(harness)).WithdrawalState);
        Assert.IsFalse(await IsHeldAsync(harness, seeded.EbookFormatId));
        Assert.IsEmpty(harness.Client.SubmittedKeys);
    }

    [TestMethod]
    public async Task ARecoveredCancelledJobThatStillReportsUncertainKeepsItsHoldThroughARestartUntilTheSourceSettles()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true, optIn: true, instanceId: SourceInstance);
        var key = (await UnsubmittedJobAsync(harness)).IdempotencyKey;
        var providerJobId = harness.Client.AcceptOriginal(key, "candidate-unused");
        // The withdrawal names the job, which reports cancelled, but its own authorization still cannot rule out the add.
        harness.Client.StatusOverride = jobId => Report(
            jobId, ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Uncertain);

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var waiting = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, waiting.WithdrawalState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Failed, waiting.LifecycleState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, waiting.LifecycleState);
        Assert.IsNotNull(waiting.NextPollAtUtc, "Never pending on a job nothing will poll again.");
        Assert.AreEqual(providerJobId, waiting.ProviderJobId);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
        Assert.AreEqual(0, await harness.ReadAsync(database => database.ProviderAttempts.CountAsync(
            attempt => attempt.RequestId == seeded.RequestId)), "No failed attempt is recorded for a withdrawn copy.");

        // A restart loses nothing: a new host still holds the format and still has the intent.
        await using var restarted = Restart(harness);
        await PollAsync(restarted);
        await using (var scope = restarted.Services.CreateAsyncScope())
        {
            Assert.IsTrue(await ProviderFormatHolds.IsHeldAsync(
                scope.ServiceProvider.GetRequiredService<IProviderAcquisitionJobStore>(), seeded.EbookFormatId,
                DateTimeOffset.UtcNow, CancellationToken.None));
        }

        // Later authoritative evidence settles the original intent, and only then is the format released.
        harness.Client.StatusOverride = jobId => Report(
            jobId, ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Ended);
        await MakeDueAsync(harness);
        await PollAsync(restarted);
        var settled = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, settled.WithdrawalState);
        Assert.IsFalse(await IsHeldAsync(harness, seeded.EbookFormatId));
    }

    [TestMethod]
    public async Task ASourceThatCannotRecoverSafelyIsNeverReplayedAndKeepsTheIntentAndHoldUntilItCan()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true);

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);
        await MakeDueAsync(harness);
        await harness.PollAsync();

        var job = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsNull(job.ProviderJobId);
        Assert.IsTrue(job.IsWithdrawalRecoveryPending);
        Assert.IsEmpty(harness.Client.SubmittedKeys, "No create-capable request is ever sent as a fallback.");
        Assert.IsEmpty(harness.Client.WithdrawalRequests);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
        StringAssert.Contains(job.WithdrawalEvidence, "cannot yet withdraw");

        // The administrator sees why it is waiting and that it cannot be recalled.
        var admin = await AdminFormatAsync(harness, seeded.RequestId);
        Assert.AreEqual("WithdrawalPending", admin.Attention!.Code);
        StringAssert.Contains(admin.Attention.AdminText, "cannot recall");

        // Once the source can withdraw safely, a legacy submission still cannot be settled by "no job": nothing was recorded.
        await EnableRecoveryAsync(harness);
        await MakeDueAsync(harness);
        await harness.PollAsync();
        var legacy = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, legacy.WithdrawalState, "A legacy submission is never settled by a 204.");
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
        Assert.IsEmpty(harness.Client.SubmittedKeys);

        // Once the source says what became of the key (it names a job), the same saved intent is reconciled by that job.
        harness.Client.AcceptOriginal(legacy.IdempotencyKey, "candidate-unused");
        harness.Client.HonorCancel = true;
        await MakeDueAsync(harness);
        await harness.PollAsync();
        var settled = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, settled.WithdrawalState);
        Assert.IsEmpty(harness.Client.SubmittedKeys);
        Assert.IsFalse(await IsHeldAsync(harness, seeded.EbookFormatId));
    }

    [TestMethod]
    public async Task AnUnreachableSourceDuringRecoveryKeepsTheIntentAndHoldAndRetries()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness);
        harness.Client.WithdrawalFailure = new HttpRequestException("down");
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true, optIn: true, instanceId: SourceInstance);

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
        Assert.IsGreaterThan(0, job.WithdrawalAttempts);

        harness.Client.WithdrawalFailure = null;
        await MakeDueAsync(harness);
        await harness.PollAsync();
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, (await UnsubmittedJobAsync(harness)).WithdrawalState);
        Assert.IsEmpty(harness.Client.SubmittedKeys);
    }

    // ---- a known uncertain add is only ever settled by evidence about that add -----------------------------------------------------

    [TestMethod]
    public async Task AMissingJobDoesNotSettleAKnownUncertainAddAndTheHoldSurvivesARestart()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook", FormatHoldUnconfirmed);
        harness.Client.StatusFailure = new HttpRequestException("gone", null, HttpStatusCode.NotFound);

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
        StringAssert.Contains(job.WithdrawalEvidence, "404");
        Assert.IsEmpty(harness.Client.SubmittedKeys);

        await using var restarted = Restart(harness);
        await MakeDueAsync(harness);
        await PollAsync(restarted);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId), "The hold survives a restart.");

        // The source can say again, authoritatively: only now is the original intent settled.
        harness.Client.StatusFailure = null;
        harness.Client.StatusOverride = jobId => Report(
            jobId, ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Ended);
        await MakeDueAsync(harness);
        await PollAsync(restarted);
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, (await JobAsync(harness, "job-ebook")).WithdrawalState);
        Assert.IsFalse(await IsHeldAsync(harness, seeded.EbookFormatId));
    }

    [TestMethod]
    public async Task AnEndedJobWithNoAuthorizationDetailDoesNotSettleAKnownUncertainAdd()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook", FormatHoldUnconfirmed);
        harness.Client.StatusOverride = jobId => new ExternalProviderJobStatus(
            jobId, ProviderAcquisitionJobLifecycleState.Cancelled, null, null, null, null, 0);

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
        StringAssert.Contains(job.WithdrawalEvidence, "no authorization");
    }

    [TestMethod]
    public async Task ARemovedSourceDoesNotSettleAKnownUncertainAddAndTheHoldIsKept()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook", FormatHoldUnconfirmed);
        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await harness.PollAsync();

        // The registration goes away (outside the application's own removal rules) while the withdrawal is pending.
        await harness.ReadAsync(async database =>
        {
            await database.Database.ExecuteSqlRawAsync(
                "DO $$ DECLARE r record; BEGIN FOR r IN SELECT conrelid::regclass AS tbl, conname FROM pg_constraint " +
                "WHERE confrelid = 'providers.external_providers'::regclass LOOP " +
                "EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I', r.tbl, r.conname); END LOOP; END $$;");
            await database.Database.ExecuteSqlRawAsync("DELETE FROM providers.external_providers");
            return 0;
        });
        await MakeDueAsync(harness);
        await harness.PollAsync();

        var job = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
        StringAssert.Contains(job.WithdrawalEvidence, "removed");
    }

    [TestMethod]
    public async Task ARecoveredJobThatFinishedIsReconciledAsTheSameJobAndKeptNotRecalled()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true);
        var key = (await UnsubmittedJobAsync(harness)).IdempotencyKey;
        var providerJobId = harness.Client.AcceptOriginal(key, "candidate-unused");
        harness.Client.StatusOverride = jobId => new ExternalProviderJobStatus(
            jobId, ProviderAcquisitionJobLifecycleState.Completed, null, null, null, null, null);

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await harness.PollAsync();
        await harness.PollAsync();

        var job = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(providerJobId, job.ProviderJobId);
        Assert.AreEqual(ProviderJobWithdrawalState.NotRecalled, job.WithdrawalState);
        Assert.AreEqual(1, harness.Client.JobCount);
    }

    // ---- duplicates and concurrency --------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task RecordingTwiceAndProcessingConcurrentlyConfirmsExactlyOnce()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.StatusFailure = new HttpRequestException("down");
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook");
        await CancelRequestAsync(harness.Admin, seeded.RequestId);

        // Two sweeps and a manual record, with the source unreachable so it stays pending: one withdrawal, one audit entry.
        await harness.PollAsync();
        await harness.PollAsync();
        await using (var scope = harness.Factory.Services.CreateAsyncScope())
        {
            var job = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ProviderAcquisitionJobs
                .SingleAsync(item => item.ProviderJobId == "job-ebook");
            Assert.IsFalse(await scope.ServiceProvider.GetRequiredService<ProviderJobWithdrawalService>()
                .RequestAsync(job, ProviderJobWithdrawalReason.RequestClosed, CancellationToken.None));
        }

        Assert.AreEqual(1, await AuditCountAsync(harness, AuditActions.ProviderJobWithdrawalRecorded));
        harness.Client.CancelRequests.Clear();
        harness.Client.StatusFailure = null;
        harness.Client.HonorCancel = true;

        await MakeDueAsync(harness);
        await Task.WhenAll(harness.PollAsync(), harness.PollAsync(), harness.PollAsync());

        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, (await JobAsync(harness, "job-ebook")).WithdrawalState);
        Assert.HasCount(1, harness.Client.CancelRequests, "The provider is asked once; the others find it settled.");
        Assert.AreEqual(1, await AuditCountAsync(harness, AuditActions.ProviderJobWithdrawalSettled));
    }

    [TestMethod]
    public async Task AnAdministratorRetryMakesAPendingWithdrawalDueAtOnceAndNothingElse()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.HonorCancel = true;
        harness.Client.StatusFailure = new HttpRequestException("down");
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook");
        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);
        var pending = await JobAsync(harness, "job-ebook");
        Assert.IsGreaterThan(DateTimeOffset.UtcNow, pending.NextPollAtUtc!.Value);

        var retry = await harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{seeded.RequestId}/formats/{seeded.EbookFormatId}/withdrawal/retry", content: null);
        Assert.AreEqual(HttpStatusCode.NoContent, retry.StatusCode);
        var due = await JobAsync(harness, "job-ebook");
        Assert.IsLessThanOrEqualTo(DateTimeOffset.UtcNow, due.NextPollAtUtc!.Value);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, due.WithdrawalState, "A retry decides nothing by itself.");

        harness.Client.StatusFailure = null;
        await harness.PollAsync();
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, (await JobAsync(harness, "job-ebook")).WithdrawalState);

        // Nothing is left to retry now.
        var nothing = await harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{seeded.RequestId}/formats/{seeded.EbookFormatId}/withdrawal/retry", content: null);
        Assert.AreEqual(HttpStatusCode.Conflict, nothing.StatusCode);
    }

    // ---- cancellation races and an add already sent -----------------------------------------------------------------------------

    [TestMethod]
    public async Task AnApprovalCannotBeGivenToACopyBeingWithdrawn()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.StatusFailure = new HttpRequestException("down");
        var seeded = await SeedRequestAsync(harness, Ebook);
        var jobId = await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook", FormatHoldNone, approval: true);
        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var response = await harness.Admin.PostAsJsonAsync(
            $"/api/v1/admin/requests/provider-interactions/{jobId}/approve",
            new { offerId = "offer-1", actionId = "approve", confirmed = true, acknowledged = true });

        Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode);
        Assert.IsEmpty(harness.Client.Approvals, "No approval reached the provider for a copy nobody needs.");
    }

    [TestMethod]
    public async Task AnAddAlreadySentIsNeverRecalledAndKeepsRunningThroughOrdinaryProcessing()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook");
        harness.Client.StatusOverride = jobId => Report(
            jobId, ProviderAcquisitionJobLifecycleState.Running, ProviderAuthorizationState.Submitted);
        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.NotRecalled, job.WithdrawalState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState, "It was not recalled.");
        StringAssert.Contains(job.WithdrawalEvidence, "submitted");
        Assert.IsNotNull(job.NextPollAtUtc, "Ordinary processing carries on with the job.");
        Assert.AreEqual(1, harness.Client.CancelRequests.Count, "Asked once, and not again after the add was seen.");
    }

    [TestMethod]
    public async Task AnUncertainAddKeepsTheWithdrawalPendingAndTheFormatHeldUntilTheSourceSettles()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook");
        harness.Client.StatusOverride = jobId => Report(
            jobId, ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Uncertain);
        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        // Cancelled and uncertain contradict each other: it is not cancelled, and nothing competing may start.
        var uncertain = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, uncertain.WithdrawalState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, uncertain.LifecycleState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, uncertain.FormatHold);
        Assert.IsTrue(uncertain.HoldsFormat(DateTimeOffset.UtcNow));
        await using (var scope = harness.Factory.Services.CreateAsyncScope())
        {
            Assert.IsTrue(await ProviderFormatHolds.IsHeldAsync(
                scope.ServiceProvider.GetRequiredService<IProviderAcquisitionJobStore>(), seeded.EbookFormatId,
                DateTimeOffset.UtcNow, CancellationToken.None));
        }

        // The administrator sees it, with the only action there is, and a requester sees nothing of it.
        var admin = await AdminFormatAsync(harness, seeded.RequestId);
        Assert.AreEqual("WithdrawalPending", admin.Attention!.Code);
        Assert.IsTrue(admin.Attention.CanRetryWithdrawal);
        StringAssert.Contains(admin.Attention.AdminText, "cannot recall");
        StringAssert.Contains(admin.Attention.AdminText, "format is held");
        StringAssert.Contains(admin.Attention.AdminText, "Last check: The source reported the job as");
        Assert.AreEqual("None", admin.Attention.State);

        // The source settles: the add never happened, so now, and only now, the job ends and the hold is released.
        harness.Client.StatusOverride = jobId => Report(
            jobId, ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Ended);
        await MakeDueAsync(harness);
        await harness.PollAsync();
        var settled = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, settled.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, settled.LifecycleState);
        Assert.AreEqual(ProviderJobFormatHold.None, settled.FormatHold);
    }

    [TestMethod]
    public async Task ACancellationNotYetTakingEffectKeepsAskingAndKeepsTheFormatHeldMeanwhile()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        // A provider with no authorization model (an ordinary one) that has not stopped the job yet.
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook", FormatHoldApproved);
        harness.Client.StatusOverride = jobId => new ExternalProviderJobStatus(
            jobId, ProviderAcquisitionJobLifecycleState.Running, null, null, null, null, null);
        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);

        harness.Client.StatusOverride = jobId => new ExternalProviderJobStatus(
            jobId, ProviderAcquisitionJobLifecycleState.Cancelled, null, null, null, null, null);
        await MakeDueAsync(harness);
        await harness.PollAsync();
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, (await JobAsync(harness, "job-ebook")).WithdrawalState);
    }

    [TestMethod]
    public async Task AFinishedDownloadIsReceivedNotRecalledWhateverWasRequested()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook");
        harness.Client.StatusOverride = jobId => Report(
            jobId, ProviderAcquisitionJobLifecycleState.Completed, ProviderAuthorizationState.Submitted);
        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await harness.PollAsync();

        // Process only the withdrawal step: use the service directly so the ordinary completion is not what is measured.
        await using (var scope = harness.Factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var job = await database.ProviderAcquisitionJobs.SingleAsync(item => item.ProviderJobId == "job-ebook");
            var provider = await database.ExternalProviders.SingleAsync();
            await scope.ServiceProvider.GetRequiredService<ProviderJobWithdrawalService>()
                .ProcessAsync(job, provider, apiKey: null, CancellationToken.None);
        }

        var settled = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.NotRecalled, settled.WithdrawalState);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, settled.LifecycleState);
    }

    [TestMethod]
    public async Task AnAdministratorCancellingACopyWhoseAddIsInDoubtOnlySavesTheRequest()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        var jobId = await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook",
            FormatHoldUnconfirmed, approval: true);

        var response = await harness.Admin.PostAsync(
            $"/api/v1/admin/requests/provider-interactions/{jobId}/cancel", content: null);

        Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode);
        var job = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(ProviderJobWithdrawalReason.AdministratorCancelled, job.WithdrawalReason);
        Assert.AreNotEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState,
            "The format hold is not released because a cancellation was asked for.");
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
    }

    // ---- approvals made in Fetch, FL offline, legacy providers -------------------------------------------------------------------

    [TestMethod]
    public async Task AnApprovalMadeInTheProvidersOwnInterfaceIsStillWithdrawnByTheApplicationThatOwnsTheJob()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-owned");

        // Approved in the provider's own interface: Family Librarian never sent an approval, only reads one that is active.
        harness.Client.StatusOverride = jobId => harness.Client.CancelledJobs.Contains(jobId)
            ? Report(jobId, ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Ended)
            : Waiting(jobId, ProviderAuthorizationState.Active, null);
        await MakeDueAsync(harness);
        await harness.PollAsync();
        var approved = await JobAsync(harness, "job-owned");
        Assert.AreEqual(ProviderJobFormatHold.Approved, approved.FormatHold);
        Assert.AreEqual(seeded.EbookFormatId, approved.RequestFormatId, "Approving it elsewhere does not unbind it.");

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await JobAsync(harness, "job-owned");
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, job.WithdrawalState);
        Assert.IsEmpty(harness.Client.Approvals, "No approval was sent by this application.");
        CollectionAssert.AreEqual(new List<string> { "job-owned" }, harness.Client.CancelRequests,
            "Only the job this application created is ever asked to cancel; the provider's own jobs are not touched.");
    }

    [TestMethod]
    public async Task AnApprovalWithNoExpiryStaysActiveWhileTheApplicationIsOfflineForAnyLengthOfTime()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.HonorCancel = true;
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-owned");
        harness.Client.StatusOverride = jobId => Waiting(jobId, ProviderAuthorizationState.Active, null);
        await MakeDueAsync(harness);
        await harness.PollAsync();

        // The application was off for a month: the job is a month overdue for its poll, and no one has withdrawn anything.
        await using (var scope = harness.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(
                "UPDATE acquisition.provider_acquisition_jobs SET next_poll_at_utc = now() - interval '30 days'");
        }

        await harness.PollAsync();
        await harness.PollAsync();

        var job = await JobAsync(harness, "job-owned");
        Assert.AreEqual(ProviderJobWithdrawalState.None, job.WithdrawalState, "Silence is not withdrawal.");
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Waiting, job.LifecycleState);
        Assert.IsNull(job.FormatHoldExpiresAtUtc);
        Assert.IsTrue(job.HoldsFormat(DateTimeOffset.UtcNow.AddDays(400)), "No expiry, however long it waits.");
        Assert.IsEmpty(harness.Client.CancelRequests);
    }

    [TestMethod]
    public async Task AFiniteApprovalKeepsItsTermsAndALegacyProviderJobIsUntouchedWhileWanted()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.HonorCancel = true;
        var seeded = await SeedRequestAsync(harness, ["Ebook", "Audiobook"]);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-finite");
        await SeedJobAsync(harness, seeded.RequestId, seeded.AudiobookFormatId!.Value, "job-legacy");
        var expires = DateTimeOffset.UtcNow.AddHours(1);
        harness.Client.StatusOverride = jobId => jobId == "job-finite"
            ? Waiting(jobId, ProviderAuthorizationState.Active, expires)
            : new ExternalProviderJobStatus(jobId, ProviderAcquisitionJobLifecycleState.Running, null, null, null, null, 0);

        await MakeDueAsync(harness);
        await harness.PollAsync();

        var finite = await JobAsync(harness, "job-finite");
        Assert.AreEqual(ProviderJobFormatHold.Approved, finite.FormatHold);
        Assert.IsTrue(finite.HoldsFormat(DateTimeOffset.UtcNow));
        Assert.IsFalse(finite.HoldsFormat(expires.AddMinutes(1)), "A finite approval still lapses at its stated expiry.");
        Assert.AreEqual(ProviderJobWithdrawalState.None, finite.WithdrawalState);
        var legacy = await JobAsync(harness, "job-legacy");
        Assert.AreEqual(ProviderJobWithdrawalState.None, legacy.WithdrawalState);
        Assert.AreEqual(ProviderJobFormatHold.None, legacy.FormatHold);
        Assert.IsEmpty(harness.Client.CancelRequests);
    }

    // ---- what administrators and requesters see; who may retry --------------------------------------------------------------------

    [TestMethod]
    public async Task AClosedRequestStillShowsItsPendingWithdrawalToAdministratorsAndNeverToRequesters()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.StatusFailure = new HttpRequestException("down");
        using var reader = await ReaderAsync(harness);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook");
        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var admin = await AdminFormatAsync(harness, seeded.RequestId);
        Assert.AreEqual("WithdrawalPending", admin.Attention!.Code);
        Assert.AreEqual("Withdrawal pending", admin.Attention.Label);
        Assert.AreEqual("None", admin.Attention.State, "Retried by itself; it never counts toward Needs attention.");
        Assert.IsTrue(admin.Attention.CanRetryWithdrawal);

        var mine = await harness.Admin.GetFromJsonAsync<BookRequestListResponse>("/api/v1/me/requests");
        var requesterFormat = mine!.Active.Concat(mine.History).Single(item => item.Id == seeded.RequestId).Formats.Single();
        Assert.IsNull(requesterFormat.Attention);
        Assert.AreNotEqual("WithdrawalPending", requesterFormat.ProgressCode);
    }

    [TestMethod]
    public async Task OnlyAnAdministratorWithAntiforgeryProtectionMayAskForARetry()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        var url = $"/api/v1/admin/requests/{seeded.RequestId}/formats/{seeded.EbookFormatId}/withdrawal/retry";

        using var anonymous = fixture.CreateAnonymousClient();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(url, content: null)).StatusCode);

        using var member = await fixture.CreateUserClientAsync();
        member.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(member));
        Assert.AreEqual(HttpStatusCode.Forbidden, (await member.PostAsync(url, content: null)).StatusCode);

        using var noToken = harness.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await noToken.PostAsJsonAsync("/api/auth/login", new FamilyLibrarian.Contracts.Authentication.LoginRequest
        {
            Email = FamilyLibrarianAppFactory.AdminEmail, Password = FamilyLibrarianAppFactory.AdminPassword
        });
        Assert.AreEqual(HttpStatusCode.BadRequest, (await noToken.PostAsync(url, content: null)).StatusCode);
    }

    // ---- what a "no job exists" answer may and may not settle ----------------------------------------------------------------------

    [TestMethod]
    public async Task ALegacySubmissionThatTheSourceClosedWithNoJobStaysPendingAndHeldThroughARestart()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true, optIn: false, instanceId: SourceInstance);

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(1, harness.Client.WithdrawalRequests.Count, "The source was asked, with the original key and no body.");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.IsWithdrawalRecoveryPending);
        Assert.IsNull(job.ProviderJobId);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
        StringAssert.Contains(job.WithdrawalEvidence, "legacy");
        Assert.IsEmpty(harness.Client.SubmittedKeys, "A create-capable request is never the fallback.");

        await using var restarted = Restart(harness);
        await MakeDueAsync(harness);
        await PollAsync(restarted);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId), "The hold survives a restart.");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, (await UnsubmittedJobAsync(harness)).WithdrawalState);
        Assert.IsEmpty(harness.Client.SubmittedKeys);
    }

    [TestMethod]
    public async Task ASubmissionToADifferentInstanceThatTheSourceClosedWithNoJobStaysPendingAndHeldUntilAJobIsNamed()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness, "instance-b");
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true, optIn: true, instanceId: "instance-a");

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.IsWithdrawalRecoveryPending);
        StringAssert.Contains(job.WithdrawalEvidence, "different instance");
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));

        // The same source later names the job: that job, not the 204, is what is reconciled.
        harness.Client.AcceptOriginal(job.IdempotencyKey, "candidate-unused");
        harness.Client.HonorCancel = true;
        await MakeDueAsync(harness);
        await harness.PollAsync();
        var settled = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, settled.WithdrawalState);
        Assert.IsNotNull(settled.ProviderJobId);
        Assert.IsFalse(await IsHeldAsync(harness, seeded.EbookFormatId));
    }

    [TestMethod]
    public async Task AnOptedInSubmissionToTheSameInstanceIsSettledByANoJobAnswer()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true, optIn: true, instanceId: SourceInstance);

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, (await UnsubmittedJobAsync(harness)).WithdrawalState);
        Assert.IsFalse(await IsHeldAsync(harness, seeded.EbookFormatId));
        Assert.IsEmpty(harness.Client.SubmittedKeys);
    }

    [TestMethod]
    public async Task ARegistrationChangeDuringWithdrawalRequiresAFreshNoJobAnswer()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true, optIn: true, instanceId: SourceInstance);
        var providerId = await harness.ReadAsync(database => database.ExternalProviders.Select(provider => provider.Id).SingleAsync());
        await CancelRequestAsync(harness.Admin, seeded.RequestId);

        harness.Client.BeforeWithdrawalResponse = async cancellationToken =>
            (await harness.Admin.PutAsJsonAsync(
                $"/api/v1/admin/external-providers/{providerId}/automatic-attempt-limit",
                new FamilyLibrarian.Contracts.Providers.SetExternalProviderAutomaticAttemptLimitRequest(7), cancellationToken))
            .EnsureSuccessStatusCode();
        await WorkAsync(harness);

        Assert.AreEqual(ProviderJobWithdrawalState.Pending, (await UnsubmittedJobAsync(harness)).WithdrawalState);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
        Assert.AreEqual(0, await AuditCountAsync(harness, AuditActions.ProviderJobWithdrawalSettled));

        harness.Client.BeforeWithdrawalResponse = null;
        await MakeDueAsync(harness);
        await harness.PollAsync();
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, (await UnsubmittedJobAsync(harness)).WithdrawalState);
        Assert.AreEqual(1, await AuditCountAsync(harness, AuditActions.ProviderJobWithdrawalSettled));
    }

    // ---- a withdrawal that no answer can settle is released ---------------------------------------------------------------------

    [TestMethod]
    public async Task ALostRequestTheSourceCanNeverAnswerIsReleasedAfterTheWaitAndTheRequestHistorySaysWhy()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true);
        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));

        await using (var scope = harness.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(
                "UPDATE acquisition.provider_acquisition_jobs SET withdrawal_requested_at_utc = now() - interval '49 hours'");
        }

        await MakeDueAsync(harness);
        await harness.PollAsync();

        var job = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(ProviderJobWithdrawalState.Released, job.WithdrawalState);
        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, job.LifecycleState);
        Assert.IsFalse(await IsHeldAsync(harness, seeded.EbookFormatId));
        Assert.IsEmpty(harness.Client.SubmittedKeys, "Releasing sends nothing to the source.");
        var view = await harness.Admin.GetFromJsonAsync<AdminBookRequestResponse>($"/api/v1/admin/requests/{seeded.RequestId}");
        Assert.AreEqual(1, view!.StatusHistory.Count(entry =>
            entry.Reason?.Contains("without confirmation", StringComparison.Ordinal) == true));
    }

    [TestMethod]
    public async Task AHistoryNoteNeverReplacesTheReasonAReviewIsShownWith()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await using (var scope = harness.Factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var request = await database.BookRequests.Include(item => item.StatusHistory).Include(item => item.ReviewCandidates)
                .SingleAsync(item => item.Id == seeded.RequestId);
            request.MarkNeedsReview(
                FamilyLibrarian.Domain.Requests.RequestReviewCategory.PreferenceAmbiguity, "Choose between copies.",
                DateTimeOffset.UtcNow,
                [new FamilyLibrarian.Domain.Requests.RequestReviewCandidateInput(
                    seeded.EbookFormatId, "gutendex", "record", "The Hobbit", "J. R. R. Tolkien", "en", null, null, null, false)]);
            request.AddNote("Something the system did on its own.", DateTimeOffset.UtcNow.AddSeconds(1));
            await database.SaveChangesAsync();
        }

        var mine = await harness.Admin.GetFromJsonAsync<BookRequestListResponse>("/api/v1/me/requests");

        Assert.AreEqual(
            "Choose between copies.",
            mine!.Active.Single(item => item.Id == seeded.RequestId).NeedsReview!.Reason);
    }

    // ---- inconclusive evidence never clears a known uncertain hold ---------------------------------------------------------------

    [TestMethod]
    [DataRow(ProviderAcquisitionJobLifecycleState.Running, null)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Queued, null)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Waiting, null)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Running, ProviderAuthorizationState.None)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Queued, ProviderAuthorizationState.None)]
    [DataRow(ProviderAcquisitionJobLifecycleState.Waiting, ProviderAuthorizationState.None)]
    public async Task AnInconclusiveLiveStatusKeepsAKnownUncertainHoldAndTheWithdrawalPendingThroughARestart(
        ProviderAcquisitionJobLifecycleState live, ProviderAuthorizationState? authorization)
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook", FormatHoldUnconfirmed);
        harness.Client.StatusOverride = jobId => Report(jobId, live, authorization);

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await JobAsync(harness, "job-ebook");
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.AreEqual(ProviderJobFormatHold.Unconfirmed, job.FormatHold);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
        Assert.IsNotNull(job.NextPollAtUtc, "Something still looks at it again.");
        Assert.IsEmpty(harness.Client.SubmittedKeys);

        await using var restarted = Restart(harness);
        await MakeDueAsync(harness);
        await PollAsync(restarted);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId), "The hold survives a restart.");

        // Authoritative evidence that the add never happened is what finally releases it.
        harness.Client.StatusOverride = jobId => Report(
            jobId, ProviderAcquisitionJobLifecycleState.Cancelled, ProviderAuthorizationState.Ended);
        await MakeDueAsync(harness);
        await PollAsync(restarted);
        Assert.AreEqual(ProviderJobWithdrawalState.Cancelled, (await JobAsync(harness, "job-ebook")).WithdrawalState);
        Assert.IsFalse(await IsHeldAsync(harness, seeded.EbookFormatId));
    }

    // ---- a removed source never frees a lost response's format ---------------------------------------------------------------------

    [TestMethod]
    public async Task ASourceRemovedBeforeTheFirstRecoveryKeepsTheUncertainHoldAndBlocksCompetingAcquisitions()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness);
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true, optIn: true, instanceId: SourceInstance);
        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await harness.PollAsync();
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, (await UnsubmittedJobAsync(harness)).WithdrawalState);

        // The registration goes away before the first recovery attempt ever ran.
        await harness.ReadAsync(async database =>
        {
            await database.Database.ExecuteSqlRawAsync(
                "DO $$ DECLARE r record; BEGIN FOR r IN SELECT conrelid::regclass AS tbl, conname FROM pg_constraint " +
                "WHERE confrelid = 'providers.external_providers'::regclass LOOP " +
                "EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I', r.tbl, r.conname); END LOOP; END $$;");
            await database.Database.ExecuteSqlRawAsync("DELETE FROM providers.external_providers");
            return 0;
        });
        await MakeDueAsync(harness);
        await harness.PollAsync();

        var job = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.IsWithdrawalRecoveryPending);
        Assert.IsNotNull(job.NextPollAtUtc, "The retry evidence is kept so a re-registered source can still reconcile it.");
        StringAssert.Contains(job.WithdrawalEvidence, "removed");
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId), "A competing acquisition stays blocked.");
        Assert.IsEmpty(harness.Client.WithdrawalRequests);
        Assert.IsEmpty(harness.Client.SubmittedKeys);

        await using var restarted = Restart(harness);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId), "The hold survives a restart.");
    }

    // ---- an unreadable answer is inconclusive ------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow("json")]
    [DataRow("protocol")]
    public async Task AnUnreadableWithdrawalAnswerKeepsTheHoldBoundsTheEvidenceAndRetries(string failure)
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        await EnableRecoveryAsync(harness);
        harness.Client.WithdrawalFailure = failure == "json"
            ? new System.Text.Json.JsonException("Unexpected end of JSON.")
            : new ExternalProviderProtocolException(new string('x', 2000));
        var seeded = await SeedRequestAsync(harness, Ebook);
        await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "unused", unsubmitted: true, optIn: true, instanceId: SourceInstance);

        await CancelRequestAsync(harness.Admin, seeded.RequestId);
        await WorkAsync(harness);

        var job = await UnsubmittedJobAsync(harness);
        Assert.AreEqual(ProviderJobWithdrawalState.Pending, job.WithdrawalState);
        Assert.IsTrue(job.IsWithdrawalRecoveryPending);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId));
        Assert.IsGreaterThan(0, job.WithdrawalAttempts);
        Assert.IsNotNull(job.NextPollAtUtc);
        Assert.IsLessThanOrEqualTo(300, job.WithdrawalEvidence!.Length);
        Assert.IsEmpty(harness.Client.SubmittedKeys);

        await using var restarted = Restart(harness);
        Assert.IsTrue(await IsHeldAsync(harness, seeded.EbookFormatId), "The hold survives a restart.");
    }

    // ---- upgrade --------------------------------------------------------------------------------------------------------------

    [TestMethod]
    [TestCategory("Migration")]
    public async Task TheMigrationLeavesEveryExistingJobUntouchedAndWithNoWithdrawalAndItsReversalLosesNothingElse()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        var jobId = await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook", FormatHoldApproved);
        var before = await JobAsync(harness, "job-ebook");

        await using var scope = harness.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrations = database.Database.GetMigrations().ToList();
        var index = migrations.FindIndex(name => name.EndsWith("_ProviderJobWithdrawal", StringComparison.Ordinal));
        Assert.IsTrue(index > 0, "The withdrawal migration is part of the model.");

        // Reversal: the column set is the earlier one and the job is still there, with everything it had.
        await database.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
        var columns = await ColumnsAsync(database);
        Assert.IsFalse(columns.Any(name => name.StartsWith("withdrawal_", StringComparison.Ordinal)));
        database.ChangeTracker.Clear();

        // Reapplication: nothing is withdrawing, nothing has been attempted, and the job is exactly as it was.
        await database.Database.MigrateAsync();
        columns = await ColumnsAsync(database);
        Assert.HasCount(8, columns.Where(name => name.StartsWith("withdrawal_", StringComparison.Ordinal)).ToList());
        var after = await database.ProviderAcquisitionJobs.AsNoTracking().SingleAsync(job => job.Id == jobId);
        Assert.AreEqual(ProviderJobWithdrawalState.None, after.WithdrawalState);
        Assert.AreEqual(0, after.WithdrawalAttempts);
        Assert.IsNull(after.WithdrawalReason);
        Assert.IsNull(after.WithdrawalRequestedAtUtc);
        Assert.IsNull(after.WithdrawalSettledAtUtc);
        Assert.IsNull(after.WithdrawalEvidence);
        Assert.AreEqual(before.ProviderJobId, after.ProviderJobId);
        Assert.AreEqual(before.LifecycleState, after.LifecycleState);
        Assert.AreEqual(before.FormatHold, after.FormatHold);
        Assert.AreEqual(before.NextPollAtUtc, after.NextPollAtUtc);
        Assert.AreEqual(before.RequestFormatId, after.RequestFormatId);
        Assert.IsFalse(database.Database.HasPendingModelChanges());
    }

    [TestMethod]
    [TestCategory("Migration")]
    public async Task TheContinuityMigrationDefaultsExistingRowsToLegacyAndReverses()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);
        var jobId = await SeedJobAsync(harness, seeded.RequestId, seeded.EbookFormatId, "job-ebook", FormatHoldApproved);
        var before = await JobAsync(harness, "job-ebook");

        await using var scope = harness.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrations = database.Database.GetMigrations().ToList();
        var index = migrations.FindIndex(name => name.EndsWith("_ProviderWithdrawalContinuity", StringComparison.Ordinal));
        Assert.IsTrue(index > 0, "The continuity migration is part of the model.");

        await database.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
        Assert.IsFalse((await ColumnsAsync(database)).Contains("acquire_withdrawal_opt_in"));
        Assert.IsFalse((await ColumnsAsync(database)).Contains("withdrawal_receipt_recovered"));
        database.ChangeTracker.Clear();

        await database.Database.MigrateAsync();
        Assert.IsTrue((await ColumnsAsync(database)).Contains("acquire_withdrawal_opt_in"));
        Assert.IsTrue((await ColumnsAsync(database)).Contains("withdrawal_receipt_recovered"));
        var after = await database.ProviderAcquisitionJobs.AsNoTracking().SingleAsync(job => job.Id == jobId);
        Assert.IsFalse(after.AcquireWithdrawalOptIn, "An existing submission is legacy: it left the source no receipt.");
        Assert.IsFalse(after.WithdrawalReceiptRecovered, "An existing provider job ID does not establish receipt recovery.");
        Assert.AreEqual(before.ProviderJobId, after.ProviderJobId);
        Assert.AreEqual(before.FormatHold, after.FormatHold);
        Assert.IsFalse(database.Database.HasPendingModelChanges());
    }

    [TestMethod]
    [TestCategory("Migration")]
    public async Task TheHoldReleaseMigrationKeepsExistingHistoryAsStatusChangesAndReverses()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var seeded = await SeedRequestAsync(harness, Ebook);

        await using var scope = harness.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrations = database.Database.GetMigrations().ToList();
        var index = migrations.FindIndex(name => name.EndsWith("_ProviderHoldRelease", StringComparison.Ordinal));
        Assert.IsTrue(index > 0, "The hold-release migration is part of the model.");

        await database.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
        database.ChangeTracker.Clear();
        await database.Database.MigrateAsync();

        var history = await database.RequestStatusHistory.AsNoTracking()
            .Where(entry => entry.RequestId == seeded.RequestId).ToListAsync();
        Assert.IsNotEmpty(history);
        Assert.IsFalse(history.Any(entry => entry.IsNote));
        Assert.IsFalse(database.Database.HasPendingModelChanges());
    }

    private static async Task<List<string>> ColumnsAsync(AppDbContext database)
    {
        var connection = database.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT column_name FROM information_schema.columns " +
            "WHERE table_schema = 'acquisition' AND table_name = 'provider_acquisition_jobs'";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------------

    private const int FormatHoldNone = 0;
    private const int FormatHoldApproved = 1;
    private const int FormatHoldUnconfirmed = 2;

    private static ExternalProviderJobStatus Report(
        string jobId, ProviderAcquisitionJobLifecycleState state, ProviderAuthorizationState? authorization) =>
        new(jobId, state, null, null, null, null, 0, authorization is { } value ? new ProviderAuthorization(value) : null);

    private static ExternalProviderJobStatus Waiting(string jobId, ProviderAuthorizationState state, DateTimeOffset? expires) =>
        new(jobId, ProviderAcquisitionJobLifecycleState.Waiting, "awaiting-eligibility",
            new ProviderInteraction("external-action", "Waiting.", null, true, null), null, null, 0,
            new ProviderAuthorization(state, ExpiresAtUtc: expires));

    /// <summary>Two passes: the first notices nothing is wanted and records it, the second carries the withdrawal out.</summary>
    private static async Task WorkAsync(WaitingHarness harness)
    {
        await harness.PollAsync();
        await harness.PollAsync();
    }

    private static async Task MakeDueAsync(WaitingHarness harness)
    {
        await using var scope = harness.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(
            "UPDATE acquisition.provider_acquisition_jobs SET next_poll_at_utc = now() - interval '1 second' " +
            "WHERE next_poll_at_utc IS NOT NULL");
    }

    private const string SourceInstance = "instance-a";

    /// <summary>The source announces <c>acquire-withdrawal</c> and identifies its instance, as a current Fetch does.</summary>
    private static async Task EnableRecoveryAsync(WaitingHarness harness, string instanceId = SourceInstance)
    {
        harness.Client.Features = ["acquire-withdrawal"];
        harness.Client.ManifestInstanceId = instanceId;
        await using var scope = harness.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var provider = await database.ExternalProviders.SingleAsync();
        provider.RecordTestResult(
            true, null, "2", "features:acquire-withdrawal", null, DateTimeOffset.UtcNow, instanceId: instanceId, manifestReached: true);
        await database.SaveChangesAsync();
    }

    private static async Task<bool> IsHeldAsync(WaitingHarness harness, Guid formatId)
    {
        await using var scope = harness.Factory.Services.CreateAsyncScope();
        return await ProviderFormatHolds.IsHeldAsync(
            scope.ServiceProvider.GetRequiredService<IProviderAcquisitionJobStore>(), formatId, DateTimeOffset.UtcNow,
            CancellationToken.None);
    }

    /// <summary>A second host over the same database and the same provider, as after a Compose restart.</summary>
    private static FamilyLibrarianAppFactory Restart(WaitingHarness first) =>
        new(first.Fixture.ConnectionString, services =>
        {
            services.RemoveAll<IExternalProviderClient>();
            services.AddSingleton<IExternalProviderClient>(first.Client);
        });

    private static async Task PollAsync(FamilyLibrarianAppFactory host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AcquisitionJobPollingService>().ProcessDueAsync(CancellationToken.None);
    }

    private static async Task<Seeded> SeedRequestAsync(WaitingHarness harness, IReadOnlyList<string> formats)
    {
        var resolve = await harness.Admin.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);
        var created = await harness.Admin.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(work.Id, formats, null, false, false));
        Assert.IsTrue(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var request = await created.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(request);
        Guid? audiobook = request.Formats.SingleOrDefault(format => format.MediaType == "Audiobook")?.FormatId;
        return new Seeded(request.Id, request.Formats.Single(format => format.MediaType == "Ebook").FormatId, audiobook);
    }

    private static async Task<HttpClient> ReaderAsync(WaitingHarness harness)
    {
        var client = harness.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await client.PostAsJsonAsync("/api/auth/login", new FamilyLibrarian.Contracts.Authentication.LoginRequest
        {
            Email = WebTestFixture.UserEmail, Password = WebTestFixture.UserPassword
        });
        Assert.AreEqual(HttpStatusCode.NoContent, login.StatusCode);
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(client));
        return client;
    }

    private static async Task JoinAsync(HttpClient reader, WaitingHarness harness, IReadOnlyList<string> formats)
    {
        var resolve = await harness.Admin.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        var joined = await reader.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(work!.Id, formats, null, false, false));
        Assert.IsTrue(joined.IsSuccessStatusCode, await joined.Content.ReadAsStringAsync());
    }

    /// <summary>The person leaves the request (their interest is withdrawn); the request itself closes only if no one is left.</summary>
    private static async Task LeaveRequestAsync(HttpClient client, Guid requestId) => await CancelRequestAsync(client, requestId);

    private static async Task CancelRequestAsync(HttpClient client, Guid requestId)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/requests/{requestId}/transitions", new ChangeBookRequestStatusRequest("Cancelled", null));
        Assert.IsTrue(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Task<RequestStatus> RequestStatusAsync(WaitingHarness harness, Guid requestId) =>
        harness.ReadAsync(database => database.BookRequests.AsNoTracking()
            .Where(request => request.Id == requestId).Select(request => request.Status).SingleAsync());

    private static async Task<uint> RequestVersionAsync(WaitingHarness harness, Guid requestId) =>
        await harness.ReadAsync(database => database.BookRequests.AsNoTracking()
            .Where(request => request.Id == requestId).Select(request => request.Version).SingleAsync());

    private static async Task<BookRequestFormatResponse> AdminFormatAsync(WaitingHarness harness, Guid requestId)
    {
        var view = await harness.Admin.GetFromJsonAsync<AdminBookRequestResponse>($"/api/v1/admin/requests/{requestId}");
        return view!.Request.Formats.Single(format => format.MediaType == "Ebook");
    }

    private static Task<ProviderAcquisitionJob> JobAsync(WaitingHarness harness, string providerJobId) =>
        harness.ReadAsync(database => database.ProviderAcquisitionJobs.AsNoTracking()
            .SingleAsync(job => job.ProviderJobId == providerJobId));

    private static Task<ProviderAcquisitionJob> UnsubmittedJobAsync(WaitingHarness harness) =>
        harness.ReadAsync(database => database.ProviderAcquisitionJobs.AsNoTracking().SingleAsync());

    private static Task<int> AuditCountAsync(WaitingHarness harness, string action) =>
        harness.ReadAsync(database => database.AuditEvents.CountAsync(entry => entry.Action == action));

    /// <summary>
    /// A job exactly as a submission leaves it: the provider's id recorded and the job live. <paramref name="approval"/> makes
    /// it one waiting on an administrator's approval; <paramref name="unsubmitted"/> leaves it with no provider id, as when a
    /// response was lost.
    /// </summary>
    private static async Task<Guid> SeedJobAsync(
        WaitingHarness harness, Guid requestId, Guid formatId, string providerJobId, int hold = FormatHoldNone,
        bool approval = false, bool unsubmitted = false, bool optIn = false, string? instanceId = null)
    {
        await using var scope = harness.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var provider = await database.ExternalProviders.SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var job = new ProviderAcquisitionJob(
            requestId, formatId, provider.Id, provider.ProviderId, instanceId, $"seed-{providerJobId}-{Guid.NewGuid():N}",
            $"candidate-{providerJobId}", null, null, now.AddMinutes(-5), acquireWithdrawalOptIn: optIn);
        if (!unsubmitted)
        {
            job.RecordSubmission(providerJobId, ProviderAcquisitionJobLifecycleState.Running, now.AddHours(1), now);
        }

        if (approval || hold == FormatHoldApproved)
        {
            job.ApplyStatus(ProviderAcquisitionJobLifecycleState.Waiting, "awaiting-eligibility",
                approval ? "approval" : "external-action", "Waiting.", null, true, null, null, null, null, null,
                now.AddHours(1), now);
        }

        job.RecordFormatHold(hold switch
        {
            FormatHoldApproved => ProviderJobFormatHold.Approved,
            FormatHoldUnconfirmed => ProviderJobFormatHold.Unconfirmed,
            _ => ProviderJobFormatHold.None
        }, null, now);
        job.Reschedule(now.AddHours(1), now);
        database.ProviderAcquisitionJobs.Add(job);
        await database.SaveChangesAsync();
        return job.Id;
    }
}
