// One-shot expected-value arrays in assertions are clearer inline than as static fields; CA1861 targets repeated calls.
#pragma warning disable CA1861
using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// The host's provider-activity endpoint (77-12 / FL-77-02) over a real PostgreSQL ledger: administrator-only, validated,
/// the latest outcome per source/format/mode, a grouped, filtered, paged history, and the raw ledger left untouched.
/// </summary>
[TestClass]
public sealed class ProviderActivityEndpointTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static async Task<(Guid RequestId, Guid Ebook, Guid Audiobook)> CreateRequestAsync(HttpClient client, string slug = "the-hobbit")
    {
        client.DefaultRequestHeaders.Remove(AntiforgeryTokenEndpoint.HeaderName);
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(client));
        var resolve = await client.PostAsync($"/api/v1/catalog/candidates/demo/{slug}/resolve", content: null);
        resolve.EnsureSuccessStatusCode();
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        var created = await client.PostAsJsonAsync(
            "/api/v1/requests/", new CreateBookRequestRequest(work!.Id, ["Ebook", "Audiobook"], null, false, false));
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var request = (await created.Content.ReadFromJsonAsync<BookRequestResponse>())!;
        return (
            request.Id,
            request.Formats.Single(format => format.MediaType == "Ebook").FormatId,
            request.Formats.Single(format => format.MediaType == "Audiobook").FormatId);
    }

    private static async Task SeedAsync(WebTestFixture fixture, Action<AppDbContext> seed)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        seed(database);
        await database.SaveChangesAsync();
    }

    private static ProviderAttempt Attempt(
        Guid request, Guid format, string provider, ProviderAttemptOutcome outcome, int minutes, string summary,
        DateTimeOffset? next = null, bool empty = false)
    {
        var attempt = new ProviderAttempt(request, format, provider, outcome, summary, Start.AddMinutes(minutes), next);
        return empty ? attempt.AsConclusivelyEmpty() : attempt;
    }

    private static async Task<ProviderActivityResponse> ActivityAsync(HttpClient admin, Guid request, string query = "") =>
        (await admin.GetFromJsonAsync<ProviderActivityResponse>(
            $"/api/v1/admin/requests/{request}/provider-activity{query}"))!;

    private static string EntriesPath(Guid request, ProviderHistoryGroupResponse group, string query = "") =>
        $"/api/v1/admin/requests/{request}/provider-activity/groups/{group.Id}/entries?through={group.LastEntryId}{query}";

    private static async Task<ProviderHistoryEntriesResponse> EntriesAsync(
        HttpClient admin, Guid request, ProviderHistoryGroupResponse group, string query = "") =>
        (await admin.GetFromJsonAsync<ProviderHistoryEntriesResponse>(EntriesPath(request, group, query)))!;

    /// <summary>Gives a row a chosen id, so a test can put rows at one instant in a known order.</summary>
    private static ProviderAttempt WithId(ProviderAttempt attempt, string id)
    {
        typeof(ProviderAttempt).GetProperty(nameof(ProviderAttempt.Id))!.SetValue(attempt, Guid.Parse(id));
        return attempt;
    }

    [TestMethod]
    public async Task OnlyAnAdministratorCanReadItAndAnUnknownRequestIsNotFound()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, _, _) = await CreateRequestAsync(reader);
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString);
        using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var admin = await fixture.CreateAdminClientAsync();

        var path = $"/api/v1/admin/requests/{requestId}/provider-activity";
        Assert.IsTrue((await anonymous.GetAsync(path)).StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await reader.GetAsync(path)).StatusCode, "Even the requester who owns the request.");
        Assert.AreEqual(HttpStatusCode.OK, (await admin.GetAsync(path)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/admin/requests/{Guid.NewGuid()}/provider-activity")).StatusCode);
    }

    [TestMethod]
    [DataRow("outcome=1", "outcome")]
    [DataRow("outcome=Failed,NoMatch", "outcome")]
    [DataRow("outcome=Nope", "outcome")]
    [DataRow("page=0", "page")]
    [DataRow("page=-2", "page")]
    [DataRow("pageSize=10", "pageSize")]
    [DataRow("pageSize=101", "pageSize")]
    [DataRow("format=not-a-guid", "format")]
    public async Task AnInvalidFilterOrPageIsRefusedWithTheReason(string query, string field)
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, _, _) = await CreateRequestAsync(reader);
        using var admin = await fixture.CreateAdminClientAsync();

        var response = await admin.GetAsync($"/api/v1/admin/requests/{requestId}/provider-activity?{query}");

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        StringAssert.Contains((await response.Content.ReadAsStringAsync()).ToLowerInvariant(), field.ToLowerInvariant());
        Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.GetAsync(
            $"/api/v1/admin/requests/{requestId}/provider-activity?provider={new string('x', 101)}")).StatusCode);
    }

    [TestMethod]
    public async Task LatestRowsAreOnePerSourceAndFormatAndSeparateFromTheGroupedFilteredHistory()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, ebook, audiobook) = await CreateRequestAsync(reader);
        var retryAt = Start.AddHours(9);
        await SeedAsync(fixture, database =>
        {
            database.ExternalProviders.Add(new ExternalProvider("example-source", "Example Source", "https://source.example", Start));
            // Eight identical conclusive "nothing" lookups, then one failure, for the ebook at the external source.
            for (var index = 0; index < 8; index++)
            {
                database.ProviderAttempts.Add(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.NoMatch, index * 10, "Nothing eligible.", empty: true));
            }

            database.ProviderAttempts.Add(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.Failed, 100, "The source timed out.", retryAt));
            database.ProviderAttempts.Add(Attempt(requestId, audiobook, "example-source", ProviderAttemptOutcome.CandidatesFound, 50, "One copy offered."));
            database.ProviderAttempts.Add(Attempt(requestId, ebook, "gutendex", ProviderAttemptOutcome.NoMatch, 60, "No high-confidence copy."));
        });
        using var admin = await fixture.CreateAdminClientAsync();

        var activity = await ActivityAsync(admin, requestId);

        Assert.HasCount(3, activity.Latest, "Ebook at two sources and the audiobook at one.");
        var ebookExternal = activity.Latest.Single(item => item.MediaType == "Ebook" && item.ProviderId == "example-source");
        Assert.AreEqual("Failed", ebookExternal.Outcome);
        Assert.AreEqual("Example Source", ebookExternal.ProviderName);
        Assert.AreEqual("Normal", ebookExternal.Mode);
        Assert.AreEqual(Start.AddMinutes(100), ebookExternal.LastRecordedAtUtc);
        Assert.AreEqual(Start.AddMinutes(70), ebookExternal.LastCompleteAnswerAtUtc, "The last conclusive answer, not the failure.");
        Assert.AreEqual("EligibleFrom", ebookExternal.NextCheck);
        Assert.AreEqual(retryAt, ebookExternal.NextCheckAtUtc);
        Assert.AreEqual(9, ebookExternal.RecordedCount);
        var gutenberg = activity.Latest.Single(item => item.ProviderId == "gutendex");
        Assert.AreEqual("Project Gutenberg", gutenberg.ProviderName);
        Assert.IsNull(gutenberg.LastCompleteAnswerAtUtc, "A bare nothing-found is an attempt, not an answer.");
        Assert.AreEqual("NoneRecorded", gutenberg.NextCheck);

        Assert.AreEqual(11, activity.History.TotalRecords);
        Assert.AreEqual(4, activity.History.TotalGroups, "The eight identical lookups are one line.");
        var repeated = activity.History.Groups.Single(group => group.Count == 8);
        Assert.AreEqual("NoMatch", repeated.Outcome);
        var members = await EntriesAsync(admin, requestId, repeated);
        Assert.AreEqual(8, members.Total);
        Assert.HasCount(8, members.Entries.Select(entry => entry.Id).Distinct().ToArray());
        Assert.AreEqual(Start.AddMinutes(100), activity.History.Groups[0].LastAtUtc, "Newest first.");

        // The filters narrow the history only; the latest rows stay as they were.
        var failedOnly = await ActivityAsync(admin, requestId, "?outcome=Failed");
        Assert.AreEqual(1, failedOnly.History.TotalGroups);
        Assert.HasCount(3, failedOnly.Latest);
        var audiobookOnly = await ActivityAsync(admin, requestId, $"?format={audiobook}");
        Assert.AreEqual(1, audiobookOnly.History.TotalGroups);
        var sourceAndFormat = await ActivityAsync(admin, requestId, $"?provider=example-source&format={ebook}");
        Assert.AreEqual(2, sourceAndFormat.History.TotalGroups);
        var none = await ActivityAsync(admin, requestId, "?provider=nobody");
        Assert.AreEqual(0, none.History.TotalGroups);
        Assert.HasCount(3, none.Latest);
        CollectionAssert.AreEquivalent(new[] { "example-source", "gutendex" }, none.History.Options.Providers.Select(item => item.ProviderId).ToArray(),
            "Options come from the whole history so a filter can be changed again.");
    }

    [TestMethod]
    public async Task HistoryIsPagedAtTwentyFiveWithTheOfferedSizesAndALastPageForOneBeyondTheEnd()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, ebook, _) = await CreateRequestAsync(reader);
        await SeedAsync(fixture, database =>
        {
            for (var index = 0; index < 60; index++)
            {
                database.ProviderAttempts.Add(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.Failed, index, $"Failure number {index}."));
            }
        });
        using var admin = await fixture.CreateAdminClientAsync();

        var first = await ActivityAsync(admin, requestId);
        Assert.AreEqual(25, first.History.PageSize);
        Assert.AreEqual(25, first.History.Groups.Count);
        Assert.AreEqual(60, first.History.TotalGroups);
        Assert.AreEqual("Failure number 59.", first.History.Groups[0].Summary);
        var third = await ActivityAsync(admin, requestId, "?page=3");
        Assert.AreEqual(10, third.History.Groups.Count);
        Assert.AreEqual(3, (await ActivityAsync(admin, requestId, "?page=40")).History.Page, "Past the end shows the last page.");
        Assert.AreEqual(50, (await ActivityAsync(admin, requestId, "?pageSize=50")).History.Groups.Count);
        Assert.AreEqual(1, first.Latest.Count, "Sixty rows, still one source on one format.");
        Assert.AreEqual(60, first.Latest[0].RecordedCount);
    }

    [TestMethod]
    public async Task ASupervisedSearchOfTheCurrentCycleIsItsOwnRowAndAnEarlierCyclesIsNotShown()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, ebook, audiobook) = await CreateRequestAsync(reader);
        using var admin = await fixture.CreateAdminClientAsync();
        var asked = (await admin.GetFromJsonAsync<AdminBookRequestResponse>($"/api/v1/admin/requests/{requestId}"))!.Request.RequestedAtUtc;
        var source = new ExternalProvider("example-source", "Example Source", "https://source.example", Start);
        var providerId = source.Id;
        await SeedAsync(fixture, database =>
        {
            database.ExternalProviders.Add(source);
            database.ProviderAttempts.Add(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.NoMatch, 0, "Normal lookup found nothing.", empty: true));
            var answered = new SupervisedSearch(requestId, ebook, providerId, "example-source", asked, Start);
            answered.Complete("[{}]", 2, Start.AddMinutes(30));
            database.SupervisedSearches.Add(answered);
            var failing = new SupervisedSearch(requestId, audiobook, providerId, "example-source", asked, Start);
            failing.Fail("The source refused the search.", TimeSpan.FromMinutes(15), Start.AddMinutes(40));
            database.SupervisedSearches.Add(failing);
            var earlierAsk = new SupervisedSearch(requestId, ebook, providerId, "example-source", asked.AddDays(-10), Start);
            earlierAsk.Complete("[{}]", 9, Start.AddMinutes(50));
            database.SupervisedSearches.Add(earlierAsk);
        });

        var activity = await ActivityAsync(admin, requestId);

        Assert.HasCount(3, activity.Latest);
        var found = activity.Latest.Single(item => item.Mode == "Supervised" && item.MediaType == "Ebook");
        Assert.AreEqual("2 copies were found.", found.Summary, "Not the earlier cycle's nine.");
        Assert.AreEqual("NotAutomatic", found.NextCheck);
        var failed = activity.Latest.Single(item => item.Mode == "Supervised" && item.MediaType == "Audiobook");
        Assert.AreEqual("Failed", failed.Outcome);
        Assert.IsNull(failed.LastCompleteAnswerAtUtc);
        Assert.AreEqual("RetryDue", failed.NextCheck);
        Assert.AreEqual(Start.AddMinutes(55), failed.NextCheckAtUtc);
        Assert.AreEqual(1, activity.History.TotalGroups, "Supervised searches keep one record each, so only the normal lookup is history.");
    }

    [TestMethod]
    public async Task TheRawLedgerEndpointStillReturnsEveryRowAndNothingIsRemoved()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, ebook, _) = await CreateRequestAsync(reader);
        await SeedAsync(fixture, database =>
        {
            for (var index = 0; index < 12; index++)
            {
                database.ProviderAttempts.Add(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.NoMatch, index, "Nothing.", empty: true));
            }
        });
        using var admin = await fixture.CreateAdminClientAsync();

        var grouped = await ActivityAsync(admin, requestId);
        var raw = (await admin.GetFromJsonAsync<ProviderAttemptResponse[]>($"/api/v1/admin/requests/{requestId}/provider-attempts"))!;

        Assert.AreEqual(1, grouped.History.TotalGroups);
        Assert.HasCount(12, raw);
        CollectionAssert.AreEquivalent(
            raw.Select(row => row.Id).ToArray(), (await EntriesAsync(admin, requestId, grouped.History.Groups.Single())).Entries.Select(entry => entry.Id).ToArray(),
            "Grouping folds the display, not the evidence: every raw row is reachable through the group.");
    }

    // ---- the conclusive lookup that is recorded as Failed ----------------------------------------------------------------

    [TestMethod]
    public async Task AConclusiveFailedLookupIsAnAnswerAndALaterOrdinaryFailureLeavesItIntact()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, ebook, _) = await CreateRequestAsync(reader);
        await SeedAsync(fixture, database =>
        {
            database.ProviderAttempts.Add(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.Failed, 10, "Every copy offered was tried.", empty: true));
            database.ProviderAttempts.Add(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.Failed, 20, "Every copy offered was tried."));
        });
        using var admin = await fixture.CreateAdminClientAsync();

        var activity = await ActivityAsync(admin, requestId);

        var latest = activity.Latest.Single();
        Assert.AreEqual("Failed", latest.Outcome, "A finished search is not a successful acquisition.");
        Assert.AreEqual(Start.AddMinutes(20), latest.LastRecordedAtUtc);
        Assert.AreEqual(Start.AddMinutes(10), latest.LastCompleteAnswerAtUtc, "The ordinary failure is an attempt and does not replace the answer.");
        Assert.AreEqual(2, activity.History.TotalGroups, "Same words and outcome, but an answer is not an attempt.");
        Assert.IsFalse(activity.History.Groups[0].CompleteAnswer);
        Assert.IsTrue(activity.History.Groups[1].CompleteAnswer);
        var entries = await EntriesAsync(admin, requestId, activity.History.Groups[1]);
        Assert.IsTrue(entries.Entries.Single().CompleteAnswer, "The entry uses the same rule as the grouping.");
    }

    // ---- bounded history: a repeat group's members are read a page at a time --------------------------------------------

    [TestMethod]
    public async Task ALargeRepeatGroupIsOneBoundedLineAndItsMembersAreReadAPageAtATime()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, ebook, _) = await CreateRequestAsync(reader);
        const int Members = 1017;
        var expected = new List<(DateTimeOffset At, Guid Id)>();
        await SeedAsync(fixture, database =>
        {
            for (var index = 0; index < Members; index++)
            {
                var row = Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.NoMatch, index, "Nothing eligible.", empty: true);
                database.ProviderAttempts.Add(row);
                expected.Add((row.AttemptedAtUtc, row.Id));
            }
        });
        using var admin = await fixture.CreateAdminClientAsync();

        var response = await admin.GetAsync($"/api/v1/admin/requests/{requestId}/provider-activity");
        var json = await response.Content.ReadAsStringAsync();
        var activity = (await response.Content.ReadFromJsonAsync<ProviderActivityResponse>())!;

        var group = activity.History.Groups.Single();
        Assert.AreEqual(Members, group.Count);
        Assert.AreEqual(Members, activity.History.TotalRecords);
        Assert.IsLessThan(4096, json.Length, "A thousand lookups folded into one line do not make the response grow.");
        Assert.IsFalse(json.Contains(expected[5].Id.ToString(), StringComparison.OrdinalIgnoreCase), "No middle member is in the history page.");
        Assert.AreEqual(Members, activity.Latest.Single().RecordedCount);

        var newestFirst = expected.OrderByDescending(item => item.At).Select(item => item.Id).ToArray();
        var first = await EntriesAsync(admin, requestId, group);
        Assert.AreEqual(25, first.PageSize);
        Assert.HasCount(25, first.Entries);
        Assert.AreEqual(Members, first.Total);
        Assert.AreEqual(1, first.Page);
        CollectionAssert.AreEqual(newestFirst.Take(25).ToArray(), first.Entries.Select(entry => entry.Id).ToArray(), "Newest first.");

        // Walk every page at the largest size: nothing is skipped or repeated, and no page exceeds its size.
        var seen = new List<Guid>();
        for (var page = 1; ; page++)
        {
            var current = await EntriesAsync(admin, requestId, group, $"&page={page}&pageSize=100");
            Assert.IsLessThanOrEqualTo(100, current.Entries.Count);
            Assert.AreEqual(page, current.Page);
            seen.AddRange(current.Entries.Select(entry => entry.Id));
            if (seen.Count >= Members)
            {
                break;
            }
        }

        CollectionAssert.AreEqual(newestFirst, seen.ToArray(), "Every record is reachable, once, newest first.");
        var lastPage = await EntriesAsync(admin, requestId, group, "&page=999&pageSize=100");
        Assert.AreEqual(11, lastPage.Page, "Past the end shows the last page.");
        Assert.HasCount(17, lastPage.Entries);
    }

    [TestMethod]
    public async Task AGroupsMembersAreOnlyTheRunBetweenItsEndsNotTheNeighboursInTheSameStream()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, ebook, audiobook) = await CreateRequestAsync(reader);
        await SeedAsync(fixture, database =>
        {
            for (var index = 0; index < 3; index++)
            {
                database.ProviderAttempts.Add(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.Failed, index, "Timed out."));
            }

            for (var index = 0; index < 40; index++)
            {
                database.ProviderAttempts.Add(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.NoMatch, 10 + index, "Nothing.", empty: true));
                // Another format and another source interleave with the run and never break or join it.
                database.ProviderAttempts.Add(Attempt(requestId, audiobook, "example-source", ProviderAttemptOutcome.NoMatch, 10 + index, "Nothing.", empty: true));
                database.ProviderAttempts.Add(Attempt(requestId, ebook, "other-source", ProviderAttemptOutcome.NoMatch, 10 + index, "Nothing.", empty: true));
            }

            for (var index = 0; index < 2; index++)
            {
                database.ProviderAttempts.Add(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.Failed, 100 + index, "Timed out."));
            }
        });
        using var admin = await fixture.CreateAdminClientAsync();

        var history = (await ActivityAsync(admin, requestId)).History;

        Assert.AreEqual(5, history.TotalGroups, "Failed(2), NoMatch(40), Failed(3), plus the other format and the other source.");
        var run = history.Groups.Single(group => group.Count == 40 && group.ProviderId == "example-source" && group.RequestFormatId == ebook);
        var members = await EntriesAsync(admin, requestId, run, "&pageSize=100");
        Assert.AreEqual(40, members.Total);
        Assert.HasCount(40, members.Entries);
        Assert.IsTrue(members.Entries.All(entry => entry.AttemptedAtUtc >= Start.AddMinutes(10) && entry.AttemptedAtUtc <= Start.AddMinutes(49)));
        var failedPair = history.Groups.Single(group => group.Count == 2);
        Assert.AreEqual(2, (await EntriesAsync(admin, requestId, failedPair)).Entries.Count);
    }

    [TestMethod]
    public async Task RowsAtTheSameInstantAreSplitAtTheirIdOrderBothByTheHistoryAndByTheRangeRead()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, ebook, _) = await CreateRequestAsync(reader);
        // One instant, ids in a known order: the failure sorts first, then two identical lookups, then a later identical one.
        await SeedAsync(fixture, database =>
        {
            database.ProviderAttempts.Add(WithId(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.Failed, 5, "Timed out."), "00000000-0000-0000-0000-000000000001"));
            database.ProviderAttempts.Add(WithId(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.NoMatch, 5, "Nothing.", empty: true), "00000000-0000-0000-0000-000000000002"));
            database.ProviderAttempts.Add(WithId(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.NoMatch, 5, "Nothing.", empty: true), "00000000-0000-0000-0000-000000000003"));
            database.ProviderAttempts.Add(WithId(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.NoMatch, 9, "Nothing.", empty: true), "00000000-0000-0000-0000-000000000000"));
            // A high first byte: where a mixed-endian order would put it first.
            database.ProviderAttempts.Add(WithId(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.NoMatch, 9, "Nothing.", empty: true), "ff000000-0000-0000-0000-000000000000"));
        });
        using var admin = await fixture.CreateAdminClientAsync();

        var history = (await ActivityAsync(admin, requestId)).History;

        Assert.AreEqual(2, history.TotalGroups);
        var run = history.Groups[0];
        Assert.AreEqual(4, run.Count);
        Assert.AreEqual(Guid.Parse("00000000-0000-0000-0000-000000000002"), run.Id);
        Assert.AreEqual(Guid.Parse("ff000000-0000-0000-0000-000000000000"), run.LastEntryId);
        var members = await EntriesAsync(admin, requestId, run);
        CollectionAssert.AreEqual(
            new[]
            {
                Guid.Parse("ff000000-0000-0000-0000-000000000000"), Guid.Parse("00000000-0000-0000-0000-000000000000"),
                Guid.Parse("00000000-0000-0000-0000-000000000003"), Guid.Parse("00000000-0000-0000-0000-000000000002")
            },
            members.Entries.Select(entry => entry.Id).ToArray(),
            "The failure at the same instant (a smaller id) is not a member; the order is time then id, newest first.");
        Assert.AreEqual(4, members.Total);
    }

    [TestMethod]
    public async Task TheGroupEntriesEndpointIsAdministratorOnlyValidatedAndNeverReadsAnotherRequestOrStream()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, ebook, audiobook) = await CreateRequestAsync(reader);
        var (otherRequestId, otherEbook, _) = await CreateRequestAsync(reader, "a-wrinkle-in-time");
        var mine = new List<ProviderAttempt>();
        var theirs = new List<ProviderAttempt>();
        var audio = new List<ProviderAttempt>();
        await SeedAsync(fixture, database =>
        {
            for (var index = 0; index < 3; index++)
            {
                mine.Add(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.NoMatch, index, "Nothing.", empty: true));
                theirs.Add(Attempt(otherRequestId, otherEbook, "example-source", ProviderAttemptOutcome.NoMatch, index, "Nothing.", empty: true));
                audio.Add(Attempt(requestId, audiobook, "example-source", ProviderAttemptOutcome.NoMatch, index, "Nothing.", empty: true));
            }

            database.ProviderAttempts.AddRange(mine);
            database.ProviderAttempts.AddRange(theirs);
            database.ProviderAttempts.AddRange(audio);
        });
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString);
        using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var admin = await fixture.CreateAdminClientAsync();
        var group = (await ActivityAsync(admin, requestId)).History.Groups.Single(item => item.RequestFormatId == ebook);
        var path = EntriesPath(requestId, group);

        Assert.IsTrue((await anonymous.GetAsync(path)).StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await reader.GetAsync(path)).StatusCode, "Even the requester who owns the request.");
        Assert.AreEqual(HttpStatusCode.OK, (await admin.GetAsync(path)).StatusCode);

        var basePath = $"/api/v1/admin/requests/{requestId}/provider-activity/groups/{group.Id}/entries";
        Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.GetAsync(basePath)).StatusCode, "The newest record id is required.");
        Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.GetAsync($"{basePath}?through={group.LastEntryId}&page=0")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.GetAsync($"{basePath}?through={group.LastEntryId}&pageSize=7")).StatusCode);

        var otherRequestRows = theirs.OrderBy(row => row.AttemptedAtUtc).ToArray();
        var audioRows = audio.OrderBy(row => row.AttemptedAtUtc).ToArray();
        string Probe(Guid request, Guid from, Guid through) =>
            $"/api/v1/admin/requests/{request}/provider-activity/groups/{from}/entries?through={through}";
        Assert.AreEqual(HttpStatusCode.NotFound,
            (await admin.GetAsync(Probe(requestId, otherRequestRows[0].Id, otherRequestRows[2].Id))).StatusCode, "Another request's records.");
        Assert.AreEqual(HttpStatusCode.NotFound,
            (await admin.GetAsync(Probe(requestId, group.Id, otherRequestRows[2].Id))).StatusCode, "One end from another request.");
        Assert.AreEqual(HttpStatusCode.NotFound,
            (await admin.GetAsync(Probe(requestId, group.Id, audioRows[2].Id))).StatusCode, "Another format of the same request.");
        Assert.AreEqual(HttpStatusCode.NotFound,
            (await admin.GetAsync(Probe(requestId, group.LastEntryId, group.Id))).StatusCode, "Ends in the wrong order.");
        Assert.AreEqual(HttpStatusCode.NotFound, (await admin.GetAsync(Probe(requestId, Guid.NewGuid(), group.LastEntryId))).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await admin.GetAsync(Probe(Guid.NewGuid(), group.Id, group.LastEntryId))).StatusCode);
    }

    [TestMethod]
    public async Task TheLatestRowsDoNotDependOnWhichHistoryPageOrFilterIsAsked()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, ebook, audiobook) = await CreateRequestAsync(reader);
        await SeedAsync(fixture, database =>
        {
            for (var index = 0; index < 90; index++)
            {
                database.ProviderAttempts.Add(Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.Failed, index, $"Failure {index}."));
            }

            database.ProviderAttempts.Add(Attempt(requestId, audiobook, "other-source", ProviderAttemptOutcome.CandidatesFound, 5, "One copy."));
        });
        using var admin = await fixture.CreateAdminClientAsync();

        var everything = await ActivityAsync(admin, requestId);
        foreach (var query in new[] { "?page=2", "?page=4&pageSize=25", "?outcome=Acquired", $"?format={audiobook}", "?provider=nobody", "?pageSize=100&page=9" })
        {
            var other = await ActivityAsync(admin, requestId, query);
            CollectionAssert.AreEqual(everything.Latest.Select(item => (item.ProviderId, item.Outcome, item.Summary, item.RecordedCount)).ToArray(),
                other.Latest.Select(item => (item.ProviderId, item.Outcome, item.Summary, item.RecordedCount)).ToArray(), query);
            Assert.IsLessThanOrEqualTo(other.History.PageSize, other.History.Groups.Count, query);
        }
    }

    [TestMethod]
    public async Task TheResponseCarriesNoRequesterFactsAndTheRequesterRoutesGainNoProviderActivity()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var reader = await fixture.CreateUserClientAsync();
        var (requestId, ebook, _) = await CreateRequestAsync(reader);
        await SeedAsync(fixture, database => database.ProviderAttempts.Add(
            Attempt(requestId, ebook, "example-source", ProviderAttemptOutcome.NoMatch, 0, "Nothing.", empty: true)));
        using var admin = await fixture.CreateAdminClientAsync();

        var json = await (await admin.GetAsync($"/api/v1/admin/requests/{requestId}/provider-activity")).Content.ReadAsStringAsync();
        Assert.IsFalse(json.Contains('@', StringComparison.Ordinal), "No requester e-mail address.");
        Assert.IsFalse(json.Contains("Reader", StringComparison.Ordinal), "No requester name.");
        Assert.IsFalse(json.Contains(requestId.ToString(), StringComparison.OrdinalIgnoreCase), "Not even the request id is repeated.");
        Assert.AreEqual(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/v1/requests/{requestId}/provider-activity")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/v1/me/requests/{requestId}/provider-activity")).StatusCode);
    }
}
