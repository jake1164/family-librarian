using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Providers;

namespace FamilyLibrarian.Infrastructure.Tests.Providers;

/// <summary>
/// Persistent approvals (docs/04 §8c): the real client reading job statuses a provider produced, the choices those
/// statuses may offer, and the reading of missing or malformed evidence, which must always give less permission.
/// </summary>
[TestClass]
public sealed class ExternalProviderPersistentApprovalContractTests
{
    private const string BaseUrl = "http://provider.test";
    private const string Headroom = "ack-account-headroom";

    private static readonly string[] BothChoices = ["when-free", "allow-cost"];
    private static readonly string[] FiniteChoices = ["when-free", "override-cost"];

    private static readonly JsonObject Fixtures = (JsonObject)JsonNode.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Providers", "Fixtures", "fetch-3d0aa6b-approval.json")))!;

    [TestMethod]
    public async Task APersistentOfferStatesTheExactCeilingOnTheCountedChoiceOnly()
    {
        var status = await ReadAsync("offered");

        Assert.AreEqual(ProviderApprovalProfile.Persistent, status.Authorization!.Profile);
        var (offer, ceilingMissing) = Usable(status);
        Assert.IsFalse(ceilingMissing);
        CollectionAssert.AreEqual(BothChoices, offer!.Actions.Select(action => action.Id).ToArray());
        Assert.IsNull(offer.Actions[0].MaxCostBytes);
        Assert.AreEqual(5_000_000, offer.Actions[1].MaxCostBytes);
    }

    [TestMethod]
    public async Task TheAccountConfirmationIsASeparateChoiceBesideTheApprovalAlreadyGiven()
    {
        var status = await ReadAsync("approvedHeld");

        Assert.AreEqual(ProviderAuthorizationState.Active, status.Authorization!.State);
        Assert.AreEqual("allow-cost", status.Authorization.ActionId);
        Assert.AreEqual(5_000_000, status.Authorization.MaxCostBytes);
        Assert.IsNull(status.Authorization.ExpiresAtUtc);
        Assert.AreEqual("account-headroom", status.Authorization.Hold!.Code);
        Assert.IsFalse(status.Authorization.Hold.Automatic);
        Assert.AreEqual(ProviderJobApprovalHold.ActionNeeded, ProviderApprovalTerms.HoldKind(status.Authorization));

        var action = Usable(status).Offer!.Actions.Single();
        Assert.AreEqual(Headroom, action.Id);
        Assert.AreEqual("account-headroom", action.Acknowledges);
        Assert.IsFalse(action.AllowsCost);
        Assert.IsNotNull(action.Acknowledgement);
    }

    [TestMethod]
    public async Task OnceConfirmedNothingMoreIsAskedAndTheNextCheckIsReported()
    {
        var status = await ReadAsync("confirmed");

        Assert.IsNull(status.Authorization!.Hold);
        Assert.AreEqual("allow-cost", status.Authorization.ActionId);
        Assert.AreEqual(ProviderJobApprovalHold.None, ProviderApprovalTerms.HoldKind(status.Authorization));
        Assert.IsNull(Usable(status).Offer);
        Assert.IsNotNull(status.Interaction!.NextCheckAtUtc);
        Assert.IsTrue(status.Interaction.Check!.Available);
    }

