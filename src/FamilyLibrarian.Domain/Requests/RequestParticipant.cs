namespace FamilyLibrarian.Domain.Requests;

/// <summary>A person's interest in a shared request; notes remain private to that person and librarians.</summary>
public sealed class RequestParticipant
{
    private readonly List<ParticipantDeliveryTarget> _deliveryTargets = [];

    private RequestParticipant() { }

    internal RequestParticipant(Guid requestId, Guid userId, IEnumerable<RequestMediaType> formats,
        string? note, DateTimeOffset atUtc, IReadOnlyCollection<Guid>? deliveryTargetIds = null)
    {
        RequestId = requestId;
        UserId = userId;
        JoinedAtUtc = atUtc;
        Join(formats, note, deliveryTargetIds);
    }

    public Guid RequestId { get; private set; }
    public Guid UserId { get; private set; }
    public bool WantsEbook { get; private set; }
    public bool WantsAudiobook { get; private set; }
    public string? Note { get; private set; }

    /// <summary>
    /// The Kindles this participant asked to receive the ebook on, snapshotted
    /// at request/join time per the same rule as <see cref="WantsEbook"/>/<see cref="WantsAudiobook"/>:
    /// changing delivery settings later must not alter an existing request.
    /// Only meaningful alongside <see cref="WantsEbook"/> -- Kindle delivery
    /// has no audiobook equivalent today.
    /// </summary>
    public IReadOnlyCollection<ParticipantDeliveryTarget> DeliveryTargets => _deliveryTargets;

    public DateTimeOffset JoinedAtUtc { get; private set; }
    public DateTimeOffset? WithdrawnAtUtc { get; private set; }

    internal void Join(IEnumerable<RequestMediaType> formats, string? note, IReadOnlyCollection<Guid>? deliveryTargetIds = null)
    {
        var includesEbook = false;
        foreach (var format in formats)
        {
            if (format == RequestMediaType.Ebook)
            {
                WantsEbook = true;
                includesEbook = true;
            }
            else if (format == RequestMediaType.Audiobook) WantsAudiobook = true;
            else throw new ArgumentException("Unknown requested format.", nameof(formats));
        }

        if (deliveryTargetIds is { Count: > 0 } && !WantsEbook)
            throw new ArgumentException("Kindle delivery requires the ebook format.", nameof(deliveryTargetIds));

        if (note?.Trim().Length > BookRequest.MaxNoteLength)
            throw new ArgumentException("The requester note is too long.", nameof(note));
        if (!string.IsNullOrWhiteSpace(note)) Note = note.Trim();
        if (includesEbook) ReplaceDeliveryTargets(deliveryTargetIds ?? []);
        WithdrawnAtUtc = null;
    }

    internal void Withdraw(DateTimeOffset atUtc) => WithdrawnAtUtc = atUtc;

    // Only the difference is changed, so a choice that stays is never deleted and re-inserted under the same key.
    private void ReplaceDeliveryTargets(IReadOnlyCollection<Guid> wanted)
    {
        _deliveryTargets.RemoveAll(existing => !wanted.Contains(existing.DeliveryTargetId));
        foreach (var id in wanted.Distinct())
        {
            if (_deliveryTargets.All(existing => existing.DeliveryTargetId != id))
                _deliveryTargets.Add(new ParticipantDeliveryTarget(RequestId, UserId, id));
        }
    }
}
