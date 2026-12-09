// One-shot expected-value arrays in assertions are clearer inline than as static fields; CA1861 targets repeated calls.
#pragma warning disable CA1861
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Catalog;
using FamilyLibrarian.Domain.Delivery;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Delivery;
using FamilyLibrarian.Infrastructure.Identity;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Infrastructure.Publishing;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// The publishing history and current work over a real PostgreSQL server (77-12 / FL-77-02): resolved records are counted,
/// filtered, ordered and cut to a page by the database; unresolved records stay in the current work whatever the history shows;
/// every record is in exactly one of the two.
/// </summary>
[TestClass]
public sealed class PublishingHistoryQueryTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task HistoryHoldsOnlyResolvedRecordsNewestFirstAndCurrentWorkHoldsTheRest()
    {
        await using var scene = await Scene.CreateAsync();
        await scene.CwaAsync("Old ebook", LibraryImportStatus.Available, 1);
        await scene.AudiobookshelfAsync("Middle audiobook", AudiobookshelfDeliveryStatus.Delivered, 2);
        await scene.KindleAsync("Newest send", KindleOutcome.Received, 3);
        await scene.CwaAsync("Broken import", LibraryImportStatus.Failed, 4);
        await scene.CwaAsync("Waiting import", LibraryImportStatus.AwaitingVerification, 5);
        await scene.AudiobookshelfAsync("Failed upload", AudiobookshelfDeliveryStatus.Failed, 6);
        await scene.AudiobookshelfAsync("Held upload", AudiobookshelfDeliveryStatus.NeedsReview, 7);
        await scene.AudiobookshelfAsync("Waiting upload", AudiobookshelfDeliveryStatus.Verifying, 8);
        await scene.KindleAsync("Failed send", KindleOutcome.Failed, 9);
        await scene.KindleAsync("Unknown send", KindleOutcome.Unknown, 10);
        await scene.KindleAsync("Missing send", KindleOutcome.ReportedMissing, 11);
        await scene.KindleAsync("Queued send", KindleOutcome.Pending, 12);

        var history = await scene.HistoryAsync();
        var current = await scene.CurrentAsync();

        CollectionAssert.AreEqual(
            new[] { "Newest send", "Middle audiobook", "Old ebook" },
            history.Items.Select(Title).ToArray(), "Resolved records only, newest first.");
        Assert.AreEqual(3, history.TotalCount);
        CollectionAssert.AreEquivalent(
            new[] { "Broken import", "Waiting import" }, current.LibraryImports.Select(view => view.WorkTitle).ToArray());
        CollectionAssert.AreEquivalent(
            new[] { "Failed upload", "Held upload", "Waiting upload" }, current.Deliveries.Select(view => view.WorkTitle).ToArray());
        CollectionAssert.AreEquivalent(
            new[] { "Failed send", "Unknown send", "Missing send", "Queued send" },
            current.DeliveryAttempts.Select(view => view.WorkTitle!).ToArray());
    }

    [TestMethod]
    public async Task EveryRecordIsInExactlyOneOfHistoryAndCurrentWork()
    {
        await using var scene = await Scene.CreateAsync();
        for (var index = 0; index < 4; index++)
        {
            await scene.CwaAsync($"Ebook {index}", index % 2 == 0 ? LibraryImportStatus.Available : LibraryImportStatus.Failed, index);
            await scene.AudiobookshelfAsync($"Audio {index}",
                index % 2 == 0 ? AudiobookshelfDeliveryStatus.Delivered : AudiobookshelfDeliveryStatus.NeedsReview, index);
        }

        foreach (var outcome in Enum.GetValues<KindleOutcome>())
        {
            await scene.KindleAsync($"Send {outcome}", outcome, 20);
        }

        var all = await scene.AllAsync();
        var history = await scene.HistoryAsync(pageSize: 100);
        var current = await scene.CurrentAsync();

        var total = all.LibraryImports.Count + all.Deliveries.Count + all.DeliveryAttempts.Count(attempt => attempt.IsLatest);
        var currentCount = current.LibraryImports.Count + current.Deliveries.Count + current.DeliveryAttempts.Count(attempt => attempt.IsLatest);
        Assert.AreEqual(total, history.TotalCount + currentCount, "Nothing falls between history and current work, and nothing is in both.");
        Assert.HasCount(history.TotalCount, history.Items);
        var historyIds = history.Items.Select(ItemId).ToHashSet();
        var currentIds = current.LibraryImports.Select(view => view.Id)
            .Concat(current.Deliveries.Select(view => view.Id))
            .Concat(current.DeliveryAttempts.Where(attempt => attempt.IsLatest).Select(view => view.Id));
        Assert.IsFalse(currentIds.Any(historyIds.Contains));
    }

    [TestMethod]
    public async Task PagesAreDisjointCompleteAndCountedAcrossPageSizes()
    {
        await using var scene = await Scene.CreateAsync();
        for (var index = 0; index < 60; index++)
        {
            switch (index % 3)
            {
                case 0: await scene.CwaAsync($"Book {index:00}", LibraryImportStatus.Available, index); break;
                case 1: await scene.AudiobookshelfAsync($"Book {index:00}", AudiobookshelfDeliveryStatus.Delivered, index); break;
                default: await scene.KindleAsync($"Book {index:00}", KindleOutcome.Received, index); break;
            }
        }

        var first = await scene.HistoryAsync(page: 1, pageSize: 25);
        var second = await scene.HistoryAsync(page: 2, pageSize: 25);
        var third = await scene.HistoryAsync(page: 3, pageSize: 25);

        Assert.AreEqual(60, first.TotalCount);
        Assert.AreEqual(60, third.TotalCount);
        CollectionAssert.AreEqual(new[] { 25, 25, 10 }, new[] { first.Items.Count, second.Items.Count, third.Items.Count });
        var seen = first.Items.Concat(second.Items).Concat(third.Items).Select(Title).ToArray();
        Assert.HasCount(60, seen.Distinct());
        CollectionAssert.AreEqual(
            Enumerable.Range(0, 60).Reverse().Select(index => $"Book {index:00}").ToArray(), seen,
            "Newest first across every page and every destination.");

        var fifty = await scene.HistoryAsync(page: 1, pageSize: 50);
        var rest = await scene.HistoryAsync(page: 2, pageSize: 50);
        var hundred = await scene.HistoryAsync(page: 1, pageSize: 100);
        Assert.AreEqual(50, fifty.Items.Count);
        Assert.AreEqual(10, rest.Items.Count);
        Assert.AreEqual(60, hundred.Items.Count);
        Assert.AreEqual(100, hundred.PageSize);
    }

    [TestMethod]
    public async Task RecordsFinishedInTheSameInstantKeepOneStableOrderAcrossPages()
    {
        await using var scene = await Scene.CreateAsync();
        for (var index = 0; index < 30; index++)
        {
            await scene.CwaAsync($"Same moment {index:00}", LibraryImportStatus.Available, 5);
        }

        var first = await scene.HistoryAsync(page: 1, pageSize: 25);
        var second = await scene.HistoryAsync(page: 2, pageSize: 25);

        var ids = first.Items.Concat(second.Items).Select(ItemId).ToArray();
        Assert.HasCount(30, ids.Distinct(), "A tie on time never repeats or drops a record between pages.");
    }

    [TestMethod]
    public async Task APagePastTheEndShowsTheLastPageAndAnEmptyHistoryIsEmpty()
    {
        await using var scene = await Scene.CreateAsync();
        var empty = await scene.HistoryAsync();
        Assert.AreEqual(0, empty.TotalCount);
        Assert.IsEmpty(empty.Items);
        Assert.AreEqual(1, empty.Page);

        for (var index = 0; index < 30; index++)
        {
            await scene.CwaAsync($"Book {index:00}", LibraryImportStatus.Available, index);
        }

        var beyond = await scene.HistoryAsync(page: 9, pageSize: 25);
        Assert.AreEqual(2, beyond.Page, "A page past the end is the last page, not an empty one.");
        Assert.HasCount(5, beyond.Items);
        Assert.AreEqual(30, beyond.TotalCount);
    }

    [TestMethod]
    public async Task DestinationStatusAndTitleFiltersCombineAndCountOnlyWhatMatches()
    {
        await using var scene = await Scene.CreateAsync();
        await scene.CwaAsync("Dune ebook", LibraryImportStatus.Available, 1);
        await scene.CwaAsync("Emma ebook", LibraryImportStatus.Available, 2);
        await scene.AudiobookshelfAsync("Dune audiobook", AudiobookshelfDeliveryStatus.Delivered, 3);
        await scene.AudiobookshelfAsync("Emma audiobook", AudiobookshelfDeliveryStatus.Delivered, 4);
        await scene.KindleAsync("Dune sent", KindleOutcome.Received, 5);
        await scene.KindleAsync("Dune unconfirmed", KindleOutcome.SentUnconfirmed, 6);
        await scene.KindleAsync("Emma cancelled", KindleOutcome.Cancelled, 7);
        await scene.KindleAsync("Dune failed", KindleOutcome.Failed, 8);

        async Task<string[]> Titles(PublishingDestination? destination = null, string? status = null, string? title = null) =>
            (await scene.HistoryAsync(new PublishingHistoryFilter(destination, status, title), pageSize: 100)).Items.Select(Title).ToArray();

        CollectionAssert.AreEqual(new[] { "Dune sent", "Dune audiobook", "Dune ebook" }.Prepend("Dune unconfirmed").ToArray(),
            await Titles(title: "dune"), "Title is a case-insensitive contains; the failed send is current work, not history.");
        CollectionAssert.AreEqual(new[] { "Emma ebook", "Dune ebook" }, await Titles(PublishingDestination.Cwa));
        CollectionAssert.AreEqual(new[] { "Emma audiobook", "Dune audiobook" }, await Titles(PublishingDestination.Audiobookshelf));
        CollectionAssert.AreEqual(new[] { "Emma cancelled", "Dune unconfirmed", "Dune sent" }, await Titles(PublishingDestination.Kindle));
        CollectionAssert.AreEqual(new[] { "Dune sent" }, await Titles(status: PublishingHistoryStatuses.Received));
        CollectionAssert.AreEqual(new[] { "Dune unconfirmed" }, await Titles(status: PublishingHistoryStatuses.SentUnconfirmed));
        CollectionAssert.AreEqual(new[] { "Emma cancelled" }, await Titles(status: PublishingHistoryStatuses.Cancelled));
        CollectionAssert.AreEqual(new[] { "Emma ebook", "Dune ebook" }, await Titles(status: PublishingHistoryStatuses.Available));
        CollectionAssert.AreEqual(new[] { "Emma audiobook", "Dune audiobook" }, await Titles(status: PublishingHistoryStatuses.Delivered));
        CollectionAssert.AreEqual(new[] { "Dune audiobook" },
            await Titles(PublishingDestination.Audiobookshelf, PublishingHistoryStatuses.Delivered, "DUN"));
        CollectionAssert.AreEqual(new[] { "Dune unconfirmed", "Dune sent" },
            await Titles(PublishingDestination.Kindle, title: "dune"));

        var contradiction = await scene.HistoryAsync(
            new PublishingHistoryFilter(PublishingDestination.Kindle, PublishingHistoryStatuses.Delivered, null));
        Assert.AreEqual(0, contradiction.TotalCount, "A status the destination never has matches nothing.");
        var none = await scene.HistoryAsync(new PublishingHistoryFilter(null, null, "no such title"));
        Assert.AreEqual(0, none.TotalCount);
        Assert.IsEmpty(none.Items);
        var count = await scene.HistoryAsync(new PublishingHistoryFilter(null, null, "emma"), pageSize: 25);
        Assert.AreEqual(count.Items.Count, count.TotalCount, "The count is the filtered count, not the whole history.");
    }

    [TestMethod]
    public async Task ATypedTitleIsTextNotAPattern()
    {
        await using var scene = await Scene.CreateAsync();
        await scene.CwaAsync("100% Pure", LibraryImportStatus.Available, 1);
        await scene.CwaAsync("1000 Pure", LibraryImportStatus.Available, 2);
        await scene.CwaAsync("Snake_case", LibraryImportStatus.Available, 3);
        await scene.CwaAsync("SnakeXcase", LibraryImportStatus.Available, 4);
        await scene.CwaAsync(@"Back\slash", LibraryImportStatus.Available, 5);

        async Task<string[]> Titles(string title) =>
            (await scene.HistoryAsync(new PublishingHistoryFilter(null, null, title))).Items.Select(Title).ToArray();

        CollectionAssert.AreEqual(new[] { "100% Pure" }, await Titles("0%"), "A percent sign is not a wildcard.");
        CollectionAssert.AreEqual(new[] { "Snake_case" }, await Titles("e_c"), "An underscore is not a single-character wildcard.");
        CollectionAssert.AreEqual(new[] { @"Back\slash" }, await Titles(@"k\s"));
        Assert.HasCount(5, (await scene.HistoryAsync(new PublishingHistoryFilter(null, null, "   "))).Items, "A blank title is no filter.");
    }

    [TestMethod]
    public async Task UnresolvedWorkIsAlwaysInFullWhateverTheHistoryHoldsOrFilters()
    {
        await using var scene = await Scene.CreateAsync();
        for (var index = 0; index < 120; index++)
        {
            await scene.CwaAsync($"Done {index:000}", LibraryImportStatus.Available, index);
        }

        await scene.AudiobookshelfAsync("Old failure", AudiobookshelfDeliveryStatus.Failed, -400);
        await scene.AudiobookshelfAsync("Old held", AudiobookshelfDeliveryStatus.NeedsReview, -401);
        await scene.KindleAsync("Old unknown", KindleOutcome.Unknown, -402);

        var firstPage = await scene.HistoryAsync(pageSize: 25);
        var filtered = await scene.HistoryAsync(new PublishingHistoryFilter(null, null, "nothing matches"));
        var current = await scene.CurrentAsync();

        Assert.AreEqual(25, firstPage.Items.Count);
        Assert.AreEqual(0, filtered.TotalCount);
        CollectionAssert.AreEquivalent(new[] { "Old failure", "Old held" }, current.Deliveries.Select(view => view.WorkTitle).ToArray());
        CollectionAssert.AreEqual(new[] { "Old unknown" }, current.DeliveryAttempts.Select(view => view.WorkTitle!).ToArray(),
            "Months-old unresolved work is still current, however much newer history there is.");
    }

    [TestMethod]
    public async Task AKindleSendShowsOnceWithItsEarlierAttemptsAndOnlyItsLatestAttemptDecides()
    {
        await using var scene = await Scene.CreateAsync();
        await scene.KindleChainAsync("Retried then sent", [KindleOutcome.Failed, KindleOutcome.Received], 1);
        await scene.KindleChainAsync("Sent then failed again", [KindleOutcome.Received, KindleOutcome.Failed], 2);

        var history = await scene.HistoryAsync();
        var current = await scene.CurrentAsync();

        var item = history.Items.Single();
        Assert.AreEqual(PublishingDestination.Kindle, item.Destination);
        Assert.AreEqual("Retried then sent", Title(item));
        CollectionAssert.AreEqual(new[] { 2, 1 }, item.Attempts.Select(attempt => attempt.AttemptNumber).ToArray());
        Assert.AreEqual(2, item.DeliveryAttempt!.AttemptNumber);
        Assert.IsTrue(item.DeliveryAttempt.IsLatest);
        Assert.AreEqual(1, history.TotalCount);
        CollectionAssert.AreEqual(new[] { 2, 1 }, current.DeliveryAttempts.Select(attempt => attempt.AttemptNumber).ToArray(),
            "A delivery whose latest attempt failed is current work, with the attempt that came before it.");
        Assert.IsTrue(current.DeliveryAttempts.All(attempt => attempt.WorkTitle == "Sent then failed again"));
    }

    [TestMethod]
    public async Task ABundledAudiobookIsListedByItsFirstTrackAndCounted()
    {
        await using var scene = await Scene.CreateAsync();
        await scene.AudiobookshelfAsync("Chaptered", AudiobookshelfDeliveryStatus.Delivered, 1, bundled: true);

        var history = await scene.HistoryAsync();

        Assert.AreEqual(1, history.TotalCount);
        Assert.AreEqual("part1.m4b", history.Items.Single().Delivery!.OriginalFilename);
    }

    [TestMethod]
    public async Task ThePageIsCutByTheDatabaseAndItsRecordsAreFetchedByIdNotByScanningTheHistory()
    {
        var statements = new List<string>();
        await using var scene = await Scene.CreateAsync(statements);
        for (var index = 0; index < 40; index++)
        {
            await scene.CwaAsync($"Book {index:00}", LibraryImportStatus.Available, index);
        }

        statements.Clear();
        var page = await scene.HistoryAsync(page: 2, pageSize: 25);

        Assert.HasCount(15, page.Items);
        var pageQuery = statements.Single(sql => sql.Contains("OFFSET", StringComparison.Ordinal));
        StringAssert.Contains(pageQuery, "LIMIT");
        StringAssert.Contains(pageQuery, "UNION ALL", "Destinations are combined in the database, not in memory.");
        StringAssert.Contains(pageQuery, "ORDER BY");
        Assert.IsTrue(statements.Any(sql => sql.Contains("count(*)", StringComparison.OrdinalIgnoreCase)),
            "The total is counted by the database.");
        var recordFetch = statements.Single(sql => sql.Contains("library_imports", StringComparison.Ordinal) &&
            !sql.Contains("OFFSET", StringComparison.Ordinal) && !sql.Contains("count(", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(recordFetch, "= ANY (@ids)", "Only the page's own ids are fetched.");
        Assert.AreEqual(40, await scene.Database.LibraryImports.CountAsync(), "Paging deletes and hides nothing.");
    }

    [TestMethod]
    public void TheWordsTheBrowserSendsAreTheWordsTheHostAccepts()
    {
        // The browser cannot reference the application layer, so its filter words and page sizes are written twice; keep them one.
        CollectionAssert.AreEqual(
            new[]
            {
                FamilyLibrarian.Contracts.Publishing.PublishingHistoryQuery.Available,
                FamilyLibrarian.Contracts.Publishing.PublishingHistoryQuery.Delivered,
                FamilyLibrarian.Contracts.Publishing.PublishingHistoryQuery.Received,
                FamilyLibrarian.Contracts.Publishing.PublishingHistoryQuery.SentUnconfirmed,
                FamilyLibrarian.Contracts.Publishing.PublishingHistoryQuery.Cancelled
            },
            PublishingHistoryStatuses.All.ToArray());
        CollectionAssert.AreEqual(FamilyLibrarian.Contracts.Publishing.PublishingHistoryQuery.PageSizes.ToArray(), PublishingHistoryPaging.PageSizes.ToArray());
        Assert.AreEqual(25, PublishingHistoryPaging.PageSizes[0]);
        Assert.AreEqual(FamilyLibrarian.Contracts.Publishing.PublishingHistoryQuery.DefaultPageSize, FamilyLibrarian.Contracts.Publishing.PublishingHistoryQuery.PageSizes[0]);
        CollectionAssert.AreEqual(new[] { 25, 50, 100 }, PublishingHistoryPaging.PageSizes.ToArray());
        foreach (var destination in Enum.GetValues<PublishingDestination>())
        {
            Assert.IsTrue(new[]
            {
                FamilyLibrarian.Contracts.Publishing.PublishingHistoryQuery.Cwa,
                FamilyLibrarian.Contracts.Publishing.PublishingHistoryQuery.Audiobookshelf,
                FamilyLibrarian.Contracts.Publishing.PublishingHistoryQuery.Kindle
            }.Contains(destination.ToString()), $"{destination} has a wire name.");
        }
    }

    private static string Title(PublishingHistoryItem item) =>
        item.LibraryImport?.WorkTitle ?? item.Delivery?.WorkTitle ?? item.DeliveryAttempt!.WorkTitle!;

    private static Guid ItemId(PublishingHistoryItem item) =>
        item.LibraryImport?.Id ?? item.Delivery?.Id ?? item.DeliveryAttempt!.Id;

    private enum KindleOutcome
    {
        Pending,
        Failed,
        Unknown,
        Received,
        SentUnconfirmed,
        ReportedMissing,
        Cancelled
    }

    private sealed class Scene : IAsyncDisposable
    {
        private readonly AppDbContext _database;
        private readonly AppUser _user;
        private readonly DeliveryTarget _target;

        private Scene(AppDbContext database, AppUser user, DeliveryTarget target)
        {
            _database = database;
            _user = user;
            _target = target;
        }

        public AppDbContext Database => _database;

        public static async Task<Scene> CreateAsync(List<string>? statements = null)
        {
            if (PostgresFixture.UnavailableReason is not null)
            {
                Assert.Inconclusive(PostgresFixture.UnavailableReason);
            }

            var connection = await PostgresFixture.CreateMigratedDatabaseAsync();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connection, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "identity"));
            if (statements is not null)
            {
                options.LogTo(statements.Add, [RelationalEventId.CommandExecuted], LogLevel.Information);
            }

            var database = new AppDbContext(options.Options);
            var user = new AppUser { Id = Guid.NewGuid(), UserName = Guid.NewGuid().ToString(), Email = "reader@example.test", DisplayName = "Reader" };
            var target = new DeliveryTarget(user.Id, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "reader@kindle.com", Start);
            database.Users.Add(user);
            database.DeliveryTargets.Add(target);
            await database.SaveChangesAsync();
            return new Scene(database, user, target);
        }

        public ValueTask DisposeAsync() => _database.DisposeAsync();

        private PublishingHistoryService History => new(
            new PublishingHistoryIndex(_database), new LibraryImportRepository(_database),
            new AudiobookshelfDeliveryRepository(_database), new DeliveryAttemptRepository(_database));

        private PublishingQueueService Queue => new(
            new LibraryImportRepository(_database), new AudiobookshelfDeliveryRepository(_database), new DeliveryAttemptRepository(_database));

        public Task<PublishingHistoryPage> HistoryAsync(int page = 1, int pageSize = 25) =>
            HistoryAsync(new PublishingHistoryFilter(null, null, null), page, pageSize);

        public Task<PublishingHistoryPage> HistoryAsync(PublishingHistoryFilter filter, int page = 1, int pageSize = 25) =>
            History.ListAsync(filter, page, pageSize, CancellationToken.None);

        public Task<PublishingQueueSnapshot> CurrentAsync() => Queue.ListCurrentAsync(CancellationToken.None);

        public Task<PublishingQueueSnapshot> AllAsync() => Queue.ListAsync(CancellationToken.None);

        private async Task<(Work Work, RequestFormat Format)> WorkAsync(string title, RequestMediaType mediaType)
        {
            var work = new Work(title, null, null, null, PublicationStatus.Published, Start);
            var request = new BookRequest(_user.Id, work.Id, [mediaType], null, Start, mediaType == RequestMediaType.Ebook ? [_target.Id] : null);
            _database.Works.Add(work);
            _database.BookRequests.Add(request);
            await _database.SaveChangesAsync();
            return (work, request.Formats.Single());
        }

        public async Task CwaAsync(string title, LibraryImportStatus status, int minutes)
        {
            var at = Start.AddMinutes(minutes);
            var (work, format) = await WorkAsync(title, RequestMediaType.Ebook);
            var asset = new MediaAsset(work.Id, null, RequestMediaType.Ebook, ".epub", "book.epub", "book.epub", 100,
                Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), "application/epub+zip", format.Id, null, at);
            var import = new LibraryImport(asset.Id, at);
            switch (status)
            {
                case LibraryImportStatus.Available: import.MarkAvailable("42", at); break;
                case LibraryImportStatus.Failed: import.MarkFailed("CWA refused it.", at); break;
                case LibraryImportStatus.AwaitingVerification: import.MarkAwaitingVerification("book.epub"); break;
            }

            _database.MediaAssets.Add(asset);
            _database.LibraryImports.Add(import);
            await _database.SaveChangesAsync();
        }

        public async Task AudiobookshelfAsync(string title, AudiobookshelfDeliveryStatus status, int minutes, bool bundled = false)
        {
            var at = Start.AddMinutes(minutes);
            var (work, format) = await WorkAsync(title, RequestMediaType.Audiobook);
            AudiobookshelfDelivery delivery;
            if (bundled)
            {
                var bundleId = Guid.NewGuid();
                _database.MediaAssets.AddRange(
                    Track(work, format, at, "part2.m4b", bundleId, 2),
                    Track(work, format, at, "part1.m4b", bundleId, 1));
                delivery = AudiobookshelfDelivery.ForBundle(bundleId, at);
            }
            else
            {
                var asset = Track(work, format, at, "book.m4b", null, null);
                _database.MediaAssets.Add(asset);
                delivery = new AudiobookshelfDelivery(asset.Id, at);
            }

            switch (status)
            {
                case AudiobookshelfDeliveryStatus.Delivered: delivery.MarkDelivered("li_abc", at); break;
                case AudiobookshelfDeliveryStatus.Failed: delivery.MarkFailed("Audiobookshelf refused it.", at); break;
                case AudiobookshelfDeliveryStatus.NeedsReview: delivery.MarkNeedsReview("The answer was lost."); break;
                case AudiobookshelfDeliveryStatus.Verifying: delivery.MarkVerifying(); break;
            }

            _database.Deliveries.Add(delivery);
            await _database.SaveChangesAsync();
        }

        private static MediaAsset Track(Work work, RequestFormat format, DateTimeOffset at, string filename, Guid? bundleId, int? sequence) =>
            new(work.Id, null, RequestMediaType.Audiobook, ".m4b", filename, filename, 100,
                Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), "audio/mp4", format.Id, null, at,
                bundleId, sequence, bundleId is null ? null : 2);

        public Task KindleAsync(string title, KindleOutcome outcome, int minutes) => KindleChainAsync(title, [outcome], minutes);

        public async Task KindleChainAsync(string title, KindleOutcome[] outcomes, int minutes)
        {
            Guid? deliveryId = null;
            for (var index = 0; index < outcomes.Length; index++)
            {
                var at = Start.AddMinutes(minutes).AddSeconds(index);
                var attempt = new DeliveryAttempt(null, _user.Id, _target.Id, "cwa", "42", "epub", false, index + 1, at, title, deliveryId);
                deliveryId = attempt.DeliveryId;
                Apply(attempt, outcomes[index], at);
                _database.DeliveryAttempts.Add(attempt);
            }

            await _database.SaveChangesAsync();
        }

        private static void Apply(DeliveryAttempt attempt, KindleOutcome outcome, DateTimeOffset at)
        {
            if (outcome == KindleOutcome.Pending)
            {
                return;
            }

            if (outcome == KindleOutcome.Cancelled)
            {
                attempt.TransitionTo(DeliveryAttemptStatus.Cancelled, at, "Cancelled.");
                return;
            }

            attempt.TransitionTo(DeliveryAttemptStatus.Submitting, at);
            switch (outcome)
            {
                case KindleOutcome.Failed: attempt.TransitionTo(DeliveryAttemptStatus.Failed, at, "CWA refused it.", retryable: false); break;
                case KindleOutcome.Unknown: attempt.TransitionTo(DeliveryAttemptStatus.SubmissionUnknown, at, "No answer."); break;
                default:
                    attempt.TransitionTo(DeliveryAttemptStatus.Submitted, at);
                    if (outcome == KindleOutcome.Received) attempt.ConfirmReceived(at);
                    if (outcome == KindleOutcome.ReportedMissing) attempt.ReportMissing(at);
                    break;
            }
        }
    }
}
