using System.Net;
using System.Text;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Infrastructure.Publishing;

namespace FamilyLibrarian.Infrastructure.Tests.Publishing;

[TestClass]
public sealed class AudiobookshelfApiClientTests
{
    [TestMethod]
    public async Task UploadBundleAsyncUsesZeroBasedFilePartNamesRequiredByAudiobookshelf()
    {
        var handler = new RecordingHandler();
        var settings = new AudiobookshelfSettings(DateTimeOffset.UtcNow);
        settings.SetSettings("http://abs.example", null, "library-id", "folder-id", null, DateTimeOffset.UtcNow);
        settings.SetApiToken("protected-token", 1, null, null, DateTimeOffset.UtcNow);
        var client = new AudiobookshelfApiClient(
            new TestHttpClientFactory(handler),
            new SettingsStore(settings),
            new PassThroughProtector(),
            NewMatchService());

        var result = await client.UploadBundleAsync(
            [
                (new MemoryStream(Encoding.UTF8.GetBytes("first")), "01.mp3"),
                (new MemoryStream(Encoding.UTF8.GetBytes("second")), "02.mp3")
            ],
            "Jack and Jill",
            "Louisa May Alcott",
            CancellationToken.None);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("http://abs.example/api/upload", handler.RequestUri);
        StringAssert.Contains(handler.Body, "name=0; filename=01.mp3");
        StringAssert.Contains(handler.Body, "name=1; filename=02.mp3");
        Assert.IsFalse(handler.Body.Contains("name=files", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ASingleMatchingItemIsReturnedAsAMatch()
    {
        var client = ClientReturningItems(Item("Moby Dick", "Herman Melville", "li_1"));

        var result = await client.FindExistingItemIdAsync("Moby Dick", "Herman Melville", CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.Match, result.Decision);
        Assert.AreEqual("li_1", result.MatchedId);
    }

    [TestMethod]
    public async Task TwoMatchingEditionsAreAmbiguousRatherThanTheFirstOneSilentlyWinning()
    {
        // This is the naive-implementation bug this test guards against: the
        // old FindMatchingItemId returned the first substring match, which
        // could silently attach the wrong edition.
        var client = ClientReturningItems(
            Item("Moby Dick", "Herman Melville", "li_1"),
            Item("Moby Dick (Annotated)", "Herman Melville", "li_2"));

        var result = await client.FindExistingItemIdAsync("Moby Dick", "Herman Melville", CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.Ambiguous, result.Decision);
        Assert.AreEqual(2, result.Candidates.Count);
    }

    [TestMethod]
    public async Task ANonMatchingLibraryReturnsNoMatch()
    {
        var client = ClientReturningItems(Item("Debt of Honor", "Tom Clancy", "li_1"));

        var result = await client.FindExistingItemIdAsync("Moby Dick", "Herman Melville", CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.NoMatch, result.Decision);
    }

    [TestMethod]
    public async Task AConflictingAuthorExcludesAnOtherwiseTitleMatchingItem()
    {
        var client = ClientReturningItems(Item("Moby Dick", "A Different Author", "li_1"));

        var result = await client.FindExistingItemIdAsync("Moby Dick", "Herman Melville", CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.NoMatch, result.Decision);
    }

    [TestMethod]
    public async Task AnItemAudiobookshelfNamedFromTheFilesTagIsFoundByTheTitleItWasUploadedUnder()
    {
        // Audiobookshelf prefers the audio file's own tags over the upload's folder name, so a collection or other
        // accepted variant is stored under its own tagged title. The folder is still the title Family Librarian
        // uploaded it as, and is the only way to recognise our own upload.
        var client = ClientReturningItems(
            ItemWithFolder("The Lantern Cycle Books 1-3", "Mara Quillon", "li_1", "Mara Quillon/Cinder Gate"));

        var result = await client.FindExistingItemIdAsync("Cinder Gate", "Mara Quillon", CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.Match, result.Decision);
        Assert.AreEqual("li_1", result.MatchedId);
    }

    [TestMethod]
    public async Task AFolderNameThatIsNotTheRequestedTitleDoesNotMakeAnItemMatch()
    {
        var client = ClientReturningItems(
            ItemWithFolder("The Lantern Cycle Books 1-3", "Mara Quillon", "li_1", "Mara Quillon/Another Book"));

        var result = await client.FindExistingItemIdAsync("Cinder Gate", "Mara Quillon", CancellationToken.None);

        Assert.AreEqual(BookMatchDecision.NoMatch, result.Decision);
    }

    private const string Temporary = "The Hobbit (upgrade ab12cd34)";

    [TestMethod]
    public async Task AnUpgradeCopyAudiobookshelfNamedFromItsTagsIsStillFoundByItsTemporaryUploadTitle()
    {
        // The real-world case: the better copy's tracks carry an album tag, so Audiobookshelf lists it under that title.
        var client = ClientReturningItems(
            ItemWithFolder("The Hobbit", "J. R. R. Tolkien", "li_old", "J. R. R. Tolkien/The Hobbit"),
            ItemWithFolder("There and Back Again (Unabridged)", "J. R. R. Tolkien", "li_new", "J. R. R. Tolkien/" + Temporary));

        Assert.AreEqual("li_new", await client.FindItemIdByExactTitleAsync(Temporary, CancellationToken.None));
    }

    [TestMethod]
    public async Task AnUpgradeCopyIsStillFoundAfterItWasRenamedBecauseItsFolderKeepsTheTemporaryName()
    {
        var client = ClientReturningItems(
            ItemWithFolder("The Hobbit", "J. R. R. Tolkien", "li_new", "J. R. R. Tolkien/" + Temporary));

        Assert.AreEqual("li_new", await client.FindItemIdByExactTitleAsync(Temporary, CancellationToken.None));
    }

    [TestMethod]
    public async Task AnItemWithANeighbouringTitleOrFolderIsNeverTakenForTheUpgradeCopy()
    {
        var client = ClientReturningItems(
            ItemWithFolder("The Hobbit", "J. R. R. Tolkien", "li_old", "J. R. R. Tolkien/The Hobbit"),
            ItemWithFolder("Other", "Someone", "li_other", "Someone/The Hobbit (upgrade 99999999)"));

        Assert.IsNull(await client.FindItemIdByExactTitleAsync(Temporary, CancellationToken.None), "Another upgrade's folder and the old item are not it.");
    }

    [TestMethod]
    public async Task TwoItemsThatBothLookLikeTheUpgradeCopyAreNotGuessedBetween()
    {
        var client = ClientReturningItems(
            ItemWithFolder("A", "x", "li_1", "x/" + Temporary),
            ItemWithFolder(Temporary, "x", "li_2", "x/Elsewhere"));

        Assert.IsNull(await client.FindItemIdByExactTitleAsync(Temporary, CancellationToken.None));
    }

    [TestMethod]
    public async Task AnItemWhoseTitleIsExactlyTheOneAskedForIsStillFoundWithoutAFolder()
    {
        var client = ClientReturningItems(Item("The Hobbit", "J. R. R. Tolkien", "li_1"));

        Assert.AreEqual("li_1", await client.FindItemIdByExactTitleAsync("The Hobbit", CancellationToken.None));
    }

    // ---- 77-10: reconciling an upload whose answer was lost ----------------------------------------------------------------

    private static AudiobookshelfUploadIdentity Identity(
        string title, string? author, string destination = "http://abs.example", string libraryId = "library-id", string folderId = "folder-id") =>
        new(new AudiobookshelfUploadTarget(destination, libraryId, folderId), title, author);

    private static string Listed(string id, string relPath, string? folderId = "folder-id", string? libraryId = "library-id", string tagTitle = "Whatever") =>
        "{" + $"\"id\": \"{id}\", \"relPath\": \"{relPath}\", " +
        (folderId is null ? string.Empty : $"\"folderId\": \"{folderId}\", ") +
        (libraryId is null ? string.Empty : $"\"libraryId\": \"{libraryId}\", ") +
        $"\"media\": {{\"metadata\": {{\"title\": \"{tagTitle}\", \"authorName\": \"x\"}}}}" + "}";

    [TestMethod]
    public async Task TheItemInTheExactUploadFolderIsOurUploadEvenWhenAudiobookshelfTitledItFromTheTags()
    {
        var client = ClientReturningItems(Listed("li_ours", "Mara Quillon/Cinder Gate", tagTitle: "The Lantern Cycle Books 1-3"));

        var result = await client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.Found, result.Kind);
        Assert.AreEqual("li_ours", result.ItemId);
    }

    [TestMethod]
    public async Task ATitleMatchAloneIsNotOurUploadWithoutTheUploadFolder()
    {
        // Same title and author in the metadata, but not stored where our upload goes: an edition that was already there.
        var client = ClientReturningItems(Listed("li_other", "Elsewhere/Another Folder", tagTitle: "Cinder Gate"));

        var result = await client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.NotFound, result.Kind);
    }

    [TestMethod]
    [DataRow("AB", "A-B")]
    [DataRow("AB", "A B")]
    [DataRow("A B", "AB")]
    [DataRow("A-B", "A B")]
    [DataRow("A B", "A-B")]
    [DataRow("Cinder Gate", "Cinder, Gate")]
    [DataRow("Cinder Gate", "Cinder  Gate")]
    [DataRow("The Hobbit", "The Hobbit 2")]
    public async Task FoldersThatDifferOnlyInPunctuationOrSpacingAreNotOurUpload(string uploadedTitle, string otherFolderTitle)
    {
        var client = ClientReturningItems(Listed("li_other", $"Mara Quillon/{otherFolderTitle}"));

        var result = await client.FindUploadedItemAsync(Identity(uploadedTitle, "Mara Quillon"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.NotFound, result.Kind, "A similar-looking folder is somebody else's item, not this upload.");
    }

    [TestMethod]
    public async Task ThePunctuationVariantIsNeverTakenForOurUploadEvenWhenTheRealOneIsAlsoThere()
    {
        var client = ClientReturningItems(
            Listed("li_variant", "Mara Quillon/A-B"), Listed("li_ours", "Mara Quillon/AB"), Listed("li_space", "Mara Quillon/A B"));

        var result = await client.FindUploadedItemAsync(Identity("AB", "Mara Quillon"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.Found, result.Kind);
        Assert.AreEqual("li_ours", result.ItemId);
    }

    [TestMethod]
    public async Task AFolderDifferingOnlyInLetterCaseIsNeitherOursNorProvenAbsentAndStaysAmbiguous()
    {
        var client = ClientReturningItems(Listed("li_case", "Mara Quillon/cinder gate"));

        var result = await client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.Ambiguous, result.Kind);
    }

    [TestMethod]
    public async Task AnItemAtTheRightPathThatDoesNotSayWhichFolderItIsInIsNotEvidence()
    {
        var client = ClientReturningItems(Listed("li_nofolder", "Mara Quillon/Cinder Gate", folderId: null));

        var result = await client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.Undeterminable, result.Kind, "Neither found nor absent: the listing lacks the identity fields.");
        Assert.IsNull(result.ItemId);
    }

    [TestMethod]
    public async Task AnItemAtTheRightPathThatDoesNotSayWhichLibraryItIsInIsNotEvidence()
    {
        var client = ClientReturningItems(Listed("li_nolibrary", "Mara Quillon/Cinder Gate", libraryId: null));

        var result = await client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.Undeterminable, result.Kind);
    }

