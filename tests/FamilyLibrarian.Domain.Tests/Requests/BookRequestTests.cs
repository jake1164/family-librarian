using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Domain.Tests.Requests;

/// <summary>
/// The request rules that must hold no matter which caller reaches them.
/// </summary>
[TestClass]
public sealed class BookRequestTests
{
    private static readonly DateTimeOffset CreatedAt =
        new(2026, 8, 13, 9, 0, 0, TimeSpan.Zero);

    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid WorkId = Guid.NewGuid();
    private static readonly string[] RetainedReviewCandidateDetails =
    [
        "EPUB · Published 2014 · Example Press",
        "epub · published 2014 · example press",
        "EPUB · Published 2015 · Archive House"
    ];
    [TestMethod]
    public void ANewRequestStartsPendingWithOneRowPerRequestedFormat()
    {
        var request = Create(RequestMediaType.Ebook, RequestMediaType.Audiobook);

        Assert.AreEqual(RequestStatus.PendingAcquisition, request.Status);
        Assert.IsTrue(request.IsActive);
        CollectionAssert.AreEquivalent(
            new[] { RequestMediaType.Ebook, RequestMediaType.Audiobook },
            request.Formats.Select(format => format.MediaType).ToArray());
        Assert.IsTrue(request.Formats.All(format => format.Status == RequestFormatStatus.Requested));
    }

    [TestMethod]
    public void CreationIsRecordedInStatusHistoryWithNoPriorStatus()
    {
        var request = Create(RequestMediaType.Ebook);

        var entry = request.StatusHistory.Single();
        Assert.IsNull(entry.FromStatus);
        Assert.AreEqual(RequestStatus.PendingAcquisition, entry.ToStatus);
        Assert.AreEqual(UserId, entry.ActorUserId);
        Assert.AreEqual(CreatedAt, entry.OccurredAtUtc);
    }

    [TestMethod]
    public void ARepeatedFormatCollapsesRatherThanCreatingTwoRows()
    {
        var request = Create(RequestMediaType.Ebook, RequestMediaType.Ebook);

        Assert.AreEqual(1, request.Formats.Count);
    }

    [TestMethod]
    public void ARequestWithNoFormatIsRejected() =>
        Assert.ThrowsExactly<ArgumentException>(() =>
            new BookRequest(UserId, WorkId, [], null, CreatedAt));

    [TestMethod]
    public void AnUnknownMediaTypeIsRejected() =>
        Assert.ThrowsExactly<ArgumentException>(() =>
            new BookRequest(UserId, WorkId, [(RequestMediaType)99], null, CreatedAt));

    [TestMethod]
    public void ANoteLongerThanTheColumnIsRejectedBeforeItReachesTheDatabase() =>
        Assert.ThrowsExactly<ArgumentException>(() =>
            new BookRequest(
                UserId,
                WorkId,
                [RequestMediaType.Ebook],
                new string('x', BookRequest.MaxNoteLength + 1),
                CreatedAt));

    [TestMethod]
    public void CancellingMovesTheFormatsAndWritesHistory()
    {
        var request = Create(RequestMediaType.Ebook, RequestMediaType.Audiobook);
        var cancelledAt = CreatedAt.AddHours(2);

        request.TransitionTo(RequestStatus.Cancelled, UserId, "Found it elsewhere.", cancelledAt);

        Assert.AreEqual(RequestStatus.Cancelled, request.Status);
        Assert.IsFalse(request.IsActive);
        Assert.AreEqual(cancelledAt, request.StatusChangedAtUtc);
        Assert.IsTrue(request.Formats.All(format => format.Status == RequestFormatStatus.Cancelled));

        var latest = request.StatusHistory.Last();
        Assert.AreEqual(RequestStatus.PendingAcquisition, latest.FromStatus);
        Assert.AreEqual(RequestStatus.Cancelled, latest.ToStatus);
        Assert.AreEqual("Found it elsewhere.", latest.Reason);
    }

