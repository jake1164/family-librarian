using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Providers;
using FamilyLibrarian.SampleProvider;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyLibrarian.Infrastructure.Tests.Providers;

/// <summary>
/// The supervised-acquisition contract (docs/04 §6 and §8c): the real client against the sample provider's simulated
/// supervised source, and the client's reading of malformed or hostile answers, which must always give less permission.
/// </summary>
[TestClass]
public sealed class ExternalProviderApprovalContractTests
{
    private const string WhenFree = "when-free";
    private const string AllowCost = "allow-cost";

    private static readonly string[] SupervisedFeatures = ["fallback-search", "approval-control"];
    private static readonly string[] BothActions = [WhenFree, AllowCost];
    private static readonly string[] OverrideOnly = [AllowCost];
    private static readonly string[] ApprovedThenSubmitted = ["approved", "submitted"];
    private static readonly string[] OnlyB = ["b"];
    private static readonly string[] OnlyOk = ["ok"];
    private static readonly string[] ExpectedRefusalCodes =
        ["CONFIRMATION_REQUIRED", "ACKNOWLEDGEMENT_REQUIRED", "OFFER_CHANGED", "ACTION_NOT_ALLOWED"];
    private static readonly string[] ApprovedOverriddenSubmitted =
        ["approved", "overridden", "submitted"];
    private static readonly ExternalProviderClient Client = new(new PlainHttpClientFactory());

    [TestMethod]
    public async Task TheSupervisedCopyIsOfferedOnlyToFallbackAndAdministratorSearches()
    {
        await using var provider = await RunningSample.StartAsync();

        var manifest = await Client.GetManifestAsync(provider.Url, null, CancellationToken.None);
        CollectionAssert.IsSubsetOf(
            SupervisedFeatures, manifest.Capabilities.Features.ToArray());

        Assert.IsEmpty(await SearchAsync(provider));
        foreach (var candidate in new[]
        {
            (await SearchAsync(provider, fallback: true)).Single(),
            (await SearchAsync(provider, administratorInitiated: true)).Single()
        })
        {
            Assert.IsTrue(candidate.Acquisition!.RequiresApproval);
            Assert.AreEqual(ProviderCandidateAvailability.Conditional, candidate.Acquisition.Availability);
            Assert.AreEqual(ProviderCostState.Incurred, candidate.Acquisition.Cost!.State);
        }
    }

    [TestMethod]
    public async Task WithoutTheSwitchNothingAboutTheSampleProviderChanges()
    {
        await using var provider = await RunningSample.StartAsync(supervised: false);

        var manifest = await Client.GetManifestAsync(provider.Url, null, CancellationToken.None);

        CollectionAssert.DoesNotContain(manifest.Capabilities.Features.ToArray(), "approval-control");
        CollectionAssert.DoesNotContain(manifest.Capabilities.Features.ToArray(), "fallback-search");
        Assert.IsEmpty(await SearchAsync(provider, fallback: true));
        Assert.AreEqual(HttpStatusCode.NotFound, (await provider.PostAsync("/test/supervised/reset")).StatusCode);
    }