    [TestMethod]
    [DataRow("rateLimited", "2026-12-02T12:25:00+00:00", null)]
    [DataRow("failedCheck", "2026-12-02T12:15:00+00:00", "2026-12-02T12:00:00+00:00")]
    public async Task ACheckThatReadNothingIsStillACheckAndRefreshesNoCost(string name, string next, string? costRead)
    {
        var status = await ReadAsync(name);

        Assert.AreEqual(ProviderJobApprovalHold.Automatic, ProviderApprovalTerms.HoldKind(status.Authorization));
        var newest = status.Events!.Last(entry => entry.Type == "checked");
        Assert.AreEqual(DateTimeOffset.Parse("2026-12-02T12:10:00+00:00", System.Globalization.CultureInfo.InvariantCulture), newest.AtUtc);
        Assert.IsNull(newest.ObservedCost);
        Assert.AreEqual(
            costRead,
            status.Events!.LastOrDefault(entry => entry.ObservedCost is not null)?.ObservedCost!.ObservedAtUtc?.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture));
        Assert.IsFalse(status.Interaction!.Check!.Available);
        Assert.AreEqual(next, status.Interaction.Check.AvailableAtUtc!.Value.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture));
        Assert.IsNull(Usable(status).Offer);
    }

    [TestMethod]
    public async Task AnUnconfirmedSubmissionIsUncertainAndStillHoldsTheFormat()
    {
        var status = await ReadAsync("uncertain");

        Assert.AreEqual(ProviderAcquisitionJobLifecycleState.Running, status.State);
        Assert.AreEqual(ProviderAuthorizationState.Uncertain, status.Authorization!.State);
        Assert.IsTrue(status.Authorization.HoldsFormat);
        Assert.AreEqual("submission-unconfirmed", status.Authorization.Hold!.Code);
        Assert.AreEqual(ProviderJobApprovalHold.None, ProviderApprovalTerms.HoldKind(status.Authorization));
    }

    [TestMethod]
    public async Task AFiniteOfferNeedsNoCeilingAndStaysAsItWas()
    {
        var status = await ReadAsync("finiteOffered");

        Assert.AreEqual(ProviderApprovalProfile.Finite, status.Authorization!.Profile);
        var (offer, ceilingMissing) = Usable(status);
        Assert.IsFalse(ceilingMissing);
        CollectionAssert.AreEqual(FiniteChoices, offer!.Actions.Select(action => action.Id).ToArray());
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("1.5")]
    [DataRow("\"5000000\"")]
    [DataRow("true")]
    [DataRow("1e400")]
    public async Task ACountedPersistentChoiceWithoutAValidCeilingIsWithheld(string? ceiling)
    {
        var status = await ReadAsync("offered", job =>
        {
            var counted = (JsonObject)job["interaction"]!["actions"]![1]!;
            counted.Remove("maxCostBytes");
            if (ceiling is not null)
            {
                counted["maxCostBytes"] = JsonNode.Parse(ceiling);
            }
        });

        var (offer, ceilingMissing) = Usable(status);

        Assert.IsTrue(ceilingMissing);
        Assert.AreEqual("when-free", offer!.Actions.Single().Id);
    }

    [TestMethod]
    [DataRow("\"forever\"")]
    [DataRow("7")]
    public async Task AnUnrecognisedProfileGetsTheRestrictionsOfAPersistentOneAndNoneOfItsPermissions(string profile)
    {
        var offered = await ReadAsync("offered", job =>
        {
            job["authorization"]!["profile"] = JsonNode.Parse(profile);
            ((JsonObject)job["interaction"]!["actions"]![1]!).Remove("maxCostBytes");
        });
        var held = await ReadAsync("approvedHeld", job => job["authorization"]!["profile"] = JsonNode.Parse(profile));

        Assert.AreEqual(ProviderApprovalProfile.Unreadable, offered.Authorization!.Profile);
        Assert.AreEqual("when-free", Usable(offered).Offer!.Actions.Single().Id);
        Assert.IsEmpty(Usable(held).Offer!.Actions);
    }

    [TestMethod]
    public async Task AMissingProfileIsNeverPersistenceEvenWithoutAnExpiry()
    {
        var status = await ReadAsync("approvedHeld", job => ((JsonObject)job["authorization"]!).Remove("profile"));

        Assert.AreEqual(ProviderApprovalProfile.Finite, status.Authorization!.Profile);
        Assert.IsNull(status.Authorization.ExpiresAtUtc);
        Assert.IsEmpty(Usable(status).Offer!.Actions);
    }

    [TestMethod]
    [DataRow("no-hold")]
    [DataRow("automatic-hold")]
    [DataRow("other-code")]
    [DataRow("not-approved")]
    [DataRow("allows-cost")]
    [DataRow("no-statement")]
    [DataRow("unreadable-code")]
    public async Task AnAccountConfirmationIsOfferedOnlyForTheExactHoldItAnswers(string change)
    {
        var status = await ReadAsync("approvedHeld", job =>
        {
            var authorization = (JsonObject)job["authorization"]!;
            var action = (JsonObject)job["interaction"]!["actions"]![0]!;
            switch (change)
            {
                case "no-hold": authorization.Remove("hold"); break;
                case "automatic-hold": authorization["hold"]!["automatic"] = true; break;
                case "other-code": authorization["hold"]!["code"] = "something-else"; break;
                case "not-approved": authorization["state"] = "none"; break;
                case "allows-cost": action["allowsCost"] = true; break;
                case "no-statement": action.Remove("acknowledgement"); break;
                default: action["acknowledges"] = "not a code"; break;
            }
        });

        Assert.IsFalse(Usable(status).Offer?.Actions.Any(action => action.Id == Headroom) ?? false);
    }

    [TestMethod]
    public async Task NothingReplacesAPersistentApprovalAlreadyGiven()
    {
        var status = await ReadAsync("approvedHeld", job => job["interaction"]!["actions"]!.AsArray().Add(
            JsonNode.Parse("""{"id":"allow-cost","label":"Approve again","allowsCost":true,"maxCostBytes":9000000}""")));

        Assert.AreEqual(Headroom, Usable(status).Offer!.Actions.Single().Id);
    }

    [TestMethod]
    [DataRow("\"later\"")]
    [DataRow("{}")]
    [DataRow("""{"code":"account-headroom"}""")]
    [DataRow("""{"automatic":true}""")]
    [DataRow("""{"code":"rate-limited","automatic":"true"}""")]
    public async Task AHoldThatCannotBeReadStaysAHoldThatNeedsAPerson(string hold)
    {
        var status = await ReadAsync("approvedHeld", job => job["authorization"]!["hold"] = JsonNode.Parse(hold));

        Assert.IsNotNull(status.Authorization!.Hold);
        Assert.AreEqual(ProviderJobApprovalHold.ActionNeeded, ProviderApprovalTerms.HoldKind(status.Authorization));
        Assert.IsEmpty(Usable(status).Offer!.Actions);
    }

    [TestMethod]
    public async Task AnUnreadableAuthorizationKeepsTheHoldOnTheFormat()
    {
        var status = await ReadAsync("approvedHeld", job => job["authorization"] = "approved");

        Assert.AreEqual(ProviderAuthorizationState.Uncertain, status.Authorization!.State);
        Assert.AreEqual(ProviderApprovalProfile.Unreadable, status.Authorization.Profile);
        Assert.IsTrue(status.Authorization.HoldsFormat);
        Assert.IsEmpty(Usable(status).Offer!.Actions);
    }

    [TestMethod]
    [DataRow("""{"state":"none","countedFraction":"0"}""")]
    [DataRow("""{"state":"none","countedFraction":-0.5}""")]
    [DataRow("""{"state":"none","countedFraction":1e400}""")]
    [DataRow("""{"state":"incurred","countedFraction":2}""")]
    [DataRow("""{"state":"none","countedFraction":1}""")]
    [DataRow("""{"state":"none","bytes":10}""")]
    [DataRow("""{"state":"incurred","countedFraction":0}""")]
    public async Task CostEvidenceThatIsMalformedOrContradictsItselfIsUnknownAndNeverFree(string cost)
    {
        var status = await ReadAsync("countedRead", job => job["events"]![2]!["observedCost"] = JsonNode.Parse(cost));

        var read = status.Events![2].ObservedCost!;
        Assert.AreEqual(ProviderCostState.Unknown, read.State);
        Assert.IsNull(read.Bytes);
        Assert.IsNull(read.ObservedAtUtc);
    }

    [TestMethod]
    [DataRow("acquire-withdrawal", true, false)]
    [DataRow("acquire-withdrawal, persistent-approval", true, true)]
    [DataRow(null, false, false)]
    public async Task ASubmissionAnnouncesExactlyWhatWasNegotiatedForIt(string? header, bool withdrawal, bool persistent)
    {
        var sent = new List<string?>();
        var client = ClientAnswering(
            HttpStatusCode.Accepted, """{"jobId":"job-1","state":"queued"}""",
            request => sent.Add(request.Headers.TryGetValues("Family-Librarian-Features", out var values) ? values.Single() : null));

        await client.SubmitAcquireAsync(
            BaseUrl, null,
            new ExternalAcquireRequest(Guid.NewGuid(), "candidate", "revision-1", null, RequestMediaType.Ebook, withdrawal, persistent),
            "the-key", CancellationToken.None);

        Assert.AreEqual(header, sent.Single());
    }

    private static (ProviderApprovalOffer? Offer, bool CeilingMissing) Usable(ExternalProviderJobStatus status) =>
        ProviderApprovalTerms.Usable(status.Interaction?.Approval, status.Authorization);

    private static Task<ExternalProviderJobStatus> ReadAsync(string name, Action<JsonObject>? change = null)
    {
        var job = (JsonObject)Fixtures[name]!.DeepClone();
        change?.Invoke(job);
        // Written back as raw JSON, so an out-of-range number reaches the client exactly as a provider would send it.
        return ClientAnswering(HttpStatusCode.OK, job.ToJsonString())
            .GetAcquireStatusAsync(BaseUrl, null, "job-1", CancellationToken.None);
    }

    private static ExternalProviderClient ClientAnswering(
        HttpStatusCode status, string body, Action<HttpRequestMessage>? observe = null) =>
        new(new HandlerFactory(new StubHandler(request =>
        {
            observe?.Invoke(request);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        })));

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class HandlerFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