    [TestMethod]
    public void ReopeningACancelledRequestReturnsItToTheQueueWithItsFormatsLive()
    {
        var request = Create(RequestMediaType.Ebook);
        request.TransitionTo(RequestStatus.Cancelled, UserId, null, CreatedAt.AddHours(1));

        request.TransitionTo(RequestStatus.PendingAcquisition, UserId, null, CreatedAt.AddHours(2));

        Assert.AreEqual(RequestStatus.PendingAcquisition, request.Status);
        Assert.IsTrue(request.IsActive);
        Assert.IsTrue(request.Formats.All(format => format.Status == RequestFormatStatus.Requested));
        Assert.AreEqual(3, request.StatusHistory.Count);
    }

    [TestMethod]
    public void ReturningAPartlyDeliveredRequestToTheQueueDoesNotReopenAnAlreadyAvailableFormat()
    {
        var request = Create(RequestMediaType.Ebook, RequestMediaType.Audiobook);
        var ebookId = request.Formats.Single(format => format.MediaType == RequestMediaType.Ebook).Id;
        request.MarkFormatAvailable(ebookId, CreatedAt.AddHours(1));
        request.TransitionTo(RequestStatus.NeedsReview, UserId, null, CreatedAt.AddHours(2));

        request.TransitionTo(RequestStatus.PendingAcquisition, UserId, null, CreatedAt.AddHours(3));

        Assert.AreEqual(
            RequestFormatStatus.Available,
            request.Formats.Single(format => format.MediaType == RequestMediaType.Ebook).Status);
        Assert.AreEqual(
            RequestFormatStatus.Requested,
            request.Formats.Single(format => format.MediaType == RequestMediaType.Audiobook).Status);
    }

    [TestMethod]
    public void MakingTheOnlyRequestedFormatAvailableCompletesTheRequestAndRecordsHistory()
    {
        var request = Create(RequestMediaType.Ebook);
        var completedAt = CreatedAt.AddHours(1);

        var completed = request.MarkFormatAvailable(request.Formats.Single().Id, completedAt);

        Assert.IsTrue(completed);
        Assert.AreEqual(RequestStatus.Available, request.Status);
        Assert.AreEqual(RequestFormatStatus.Available, request.Formats.Single().Status);
        Assert.AreEqual(RequestStatus.Available, request.StatusHistory.Last().ToStatus);
    }

    [TestMethod]
    public void ADisallowedTransitionIsRefusedAndChangesNothing()
    {
        var request = Create(RequestMediaType.Ebook);
        request.TransitionTo(RequestStatus.Cancelled, UserId, null, CreatedAt.AddHours(1));

        // Cancelled reopens only to PendingAcquisition; it cannot jump straight to
        // a review or unavailable state.
        Assert.ThrowsExactly<InvalidRequestTransitionException>(() =>
            request.TransitionTo(RequestStatus.NeedsReview, UserId, null, CreatedAt.AddHours(2)));

        Assert.AreEqual(RequestStatus.Cancelled, request.Status);
        Assert.AreEqual(2, request.StatusHistory.Count);
    }

    [TestMethod]
    public void RequestsFormatAnswersOnlyForWhatWasAsked()
    {
        var request = Create(RequestMediaType.Audiobook);

        Assert.IsTrue(request.RequestsFormat(RequestMediaType.Audiobook));
        Assert.IsFalse(request.RequestsFormat(RequestMediaType.Ebook));
    }

    [TestMethod]
    public void RequestingDeliveryAtCreationRecordsItOnTheOwningParticipant()
    {
        var deliveryTargetId = Guid.NewGuid();

        var request = new BookRequest(UserId, WorkId, [RequestMediaType.Ebook], null, CreatedAt, [deliveryTargetId]);

        var participant = request.Participants.Single();
        Assert.AreEqual(deliveryTargetId, participant.DeliveryTargets.Single().DeliveryTargetId);
    }

    [TestMethod]
    public void DeliveryIsNotRequestedByDefault()
    {
        var request = Create(RequestMediaType.Ebook);

        Assert.IsEmpty(request.Participants.Single().DeliveryTargets);
    }

