using System.Net;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Infrastructure.Publishing;
using Microsoft.Extensions.Logging.Abstractions;

namespace FamilyLibrarian.Infrastructure.Tests.Publishing;

/// <summary>
/// HTTP/Atom-plumbing coverage for <see cref="CwaCatalogClient"/> -- ISBN
/// query ordering, feed parsing, and delegation to
/// <see cref="IBookMatchService"/>. Matching-decision edge cases (unwanted
/// variants, author conflicts, ambiguity) are covered directly against
/// <see cref="DeterministicBookMatcher"/> in DeterministicBookMatcherTests.
/// </summary>
[TestClass]
public sealed class CwaCatalogClientTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 31, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] MobyFallbackSearchQueries = ["Moby Dick", "Moby"];
    private static readonly string[] MobyRecentBooksFallbackRequests = ["Moby Dick", "Moby", "Dick", "recent-books"];

    [TestMethod]
    public async Task NoOpdsConfiguredReturnsNoMatch()
    {
        var context = new TestContext();
        context.SettingsStore.Exists = false;

        var result = await context.Client.FindBookIdAsync("Debt of Honor", "Tom Clancy", [], CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.NoMatch, result.Decision);
    }

    [TestMethod]
    public async Task ASingleTitleAndAuthorMatchReturnsItsBookId()
    {
        var context = ConfiguredContext();
        context.Handler.Responses["Debt of Honor"] =
            Feed(("Debt of Honor", "Tom Clancy", "42"));

        var result = await context.Client.FindBookIdAsync("Debt of Honor", "Tom Clancy", [], CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.Match, result.Decision);
        Assert.AreEqual("42", result.MatchedId);
    }

    [TestMethod]
    public async Task ACwaCatalogTitleWithPunctuationAndASubtitleReturnsItsBookId()
    {
        var context = ConfiguredContext();
        context.Handler.Responses["Moby Dick"] =
            Feed(("Moby-Dick; or, The Whale", "Melville, Herman", "2"));

        var result = await context.Client.FindBookIdAsync("Moby Dick", "Herman Melville", [], CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.Match, result.Decision);
        Assert.AreEqual("2", result.MatchedId);
    }

    [TestMethod]
    public async Task ALiteralCwaSearchMissFallsBackToAPunctuationIndependentTitleToken()
    {
        var context = ConfiguredContext();
        // CWA uses a literal SQL substring search: "Moby Dick" does not find
        // its "Moby-Dick; or, The Whale" title, but "Moby" does.
        context.Handler.Responses["Moby"] =
            Feed(("Moby-Dick; or, The Whale", "Herman Melville", "2"));

        var result = await context.Client.FindBookIdAsync("Moby Dick", "Herman Melville", [], CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.Match, result.Decision);
        Assert.AreEqual("2", result.MatchedId);
        CollectionAssert.AreEqual(
            MobyFallbackSearchQueries,
            context.Handler.RequestedUris.Select(uri => Uri.UnescapeDataString(uri.Segments[^1])).ToArray());
    }

    [TestMethod]
    public async Task ATitleSearchMissFallsBackToTheRecentCwaBooksFeed()
    {
        var context = ConfiguredContext();
        context.Handler.Responses[RoutingHandler.RecentBooksFeedKey] =
            Feed(("Moby-Dick; or, The Whale", "Herman Melville", "2"));

        var result = await context.Client.FindBookIdAsync("Moby Dick", "Herman Melville", [], CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.Match, result.Decision);
        Assert.AreEqual("2", result.MatchedId);
        CollectionAssert.AreEqual(
            MobyRecentBooksFallbackRequests,
            context.Handler.RequestedUris.Select(RoutingHandler.RequestKey).ToArray());
    }

    [TestMethod]
    public async Task AnUnavailableRecentCwaBooksFeedDoesNotTurnASearchMissIntoAFailure()
    {
        var context = ConfiguredContext();
        context.Handler.StatusCodes[RoutingHandler.RecentBooksFeedKey] = HttpStatusCode.NotFound;

        var result = await context.Client.FindBookIdAsync("Moby Dick", "Herman Melville", [], CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.NoMatch, result.Decision);
    }

    [TestMethod]
    public async Task AFailedLiteralTitleRequestStillFallsBackToTheRemainingTitleQueries()
    {
        var context = ConfiguredContext();
        // The literal query fails outright (e.g. a transient 5xx) rather than
        // just missing -- the client should still try the punctuation-
        // independent token fallback instead of giving up immediately.
        context.Handler.StatusCodes["Clear and Present Danger"] = HttpStatusCode.InternalServerError;
        context.Handler.Responses["Clear"] =
            Feed(("Clear and Present Danger", "Tom Clancy", "4"));

        var result = await context.Client.FindBookIdAsync(
            "Clear and Present Danger", "Tom Clancy", [], CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.Match, result.Decision);
        Assert.AreEqual("4", result.MatchedId);
    }

    [TestMethod]
    public async Task MultipleDistinctTitleMatchesAreAmbiguous()
    {
        var context = ConfiguredContext();
        context.Handler.Responses["Debt of Honor"] = Feed(
            ("Debt of Honor", "Tom Clancy", "42"),
            ("Debt of Honor", "Tom Clancy", "99"));

        var result = await context.Client.FindBookIdAsync("Debt of Honor", "Tom Clancy", [], CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.Ambiguous, result.Decision);
        Assert.AreEqual(2, result.Candidates.Count);
    }

    [TestMethod]
    public async Task ASingleIsbnHitIsReturnedWithoutEverSearchingByTitle()
    {
        var context = ConfiguredContext();
        // Deliberately a different title than requested -- proves the match
        // came from the ISBN query, not a title-substring fallback.
        context.Handler.Responses["9780000000001"] =
            Feed(("Executive Orders", "Tom Clancy", "77"));

        var result = await context.Client.FindBookIdAsync(
            "Debt of Honor", "Tom Clancy", ["9780000000001"], CancellationToken.None);

        Assert.AreEqual("77", result.MatchedId);
        Assert.IsFalse(context.Handler.RequestedUris.Any(
            uri => uri.AbsolutePath.EndsWith("/Debt%20of%20Honor", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task AnIsbnSearchWithNoHitFallsBackToTitleSearch()
    {
        var context = ConfiguredContext();
        context.Handler.Responses["9780000000001"] = Feed();
        context.Handler.Responses["Debt of Honor"] =
            Feed(("Debt of Honor", "Tom Clancy", "42"));

        var result = await context.Client.FindBookIdAsync(
            "Debt of Honor", "Tom Clancy", ["9780000000001"], CancellationToken.None);

        Assert.AreEqual("42", result.MatchedId);
    }

    [TestMethod]
    public async Task AnIsbnSearchWithMultipleHitsFallsBackToTitleSearch()
    {
        var context = ConfiguredContext();
        context.Handler.Responses["9780000000001"] = Feed(
            ("Something Else", null, "1"),
            ("Something Else Too", null, "2"));
        context.Handler.Responses["Debt of Honor"] =
            Feed(("Debt of Honor", "Tom Clancy", "42"));

        var result = await context.Client.FindBookIdAsync(
            "Debt of Honor", "Tom Clancy", ["9780000000001"], CancellationToken.None);

        Assert.AreEqual("42", result.MatchedId);
    }

    [TestMethod]
    public async Task ASummaryEditionIsNotTreatedAsAMatchEvenThoughItContainsTheTitle()
    {
        var context = ConfiguredContext();
        context.Handler.Responses["Debt of Honor"] =
            Feed(("Summary of Debt of Honor by Tom Clancy", "Some Summarizer", "13"));

        var result = await context.Client.FindBookIdAsync("Debt of Honor", "Tom Clancy", [], CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.NoMatch, result.Decision);
    }

    [TestMethod]
    public async Task ACombinedEditionIsNotTreatedAsAMatchEvenThoughItContainsTheTitle()
    {
        var context = ConfiguredContext();
        context.Handler.Responses["Debt of Honor"] =
            Feed(("Debt of Honor / Executive Orders", "Tom Clancy", "13"));

        var result = await context.Client.FindBookIdAsync("Debt of Honor", "Tom Clancy", [], CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.NoMatch, result.Decision);
    }

    [TestMethod]
    public async Task AMatchNamesTheFormatTheBrowserReaderCanOpen()
    {
        var context = ConfiguredContext();
        context.Handler.Responses["Debt of Honor"] = """
            <feed xmlns="http://www.w3.org/2005/Atom"><entry>
              <title>Debt of Honor</title><author><name>Tom Clancy</name></author>
              <link rel="http://opds-spec.org/acquisition" href="/library/opds/download/42/azw3/"/>
              <link rel="http://opds-spec.org/acquisition" href="/library/opds/download/42/pdf/"/>
              <link rel="http://opds-spec.org/acquisition" href="/library/opds/download/42/epub/"/>
            </entry></feed>
            """;

        var result = await context.Client.FindBookIdAsync("Debt of Honor", "Tom Clancy", [], CancellationToken.None);

        Assert.AreEqual("epub", result.Candidates.Single().ReadableFormat);
    }

    private static string Feed(params (string Title, string? Author, string BookId)[] entries)
    {
        var entryXml = string.Join(
            string.Empty,
            entries.Select(entry =>
                $"""
                <entry>
                  <title>{entry.Title}</title>
                  {(entry.Author is null ? string.Empty : $"<author><name>{entry.Author}</name></author>")}
                  <link rel="http://opds-spec.org/acquisition" href="/opds/download/{entry.BookId}"/>
                </entry>
                """));

        return $"""<feed xmlns="http://www.w3.org/2005/Atom">{entryXml}</feed>""";
    }

    private static TestContext ConfiguredContext()
    {
        var context = new TestContext();
        context.Settings.SetSettings(
            CwaTransportMode.Local, "/ingest", null, null, null, null, CwaSftpAuthenticationMode.PrivateKey,
            "https://cwa.example.test", null, null, null, null, Now);
        context.SettingsStore.Exists = true;
        return context;
    }

    private sealed class TestContext
    {
        public TestContext()
        {
            SettingsStore = new FakeCwaSettingsStore(Settings);
            var matchService = new BookMatchService(new DeterministicBookMatcher(), new NoOpAmbiguityResolver());
            Client = new CwaCatalogClient(
                new TestHttpClientFactory(Handler), SettingsStore, new TestCredentialProtector(), matchService,
                NullLogger<CwaCatalogClient>.Instance);
        }

        public CwaSettings Settings { get; } = new(Now);

        public FakeCwaSettingsStore SettingsStore { get; }

        public RoutingHandler Handler { get; } = new();

        public CwaCatalogClient Client { get; }
    }

    private sealed class FakeCwaSettingsStore(CwaSettings settings) : ICwaSettingsStore
    {
        public bool Exists { get; set; }

        public Task<CwaSettings?> FindAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Exists ? settings : null);

        public Task<CwaSettings> GetOrCreateAsync(CancellationToken cancellationToken) => Task.FromResult(settings);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TestCredentialProtector : ICredentialProtector
    {
        public int FormatVersion => 1;

        public string Protect(string providerId, string plaintext) => plaintext;

        public string? Unprotect(string providerId, string protectedValue, int formatVersion) => protectedValue;
    }

    private sealed class TestHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>
    /// Serves a canned Atom body keyed by the exact (decoded) OPDS search
    /// query -- title or ISBN -- so a test can control the title-query and
    /// ISBN-query responses independently. An unconfigured query returns an
    /// empty feed rather than throwing, matching "not found" as the default.
    /// </summary>
    private sealed class RoutingHandler : HttpMessageHandler
    {
        public const string RecentBooksFeedKey = "recent-books";

        public Dictionary<string, string> Responses { get; } = [];

        public Dictionary<string, HttpStatusCode> StatusCodes { get; } = [];

        public List<Uri> RequestedUris { get; } = [];

        public static string RequestKey(Uri uri) => uri.AbsolutePath.EndsWith("/opds/new", StringComparison.Ordinal)
            ? RecentBooksFeedKey
            : Uri.UnescapeDataString(uri.Segments[^1]);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUris.Add(request.RequestUri!);

            var key = RequestKey(request.RequestUri!);
            var body = Responses.GetValueOrDefault(key, Feed());
            var statusCode = StatusCodes.GetValueOrDefault(key, HttpStatusCode.OK);
            return Task.FromResult(new HttpResponseMessage(statusCode) { Content = new StringContent(body) });
        }
    }
}
