using System.Net;
using System.Text.Json.Nodes;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Web.Tests;

/// <summary>An approval reported by a provider is saved, holds its requested format, and releases it again.</summary>
[TestClass]
public sealed class ExternalProviderApprovalHoldEndpointTests
{
    [TestMethod]
    public async Task AReportedApprovalIsSavedHoldsTheFormatAndIsReleasedWhenItEnds()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.Script = search => [WaitingRecheckClient.Identifier("ident-1", search)];
        var request = await harness.RequestHobbitAsync();
        var formatId = request.Formats.Single().FormatId;
        await harness.RecheckAsync();
        CollectionAssert.AreEqual(new List<string> { "ident-1" }, harness.Client.SubmittedCandidates);

        var expires = DateTimeOffset.UtcNow.AddHours(1);
        harness.Client.StatusOverride = jobId => Waiting(jobId, ProviderAuthorizationState.Active, expires);
        await harness.PollAsync();

        var held = await JobAsync(harness, formatId);
        Assert.AreEqual(ProviderJobFormatHold.Approved, held.FormatHold);
        Assert.IsTrue(held.HoldsFormat(DateTimeOffset.UtcNow));
        // PostgreSQL keeps microseconds.
        Assert.IsTrue((held.FormatHoldExpiresAtUtc!.Value - expires).Duration() < TimeSpan.FromMilliseconds(1));

        // A job waiting on a person never held other sources back before. An approved one does: nothing is searched.
        var searches = harness.Client.SearchCount;
        await harness.MakeEverythingDueAsync();
        await harness.RecheckAsync();
        Assert.AreEqual(searches, harness.Client.SearchCount);

        var direct = $"/api/v1/admin/requests/{request.Id}/formats/{formatId}/direct-acquisitions/waiting-source/ident-2";
        harness.Client.Script = search => [WaitingRecheckClient.Identifier("ident-2", search)];
        var asked = await harness.Admin.PostAsync($"{direct}?confirmLowConfidenceMatch=true", content: null);
        Assert.AreEqual(HttpStatusCode.Conflict, asked.StatusCode);
        var body = await asked.Content.ReadFromJsonAsync<JsonNode>();
        Assert.IsTrue(body!["requiresCompetingAcknowledgement"]!.GetValue<bool>());
        CollectionAssert.AreEqual(new List<string> { "ident-1" }, harness.Client.SubmittedCandidates);