    [TestMethod]
    public void RequestingDeliveryWithoutTheEbookFormatIsRejected() =>
        Assert.ThrowsExactly<ArgumentException>(() =>
            new BookRequest(UserId, WorkId, [RequestMediaType.Audiobook], null, CreatedAt, [Guid.NewGuid()]));

    [TestMethod]
    public void JoinCanAddDeliveryIntentForANewParticipant()
    {
        var request = Create(RequestMediaType.Ebook);
        var joiningUserId = Guid.NewGuid();
        var deliveryTargetId = Guid.NewGuid();

        request.Join(joiningUserId, [RequestMediaType.Ebook], null, CreatedAt.AddHours(1), [deliveryTargetId]);

        var participant = request.Participants.Single(candidate => candidate.UserId == joiningUserId);
        Assert.AreEqual(deliveryTargetId, participant.DeliveryTargets.Single().DeliveryTargetId);
    }

    [TestMethod]
    public void RejoiningReplacesThePreviouslyRequestedDeliveryTarget()
    {
        var request = Create(RequestMediaType.Ebook);
        var firstTargetId = Guid.NewGuid();
        request.Join(UserId, [RequestMediaType.Ebook], null, CreatedAt.AddHours(1), [firstTargetId]);

        request.Join(UserId, [RequestMediaType.Ebook], null, CreatedAt.AddHours(2), deliveryTargetIds: null);

        Assert.IsEmpty(request.Participants.Single().DeliveryTargets);
    }

    [TestMethod]
    public void RejoiningKeepsTheKindlesStillChosenAndReplacesTheRest()
    {
        var request = Create(RequestMediaType.Ebook);
        var kept = Guid.NewGuid();
        var added = Guid.NewGuid();
        request.Join(UserId, [RequestMediaType.Ebook], null, CreatedAt.AddHours(1), [kept, Guid.NewGuid()]);
        var keptLink = request.Participants.Single().DeliveryTargets.Single(link => link.DeliveryTargetId == kept);

        request.Join(UserId, [RequestMediaType.Ebook], null, CreatedAt.AddHours(2), [kept, added, added]);

        var links = request.Participants.Single().DeliveryTargets;
        CollectionAssert.AreEquivalent(new[] { kept, added }, links.Select(link => link.DeliveryTargetId).ToArray());
        Assert.IsTrue(links.Contains(keptLink));
    }

    /// <summary>
    /// F6 regression: joining again to add a *different* format the caller
    /// never mentions delivery for must not erase a Kindle target already
    /// set for the ebook -- unlike <see cref="RejoiningReplacesThePreviouslyRequestedDeliveryTarget"/>,
    /// which re-specifies the ebook format itself and is therefore authoritative.
    /// </summary>
    [TestMethod]
    public void AddingAnAudiobookFormatPreservesTheExistingEbookDeliveryTarget()
    {
        var request = Create(RequestMediaType.Ebook);
        var targetId = Guid.NewGuid();
        request.Join(UserId, [RequestMediaType.Ebook], null, CreatedAt.AddHours(1), [targetId]);

        request.Join(UserId, [RequestMediaType.Audiobook], null, CreatedAt.AddHours(2), deliveryTargetIds: null);

        var participant = request.Participants.Single();
        Assert.AreEqual(targetId, participant.DeliveryTargets.Single().DeliveryTargetId);
        Assert.IsTrue(participant.WantsEbook);
        Assert.IsTrue(participant.WantsAudiobook);
    }