    [TestMethod]
    public async Task AnItemThatReportsNoPathMeansTheListingCannotRuleTheUploadOut()
    {
        var client = ClientReturningItems("""{"id": "li_odd", "folderId": "folder-id", "libraryId": "library-id"}""");

        var result = await client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.Undeterminable, result.Kind);
    }

    [TestMethod]
    public async Task ATruncatedListingNeverAnswersNone()
    {
        var client = ClientWith(new StatusHandler(HttpStatusCode.OK, "{\"results\": [], \"total\": 5}"));

        var result = await client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.Undeterminable, result.Kind);
    }

    [TestMethod]
    public async Task TheSameTitleUnderAnotherAuthorFolderIsNotOurUpload()
    {
        var client = ClientReturningItems(
            Listed("li_other", "Someone Else/Cinder Gate"), Listed("li_deep", "Mara Quillon/A Series/Cinder Gate"));

        var result = await client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.NotFound, result.Kind);
    }

    [TestMethod]
    public async Task AnUploadWithNoAuthorIsOnlyTheFolderDirectlyUnderTheUploadFolder()
    {
        var client = ClientReturningItems(Listed("li_nested", "Someone/Cinder Gate"), Listed("li_root", "Cinder Gate"));

        var result = await client.FindUploadedItemAsync(Identity("Cinder Gate", null), CancellationToken.None);

        Assert.AreEqual("li_root", result.ItemId);
    }

    [TestMethod]
    public async Task TwoItemsInTheSameUploadFolderAreAmbiguousAndNeverGuessedBetween()
    {
        var client = ClientReturningItems(Listed("li_1", "Mara Quillon/Cinder Gate"), Listed("li_2", "Mara Quillon/Cinder Gate"));

        var result = await client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.Ambiguous, result.Kind);
        Assert.IsNull(result.ItemId);
    }

    [TestMethod]
    public async Task AnItemInAnotherFolderOrLibraryIsNotOurUpload()
    {
        var client = ClientReturningItems(
            Listed("li_1", "Mara Quillon/Cinder Gate", folderId: "another-folder"),
            Listed("li_2", "Mara Quillon/Cinder Gate", libraryId: "another-library"));

        var result = await client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.NotFound, result.Kind);
    }

    [TestMethod]
    public async Task TheOriginalLibraryIsTheOneSearchedNotTheLibraryConfiguredToday()
    {
        var handler = new CountingHandler("""{"results": []}""");
        var client = ClientWith(handler);

        await client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon", libraryId: "original-library", folderId: "original-folder"), CancellationToken.None);

        Assert.AreEqual(1, handler.Requests.Count);
        StringAssert.Contains(handler.Requests[0], "/api/libraries/original-library/items");
    }

    [TestMethod]
    public async Task AChangedServerAddressIsUndeterminableAndNothingIsSentToTheNewServer()
    {
        var handler = new CountingHandler("""{"results": []}""");
        var client = ClientWith(handler);

        var result = await client.FindUploadedItemAsync(
            Identity("Cinder Gate", "Mara Quillon", destination: "http://old-abs.example"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.Undeterminable, result.Kind);
        Assert.AreEqual(0, handler.Requests.Count, "The credentials belong to the new address, so nothing is sent there on the old upload's behalf.");
    }

    [TestMethod]
    [DataRow("Who Moved My Cheese?", "Spencer Johnson")]
    [DataRow("Cinder \"Gate\"", "Mara Quillon")]
    [DataRow("Cinder Gate", "AC/DC")]
    [DataRow("Cinder Gate.", "Mara Quillon")]
    [DataRow(" Cinder Gate", "Mara Quillon")]
    [DataRow("CON", "Mara Quillon")]
    public async Task AFolderNameAudiobookshelfMayRewriteIsUndeterminableNotAbsent(string title, string author)
    {
        var handler = new CountingHandler("""{"results": []}""");
        var client = ClientWith(handler);

        var result = await client.FindUploadedItemAsync(Identity(title, author), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.Undeterminable, result.Kind);
        Assert.AreEqual(0, handler.Requests.Count);
    }

    [TestMethod]
    public async Task ADocumentedColonReplacementIsFoundButAnAbsentFolderIsStillNotProofOfAbsence()
    {
        var found = await ClientReturningItems(Listed("li_colon", "Frank Herbert/Dune - Messiah"))
            .FindUploadedItemAsync(Identity("Dune: Messiah", "Frank Herbert"), CancellationToken.None);
        var absent = await ClientReturningItems(Listed("li_other", "Frank Herbert/Dune"))
            .FindUploadedItemAsync(Identity("Dune: Messiah", "Frank Herbert"), CancellationToken.None);

        Assert.AreEqual(UploadedItemLookupKind.Found, found.Kind, found.Detail);
        Assert.AreEqual(UploadedItemLookupKind.Undeterminable, absent.Kind);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized)]
    [DataRow(HttpStatusCode.InternalServerError)]
    public async Task AnUnreadableLibraryThrowsRatherThanAnsweringNoneBecauseNoneWouldAllowAnotherUpload(HttpStatusCode status)
    {
        var client = ClientWith(new StatusHandler(status, "no"));

        await Assert.ThrowsAsync<HttpRequestException>(
            () => client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon"), CancellationToken.None));
    }

    [TestMethod]
    public async Task AListingThatCannotBeReadThrowsRatherThanAnsweringNone()
    {
        var client = ClientWith(new StatusHandler(HttpStatusCode.OK, "{\"unexpected\": true}"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.FindUploadedItemAsync(Identity("Cinder Gate", "Mara Quillon"), CancellationToken.None));
    }

    [TestMethod]
    public async Task TheUploadTargetIsTheNormalizedAddressLibraryAndFolderWithoutCredentials()
    {
        var settings = new AudiobookshelfSettings(DateTimeOffset.UtcNow);
        settings.SetSettings("HTTPS://user:secret@Abs.Example:443/audio/?x=1/", null, "library-id", "folder-id", null, DateTimeOffset.UtcNow);
        settings.SetApiToken("protected-token", 1, null, null, DateTimeOffset.UtcNow);
        var client = new AudiobookshelfApiClient(
            new TestHttpClientFactory(new CountingHandler("{}")), new SettingsStore(settings), new PassThroughProtector(), NewMatchService());

        var target = await client.GetUploadTargetAsync(CancellationToken.None);

        Assert.AreEqual(new AudiobookshelfUploadTarget("https://abs.example/audio", "library-id", "folder-id"), target);
    }

    [TestMethod]
    public async Task AnUploadToARecordedTargetIsSentUnderTheRecordedTitleAndAuthor()
    {
        var handler = new CountingHandler("""{"id": "li_new"}""");
        var client = ClientWith(handler);

        var result = await client.UploadToTargetAsync(
            new MemoryStream([1]), "a.m4b", Identity("Original Title", "Original Author"), CancellationToken.None);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(1, handler.Requests.Count);
        StringAssert.Contains(handler.Bodies[0], "Original Title");
        StringAssert.Contains(handler.Bodies[0], "Original Author");
    }

    [TestMethod]
    [DataRow("http://other-abs.example", "library-id", "folder-id")]
    [DataRow("http://abs.example", "other-library", "folder-id")]
    [DataRow("http://abs.example", "library-id", "other-folder")]
    public async Task AnUploadRecordedForAnotherDestinationIsRefusedBeforeAnythingIsSent(string destination, string library, string folder)
    {
        var handler = new CountingHandler("""{"id": "li_new"}""");
        var client = ClientWith(handler);
        var identity = Identity("Cinder Gate", "Mara Quillon", destination, library, folder);

        var single = await client.UploadToTargetAsync(new MemoryStream([1]), "a.m4b", identity, CancellationToken.None);
        var bundle = await client.UploadBundleToTargetAsync([(new MemoryStream([1]), "a.m4b")], identity, CancellationToken.None);

        Assert.IsFalse(single.Succeeded);
        Assert.IsFalse(bundle.Succeeded);
        Assert.IsNull(single.HttpStatus, "No request reached Audiobookshelf, so the failure is certain.");
        Assert.AreEqual(0, handler.Requests.Count);
    }

    [TestMethod]
    public async Task ARefusedUploadCarriesTheStatusAndAudiobookshelfsOwnWordsForTheCaller()
    {
        var client = ClientWith(new StatusHandler(HttpStatusCode.Forbidden, "A user with upload permissions is required"));

        var result = await client.UploadAsync(new MemoryStream([1]), "a.m4b", "Cinder Gate", "Mara Quillon", CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(403, result.HttpStatus);
        Assert.AreEqual("A user with upload permissions is required", result.ServerMessage);
    }

    [TestMethod]
    [DataRow("library-id", "folder-id", false, true, true)]
    [DataRow("other-library", "folder-id", false, true, false)]
    [DataRow("library-id", "other-folder", false, true, false)]
    [DataRow("library-id", "folder-id", true, true, false)]
    [DataRow("library-id", "folder-id", false, false, false)]
    public async Task RecoveryReadsAnExactPlayableItemFromTheExpectedFolder(
        string library, string folder, bool missing, bool hasAudio, bool accepted)
    {
        var body = System.Text.Json.JsonSerializer.Serialize(new
        {
            id = "li_existing",
            libraryId = library,
            folderId = folder,
            mediaType = "book",
            isMissing = missing,
            isInvalid = false,
            media = new
            {
                audioFiles = hasAudio ? new[] { new { index = 1 } } : [],
                tracks = hasAudio ? new[] { new { index = 1 } } : [],
                metadata = new { title = "Cinder Gate", authors = new[] { new { name = "Mara Quillon" } }, language = "English" }
            }
        });
        var handler = new RecoveryHandler(body);
        var client = ClientWith(handler, enabled: true);
        var item = await client.FindRecoveryItemAsync(
            new("http://abs.example", "library-id", "folder-id"), "li_existing", CancellationToken.None);

        Assert.AreEqual(accepted, item is not null);
        Assert.AreEqual("http://abs.example/api/items/li_existing?expanded=1", handler.RequestUri);
        Assert.AreEqual(HttpMethod.Get, handler.Method);
        if (accepted) Assert.AreEqual("Mara Quillon", item!.Author);
    }

    private sealed class RecoveryHandler(string body) : HttpMessageHandler
    {
        public string? RequestUri { get; private set; }
        public HttpMethod? Method { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri?.AbsoluteUri;
            Method = request.Method;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(body) });
        }
    }

    private static AudiobookshelfApiClient ClientWith(HttpMessageHandler handler, bool enabled = false)
    {
        var settings = new AudiobookshelfSettings(DateTimeOffset.UtcNow);
        settings.SetSettings("http://abs.example", null, "library-id", "folder-id", null, DateTimeOffset.UtcNow);
        settings.SetApiToken("protected-token", 1, null, null, DateTimeOffset.UtcNow);
        if (enabled) settings.SetEnabled(true, null, DateTimeOffset.UtcNow);
        return new AudiobookshelfApiClient(
            new TestHttpClientFactory(handler), new SettingsStore(settings), new PassThroughProtector(), NewMatchService());
    }

    private sealed class StatusHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }

    private static string ItemWithFolder(string title, string author, string id, string relPath) =>
        $$"""{"id": "{{id}}", "relPath": "{{relPath}}", "media": {"metadata": {"title": "{{title}}", "authorName": "{{author}}" } } }""";

    private static string Item(string title, string? author, string id)
    {
        var authorField = author is null ? string.Empty : $", \"authorName\": \"{author}\"";
        return $$"""{"id": "{{id}}", "media": {"metadata": {"title": "{{title}}"{{authorField}} } } }""";
    }

    private static AudiobookshelfApiClient ClientReturningItems(params string[] items)
    {
        var body = $"{{\"results\": [{string.Join(",", items)}]}}";
        var handler = new FixedBodyHandler(body);
        var settings = new AudiobookshelfSettings(DateTimeOffset.UtcNow);
        settings.SetSettings("http://abs.example", null, "library-id", "folder-id", null, DateTimeOffset.UtcNow);
        settings.SetApiToken("protected-token", 1, null, null, DateTimeOffset.UtcNow);
        return new AudiobookshelfApiClient(
            new TestHttpClientFactory(handler), new SettingsStore(settings), new PassThroughProtector(), NewMatchService());
    }

    private static BookMatchService NewMatchService() =>
        new(new DeterministicBookMatcher(), new NoOpAmbiguityResolver());

    private sealed class CountingHandler(string body) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri?.ToString() ?? string.Empty);
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    private sealed class FixedBodyHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public string RequestUri { get; private set; } = string.Empty;

        public string Body { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri?.ToString() ?? string.Empty;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}")
            };
        }
    }

    private sealed class TestHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class SettingsStore(AudiobookshelfSettings settings) : IAudiobookshelfSettingsStore
    {
        public Task<AudiobookshelfSettings?> FindAsync(CancellationToken cancellationToken) => Task.FromResult<AudiobookshelfSettings?>(settings);

        public Task<AudiobookshelfSettings> GetOrCreateAsync(CancellationToken cancellationToken) => Task.FromResult(settings);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class PassThroughProtector : ICredentialProtector
    {
        public int FormatVersion => 1;

        public string Protect(string providerId, string plaintext) => plaintext;

        public string? Unprotect(string providerId, string protectedValue, int formatVersion) => protectedValue;
    }
}
