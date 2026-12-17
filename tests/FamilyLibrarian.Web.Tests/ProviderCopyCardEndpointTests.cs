using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Domain.Requests;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// The administrator's one card for a chosen copy: asking again finds the same waiting job, reading approves nothing, and
/// the card stays with that job through approval, download and delivery, or through withdrawal.
/// </summary>
[TestClass]
public sealed class ProviderCopyCardEndpointTests
{
    [TestMethod]
    public async Task AskingAgainForAWaitingCopyReturnsTheSameJobAndApprovesNothing()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        var jobId = scenario.Job.Id;

        var again = await AskAgainAsync(scenario);
        // The source has since revised its listing; it is still the same copy waiting for the same decision.
        await scenario.Harness.ReadAsync(database => database.ProviderAcquisitionJobs
            .ExecuteUpdateAsync(set => set.SetProperty(job => job.CandidateFingerprint, "an-earlier-listing")));
        var afterRevision = await AskAgainAsync(scenario);

        Assert.AreEqual(jobId, again);
        Assert.AreEqual(jobId, afterRevision);
        Assert.AreEqual(1, scenario.Client.SubmittedCandidates.Count);
        Assert.AreEqual(1, await scenario.Harness.ReadAsync(database => database.ProviderAcquisitionJobs.CountAsync()));
        var card = (await scenario.GetAsync()).Copies!.Single();
        Assert.AreEqual(jobId, card.JobId);
        Assert.IsNull(card.ApprovedAtUtc);
        Assert.IsEmpty(scenario.Client.Approvals);
    }

    [TestMethod]
    public async Task TheCardKeepsTheReviewedReleaseAsTheSourceDescribedItWithNoLink()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();

        var card = (await scenario.GetAsync()).Copies!.Single();
        var stored = (await scenario.ReloadJobAsync()).ReviewedReleaseJson!;

        Assert.AreEqual("approval-1", card.CandidateReference);
        Assert.IsNotNull(card.Release);
        Assert.AreEqual("Conditional", card.Release.Availability);
        Assert.AreEqual("Needs approval.", card.Release.PolicyReason);
        Assert.AreEqual("Counts against an allowance.", card.Release.CostSummary);
        Assert.AreEqual(4096, card.Release.CostBytes);
        Assert.IsFalse(stored.Contains("http", StringComparison.OrdinalIgnoreCase), stored);
    }

    [TestMethod]
    public async Task OneCardFollowsTheCopyFromApprovalThroughDownloadToDelivery()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        var jobId = scenario.Job.Id;
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        var waiting = await CardAsync(scenario, jobId);
        Assert.AreEqual("AwaitingApproval", waiting.Stage);
        Assert.AreEqual("Open", waiting.Alternatives);
        Assert.IsNull(waiting.LastCheckedAtUtc, "Fetch reports no last check.");

        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        var approved = await CardAsync(scenario, jobId);
        Assert.AreEqual("ApprovedWaiting", approved.Stage);
        Assert.AreEqual("AcknowledgeToStart", approved.Alternatives);
        Assert.IsTrue(approved.CanCancel);
        Assert.IsNotNull(approved.ApprovedAtUtc);
        Assert.IsNull(approved.NextCheckAtUtc, "No next check was reported.");

        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Running, "downloading", null, null, null, 60,
            new ProviderAuthorization(ProviderAuthorizationState.Submitted));
        await scenario.PollAsync();
        var downloading = await CardAsync(scenario, jobId);
        Assert.AreEqual("Downloading", downloading.Stage);
        Assert.AreEqual("Closed", downloading.Alternatives);
        Assert.IsFalse(downloading.CanCancel);

        scenario.Client.StatusOverride = null;
        await scenario.PollAsync();
        var received = await CardAsync(scenario, jobId);
        Assert.AreNotEqual("Delivered", received.Stage);
        Assert.IsNull(received.DeliveryUrl);
        Assert.IsNotNull(received.Release);

        await DeliverAsync(scenario);
        var delivered = await CardAsync(scenario, jobId);
        Assert.AreEqual("Delivered", delivered.Stage);
        Assert.AreEqual("Available", delivered.ChipStatus);
        Assert.AreEqual("http://cwa.test/book/42", delivered.DeliveryUrl);
        Assert.AreEqual("Closed", delivered.Alternatives);
        Assert.AreEqual(1, scenario.Client.Approvals.Count);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AReceivedFileThatWasDiscardedReopensTheOtherCopies(bool destroyed)
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        var jobId = scenario.Job.Id;
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);
        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Running, "downloading", null, null, null, 60,
            new ProviderAuthorization(ProviderAuthorizationState.Submitted));
        await scenario.PollAsync();
        scenario.Client.StatusOverride = null;
        await scenario.PollAsync();
        Assert.AreNotEqual("NotUsed", (await CardAsync(scenario, jobId)).Stage);

        var formatId = scenario.Request.Formats.Single().FormatId;
        var changed = await scenario.Harness.ReadAsync(database =>
        {
            var file = database.MediaAssets.Where(asset => asset.AssociatedRequestFormatId == formatId);
            return destroyed
                ? file.ExecuteUpdateAsync(set => set.SetProperty(asset => asset.StorageState, MediaAssetStorageState.Destroyed))
                : file.ExecuteUpdateAsync(set => set.SetProperty(asset => asset.RuledOutAtUtc, DateTimeOffset.UtcNow));
        });

        Assert.AreEqual(1, changed);
        var card = await CardAsync(scenario, jobId);
        Assert.AreEqual("NotUsed", card.Stage);
        Assert.AreEqual("Open", card.Alternatives);
    }

    [TestMethod]
    public async Task AWithdrawalIsShownOnTheSameCardUntilTheSourceConfirmsIt()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        var jobId = scenario.Job.Id;
        await scenario.OfferAsync("offer-1", ApprovalScenario.Free);
        await scenario.ApproveAsync("offer-1", "when-free", acknowledged: false);

        using var cancel = await scenario.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/provider-interactions/{jobId}/cancel", null);
        Assert.AreEqual(HttpStatusCode.Accepted, cancel.StatusCode);
        var pending = await CardAsync(scenario, jobId);
        Assert.AreEqual("Withdrawing", pending.Stage);
        Assert.AreEqual("Closed", pending.Alternatives);
        Assert.IsTrue(pending.CanRetryWithdrawal);
        Assert.IsFalse(pending.CanCancel);

        scenario.Client.StatusOverride = id => new ExternalProviderJobStatus(
            id, ProviderAcquisitionJobLifecycleState.Cancelled, null, null, null, null, null,
            new ProviderAuthorization(ProviderAuthorizationState.Ended));
        await scenario.PollAsync();
        await scenario.PollAsync();

        var withdrawn = await CardAsync(scenario, jobId);
        Assert.AreEqual("Withdrawn", withdrawn.Stage);
        Assert.AreEqual("Open", withdrawn.Alternatives);
        Assert.IsFalse(withdrawn.CanRetryWithdrawal);
    }

    private static async Task<ProviderCopyResponse> CardAsync(ApprovalScenario scenario, Guid jobId)
    {
        var card = (await scenario.GetAsync()).Copies!.Single();
        Assert.AreEqual(jobId, card.JobId);
        return card;
    }

    [TestMethod]
    public async Task AnOrdinaryDownloadCanBeWithdrawnButCannotUseSavedFileRecoveryBeforeStaging()
    {
        await using var scenario = await ApprovalScenario.CreateAsync();
        await scenario.RequestSupervisedCopyAsync();
        var jobId = scenario.Job.Id;
        await scenario.Harness.ReadAsync(database => database.ProviderAcquisitionJobs.Where(job => job.Id == jobId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(job => job.IsAutomaticAcquisition, true)
                .SetProperty(job => job.InteractionType, (string?)null)
                .SetProperty(job => job.ReviewedReleaseJson, (string?)null)
                .SetProperty(job => job.LifecycleState, ProviderAcquisitionJobLifecycleState.Running)));

        var card = await CardAsync(scenario, jobId);
        Assert.AreEqual("Closed", card.Alternatives);
        Assert.IsTrue(card.CanCancel);
        Assert.IsFalse(card.CanReconcile);

        using var recheck = await scenario.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{scenario.Request.Id}/approvals/{jobId}/reconcile", null);
        Assert.AreEqual(HttpStatusCode.Conflict, recheck.StatusCode);
        using var cancel = await scenario.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/provider-interactions/{jobId}/cancel", null);
        Assert.AreEqual(HttpStatusCode.Accepted, cancel.StatusCode);
        Assert.AreEqual("Withdrawing", (await CardAsync(scenario, jobId)).Stage);
    }

    private static async Task<Guid> AskAgainAsync(ApprovalScenario scenario)
    {
        using var response = await scenario.Harness.Admin.PostAsync(
            $"/api/v1/admin/requests/{scenario.Request.Id}/formats/{scenario.Request.Formats.Single().FormatId}" +
            "/direct-acquisitions/waiting-source/approval-1?supervisedSearch=true&confirmLowConfidenceMatch=true", null);
        Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ManualAcquisitionInProgressResponse>())!.ProviderAcquisitionJobId;
    }

    /// <summary>The received file is published and found in the family library.</summary>
    private static async Task DeliverAsync(ApprovalScenario scenario) => await scenario.Harness.ReadAsync(async database =>
    {
        var now = DateTimeOffset.UtcNow;
        var formatId = scenario.Request.Formats.Single().FormatId;
        var asset = await database.MediaAssets.AsNoTracking().SingleAsync(item => item.AssociatedRequestFormatId == formatId);
        var settings = new CwaSettings(now);
        settings.SetSettings(CwaTransportMode.Local, "/tmp/unused", null, null, null, null,
            CwaSftpAuthenticationMode.PrivateKey, "http://cwa.test", null, null, null, null, now);
        settings.SetEnabled(true, null, now);
        database.CwaSettings.Add(settings);
        var import = await database.LibraryImports.SingleOrDefaultAsync(item => item.AssetId == asset.Id);
        if (import is null)
        {
            import = new LibraryImport(asset.Id, now);
            database.LibraryImports.Add(import);
        }
        import.MarkAvailable("42", now);
        await database.SaveChangesAsync();
        await database.RequestFormats.Where(format => format.Id == formatId)
            .ExecuteUpdateAsync(set => set.SetProperty(format => format.Status, RequestFormatStatus.Available));
        return 0;
    });
}