    [TestMethod]
    public async Task AcquiringDownloadsNothingAndOffersTheChoicesForApproval()
    {
        await using var provider = await RunningSample.StartAsync();
        var jobId = await AcquireAsync(provider);

        var status = await StatusAsync(provider, jobId);

        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Waiting, status.State);
        Assert.AreEqual("approval", status.Interaction!.Type);
        Assert.AreEqual(ProviderAuthorizationState.None, status.Authorization!.State);
        Assert.IsFalse(status.Authorization.HoldsFormat);
        CollectionAssert.AreEqual(
            BothActions, status.Interaction.Approval!.Actions.Select(action => action.Id).ToArray());
        Assert.IsNull(status.Interaction.Approval.Actions[0].Acknowledgement);
        Assert.IsFalse(status.Interaction.Approval.Actions[0].AllowsCost);
        Assert.IsNotNull(status.Interaction.Approval.Actions[1].Acknowledgement);
        Assert.AreEqual("https://source.example.test/items/salt-orchard", status.Interaction.Link!.Uri.ToString());
        await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => Client.ListOutputsAsync(provider.Url, null, jobId, CancellationToken.None));
    }

    [TestMethod]
    public async Task AFreeOnlyApprovalWaitsThroughACountedCopyAndDownloadsOnceItIsFree()
    {
        await using var provider = await RunningSample.StartAsync(stageMilliseconds: 50);
        var jobId = await AcquireAsync(provider);
        var offer = (await StatusAsync(provider, jobId)).Interaction!.Approval!;

        var approved = await ApproveAsync(provider, jobId, offer.OfferId, WhenFree);

        Assert.AreEqual(ProviderApprovalResultKind.Applied, approved.Kind);
        var waiting = approved.Status!;
        Assert.AreEqual("external-action", waiting.Interaction!.Type);
        Assert.AreEqual(ProviderAuthorizationState.Active, waiting.Authorization!.State);
        Assert.IsTrue(waiting.Authorization.HoldsFormat);
        Assert.IsFalse(waiting.Authorization.AllowsCost);
        Assert.AreNotEqual(offer.OfferId, waiting.Interaction.Approval!.OfferId);
        CollectionAssert.AreEqual(
            OverrideOnly, waiting.Interaction.Approval.Actions.Select(action => action.Id).ToArray());

        // Time passing alone never downloads a counted copy.
        await Task.Delay(200);
        Assert.AreEqual(
            ProviderAcquisitionJobLifecycleState.Waiting, (await StatusAsync(provider, jobId)).State);

        await provider.SetCostAsync("none");
        var completed = await PollUntilAsync(provider, jobId, ProviderAcquisitionJobLifecycleState.Completed);

        Assert.AreEqual(ProviderAuthorizationState.Submitted, completed.Authorization!.State);
        Assert.IsFalse(completed.Authorization.HoldsFormat);
        CollectionAssert.AreEqual(
            ApprovedThenSubmitted, completed.Events!.Select(entry => entry.Type).ToArray());
        Assert.AreEqual(ProviderCostState.None, completed.Events![1].ObservedCost!.State);
        Assert.IsNotEmpty(await Client.ListOutputsAsync(provider.Url, null, jobId, CancellationToken.None));
    }

    [TestMethod]
    [DataRow("incurred")]
    [DataRow("unknown")]
    public async Task AFreeOnlyApprovalNeverDownloadsACountedOrUnreadableCost(string cost)
    {
        await using var provider = await RunningSample.StartAsync(stageMilliseconds: 20);
        await provider.SetCostAsync(cost);
        var jobId = await AcquireAsync(provider);
        var offer = (await StatusAsync(provider, jobId)).Interaction!.Approval!;

        await ApproveAsync(provider, jobId, offer.OfferId, WhenFree);
        await Task.Delay(150);
        var status = await StatusAsync(provider, jobId);

        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Waiting, status.State);
        Assert.AreEqual(ProviderAuthorizationState.Active, status.Authorization!.State);
    }

    [TestMethod]
    public async Task RefusalsAreDefiniteAndApproveNothing()
    {
        await using var provider = await RunningSample.StartAsync();
        var jobId = await AcquireAsync(provider);
        var offer = (await StatusAsync(provider, jobId)).Interaction!.Approval!;

        var unconfirmed = await ApproveAsync(provider, jobId, offer.OfferId, WhenFree, confirmed: false);
        var unacknowledged = await ApproveAsync(provider, jobId, offer.OfferId, AllowCost);
        var stale = await ApproveAsync(provider, jobId, "offer-999", WhenFree);
        var unknownAction = await ApproveAsync(provider, jobId, offer.OfferId, "something-else");

        CollectionAssert.AreEqual(
            ExpectedRefusalCodes,
            new[] { unconfirmed, unacknowledged, stale, unknownAction }.Select(result => result.Code).ToArray());
        Assert.IsTrue(new[] { unconfirmed, unacknowledged, stale, unknownAction }
            .All(result => result.Kind == ProviderApprovalResultKind.Refused && result.Status is null));
        Assert.AreEqual(
            ProviderAuthorizationState.None, (await StatusAsync(provider, jobId)).Authorization!.State);
    }

    [TestMethod]
    public async Task AChangedCostWithdrawsTheOfferThatShowedTheOldOne()
    {
        await using var provider = await RunningSample.StartAsync();
        var jobId = await AcquireAsync(provider);
        var offer = (await StatusAsync(provider, jobId)).Interaction!.Approval!;

        await provider.SetCostAsync("unknown");
        var result = await ApproveAsync(provider, jobId, offer.OfferId, AllowCost, acknowledged: true);

        Assert.AreEqual("OFFER_CHANGED", result.Code);
    }

    [TestMethod]
    public async Task AnOverrideReplacesTheWaitingApprovalAndReplayingTheEarlierOneChangesNothing()
    {
        await using var provider = await RunningSample.StartAsync(stageMilliseconds: 60_000);
        var jobId = await AcquireAsync(provider);
        var first = (await StatusAsync(provider, jobId)).Interaction!.Approval!.OfferId;
        var waiting = (await ApproveAsync(provider, jobId, first, WhenFree)).Status!;

        var overridden = (await ApproveAsync(
            provider, jobId, waiting.Interaction!.Approval!.OfferId, AllowCost, acknowledged: true)).Status!;
        var replay = await ApproveAsync(provider, jobId, first, WhenFree);

        Assert.AreEqual(ProviderAuthorizationState.Submitted, overridden.Authorization!.State);
        Assert.IsTrue(overridden.Authorization.AllowsCost);
        Assert.AreEqual(ProviderApprovalResultKind.Applied, replay.Kind);
        Assert.AreEqual(ProviderAuthorizationState.Submitted, replay.Status!.Authorization!.State);
        Assert.AreEqual(AllowCost, replay.Status.Authorization.ActionId);
        CollectionAssert.AreEqual(
            ApprovedOverriddenSubmitted,
            replay.Status.Events!.Select(entry => entry.Type).ToArray());
    }

    [TestMethod]
    public async Task ExpiryDownloadsNothingAndReplayingTheApprovalDoesNotReopenIt()
    {
        await using var provider = await RunningSample.StartAsync(
            stageMilliseconds: 60_000, approvalWindowMilliseconds: 100);
        var jobId = await AcquireAsync(provider);
        var offer = (await StatusAsync(provider, jobId)).Interaction!.Approval!.OfferId;
        await ApproveAsync(provider, jobId, offer, WhenFree);

        await Task.Delay(200);
        await provider.SetCostAsync("none");
        var expired = await StatusAsync(provider, jobId);
        var replay = await ApproveAsync(provider, jobId, offer, WhenFree);

        foreach (var status in new[] { expired, replay.Status! })
        {
            Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Failed, status.State);
            Assert.AreEqual("AUTHORIZATION_EXPIRED", status.Error!.Code);
            Assert.AreEqual(ProviderAuthorizationState.Ended, status.Authorization!.State);
            Assert.IsFalse(status.Events!.Any(entry => entry.Type == "submitted"));
        }
    }

    [TestMethod]
    public async Task AWithdrawnApprovalReleasesItsHoldAndNeedsANewChoice()
    {
        await using var provider = await RunningSample.StartAsync(stageMilliseconds: 60_000);
        var jobId = await AcquireAsync(provider);
        var offer = (await StatusAsync(provider, jobId)).Interaction!.Approval!.OfferId;
        await ApproveAsync(provider, jobId, offer, WhenFree);

        await provider.PostAsync("/test/supervised/invalidate");
        var withdrawn = await StatusAsync(provider, jobId);
        await provider.SetCostAsync("none");
        var replay = (await ApproveAsync(provider, jobId, offer, WhenFree)).Status!;

        foreach (var status in new[] { withdrawn, replay })
        {
            Assert.AreEqual("approval", status.Interaction!.Type);
            Assert.AreEqual(ProviderAuthorizationState.Ended, status.Authorization!.State);
            Assert.IsFalse(status.Authorization.HoldsFormat);
        }
    }

    [TestMethod]
    public async Task OnlyOneApprovalMayBePendingAtATime()
    {
        await using var provider = await RunningSample.StartAsync(stageMilliseconds: 60_000);
        var first = await AcquireAsync(provider);
        var second = await AcquireAsync(provider);
        await ApproveAsync(
            provider, first, (await StatusAsync(provider, first)).Interaction!.Approval!.OfferId, WhenFree);

        var refused = await ApproveAsync(
            provider, second, (await StatusAsync(provider, second)).Interaction!.Approval!.OfferId, WhenFree);

        Assert.AreEqual(ProviderApprovalResultKind.Refused, refused.Kind);
        Assert.AreEqual("APPROVAL_LIMIT_REACHED", refused.Code);
    }

    [TestMethod]
    public async Task CheckNowSubmitsAnEligibleCopy()
    {
        await using var provider = await RunningSample.StartAsync(stageMilliseconds: 60_000);
        var jobId = await AcquireAsync(provider);
        await ApproveAsync(
            provider, jobId, (await StatusAsync(provider, jobId)).Interaction!.Approval!.OfferId, WhenFree);
        await provider.SetCostAsync("none");

        var result = await Client.CheckAcquireAsync(provider.Url, null, jobId, CancellationToken.None);

        Assert.AreEqual(ProviderApprovalResultKind.Applied, result.Kind);
        Assert.AreEqual(ProviderAuthorizationState.Submitted, result.Status!.Authorization!.State);
    }

    [TestMethod]
    public async Task CheckNowTooSoonIsThrottledWithARetryTime()
    {
        await using var provider = await RunningSample.StartAsync(
            stageMilliseconds: 60_000, checkSpacingMilliseconds: 60_000);
        var jobId = await AcquireAsync(provider);
        await ApproveAsync(
            provider, jobId, (await StatusAsync(provider, jobId)).Interaction!.Approval!.OfferId, WhenFree);

        var result = await Client.CheckAcquireAsync(provider.Url, null, jobId, CancellationToken.None);

        Assert.AreEqual(ProviderApprovalResultKind.Throttled, result.Kind);
        Assert.IsTrue(result.RetryAfterSeconds is > 0 and <= 60);
    }

    [TestMethod]
    public async Task CancellingAWaitingApprovalDownloadsNothing()
    {
        await using var provider = await RunningSample.StartAsync(stageMilliseconds: 60_000);
        var jobId = await AcquireAsync(provider);
        await ApproveAsync(
            provider, jobId, (await StatusAsync(provider, jobId)).Interaction!.Approval!.OfferId, WhenFree);

        await Client.CancelAcquireAsync(provider.Url, null, jobId, CancellationToken.None);
        await provider.SetCostAsync("none");
        var status = await StatusAsync(provider, jobId);

        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Cancelled, status.State);
        Assert.AreEqual(ProviderAuthorizationState.Ended, status.Authorization!.State);
        Assert.IsFalse(status.Events!.Any(entry => entry.Type == "submitted"));
    }

    [TestMethod]
    [DataRow(400)]
    [DataRow(401)]
    [DataRow(404)]
    [DataRow(409)]
    public async Task AClientErrorMeansTheApprovalWasNotApplied(int status)
    {
        var result = await ApproveAgainstAsync((HttpStatusCode)status, """{"code":"SOMETHING","message":"No."}""");

        Assert.AreEqual(ProviderApprovalResultKind.Refused, result.Kind);
        Assert.AreEqual("SOMETHING", result.Code);
    }

    [TestMethod]
    public async Task ARefusalWithAnUnreadableBodyIsStillARefusal() =>
        Assert.AreEqual(
            ProviderApprovalResultKind.Refused,
            (await ApproveAgainstAsync(HttpStatusCode.Conflict, "<html>")).Kind);

    [TestMethod]
    [DataRow(408, "{}")]
    [DataRow(500, "{}")]
    [DataRow(503, "{}")]
    [DataRow(200, "<html>")]
    [DataRow(200, "[]")]
    public async Task AnUnknownOutcomeThrowsSoItIsNeverTakenForARefusal(int status, string body) =>
        await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => ApproveAgainstAsync((HttpStatusCode)status, body));

    [TestMethod]
    public async Task FallbackIsSentOnlyWhenAskedFor()
    {
        var sent = new List<JsonNode>();
        var client = new ExternalProviderClient(new HandlerClientFactory(async request =>
        {
            sent.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync())!);
            return Respond(HttpStatusCode.OK, """{"candidates":[]}""");
        }));

        await client.SearchAsync("http://provider.invalid", null, Request(), CancellationToken.None);
        await client.SearchAsync(
            "http://provider.invalid", null, Request() with { Fallback = true }, CancellationToken.None);

        Assert.IsFalse(sent[0].AsObject().ContainsKey("fallback"));
        Assert.IsTrue(sent[1]["fallback"]!.GetValue<bool>());
        Assert.IsFalse(sent[1].AsObject().ContainsKey("administratorInitiated"));
    }

    [TestMethod]
    [DataRow("{}", true)]
    [DataRow("""{"requiresApproval":"false"}""", true)]
    [DataRow("""{"requiresApproval":null}""", true)]
    [DataRow("\"nothing\"", true)]
    [DataRow("""{"requiresApproval":false}""", false)]
    public void AnAcquisitionObjectRequiresApprovalUnlessItSaysExactlyOtherwise(string json, bool expected) =>
        Assert.AreEqual(
            expected, ExternalProviderClient.ParseCandidateAcquisition(JsonNode.Parse(json))!.RequiresApproval);

    [TestMethod]
    [DataRow("""{"requiresVip":true}""", true)]
    [DataRow("""{"requiresVip":"true"}""", false)]
    [DataRow("{}", false)]
    public void AReleaseIsAVipOneOnlyWhenTheSourceSaysExactlyThat(string json, bool expected) =>
        Assert.AreEqual(
            expected, ExternalProviderClient.ParseCandidateAcquisition(JsonNode.Parse(json))!.RequiresVip);

    [TestMethod]
    public void ACandidateWithoutAnAcquisitionObjectIsUnchanged() =>
        Assert.IsNull(ExternalProviderClient.ParseCandidateAcquisition(null));

    [TestMethod]
    [DataRow("""{"state":"free"}""")]
    [DataRow("""{"state":0}""")]
    [DataRow("{}")]
    [DataRow("0")]
    public void AnUnreadableCostIsUnknownNeverFree(string json) =>
        Assert.AreEqual(ProviderCostState.Unknown, ExternalProviderClient.ParseCost(JsonNode.Parse(json))!.State);

    [TestMethod]
    public void AnActionWhoseConsentTextCannotBeShownInFullIsNotOffered()
    {
        var tooLong = new string('x', ExternalProviderClient.MaxConsentTextLength + 1);
        // One character short of the limit followed by a two-unit character: trimming it would pass as complete.
        var straddling = new string('x', ExternalProviderClient.MaxConsentTextLength - 1) + "\U0001F4DA";
        var manyWarnings = new JsonArray(Enumerable
            .Range(0, ExternalProviderClient.MaxApprovalWarnings + 1)
            .Select(index => (JsonNode)JsonValue.Create($"warning {index}"))
            .ToArray());

        foreach (var broken in new[]
        {
            Action("a", acknowledgement: tooLong),
            Action("a", acknowledgement: straddling),
            Action("a", acknowledgement: "   "),
            Action("a", warnings: new JsonArray(tooLong)),
            Action("a", warnings: new JsonArray(1)),
            Action("a", warnings: manyWarnings)
        })
        {
            var offer = ExternalProviderClient.ParseApprovalOffer(Interaction(broken, Action("b")));
            CollectionAssert.AreEqual(OnlyB, offer!.Actions.Select(action => action.Id).ToArray());
        }
    }

    [TestMethod]
    public void ConsentTextAtTheLimitIsKeptWhole()
    {
        var exact = new string('x', ExternalProviderClient.MaxConsentTextLength);

        var offer = ExternalProviderClient.ParseApprovalOffer(Interaction(Action("a", acknowledgement: exact)));

        Assert.AreEqual(exact, offer!.Actions.Single().Acknowledgement);
    }

    [TestMethod]
    public void AnActionMustSayWhetherItAllowsACostAndHaveAUsableNameAndLabel()
    {
        var noCostFlag = Action("a");
        noCostFlag.Remove("allowsCost");
        var textFlag = Action("c");
        textFlag["allowsCost"] = "false";

        var offer = ExternalProviderClient.ParseApprovalOffer(Interaction(
            noCostFlag, textFlag, Action("has space"), Action("d", label: " "), Action("ok")));

        CollectionAssert.AreEqual(OnlyOk, offer!.Actions.Select(action => action.Id).ToArray());
    }

    [TestMethod]
    public void AnOfferIsWithdrawnWhenItsChoicesCannotBeToldApartOrConfirmed()
    {
        Assert.IsNull(ExternalProviderClient.ParseApprovalOffer(Interaction(Action("a"), Action("a"))));

        var unreadableConfirmation = Interaction(Action("a"));
        unreadableConfirmation["confirmation"] =
            new string('x', ExternalProviderClient.MaxConsentTextLength + 1);
        Assert.IsNull(ExternalProviderClient.ParseApprovalOffer(unreadableConfirmation));

        var badOfferId = Interaction(Action("a"));
        badOfferId["offerId"] = "not an id";
        Assert.IsNull(ExternalProviderClient.ParseApprovalOffer(badOfferId));

        Assert.IsNull(ExternalProviderClient.ParseApprovalOffer(Interaction()));
    }

    [TestMethod]
    [DataRow("https://user:secret@source.example.test/item")]
    [DataRow("https://source.example.test/item?key=secret")]
    [DataRow("https://source.example.test/item#session")]
    [DataRow("ftp://source.example.test/item")]
    [DataRow("javascript:alert(1)")]
    [DataRow("/relative/item")]
    public void ALinkThatCouldCarryASecretOrRunCodeIsDropped(string url) =>
        Assert.IsNull(ExternalProviderClient.ParseActionLink(new JsonObject { ["url"] = url }));

    [TestMethod]
    [DataRow("""{"state":"approved-ish"}""")]
    [DataRow("""{"state":7}""")]
    [DataRow("{}")]
    [DataRow("\"active\"")]
    public void AnUnreadableAuthorizationKeepsCompetingDownloadsHeld(string json)
    {
        var authorization = ExternalProviderClient.ParseAuthorization(JsonNode.Parse(json))!;

        Assert.AreEqual(ProviderAuthorizationState.Uncertain, authorization.State);
        Assert.IsTrue(authorization.HoldsFormat);
    }

    [TestMethod]
    public void MalformedEventsAreSkippedAndOnlyTheNewestAreKept()
    {
        var events = new JsonArray();
        for (var index = 0; index < ExternalProviderClient.MaxJobEvents + 5; index++)
        {
            events.Add(new JsonObject
            {
                ["id"] = $"event-{index}", ["at"] = "2026-12-01T10:00:00Z", ["type"] = "approved"
            });
        }

        events.Add(new JsonObject { ["id"] = "no-time", ["type"] = "approved" });
        events.Add(JsonValue.Create("not an object"));

        var parsed = ExternalProviderClient.ParseJobEvents(events)!;

        Assert.IsLessThanOrEqualTo(ExternalProviderClient.MaxJobEvents, parsed.Count);
        Assert.AreEqual($"event-{ExternalProviderClient.MaxJobEvents + 4}", parsed[^1].Id);
    }

    private static JsonObject Action(
        string id, string label = "Approve", string? acknowledgement = null, JsonArray? warnings = null)
    {
        var action = new JsonObject { ["id"] = id, ["label"] = label, ["allowsCost"] = true };
        if (acknowledgement is not null)
        {
            action["acknowledgement"] = acknowledgement;
        }

        if (warnings is not null)
        {
            action["warnings"] = warnings.DeepClone();
        }

        return action;
    }

    private static JsonObject Interaction(params JsonObject[] actions) => new()
    {
        ["offerId"] = "offer-1",
        ["actions"] = new JsonArray(actions.Select(action => (JsonNode)action).ToArray())
    };

    private static ExternalProviderSearchRequest Request() => new(
        Guid.NewGuid(), RequestMediaType.Ebook,
        new ExternalProviderWorkEvidence("The Salt Orchard", null, [], [], []));

    private static Task<IReadOnlyList<ExternalProviderCandidate>> SearchAsync(
        RunningSample provider, bool fallback = false, bool administratorInitiated = false) =>
        Client.SearchAsync(
            provider.Url, null,
            Request() with { Fallback = fallback, AdministratorInitiated = administratorInitiated },
            CancellationToken.None);

    private static async Task<string> AcquireAsync(RunningSample provider)
    {
        var submission = await Client.SubmitAcquireAsync(
            provider.Url, null,
            new ExternalAcquireRequest(
                Guid.NewGuid(), "supervised-salt-orchard", null, null, RequestMediaType.Ebook),
            Guid.NewGuid().ToString("N"), CancellationToken.None);
        return submission.JobId!;
    }

    private static Task<ExternalProviderJobStatus> StatusAsync(RunningSample provider, string jobId) =>
        Client.GetAcquireStatusAsync(provider.Url, null, jobId, CancellationToken.None);

    private static Task<ProviderApprovalResult> ApproveAsync(
        RunningSample provider, string jobId, string offerId, string actionId,
        bool confirmed = true, bool acknowledged = false) =>
        Client.ApproveAcquireAsync(
            provider.Url, null, jobId, new ProviderApprovalRequest(offerId, actionId, confirmed, acknowledged),
            CancellationToken.None);

    private static async Task<ExternalProviderJobStatus> PollUntilAsync(
        RunningSample provider, string jobId, ProviderAcquisitionJobLifecycleState expected)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var status = await StatusAsync(provider, jobId);
            if (status.State == expected)
            {
                return status;
            }

            await Task.Delay(20, limit.Token);
        }
    }

    private static Task<ProviderApprovalResult> ApproveAgainstAsync(HttpStatusCode status, string body) =>
        new ExternalProviderClient(new HandlerClientFactory(_ => Task.FromResult(Respond(status, body))))
            .ApproveAcquireAsync(
                "http://provider.invalid", null, "job-1",
                new ProviderApprovalRequest("offer-1", WhenFree, true, false), CancellationToken.None);

    private static HttpResponseMessage Respond(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class PlainHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class HandlerClientFactory(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond)
        : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(respond));

        private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
        }
    }

    /// <summary>A fresh sample provider per test: its simulated source holds state that a test changes.</summary>
    private sealed class RunningSample(WebApplication app, string url) : IAsyncDisposable
    {
        private readonly HttpClient _control = new() { BaseAddress = new Uri(url) };

        public string Url { get; } = url;

        public static async Task<RunningSample> StartAsync(
            bool supervised = true, int stageMilliseconds = 1000, int approvalWindowMilliseconds = 3_600_000,
            int checkSpacingMilliseconds = 0)
        {
            var app = SampleProviderHost.Build(
            [
                "--urls=http://127.0.0.1:0",
                $"--SampleProvider:SupervisedFixtures={supervised}",
                $"--SampleProvider:JobStageMilliseconds={stageMilliseconds}",
                $"--SampleProvider:ApprovalWindowMilliseconds={approvalWindowMilliseconds}",
                $"--SampleProvider:CheckSpacingMilliseconds={checkSpacingMilliseconds}"
            ]);
            await app.StartAsync();
            return new RunningSample(
                app, app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
        }

        public Task<HttpResponseMessage> PostAsync(string path) => _control.PostAsync(path, null);

        public async Task SetCostAsync(string state) =>
            (await PostAsync($"/test/supervised/cost/{state}")).EnsureSuccessStatusCode();

        public async ValueTask DisposeAsync()
        {
            _control.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
