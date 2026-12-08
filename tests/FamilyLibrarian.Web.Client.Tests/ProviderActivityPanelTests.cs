// One-shot expected-value arrays in assertions are clearer inline than as static fields; CA1861 targets repeated calls.
#pragma warning disable CA1861
using System.Collections.Specialized;
using System.Net;
using System.Net.Http.Json;
using System.Web;
using Bunit;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Pages.Admin;
using FamilyLibrarian.Web.Client.Requests;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

/// <summary>
/// The request page's provider activity (77-12 / FL-77-02): one compact latest row per source, format and search mode that is
/// never filtered or collapsed, with the grouped, filtered and paged history collapsed behind it. The host decides what is
/// latest, grouped and next; these tests pin what the page makes of it and that its state follows the right record.
/// </summary>
[TestClass]
public sealed class ProviderActivityPanelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid RequestId = Guid.NewGuid();
    private static readonly Guid Ebook = Guid.NewGuid();
    private static readonly Guid Audiobook = Guid.NewGuid();

    [TestMethod]
    public async Task EachSourceAndFormatIsOneCompactRowAndAnAttemptIsNeverPassedOffAsAnAnswer()
    {
        await using var context = NewContext(out var server);
        server.Activity = _ => Activity(
        [
            Latest(Ebook, "Ebook", "alpha", "Alpha", "Failed", "The source timed out.", recorded: 40, answered: 10,
                next: "EligibleFrom", nextAt: T0.AddHours(6)),
            Latest(Audiobook, "Audiobook", "alpha", "Alpha", "NoMatch", "Nothing eligible.", recorded: 20, answered: 20,
                next: "NoneRecorded"),
            Latest(Ebook, "Ebook", "beta", "Beta", "Failed", "Refused.", recorded: 30, answered: null, next: "NotApplicable"),
            Latest(Ebook, "Ebook", "alpha", "Alpha", "CandidatesFound", "2 copies were found.", mode: "Supervised",
                recorded: 15, answered: 15, next: "NotAutomatic")
        ], History([], 0));

        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId));
        cut.WaitForAssertion(() => Assert.HasCount(4, cut.FindAll("[data-latest-row]")));

        var rows = cut.FindAll("[data-latest-row]");
        var failedWithAnswer = rows[0].TextContent;
        StringAssert.Contains(failedWithAnswer, "The source timed out.");
        StringAssert.Contains(failedWithAnswer, "Last attempt");
        StringAssert.Contains(failedWithAnswer, "last complete answer");
        Assert.IsFalse(failedWithAnswer.Contains("Answered", StringComparison.Ordinal), "A failure is not an observation.");
        StringAssert.Contains(failedWithAnswer, "Earliest next check");
        StringAssert.Contains(failedWithAnswer, "not a promised time");

        StringAssert.Contains(rows[1].TextContent, "Answered ");
        StringAssert.Contains(rows[1].TextContent, "No next check time is recorded.");
        StringAssert.Contains(rows[2].TextContent, "no complete answer on record");
        Assert.IsNull(rows[2].QuerySelector("[data-next-check]"), "A row with nothing to schedule shows no next-check line.");
        StringAssert.Contains(rows[3].TextContent, "Approval source");
        StringAssert.Contains(rows[3].TextContent, "search again from the approval panel");
        Assert.AreEqual("Supervised", rows[3].GetAttribute("data-mode"));
    }

    [TestMethod]
    public async Task TheHistoryIsCollapsedByDefaultAndTheLatestRowsAreNotInsideIt()
    {
        await using var context = NewContext(out var server);
        server.Activity = _ => Activity([Latest(Ebook, "Ebook", "alpha", "Alpha", "NoMatch", "Nothing.")], History([Group("alpha", "NoMatch", 1)], 1));

        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId));
        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[data-history-group]")));

        var disclosure = cut.Find("[data-provider-history-details]");
        Assert.IsFalse(disclosure.HasAttribute("open"), "Collapsed until opened.");
        Assert.IsNull(disclosure.QuerySelector("[data-latest-row]"), "The compact rows stay outside the collapsed history.");
        Assert.IsNotNull(cut.Find("[data-provider-latest] [data-latest-row]"));
        StringAssert.Contains(disclosure.QuerySelector("summary")!.TextContent, "1 recorded lookup");
    }

    [TestMethod]
    public async Task GroupsKeepTheHostsNewestFirstOrderAndARepeatIsOneLineWhoseRecordsAreNotLoadedUntilItIsOpened()
    {
        await using var context = NewContext(out var server);
        var repeated = Group("alpha", "NoMatch", 12, summary: "Nothing eligible.");
        var single = Group("beta", "Failed", 1, summary: "Timed out.");
        server.Activity = _ => Activity([], History([single, repeated], 13));
        server.Entries = (_, _) => Task.FromResult(Entries(repeated, 1));

        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId));
        cut.WaitForAssertion(() => Assert.HasCount(2, cut.FindAll("[data-history-group]")));

        CollectionAssert.AreEqual(
            new[] { single.Id.ToString(), repeated.Id.ToString() },
            cut.FindAll("[data-history-group]").Select(item => item.GetAttribute("data-history-group")).ToArray(),
            "The page shows the order the host chose.");
        var group = cut.Find($"[data-history-group='{repeated.Id}']");
        StringAssert.Contains(group.TextContent, "repeated 12 times");
        Assert.HasCount(0, group.QuerySelectorAll("[data-history-entry]"), "Closed: nothing of the 12 is on the page yet.");
        Assert.HasCount(0, server.EntryRequests, "Nothing is asked for until the line is opened.");
        Assert.AreEqual("false", group.QuerySelector("[data-group-toggle]")!.GetAttribute("aria-expanded"));

        group.QuerySelector("[data-group-toggle]")!.Click();
        cut.WaitForAssertion(() => Assert.HasCount(12, cut.Find($"[data-history-group='{repeated.Id}']").QuerySelectorAll("[data-history-entry]")));

        group = cut.Find($"[data-history-group='{repeated.Id}']");
        Assert.AreEqual("true", group.QuerySelector("[data-group-toggle]")!.GetAttribute("aria-expanded"));
        var request = server.EntryRequests.Single();
        Assert.AreEqual(repeated.Id, request.GroupId);
        Assert.AreEqual(repeated.LastEntryId.ToString(), request.Query["through"], "The host is told the group's two ends.");
        Assert.AreEqual("1", request.Query["page"]);
        Assert.AreEqual("25", request.Query["pageSize"]);
        CollectionAssert.AreEqual(
            Entries(repeated, 1).Entries.Select(entry => entry.Id.ToString()).ToArray(),
            group.QuerySelectorAll("[data-history-entry]").Select(item => item.GetAttribute("data-history-entry")).ToArray());
        Assert.IsNull(cut.Find($"[data-history-group='{single.Id}']").QuerySelector("[data-history-entry]"), "A single result is its own evidence.");
        Assert.IsNull(cut.Find($"[data-history-group='{single.Id}']").QuerySelector("[data-group-toggle]"));
        StringAssert.Contains(cut.Find("[data-history-summary]").TextContent, "Showing 1–2 of 2 lines (13 lookups).");
    }

    [TestMethod]
    public async Task AnOpenedGroupShowsOnePageOfItsRecordsAndPagingAsksForTheNextOneOnly()
    {
        await using var context = NewContext(out var server);
        var repeated = Group("alpha", "NoMatch", 1017, summary: "Nothing eligible.");
        server.Activity = _ => Activity([], History([repeated], 1017));
        server.Entries = (_, query) => Task.FromResult(Entries(repeated, int.Parse(query["page"]!, System.Globalization.CultureInfo.InvariantCulture)));
        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId));
        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[data-history-group]")));

        cut.Find("[data-group-toggle]").Click();
        cut.WaitForAssertion(() => Assert.HasCount(25, cut.FindAll("[data-history-entry]")));

        StringAssert.Contains(cut.Find("[data-entries-summary]").TextContent, "Showing 1–25 of 1017 lookups, newest first.");
        Assert.HasCount(1, server.EntryRequests, "One page, not a thousand records.");
        cut.FindAll("[data-history-entries] button").Single(button => button.TextContent.Trim() == "2").Click();
        cut.WaitForAssertion(() => Assert.AreEqual("2", server.EntryRequests[^1].Query["page"]));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Find("[data-entries-summary]").TextContent, "Showing 26–50 of 1017"));
        Assert.HasCount(25, cut.FindAll("[data-history-entry]"));
    }

    [TestMethod]
    public async Task AnOpenGroupStaysOpenAcrossARefreshAndReadsAgainOnlyWhenTheGroupGrew()
    {
        await using var context = NewContext(out var server);
        var repeated = Group("alpha", "NoMatch", 30, summary: "Nothing eligible.");
        var other = Group("beta", "Failed", 4, summary: "Timed out.");
        server.Activity = _ => Activity([], History([other, repeated], 34));
        server.Entries = (_, query) => Task.FromResult(Entries(repeated, int.Parse(query["page"]!, System.Globalization.CultureInfo.InvariantCulture)));
        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId).Add(p => p.Revision, 1));
        cut.WaitForAssertion(() => Assert.HasCount(2, cut.FindAll("[data-history-group]")));
        cut.Find($"[data-history-group='{repeated.Id}'] [data-group-toggle]").Click();
        cut.WaitForAssertion(() => Assert.HasCount(25, cut.FindAll("[data-history-entry]")));

        // The same history again (a live refresh that changed nothing for this group): still open, not read again.
        cut.Render(parameters => parameters.Add(p => p.RequestId, RequestId).Add(p => p.Revision, 2));
        cut.WaitForAssertion(() => Assert.HasCount(2, server.Requests));
        Assert.HasCount(1, server.EntryRequests);
        Assert.HasCount(25, cut.FindAll("[data-history-entry]"));
        Assert.HasCount(1, cut.FindAll($"[data-history-group='{other.Id}']"));
        Assert.HasCount(0, cut.Find($"[data-history-group='{other.Id}']").QuerySelectorAll("[data-history-entries]"), "Opening one line never opens another.");

        // A new group arrives above it and the repeat grew by one: the open line is the same line, read again.
        var newer = Group("gamma", "Failed", 1, summary: "Refused.");
        var grown = repeated with { LastEntryId = Guid.NewGuid(), Count = 31 };
        server.Activity = _ => Activity([], History([newer, other, grown], 36));
        server.Entries = (_, query) => Task.FromResult(Entries(grown, int.Parse(query["page"]!, System.Globalization.CultureInfo.InvariantCulture)));
        cut.Render(parameters => parameters.Add(p => p.RequestId, RequestId).Add(p => p.Revision, 3));

        cut.WaitForAssertion(() => Assert.HasCount(2, server.EntryRequests));
        Assert.AreEqual(grown.LastEntryId.ToString(), server.EntryRequests[^1].Query["through"]);
        var open = cut.Find($"[data-history-group='{repeated.Id}']");
        Assert.AreEqual("true", open.QuerySelector("[data-group-toggle]")!.GetAttribute("aria-expanded"));
        Assert.HasCount(0, cut.Find($"[data-history-group='{newer.Id}']").QuerySelectorAll("[data-history-entries]"));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Find("[data-entries-summary]").TextContent, "of 31 lookups"));
    }

    [TestMethod]
    public async Task ClosingAGroupHidesItsRecordsAndAnotherRequestNeverShowsAnOpenGroupsRecords()
    {
        await using var context = NewContext(out var server);
        var repeated = Group("alpha", "NoMatch", 12, summary: "Nothing eligible.");
        server.Activity = _ => Activity([], History([repeated], 12));
        server.Entries = (_, _) => Task.FromResult(Entries(repeated, 1));
        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId).Add(p => p.Revision, 1));
        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[data-group-toggle]")));
        cut.Find("[data-group-toggle]").Click();
        cut.WaitForAssertion(() => Assert.HasCount(12, cut.FindAll("[data-history-entry]")));
        cut.Find("[data-group-toggle]").Click();
        Assert.HasCount(0, cut.FindAll("[data-history-entry]"));
        cut.Find("[data-group-toggle]").Click();
        cut.WaitForAssertion(() => Assert.HasCount(12, cut.FindAll("[data-history-entry]")));

        // Another request with a group that happens to have the same id: nothing stays open.
        var reused = repeated with { };
        server.Activity = _ => Activity([], History([reused], 12));
        cut.Render(parameters => parameters.Add(p => p.RequestId, Guid.NewGuid()).Add(p => p.Revision, 2));

        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[data-group-toggle]")));
        Assert.HasCount(0, cut.FindAll("[data-history-entry]"));
        Assert.AreEqual("false", cut.Find("[data-group-toggle]").GetAttribute("aria-expanded"), "Open state never crosses requests.");
    }

    [TestMethod]
    public async Task ASlowEarlierPageOfARepeatGroupNeverReplacesTheNewerOne()
    {
        await using var context = NewContext(out var server);
        var repeated = Group("alpha", "NoMatch", 100, summary: "Nothing eligible.");
        server.Activity = _ => Activity([], History([repeated], 100));
        var release = new TaskCompletionSource();
        server.Entries = async (_, query) =>
        {
            var page = int.Parse(query["page"]!, System.Globalization.CultureInfo.InvariantCulture);
            if (page == 2)
            {
                await release.Task;
            }

            return Entries(repeated, page);
        };
        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId));
        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[data-group-toggle]")));
        cut.Find("[data-group-toggle]").Click();
        cut.WaitForAssertion(() => Assert.HasCount(25, cut.FindAll("[data-history-entry]")));

        cut.FindAll("[data-history-entries] button").Single(button => button.TextContent.Trim() == "2").Click();   // held
        cut.FindAll("[data-history-entries] button").Single(button => button.TextContent.Trim() == "3").Click();   // answers at once
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Find("[data-entries-summary]").TextContent, "Showing 51–75"));
        var shown = cut.FindAll("[data-history-entry]").Select(item => item.GetAttribute("data-history-entry")).ToArray();
        release.SetResult();
        await Task.Delay(100);

        StringAssert.Contains(cut.Find("[data-entries-summary]").TextContent, "Showing 51–75");
        CollectionAssert.AreEqual(shown, cut.FindAll("[data-history-entry]").Select(item => item.GetAttribute("data-history-entry")).ToArray());
    }

    [TestMethod]
    public async Task AFailedReadOfARepeatGroupSaysSoAndCanBeTriedAgain()
    {
        await using var context = NewContext(out var server);
        var repeated = Group("alpha", "NoMatch", 12, summary: "Nothing eligible.");
        server.Activity = _ => Activity([], History([repeated], 12));
        var fail = true;
        server.Entries = (_, _) => fail ? throw new HttpRequestException("down") : Task.FromResult(Entries(repeated, 1));
        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId));
        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[data-group-toggle]")));

        cut.Find("[data-group-toggle]").Click();

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "These lookups could not be loaded."));
        fail = false;
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Try again").Click();
        cut.WaitForAssertion(() => Assert.HasCount(12, cut.FindAll("[data-history-entry]")));
    }

    [TestMethod]
    public async Task ChoosingAFilterAsksTheHostRestartsAtPageOneAndLeavesTheLatestRowsAlone()
    {
        await using var context = NewContext(out var server);
        var latest = new[] { Latest(Ebook, "Ebook", "alpha", "Alpha", "Failed", "Needs a look.", next: "NoneRecorded") };
        server.Activity = request => Activity(latest, History(
            request["provider"] == "beta" ? [] : [Group("alpha", "Failed", 1)], request["provider"] == "beta" ? 0 : 90,
            page: int.Parse(request["page"]!, System.Globalization.CultureInfo.InvariantCulture),
            totalGroups: request["provider"] == "beta" ? 0 : 90));

        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId));
        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[data-history-group]")));
        cut.FindAll("button").Single(button => button.GetAttribute("aria-label") == "Page 2" ||
            (button.TextContent.Trim() == "2" && button.ClassList.Contains("mud-pagination-item"))).Click();
        cut.WaitForAssertion(() => Assert.AreEqual("2", server.Requests[^1]["page"]));

        OpenSelect(cut, "Source");
        CollectionAssert.AreEqual(new[] { "All sources", "Alpha", "Beta" },
            server.Popovers.FindAll(".mud-list-item").Select(item => item.TextContent.Trim()).ToArray());
        server.Popovers.FindAll(".mud-list-item").Single(item => item.TextContent.Trim() == "Beta").Click();

        cut.WaitForAssertion(() => Assert.AreEqual("beta", server.Requests[^1]["provider"]));
        Assert.AreEqual("1", server.Requests[^1]["page"], "A filter change starts again at the first page.");
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Nothing in the history matches these filters."));
        StringAssert.Contains(cut.Markup, "The latest results above are not affected by them.");
        Assert.HasCount(1, cut.FindAll("[data-latest-row]"));
        StringAssert.Contains(cut.Find("[data-latest-row]").TextContent, "Needs a look.");

        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Clear filters").Click();
        cut.WaitForAssertion(() => Assert.IsNull(server.Requests[^1]["provider"]));
        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[data-history-group]")));
    }

    [TestMethod]
    public async Task FormatOutcomeAndPageSizeFiltersAreSentByNameAndThePageSizeOffersTwentyFiveFiftyAndOneHundred()
    {
        await using var context = NewContext(out var server);
        server.Activity = _ => Activity([], History([Group("alpha", "Failed", 1)], 1));
        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId));
        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[data-history-group]")));

        OpenSelect(cut, "Format");
        CollectionAssert.AreEqual(new[] { "All formats", "Ebook", "Audiobook" },
            server.Popovers.FindAll(".mud-list-item").Select(item => item.TextContent.Trim()).ToArray());
        server.Popovers.FindAll(".mud-list-item").Single(item => item.TextContent.Trim() == "Audiobook").Click();
        cut.WaitForAssertion(() => Assert.AreEqual(Audiobook.ToString(), server.Requests[^1]["format"]));

        OpenSelect(cut, "Outcome");
        CollectionAssert.AreEqual(new[] { "Any outcome", "Nothing found", "Failed" },
            server.Popovers.FindAll(".mud-list-item").Select(item => item.TextContent.Trim()).ToArray());
        server.Popovers.FindAll(".mud-list-item").Single(item => item.TextContent.Trim() == "Failed").Click();
        cut.WaitForAssertion(() => Assert.AreEqual("Failed", server.Requests[^1]["outcome"]));
        Assert.AreEqual(Audiobook.ToString(), server.Requests[^1]["format"], "Filters combine.");

        OpenSelect(cut, "Per page");
        CollectionAssert.AreEqual(new[] { "25", "50", "100" },
            server.Popovers.FindAll(".mud-list-item").Select(item => item.TextContent.Trim()).ToArray());
        server.Popovers.FindAll(".mud-list-item").Single(item => item.TextContent.Trim() == "50").Click();
        cut.WaitForAssertion(() => Assert.AreEqual("50", server.Requests[^1]["pageSize"]));
        Assert.AreEqual("1", server.Requests[^1]["page"]);
    }

    [TestMethod]
    public async Task ARefreshKeepsTheFiltersAndPageButAnotherRequestStartsClean()
    {
        await using var context = NewContext(out var server);
        server.Activity = _ => Activity([Latest(Ebook, "Ebook", "alpha", "Alpha", "NoMatch", "First request.")], History([Group("alpha", "NoMatch", 1)], 1));
        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId).Add(p => p.Revision, 1));
        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[data-history-group]")));
        OpenSelect(cut, "Source");
        server.Popovers.FindAll(".mud-list-item").Single(item => item.TextContent.Trim() == "Alpha").Click();
        cut.WaitForAssertion(() => Assert.AreEqual("alpha", server.Requests[^1]["provider"]));
        var before = server.Requests.Count;

        cut.Render(parameters => parameters.Add(p => p.RequestId, RequestId).Add(p => p.Revision, 2));

        cut.WaitForAssertion(() => Assert.IsGreaterThan(before, server.Requests.Count));
        Assert.AreEqual("alpha", server.Requests[^1]["provider"], "A live refresh keeps what the administrator chose.");

        var other = Guid.NewGuid();
        server.Activity = _ => Activity([Latest(Ebook, "Ebook", "gamma", "Gamma", "Failed", "Second request.")], History([], 0));
        cut.Render(parameters => parameters.Add(p => p.RequestId, other).Add(p => p.Revision, 3));

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Second request."));
        Assert.IsNull(server.Requests[^1]["provider"], "A filter never carries over to another request.");
        Assert.AreEqual("1", server.Requests[^1]["page"]);
        Assert.IsFalse(cut.Markup.Contains("First request.", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ASlowEarlierAnswerNeverReplacesANewerOne()
    {
        await using var context = NewContext(out var server);
        var release = new TaskCompletionSource();
        var calls = 0;
        server.ActivityAsync = async request =>
        {
            if (Interlocked.Increment(ref calls) == 2)
            {
                await release.Task;
                return Activity([Latest(Ebook, "Ebook", "alpha", "Alpha", "Failed", "Stale answer.")], History([], 0));
            }

            return Activity([Latest(Ebook, "Ebook", "alpha", "Alpha", "NoMatch", request["provider"] == "alpha" ? "Newest answer." : "First answer.")], History([Group("alpha", "NoMatch", 1)], 1));
        };
        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "First answer."));

        OpenSelect(cut, "Source");
        server.Popovers.FindAll(".mud-list-item").Single(item => item.TextContent.Trim() == "Alpha").Click();   // call 2: held
        OpenSelect(cut, "Outcome");
        server.Popovers.FindAll(".mud-list-item").Single(item => item.TextContent.Trim() == "Nothing found").Click();   // call 3: answers at once
        cut.WaitForAssertion(() => Assert.AreEqual(3, calls));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Newest answer."));
        release.SetResult();
        await Task.Delay(100);

        StringAssert.Contains(cut.Markup, "Newest answer.");
        Assert.IsFalse(cut.Markup.Contains("Stale answer.", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task AFailedFirstLoadIsSaidPlainlyAndAFailedRefreshKeepsWhatWasShownAndSaysItMayBeOld()
    {
        await using var context = NewContext(out var server);
        server.Activity = _ => throw new HttpRequestException("down");
        var failed = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId));
        failed.WaitForAssertion(() => StringAssert.Contains(failed.Markup, "Provider activity could not be loaded."));

        await using var other = NewContext(out var otherServer);
        otherServer.Activity = _ => Activity([Latest(Ebook, "Ebook", "alpha", "Alpha", "NoMatch", "Still here.")], History([], 0));
        var cut = other.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId).Add(p => p.Revision, 1));
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Still here."));
        otherServer.Activity = _ => throw new HttpRequestException("down");

        cut.Render(parameters => parameters.Add(p => p.RequestId, RequestId).Add(p => p.Revision, 2));

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "could not be refreshed; this may be out of date"));
        StringAssert.Contains(cut.Markup, "Still here.");
    }

    [TestMethod]
    public async Task NothingRecordedIsSaidPlainlyAndCreatesNoPager()
    {
        await using var context = NewContext(out var server);
        server.Activity = _ => Activity([], History([], 0));

        var cut = context.Render<ProviderActivityPanel>(parameters => parameters.Add(p => p.RequestId, RequestId));

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "No source has been asked about this request yet."));
        StringAssert.Contains(cut.Markup, "No lookups have been recorded yet.");
        Assert.IsFalse(cut.Markup.Contains("Provider history pages", StringComparison.Ordinal));
    }

    // ---- fixtures -----------------------------------------------------------------------------------------------------

    private static void OpenSelect(IRenderedComponent<ProviderActivityPanel> cut, string label) =>
        cut.Find($"[role='combobox'][aria-label='{label}']").MouseDown();

    private static ProviderActivityResponse Activity(IReadOnlyList<ProviderLatestOutcomeResponse> latest, ProviderHistoryResponse history) =>
        new(latest, history);

    private static ProviderLatestOutcomeResponse Latest(
        Guid format, string mediaType, string provider, string name, string outcome, string summary, string mode = "Normal",
        int recorded = 0, int? answered = null, string next = "NotApplicable", DateTimeOffset? nextAt = null) =>
        new(format, mediaType, provider, name, mode, outcome, summary, T0.AddMinutes(recorded),
            answered is { } minutes ? T0.AddMinutes(minutes) : null, next, nextAt, 1);

    private static ProviderHistoryGroupResponse Group(string provider, string outcome, int count, string summary = "Summary.") =>
        new(Guid.NewGuid(), Guid.NewGuid(), Ebook, "Ebook", provider, char.ToUpperInvariant(provider[0]) + provider[1..], outcome, summary,
            T0, T0.AddMinutes(count), count, true, null);

    /// <summary>The host's answer for one page of a group's records (25 a page), newest first, with ids that are stable per group and position.</summary>
    private static ProviderHistoryEntriesResponse Entries(ProviderHistoryGroupResponse group, int page)
    {
        var from = (page - 1) * 25;
        var take = Math.Max(0, Math.Min(25, group.Count - from));
        return new(
            [.. Enumerable.Range(from, take).Select(index => new ProviderHistoryEntryResponse(
                new Guid(index, 0, 0, group.Id.ToByteArray().AsSpan(8, 8).ToArray()), T0.AddMinutes(group.Count - index), true, null))],
            group.Count, page, 25);
    }

    private static ProviderHistoryResponse History(
        IReadOnlyList<ProviderHistoryGroupResponse> groups, int records, int page = 1, int? totalGroups = null) =>
        new(groups, totalGroups ?? groups.Count, records, page, 25,
            new ProviderHistoryOptionsResponse(
                [new("alpha", "Alpha"), new("beta", "Beta")],
                [new(Ebook, "Ebook"), new(Audiobook, "Audiobook")],
                ["NoMatch", "Failed"]));

    private static BunitContext NewContext(out FakeServer server)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var fake = new FakeServer();
        var http = new HttpClient(fake) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new AdminRequestsApiClient(http, new AntiforgeryTokenProvider(http)));
        fake.Popovers = context.Render<MudBlazor.MudPopoverProvider>();
        server = fake;
        return context;
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        public IRenderedComponent<MudBlazor.MudPopoverProvider> Popovers { get; set; } = null!;

        public Func<NameValueCollection, ProviderActivityResponse> Activity { get; set; } = _ => new([], new([], 0, 0, 1, 25, new([], [], [])));

        public Func<NameValueCollection, Task<ProviderActivityResponse>>? ActivityAsync { get; set; }

        /// <summary>The answer to a repeat group's records; absent means the host does not know the group.</summary>
        public Func<Guid, NameValueCollection, Task<ProviderHistoryEntriesResponse>>? Entries { get; set; }

        public List<NameValueCollection> Requests { get; } = [];

        public List<(Guid GroupId, NameValueCollection Query)> EntryRequests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/provider-activity", StringComparison.Ordinal))
            {
                var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
                lock (Requests)
                {
                    Requests.Add(query);
                }

                var body = ActivityAsync is { } asynchronous ? await asynchronous(query) : Activity(query);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
            }

            if (request.RequestUri.AbsolutePath.Contains("/provider-activity/groups/", StringComparison.Ordinal) &&
                request.RequestUri.AbsolutePath.EndsWith("/entries", StringComparison.Ordinal))
            {
                var segments = request.RequestUri.AbsolutePath.Split('/');
                var groupId = Guid.Parse(segments[^2]);
                var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
                lock (EntryRequests)
                {
                    EntryRequests.Add((groupId, query));
                }

                if (Entries is null)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(await Entries(groupId, query)) };
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/search-variants", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<SearchVariantSummaryResponse>()) };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