    [TestMethod]
    public void PreferenceReviewRetainsEveryDistinctProviderRecordForLibrarianReview()
    {
        var request = Create(RequestMediaType.Ebook);
        var formatId = request.Formats.Single().Id;

        request.MarkNeedsReview(
            RequestReviewCategory.PreferenceAmbiguity,
            "Choose an edition.",
            CreatedAt.AddHours(1),
            [
                new RequestReviewCandidateInput(formatId, "provider-a", "opaque-a", "The Martian", "Andy Weir", "en", "EPUB · Published 2014 · Example Press", null, null, false),
                new RequestReviewCandidateInput(formatId, "provider-a", "opaque-b", "the   martian", "Weir, Andy", "EN", "epub · published 2014 · example press", null, null, false),
                new RequestReviewCandidateInput(formatId, "provider-a", "opaque-c", "The Martian", "Andy Weir", "en", "EPUB · Published 2015 · Archive House", null, null, false)
            ]);

        Assert.HasCount(3, request.ReviewCandidates);
        Assert.AreEqual("opaque-a", request.ReviewCandidates.First().ProviderResultId);
        CollectionAssert.AreEquivalent(
            RetainedReviewCandidateDetails,
            request.ReviewCandidates.Select(candidate => candidate.Details).ToArray());
    }

    /// <summary>
    /// The live bug: two formats of the same request can each complete their
    /// own lookup in the same background pass. Whichever gets there first
    /// correctly calls <see cref="BookRequest.MarkNeedsReview"/> and flips the
    /// status; the second format's own candidates must then be added, not
    /// silently dropped (the old behavior for any caller that only checked
    /// for <see cref="RequestStatus.PendingAcquisition"/>) or wipe the first
    /// format's candidates (what <see cref="BookRequest.RefreshPreferenceReview"/>
    /// would do, since it replaces the whole list).
    /// </summary>
    [TestMethod]
    public void AddReviewCandidatesForFormatAddsASecondFormatWithoutDisturbingTheFirst()
    {
        var request = Create(RequestMediaType.Ebook, RequestMediaType.Audiobook);
        var ebookFormatId = request.Formats.Single(format => format.MediaType == RequestMediaType.Ebook).Id;
        var audiobookFormatId = request.Formats.Single(format => format.MediaType == RequestMediaType.Audiobook).Id;

        request.MarkNeedsReview(
            RequestReviewCategory.PreferenceAmbiguity,
            "Found 23 candidate(s); choose a reviewed candidate before acquisition.",
            CreatedAt.AddHours(1),
            [new RequestReviewCandidateInput(
                ebookFormatId, "example-source", "ebook-ref", "Day of the Dead", "Rebecca Pettiford", "en", null, null, null, false)]);

        request.AddReviewCandidatesForFormat(
            audiobookFormatId,
            "Found 1 candidate(s); choose a reviewed candidate before acquisition.",
            CreatedAt.AddHours(1).AddSeconds(2),
            [new RequestReviewCandidateInput(
                audiobookFormatId, "example-indexer", "audio-ref", "Threshing Day", "Rebecca Yarros", "en", null, null, null, false)]);

        Assert.HasCount(2, request.ReviewCandidates);
        Assert.IsTrue(request.ReviewCandidates.Any(candidate =>
            candidate.RequestFormatId == ebookFormatId && candidate.ProviderResultId == "ebook-ref"));
        Assert.IsTrue(request.ReviewCandidates.Any(candidate =>
            candidate.RequestFormatId == audiobookFormatId && candidate.ProviderResultId == "audio-ref"));
    }

    [TestMethod]
    public void AddReviewCandidatesForFormatIsANoOpWhenThatFormatAlreadyHasCandidates()
    {
        var request = Create(RequestMediaType.Ebook);
        var formatId = request.Formats.Single().Id;
        request.MarkNeedsReview(
            RequestReviewCategory.PreferenceAmbiguity,
            "Found 1 candidate(s).",
            CreatedAt.AddHours(1),
            [new RequestReviewCandidateInput(formatId, "example-source", "ref-1", "Title", "Author", "en", null, null, null, false)]);

        request.AddReviewCandidatesForFormat(
            formatId,
            "A retry landed here after success.",
            CreatedAt.AddHours(2),
            [new RequestReviewCandidateInput(formatId, "example-source", "ref-2", "Title", "Author", "en", null, null, null, false)]);

        Assert.HasCount(1, request.ReviewCandidates);
        Assert.AreEqual("ref-1", request.ReviewCandidates.Single().ProviderResultId);
    }

