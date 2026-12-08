// One-shot expected-value arrays in assertions are clearer inline than as static fields; CA1861 targets repeated calls.
#pragma warning disable CA1861
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Infrastructure.Tests.Acquisition;

/// <summary>
/// 77-12 / FL-77-02: the compact latest outcome per source, format and search mode, and the grouped, filtered, paged
/// history behind it. Pure projection over stored rows; nothing here calls a source.
/// </summary>
[TestClass]
public sealed class ProviderActivityProjectionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid RequestId = Guid.NewGuid();
    private static readonly Guid Ebook = Guid.NewGuid();
    private static readonly Guid Audiobook = Guid.NewGuid();
    private static readonly ProviderActivityFormat[] Formats = [new(Ebook, "Ebook"), new(Audiobook, "Audiobook")];

    private static ProviderAttempt Row(
        string provider, ProviderAttemptOutcome outcome, int minutes, string summary = "summary", Guid? format = null,
        DateTimeOffset? next = null, bool empty = false)
    {
        var attempt = new ProviderAttempt(
            RequestId, format ?? Ebook, provider, outcome, summary, T0.AddMinutes(minutes), next);
        return empty ? attempt.AsConclusivelyEmpty() : attempt;
    }

    private static ProviderActivity Project(
        IReadOnlyList<ProviderAttempt> ledger, IReadOnlyList<SupervisedSearch>? supervised = null,
        ProviderHistoryFilter? filter = null, int page = 1, int pageSize = 25,
        IReadOnlyDictionary<Guid, string>? display = null) =>
        ProviderActivityProjection.Project(
            ledger, display ?? new Dictionary<Guid, string>(), supervised ?? [], Formats, id => id.ToUpperInvariant(),
            filter ?? new ProviderHistoryFilter(null, null, null), page, pageSize);

    private static SupervisedSearch Search(
        string provider, Guid format, int minutes, Action<SupervisedSearch>? configure = null)
    {
        var search = new SupervisedSearch(RequestId, format, Guid.NewGuid(), provider, T0, T0);
        configure?.Invoke(search);
        return search;
    }

    // ---- latest outcome -------------------------------------------------------------------------------------------

    [TestMethod]
    public void TheLatestOutcomeIsTheNewestRowNotTheLastOneInTheInput()
    {
        var oldest = Row("alpha", ProviderAttemptOutcome.NoMatch, 0);
        var newest = Row("alpha", ProviderAttemptOutcome.CandidatesFound, 20, "two copies");
        var middle = Row("alpha", ProviderAttemptOutcome.Failed, 10);

        foreach (var ledger in new[] { new[] { oldest, newest, middle }, [middle, newest, oldest], [newest, oldest, middle] })
        {
            var latest = Project(ledger).Latest.Single();
            Assert.AreEqual("CandidatesFound", latest.Outcome);
            Assert.AreEqual("two copies", latest.Summary);
            Assert.AreEqual(T0.AddMinutes(20), latest.LastRecordedAtUtc);
            Assert.AreEqual(3, latest.RecordedCount);
        }
    }

    [TestMethod]
    public void RowsRecordedAtTheSameInstantAreOrderedByIdSoTheChoiceNeverDependsOnInputOrder()
    {
        var a = Row("alpha", ProviderAttemptOutcome.NoMatch, 5, "first");
        var b = Row("alpha", ProviderAttemptOutcome.Failed, 5, "second");
        var expected = a.Id.CompareTo(b.Id) > 0 ? a : b;

        Assert.AreEqual(expected.Summary, Project([a, b]).Latest.Single().Summary);
        Assert.AreEqual(expected.Summary, Project([b, a]).Latest.Single().Summary);
    }

    [TestMethod]
    public void EachFormatAndEachSourceGetsItsOwnRowAndTheOutcomesAreNeverMixedAcrossThem()
    {
        var latest = Project(
        [
            Row("beta", ProviderAttemptOutcome.Failed, 3, "beta ebook"),
            Row("alpha", ProviderAttemptOutcome.NoMatch, 1, "alpha ebook"),
            Row("alpha", ProviderAttemptOutcome.Acquired, 9, "alpha audiobook", Audiobook),
            Row("alpha", ProviderAttemptOutcome.Failed, 2, "alpha ebook later failure"),
            Row("beta", ProviderAttemptOutcome.CandidatesFound, 8, "beta audiobook", Audiobook)
        ]).Latest;

        CollectionAssert.AreEqual(
            new[] { "Ebook/ALPHA", "Ebook/BETA", "Audiobook/ALPHA", "Audiobook/BETA" },
            latest.Select(item => $"{item.MediaType}/{item.ProviderName}").ToArray(),
            "Formats in the request's order, then sources by name.");
        Assert.AreEqual("alpha ebook later failure", latest[0].Summary);
        Assert.AreEqual("beta ebook", latest[1].Summary);
        Assert.AreEqual("Acquired", latest[2].Outcome);
        Assert.AreEqual("CandidatesFound", latest[3].Outcome);
    }

    [TestMethod]
    public void TheDisplayOutcomeIsWhatIsShownNotTheStoredOne()
    {
        var submitted = Row("alpha", ProviderAttemptOutcome.Submitted, 0);
        var latest = Project([submitted], display: new Dictionary<Guid, string> { [submitted.Id] = ProviderAttemptDisplay.Finished }).Latest.Single();

        Assert.AreEqual("Finished", latest.Outcome);
    }

    // ---- attempt versus answer -----------------------------------------------------------------------------------------

    [TestMethod]
    public void AFailedAttemptIsNewerButNeverReplacesTheLastCompleteAnswer()
    {
        var answered = Row("alpha", ProviderAttemptOutcome.CandidatesFound, 0);
        var failed = Row("alpha", ProviderAttemptOutcome.Failed, 30, "The source timed out.");

        var latest = Project([answered, failed]).Latest.Single();

        Assert.AreEqual("Failed", latest.Outcome);
        Assert.AreEqual(T0.AddMinutes(30), latest.LastRecordedAtUtc);
        Assert.AreEqual(T0, latest.LastCompleteAnswerAtUtc, "The failure is an attempt, not an observation.");
    }

    [TestMethod]
    public void OnlyASearchedToTheEndNothingFoundIsAnAnswerAndABareNoMatchIsNot()
    {
        var bare = Row("alpha", ProviderAttemptOutcome.NoMatch, 0);
        Assert.IsNull(Project([bare]).Latest.Single().LastCompleteAnswerAtUtc, "A nothing-found that was never confirmed complete is an attempt.");

        var conclusive = Row("alpha", ProviderAttemptOutcome.NoMatch, 5, empty: true);
        Assert.AreEqual(T0.AddMinutes(5), Project([bare, conclusive]).Latest.Single().LastCompleteAnswerAtUtc);

        foreach (var outcome in new[] { ProviderAttemptOutcome.Failed, ProviderAttemptOutcome.Blocked, ProviderAttemptOutcome.Paused,
            ProviderAttemptOutcome.Retrying, ProviderAttemptOutcome.Resumed, ProviderAttemptOutcome.ApprovalEnded })
        {
            Assert.IsNull(Project([Row("alpha", outcome, 0)]).Latest.Single().LastCompleteAnswerAtUtc, outcome.ToString());
        }

        foreach (var outcome in new[] { ProviderAttemptOutcome.CandidatesFound, ProviderAttemptOutcome.Acquired, ProviderAttemptOutcome.Submitted })
        {
            Assert.AreEqual(T0, Project([Row("alpha", outcome, 0)]).Latest.Single().LastCompleteAnswerAtUtc, outcome.ToString());
        }
    }

    // ---- a conclusive lookup can be recorded as Failed (FoundNoEligibleSource) -------------------------------------------------

    [TestMethod]
    public void AFailedRowThatFoundNoEligibleSourceIsACompleteAnswerButStaysFailed()
    {
        // ExternalProviderRecheckService records "every offered copy was tried and none worked" as Failed + FoundNoEligibleSource.
        var conclusive = Row("alpha", ProviderAttemptOutcome.Failed, 5, "Every copy offered was tried.", empty: true);

        Assert.IsTrue(ProviderActivityProjection.IsCompleteAnswer(conclusive));
        var latest = Project([conclusive]).Latest.Single();
        Assert.AreEqual("Failed", latest.Outcome, "A finished search is not a successful acquisition.");
        Assert.AreEqual(T0.AddMinutes(5), latest.LastCompleteAnswerAtUtc);
    }

    [TestMethod]
    public void OnlyTheConclusiveFlagMakesAnOutcomeCompleteSoOrdinaryFailuresPartialsBlocksAndDeferralsStayIncomplete()
    {
        foreach (var outcome in new[] { ProviderAttemptOutcome.Failed, ProviderAttemptOutcome.Blocked, ProviderAttemptOutcome.Paused,
            ProviderAttemptOutcome.Retrying, ProviderAttemptOutcome.Resumed, ProviderAttemptOutcome.ApprovalEnded, ProviderAttemptOutcome.NoMatch })
        {
            Assert.IsFalse(ProviderActivityProjection.IsCompleteAnswer(Row("alpha", outcome, 0)), $"{outcome} without the flag");
        }

        // The flag is only ever set by AsConclusivelyEmpty on a lookup that searched to the end; with it, Failed is an answer.
        Assert.IsTrue(ProviderActivityProjection.IsCompleteAnswer(Row("alpha", ProviderAttemptOutcome.Failed, 0, empty: true)));
        Assert.IsTrue(ProviderActivityProjection.IsCompleteAnswer(Row("alpha", ProviderAttemptOutcome.NoMatch, 0, empty: true)));
    }

    [TestMethod]
    public void AnOrdinaryFailureAfterAConclusiveFailedAnswerLeavesTheEarlierAnswerIntact()
    {
        var conclusive = Row("alpha", ProviderAttemptOutcome.Failed, 5, "Every copy offered was tried.", empty: true);
        var ordinary = Row("alpha", ProviderAttemptOutcome.Failed, 50, "The source timed out.");

        var latest = Project([conclusive, ordinary]).Latest.Single();

        Assert.AreEqual("The source timed out.", latest.Summary);
        Assert.AreEqual(T0.AddMinutes(50), latest.LastRecordedAtUtc);
        Assert.AreEqual(T0.AddMinutes(5), latest.LastCompleteAnswerAtUtc, "Only the conclusive search was an answer; the timeout was an attempt.");
    }

    [TestMethod]
    public void TheLastCompleteAnswerAdvancesToTheNewestConclusiveSearchWhateverItsStoredOutcome()
    {
        var found = Row("alpha", ProviderAttemptOutcome.CandidatesFound, 0, "One copy.");
        var conclusiveFailed = Row("alpha", ProviderAttemptOutcome.Failed, 20, "Every copy offered was tried.", empty: true);
        var ordinary = Row("alpha", ProviderAttemptOutcome.Failed, 40, "Timed out.");

        Assert.AreEqual(T0, Project([found]).Latest.Single().LastCompleteAnswerAtUtc);
        Assert.AreEqual(T0.AddMinutes(20), Project([found, conclusiveFailed]).Latest.Single().LastCompleteAnswerAtUtc);
        Assert.AreEqual(T0.AddMinutes(20), Project([ordinary, conclusiveFailed, found]).Latest.Single().LastCompleteAnswerAtUtc);
    }

    [TestMethod]
    public void HistoryEntriesAndRepeatGroupingUseTheSameCompletenessRule()
    {
        var rows = new[]
        {
            Row("alpha", ProviderAttemptOutcome.Failed, 0, "Every copy offered was tried.", empty: true),
            Row("alpha", ProviderAttemptOutcome.Failed, 10, "Every copy offered was tried.", empty: true),
            Row("alpha", ProviderAttemptOutcome.Failed, 20, "Every copy offered was tried."),
            Row("alpha", ProviderAttemptOutcome.Failed, 30, "Every copy offered was tried.")
        };

        var groups = Project(rows).History.Groups;

        CollectionAssert.AreEqual(new[] { 2, 2 }, groups.Select(group => group.Count).ToArray(),
            "The same words and outcome, but an answer is not an attempt, so they are two groups.");
        Assert.IsTrue(groups[1].CompleteAnswer, "The conclusive pair.");
        Assert.IsFalse(groups[0].CompleteAnswer, "The ordinary pair.");
        Assert.IsTrue(rows.Take(2).All(row => ProviderActivityProjection.ToEntry(row).CompleteAnswer), "Entries read the same rule.");
        Assert.IsTrue(rows.Skip(2).All(row => !ProviderActivityProjection.ToEntry(row).CompleteAnswer));
    }

    [TestMethod]
    public void ABlockedPausedOrRetryingRowIsNeverAnAnswerEvenIfTheFlagIsSet()
    {
        foreach (var outcome in new[] { ProviderAttemptOutcome.Blocked, ProviderAttemptOutcome.Paused, ProviderAttemptOutcome.Retrying,
            ProviderAttemptOutcome.Resumed, ProviderAttemptOutcome.ApprovalEnded })
        {
            Assert.IsFalse(ProviderActivityProjection.IsCompleteAnswer(Row("alpha", outcome, 0, empty: true)), outcome.ToString());
        }
    }

    // ---- next check ---------------------------------------------------------------------------------------------------

    [TestMethod]
    public void ANextCheckIsOnlyEverTheStoredTimeAndMissingOnesAreSaidToBeMissing()
    {
        var stored = T0.AddHours(6);
        var withTime = Project([Row("alpha", ProviderAttemptOutcome.NoMatch, 0, next: stored)]).Latest.Single();
        Assert.AreEqual(ProviderNextCheck.EligibleFrom, withTime.NextCheck);
        Assert.AreEqual(stored, withTime.NextCheckAtUtc);

        var without = Project([Row("alpha", ProviderAttemptOutcome.Failed, 0)]).Latest.Single();
        Assert.AreEqual(ProviderNextCheck.NoneRecorded, without.NextCheck, "No time is invented from a cooldown the row does not hold.");
        Assert.IsNull(without.NextCheckAtUtc);

        var download = Project([Row("alpha", ProviderAttemptOutcome.Submitted, 0)]).Latest.Single();
        Assert.AreEqual(ProviderNextCheck.NotApplicable, download.NextCheck, "A download under way has no check to schedule.");
    }

    [TestMethod]
    public void OnlyTheNewestRowsNextCheckCountsAnEarlierRowsTimeIsNotShown()
    {
        var older = Row("alpha", ProviderAttemptOutcome.NoMatch, 0, next: T0.AddHours(24));
        var newer = Row("alpha", ProviderAttemptOutcome.NoMatch, 60);

        var latest = Project([older, newer]).Latest.Single();

        Assert.AreEqual(ProviderNextCheck.NoneRecorded, latest.NextCheck);
        Assert.IsNull(latest.NextCheckAtUtc);
    }

    // ---- supervised -----------------------------------------------------------------------------------------------------

    [TestMethod]
    public void ASupervisedSearchIsItsOwnRowBesideTheSameSourcesNormalOne()
    {
        var normal = Row("alpha", ProviderAttemptOutcome.NoMatch, 0, "normal said nothing");
        var supervised = Search("alpha", Ebook, 5, search => search.Complete("[{}]", 2, T0.AddMinutes(5)));

        var latest = Project([normal], [supervised]).Latest;

        Assert.HasCount(2, latest);
        Assert.AreEqual(ProviderActivityMode.Normal, latest[0].Mode);
        Assert.AreEqual("normal said nothing", latest[0].Summary);
        Assert.AreEqual(ProviderActivityMode.Supervised, latest[1].Mode);
        Assert.AreEqual("CandidatesFound", latest[1].Outcome);
        Assert.AreEqual("2 copies were found.", latest[1].Summary);
        Assert.AreEqual(T0.AddMinutes(5), latest[1].LastCompleteAnswerAtUtc);
        Assert.AreEqual(ProviderNextCheck.NotAutomatic, latest[1].NextCheck, "A complete supervised answer is never repeated automatically.");
        Assert.IsNull(latest[1].NextCheckAtUtc);
    }

    [TestMethod]
    public void ASupervisedFailureKeepsTheEarlierAnswerAndOnlyItsStoredRetryTimeIsShown()
    {
        var failing = Search("alpha", Ebook, 0, search => search.Fail("Source unreachable.", TimeSpan.FromMinutes(15), T0.AddMinutes(5)));
        var failed = Project([], [failing]).Latest.Single();
        Assert.AreEqual("Failed", failed.Outcome);
        Assert.AreEqual("Source unreachable.", failed.Summary);
        Assert.AreEqual(T0.AddMinutes(5), failed.LastRecordedAtUtc);
        Assert.IsNull(failed.LastCompleteAnswerAtUtc);
        Assert.AreEqual(ProviderNextCheck.RetryDue, failed.NextCheck);
        Assert.AreEqual(failing.NextAttemptAtUtc, failed.NextCheckAtUtc);
        Assert.AreEqual(T0.AddMinutes(20), failed.NextCheckAtUtc, "Five minutes in plus the stored fifteen-minute retry delay.");

        var exhausted = Search("alpha", Ebook, 0, search =>
        {
            for (var attempt = 0; attempt <= SupervisedSearch.MaximumRetries; attempt++)
            {
                search.Fail("Still unreachable.", TimeSpan.FromMinutes(15), T0.AddMinutes(attempt));
            }
        });
        var spent = Project([], [exhausted]).Latest.Single();
        Assert.AreEqual(ProviderNextCheck.NotAutomatic, spent.NextCheck, "Retries are used up, so none is promised.");

        var answeredThenFailed = Search("alpha", Ebook, 0, search =>
        {
            search.Complete("[{}]", 1, T0.AddMinutes(1));
            search.Fail("A later search failed.", TimeSpan.FromMinutes(15), T0.AddMinutes(9));
        });
        var both = Project([], [answeredThenFailed]).Latest.Single();
        Assert.AreEqual("Failed", both.Outcome);
        Assert.AreEqual(T0.AddMinutes(9), both.LastRecordedAtUtc);
        Assert.AreEqual(T0.AddMinutes(1), both.LastCompleteAnswerAtUtc);
    }

    [TestMethod]
    public void ASupervisedRecordNothingHasSearchedYetSaysNothing()
    {
        Assert.IsEmpty(Project([], [Search("alpha", Ebook, 0)]).Latest);
    }

    [TestMethod]
    public void TheNewestSupervisedRecordForASourceAndFormatWinsAndOtherFormatsStaySeparate()
    {
        var older = Search("alpha", Ebook, 0, search => search.Complete("[]", 0, T0));
        var newer = Search("alpha", Ebook, 0, search => search.Complete("[{}]", 3, T0.AddHours(2)));
        var audio = Search("alpha", Audiobook, 0, search => search.Complete("[]", 0, T0.AddHours(1)));

        var latest = Project([], [older, newer, audio]).Latest;

        Assert.HasCount(2, latest);
        Assert.AreEqual("3 copies were found.", latest.Single(item => item.RequestFormatId == Ebook).Summary);
        Assert.AreEqual("NoMatch", latest.Single(item => item.RequestFormatId == Audiobook).Outcome);
    }

    // ---- grouping -----------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void RepeatedIdenticalResultsAreOneGroupThatKeepsEveryRecord()
    {
        var rows = Enumerable.Range(0, 12)
            .Select(index => Row("alpha", ProviderAttemptOutcome.NoMatch, index * 60, "Nothing found.", empty: true)).ToArray();

        var history = Project(rows).History;

        var group = history.Groups.Single();
        Assert.AreEqual(12, group.Count);
        Assert.AreEqual(12, history.TotalRecords);
        Assert.AreEqual(1, history.TotalGroups);
        Assert.AreEqual(rows[0].Id, group.Id, "The group is named by its oldest record, which never changes as more arrive.");
        Assert.AreEqual(T0, group.FirstAtUtc);
        Assert.AreEqual(T0.AddMinutes(11 * 60), group.LastAtUtc);
        Assert.AreEqual(rows[^1].Id, group.LastEntryId, "Its two end records name the range its members are read from.");
        Assert.IsTrue(group.CompleteAnswer);
    }

    [TestMethod]
    public void AGroupKeepsItsIdentityWhenAnotherIdenticalResultJoinsIt()
    {
        var first = Row("alpha", ProviderAttemptOutcome.NoMatch, 0, "Nothing.", empty: true);
        var second = Row("alpha", ProviderAttemptOutcome.NoMatch, 60, "Nothing.", empty: true);
        var third = Row("alpha", ProviderAttemptOutcome.NoMatch, 120, "Nothing.", empty: true);

        Assert.AreEqual(Project([first, second]).History.Groups.Single().Id, Project([first, second, third]).History.Groups.Single().Id);
    }

    [TestMethod]
    public void ADifferentResultBetweenTwoIdenticalOnesSplitsThemAndNothingIsHidden()
    {
        var rows = new[]
        {
            Row("alpha", ProviderAttemptOutcome.NoMatch, 0, "Nothing.", empty: true),
            Row("alpha", ProviderAttemptOutcome.NoMatch, 10, "Nothing.", empty: true),
            Row("alpha", ProviderAttemptOutcome.Failed, 20, "Timed out."),
            Row("alpha", ProviderAttemptOutcome.NoMatch, 30, "Nothing.", empty: true)
        };

        var groups = Project(rows).History.Groups;

        CollectionAssert.AreEqual(new[] { 1, 1, 2 }, groups.Select(group => group.Count).ToArray());
        CollectionAssert.AreEqual(new[] { "NoMatch", "Failed", "NoMatch" }, groups.Select(group => group.Outcome).ToArray(), "Newest first.");
        Assert.AreEqual(4, Project(rows).History.TotalRecords);
    }

    [TestMethod]
    public void SameWordsButDifferentCompletenessOrWordingAreNotTheSameResult()
    {
        var rows = new[]
        {
            Row("alpha", ProviderAttemptOutcome.NoMatch, 0, "Nothing.", empty: true),
            Row("alpha", ProviderAttemptOutcome.NoMatch, 10, "Nothing."),
            Row("alpha", ProviderAttemptOutcome.NoMatch, 20, "Nothing found today.")
        };

        Assert.AreEqual(3, Project(rows).History.Groups.Count);
    }

    [TestMethod]
    public void AnotherSourcesRowsBetweenTwoIdenticalResultsDoNotBreakTheRun()
    {
        var rows = new[]
        {
            Row("alpha", ProviderAttemptOutcome.NoMatch, 0, "Nothing.", empty: true),
            Row("beta", ProviderAttemptOutcome.Failed, 5, "Down."),
            Row("alpha", ProviderAttemptOutcome.NoMatch, 10, "Nothing.", empty: true),
            Row("alpha", ProviderAttemptOutcome.NoMatch, 15, "Nothing.", Audiobook, empty: true)
        };

        var groups = Project(rows).History.Groups;

        Assert.AreEqual(3, groups.Count, "alpha/Ebook (2), beta/Ebook (1), alpha/Audiobook (1).");
        Assert.AreEqual(2, groups.Single(group => group.ProviderId == "alpha" && group.RequestFormatId == Ebook).Count);
    }

    [TestMethod]
    public void TheHistoryOrderIsNewestFirstAndDoesNotDependOnTheInputOrder()
    {
        var rows = Enumerable.Range(0, 6)
            .Select(index => Row(index % 2 == 0 ? "alpha" : "beta", ProviderAttemptOutcome.Failed, index * 10, $"failure {index}")).ToArray();

        var forward = Project(rows).History.Groups.Select(group => group.Summary).ToArray();
        var shuffled = Project([rows[3], rows[0], rows[5], rows[2], rows[4], rows[1]]).History.Groups.Select(group => group.Summary).ToArray();

        CollectionAssert.AreEqual(new[] { "failure 5", "failure 4", "failure 3", "failure 2", "failure 1", "failure 0" }, forward);
        CollectionAssert.AreEqual(forward, shuffled);
    }

    [TestMethod]
    public void AGroupShowsTheDisplayOutcomeSoARowThatHasSinceFinishedIsNotGroupedWithOneStillRunning()
    {
        var finished = Row("alpha", ProviderAttemptOutcome.Submitted, 0, "Submitted.");
        var running = Row("alpha", ProviderAttemptOutcome.Submitted, 10, "Submitted.");

        var groups = Project(
            [finished, running],
            display: new Dictionary<Guid, string> { [finished.Id] = "Finished", [running.Id] = "Submitted" }).History.Groups;

        CollectionAssert.AreEqual(new[] { "Submitted", "Finished" }, groups.Select(group => group.Outcome).ToArray());
    }

    // ---- filters and paging ------------------------------------------------------------------------------------------------------

    private static ProviderAttempt[] Mixed() =>
    [
        Row("alpha", ProviderAttemptOutcome.NoMatch, 0, "a-e-nothing", empty: true),
        Row("alpha", ProviderAttemptOutcome.Failed, 10, "a-e-failed"),
        Row("beta", ProviderAttemptOutcome.CandidatesFound, 20, "b-e-found"),
        Row("alpha", ProviderAttemptOutcome.Acquired, 30, "a-a-acquired", Audiobook),
        Row("beta", ProviderAttemptOutcome.Failed, 40, "b-a-failed", Audiobook)
    ];

    [TestMethod]
    public void TheProviderFormatAndOutcomeFiltersNarrowTheHistoryAndCombine()
    {
        var all = Mixed();
        Assert.AreEqual(5, Project(all).History.TotalGroups);

        Assert.AreEqual(3, Project(all, filter: new("alpha", null, null)).History.TotalGroups);
        Assert.AreEqual(3, Project(all, filter: new("ALPHA", null, null)).History.TotalGroups, "Provider ids compare without case.");
        Assert.AreEqual(2, Project(all, filter: new(null, Audiobook, null)).History.TotalGroups);
        Assert.AreEqual(2, Project(all, filter: new(null, null, "Failed")).History.TotalGroups);
        Assert.AreEqual(1, Project(all, filter: new("beta", Audiobook, "Failed")).History.TotalGroups);
        Assert.AreEqual("b-a-failed", Project(all, filter: new("beta", Audiobook, "Failed")).History.Groups.Single().Summary);
        Assert.AreEqual(0, Project(all, filter: new("beta", Ebook, "Acquired")).History.TotalGroups);
    }

    [TestMethod]
    public void FiltersNeverChangeTheLatestRowsSoActionableStateStaysVisible()
    {
        var all = Mixed();
        var unfiltered = Project(all).Latest;

        var filtered = Project(all, filter: new("nobody", Guid.NewGuid(), "Resumed"));

        Assert.AreEqual(0, filtered.History.TotalGroups);
        CollectionAssert.AreEqual(
            unfiltered.Select(item => (item.ProviderId, item.RequestFormatId, item.Outcome)).ToArray(),
            filtered.Latest.Select(item => (item.ProviderId, item.RequestFormatId, item.Outcome)).ToArray());
    }

    [TestMethod]
    public void TheFilterOptionsListOnlyWhatTheWholeHistoryHoldsEvenWhileFiltered()
    {
        var options = Project(Mixed(), filter: new("beta", Audiobook, "Failed")).History.Options;

        CollectionAssert.AreEqual(new[] { "alpha", "beta" }, options.Providers.Select(item => item.ProviderId).ToArray());
        CollectionAssert.AreEqual(new[] { Ebook, Audiobook }, options.Formats.Select(item => item.RequestFormatId).ToArray());
        CollectionAssert.AreEqual(new[] { "CandidatesFound", "Acquired", "Failed", "NoMatch" }.OrderBy(name => name).ToArray(),
            options.Outcomes.OrderBy(name => name).ToArray());
    }

    [TestMethod]
    public void PagingIsOverGroupsAndAPastTheEndPageShowsTheLastOne()
    {
        var rows = Enumerable.Range(0, 60).Select(index => Row("alpha", ProviderAttemptOutcome.Failed, index, $"failure {index}")).ToArray();

        var first = Project(rows).History;
        Assert.AreEqual(25, first.Groups.Count);
        Assert.AreEqual(60, first.TotalGroups);
        Assert.AreEqual("failure 59", first.Groups[0].Summary);

        var third = Project(rows, page: 3).History;
        Assert.AreEqual(10, third.Groups.Count);
        Assert.AreEqual("failure 9", third.Groups[0].Summary);

        var beyond = Project(rows, page: 99).History;
        Assert.AreEqual(3, beyond.Page);
        Assert.AreEqual(10, beyond.Groups.Count);

        Assert.AreEqual(50, Project(rows, pageSize: 50).History.Groups.Count);
        Assert.AreEqual(60, Project(rows, pageSize: 100).History.Groups.Count);
    }

    [TestMethod]
    public void AnUnofferedPageSizeIsRefused()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Project([], pageSize: 30));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Project([], page: 0));
    }

    [TestMethod]
    public void OutcomeFilterNamesAreMatchedByNameOnly()
    {
        foreach (var name in new[] { "Failed", "failed", "NoMatch", "Finished", "MovedOn", "ApprovalEnded" })
        {
            Assert.IsTrue(ProviderActivityOutcomes.IsKnown(name), name);
        }

        foreach (var name in new[] { "1", "0", "Failed,NoMatch", "Nope", "", " Failed" })
        {
            Assert.IsFalse(ProviderActivityOutcomes.IsKnown(name), name);
        }
    }

    [TestMethod]
    public void ARowForAFormatTheRequestNoLongerHasStaysVisibleUnderOther()
    {
        var orphan = Row("alpha", ProviderAttemptOutcome.Failed, 0, "orphan", Guid.NewGuid());

        Assert.AreEqual("Other", Project([orphan]).Latest.Single().MediaType);
        Assert.AreEqual("Other", Project([orphan]).History.Groups.Single().MediaType);
    }
}