        var acknowledged = await harness.Admin.PostAsync(
            $"{direct}?confirmLowConfidenceMatch=true&acknowledgeCompetingDownload=true", content: null);
        Assert.AreEqual(HttpStatusCode.Accepted, acknowledged.StatusCode);
        CollectionAssert.AreEqual(new List<string> { "ident-1", "ident-2" }, harness.Client.SubmittedCandidates);
        Assert.AreEqual(1, await harness.ReadAsync(database => database.AuditEvents.CountAsync(
            entry => entry.Action == AuditActions.ProviderApprovalHoldOverridden)));
    }

    [TestMethod]
    [DataRow("pending-withdrawal")]
    [DataRow("recorded-uncertainty")]
    [DataRow("live-uncertainty")]
    [DataRow("already-submitted")]
    [DataRow("source-unreachable")]
    public async Task ACompetingAcknowledgementCannotStartAnotherCopyWithoutAVerifiedWaitingApproval(string condition)
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.Script = search => [WaitingRecheckClient.Identifier("ident-1", search)];
        var request = await harness.RequestHobbitAsync();
        var formatId = request.Formats.Single().FormatId;
        await harness.RecheckAsync();
        harness.Client.StatusOverride = id => Waiting(id, ProviderAuthorizationState.Active, null);
        await harness.PollAsync();

        var job = await JobAsync(harness, formatId);
        switch (condition)
        {
            case "pending-withdrawal":
                using (var cancel = await harness.Admin.PostAsync(
                           $"/api/v1/admin/requests/provider-interactions/{job.Id}/cancel", null))
                {
                    Assert.AreEqual(HttpStatusCode.Accepted, cancel.StatusCode);
                }
                break;
            case "recorded-uncertainty":
                harness.Client.StatusOverride = id => Waiting(id, ProviderAuthorizationState.Uncertain, null);
                await harness.PollAsync();
                harness.Client.StatusOverride = id => Waiting(id, ProviderAuthorizationState.Active, null);
                break;
            case "live-uncertainty":
                harness.Client.StatusOverride = id => Waiting(id, ProviderAuthorizationState.Uncertain, null);
                break;
            case "already-submitted":
                harness.Client.StatusOverride = id => Waiting(id, ProviderAuthorizationState.Submitted, null);
                break;
            case "source-unreachable":
                harness.Client.StatusFailure = new HttpRequestException("Source unavailable");
                break;
        }

        harness.Client.Script = search => [WaitingRecheckClient.Identifier("ident-2", search)];
        var direct = $"/api/v1/admin/requests/{request.Id}/formats/{formatId}/direct-acquisitions/waiting-source/ident-2";
        using var rejected = await harness.Admin.PostAsync(
            $"{direct}?confirmLowConfidenceMatch=true&acknowledgeCompetingDownload=true", null);
        Assert.AreEqual(HttpStatusCode.Conflict, rejected.StatusCode);
        var body = await rejected.Content.ReadFromJsonAsync<JsonNode>();
        Assert.IsNull(body!["requiresCompetingAcknowledgement"], "The response must not offer a way around the block.");
        CollectionAssert.AreEqual(new List<string> { "ident-1" }, harness.Client.SubmittedCandidates);
        Assert.AreEqual(0, await harness.ReadAsync(database => database.AuditEvents.CountAsync(
            entry => entry.Action == AuditActions.ProviderApprovalHoldOverridden)));
    }

    [TestMethod]
    public async Task AnEndedApprovalLetsNormalAcquisitionResume()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.Script = search => [WaitingRecheckClient.Identifier("ident-1", search)];
        var request = await harness.RequestHobbitAsync();
        var formatId = request.Formats.Single().FormatId;
        await harness.RecheckAsync();

        harness.Client.StatusOverride = jobId =>
            Waiting(jobId, ProviderAuthorizationState.Active, DateTimeOffset.UtcNow.AddHours(1));
        await harness.PollAsync();
        harness.Client.StatusOverride = jobId => Waiting(jobId, ProviderAuthorizationState.Ended, null);
        await harness.PollAsync();

        Assert.AreEqual(ProviderJobFormatHold.None, (await JobAsync(harness, formatId)).FormatHold);
        var searches = harness.Client.SearchCount;
        await harness.MakeEverythingDueAsync();
        await harness.RecheckAsync();
        Assert.IsGreaterThan(searches, harness.Client.SearchCount);
    }

    private static Task<ProviderAcquisitionJob> JobAsync(WaitingHarness harness, Guid formatId) =>
        harness.ReadAsync(database => database.ProviderAcquisitionJobs.AsNoTracking()
            .SingleAsync(job => job.RequestFormatId == formatId));

    private static ExternalProviderJobStatus Waiting(
        string jobId, ProviderAuthorizationState state, DateTimeOffset? expiresAtUtc) => new(
        jobId, ProviderAcquisitionJobLifecycleState.Waiting, "awaiting-eligibility",
        new ProviderInteraction("external-action", "Waiting.", null, true, null), null, null, 0,
        new ProviderAuthorization(state, ExpiresAtUtc: expiresAtUtc));
}

/// <summary>A copy that requires approval is never fetched by the background pass, however well it matches.</summary>
[TestClass]
public sealed class ExternalProviderApprovalRequiredRecheckEndpointTests
{
    [TestMethod]
    public async Task TheScheduledRecheckNeitherSubmitsNorOffersACopyRequiringApproval()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        harness.Client.Script = search =>
        [
            WaitingRecheckClient.Identifier("approval-1", search) with
            {
                Acquisition = new ProviderCandidateAcquisition(true, ProviderCandidateAvailability.Conditional)
            }
        ];
        var request = await harness.RequestHobbitAsync();

        await harness.RecheckAsync();

        Assert.IsEmpty(harness.Client.SubmittedCandidates);
        Assert.AreEqual(0, await harness.ReadAsync(database =>
            database.RequestReviewCandidates.CountAsync(item => item.RequestId == request.Id)));

        // The same copy without the requirement is fetched, so the requirement is what stopped it.
        harness.Client.Script = search => [WaitingRecheckClient.Identifier("ordinary-1", search)];
        await harness.MakeEverythingDueAsync();
        await harness.RecheckAsync();
        CollectionAssert.AreEqual(new List<string> { "ordinary-1" }, harness.Client.SubmittedCandidates);
    }
}