    [TestMethod]
    public void AddReviewCandidatesForFormatThrowsWhenNotAlreadyAPreferenceReview()
    {
        var request = Create(RequestMediaType.Ebook);
        var formatId = request.Formats.Single().Id;

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            request.AddReviewCandidatesForFormat(
                formatId, "reason", CreatedAt.AddHours(1),
                [new RequestReviewCandidateInput(formatId, "example-source", "ref", "Title", "Author", "en", null, null, null, false)]));
    }

    [TestMethod]
    public void RefreshPreferenceReviewReplacesLegacyEvidenceWithoutReopeningTheRequest()
    {
        var request = Create(RequestMediaType.Audiobook);
        var formatId = request.Formats.Single().Id;
        request.MarkNeedsReview(
            RequestReviewCategory.PreferenceAmbiguity,
            "Multiple plausible editions were found.",
            CreatedAt.AddHours(1),
            [new RequestReviewCandidateInput(formatId, "gutendex", "9147", "Moby Dick", "Herman Melville", "en", null, null, null, false)]);

        request.RefreshPreferenceReview(
            "Project Gutenberg found 2 eligible records. Its leading record (#28794, 5,505 downloads) is only 1.8× the runner-up (#9147, 3,064). Automatic selection requires at least 1,000 downloads and a 3× lead.",
            CreatedAt.AddHours(2),
            [
                new RequestReviewCandidateInput(formatId, "gutendex", "9147", "Moby Dick", "Herman Melville", "en", "MP3 audiobook · 155 parts · 3,064 source downloads", null, null, false),
                new RequestReviewCandidateInput(formatId, "gutendex", "28794", "Moby Dick", "Herman Melville", "en", "MP3 audiobook · 44 parts · 5,505 source downloads", null, null, false)
            ]);

        Assert.AreEqual(RequestStatus.NeedsReview, request.Status);
        Assert.HasCount(2, request.ReviewCandidates);
        Assert.AreEqual("28794", request.ReviewCandidates.Last().ProviderResultId);
        Assert.IsTrue(request.StatusHistory.Last().Reason!.Contains("1.8×", StringComparison.Ordinal));
    }

    private static BookRequest Create(params RequestMediaType[] mediaTypes) =>
        new(UserId, WorkId, mediaTypes, null, CreatedAt);

    // The lab: a review reason built from three long provider failures exceeded the limit, the domain threw, and the
    // background pass that moves every request forward failed on each run.
    [TestMethod]
    public void AReasonTheSystemWroteIsTrimmedToFitInsteadOfRejected()
    {
        var request = new BookRequest(UserId, WorkId, [RequestMediaType.Audiobook], null, CreatedAt);
        var longReason = string.Concat(Enumerable.Repeat("Attempt did not work out because of a long provider message. ", 40));

        request.TransitionTo(RequestStatus.NeedsReview, actorUserId: null, longReason, CreatedAt.AddMinutes(1));

        Assert.AreEqual(RequestStatus.NeedsReview, request.Status);
        var recorded = request.StatusHistory.Last().Reason!;
        Assert.AreEqual(BookRequest.MaxReasonLength, recorded.Length);
        Assert.EndsWith("…", recorded);
    }

    [TestMethod]
    public void AReasonAPersonWroteMustFitAndARejectedOneChangesNothing()
    {
        var request = new BookRequest(UserId, WorkId, [RequestMediaType.Audiobook], null, CreatedAt);
        var tooLong = new string('x', BookRequest.MaxReasonLength + 1);

        Assert.ThrowsExactly<ArgumentException>(() =>
            request.TransitionTo(RequestStatus.Cancelled, actorUserId: UserId, tooLong, CreatedAt.AddMinutes(1)));
        Assert.AreEqual(RequestStatus.PendingAcquisition, request.Status, "A rejected reason must leave the request as it was.");
    }
}
