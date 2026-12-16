using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;

namespace FamilyLibrarian.SampleProvider;

/// <summary>
/// A simulated supervised source (protocol v2 §8c): one invented book that may be downloaded only after approval,
/// either once it stops counting against a pretend allowance or by explicitly accepting the cost. Off unless
/// <c>SampleProvider:SupervisedFixtures</c> or <c>SAMPLE_PROVIDER_SUPERVISED_FIXTURES=1</c> is set. Nothing here
/// contacts anything; the <c>/test/supervised/*</c> routes stand in for what happens at a real source.
/// </summary>
internal sealed class SupervisedFixtures(
    TimeSpan approvalWindow, TimeSpan checkSpacing, TimeSpan stage, ConcurrentDictionary<string, SampleJob> transfers)
{
    public const string Reference = "supervised-salt-orchard";
    public const string Title = "The Salt Orchard";
    private const string Author = "Corvin Hale";
    private const long SizeBytes = 4096;
    private const int ChecksPerApproval = 5;
    private const string WhenFree = "when-free";
    private const string AllowCost = "allow-cost";

    private static readonly SampleCandidate Candidate = new(
        Reference, Title, Author, "epub", RequiresInteraction: false, Publisher: "Fixture Press");

    private readonly Lock _sync = new();
    private readonly Dictionary<string, SupervisedJob> _jobs = new(StringComparer.Ordinal);
    private string _cost = "incurred";

    /// <summary>Offered only to the two searches a client makes for supervised sources.</summary>
    public static bool Answers(string title, string mediaType, bool fallback, bool administratorInitiated) =>
        (fallback || administratorInitiated) &&
        string.Equals(title, Title, StringComparison.OrdinalIgnoreCase) &&
        (mediaType.Length == 0 || string.Equals(mediaType, "ebook", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The one copy. It carries the author the request asked for, when it names one, so a deployment whose catalogue gives this
    /// title another author still sees the copy as the book asked for rather than as a different one.
    /// </summary>
    public object SearchResult(string? requestedAuthor = null)
    {
        lock (_sync)
        {
            return new
            {
                providerReference = Reference,
                work = new
                {
                    title = Title,
                    authors = new[] { new { name = string.IsNullOrWhiteSpace(requestedAuthor) ? Author : requestedAuthor, role = "author" } },
                    series = Array.Empty<object>(),
                    identifiers = Array.Empty<object>()
                },
                edition = new { language = "en", identifiers = Array.Empty<object>() },
                release = new
                {
                    name = $"{Reference}.epub", format = "epub", sizeBytes = SizeBytes, isCollection = false,
                    isSample = false, drm = "none"
                },
                acquisition = new
                {
                    requiresApproval = true,
                    availability = _cost == "none" ? "available" : "conditional",
                    reason = "A simulated copy that needs approval.",
                    cost = Cost(_cost)
                }
            };
        }
    }

    public string Create()
    {
        var jobId = Guid.NewGuid().ToString("N");
        lock (_sync)
        {
            _jobs[jobId] = new SupervisedJob();
        }

        return jobId;
    }

    /// <summary>The job as it now stands, after any scheduled check or expiry that has come due; null if unknown.</summary>
    public object? Describe(string jobId)
    {
        lock (_sync)
        {
            return _jobs.TryGetValue(jobId, out var job) ? Describe(jobId, job, DateTimeOffset.UtcNow) : null;
        }
    }

    public IResult Approve(string jobId, JsonNode? body)
    {
        lock (_sync)
        {
            if (!_jobs.TryGetValue(jobId, out var job))
            {
                return Results.NotFound();
            }

            var now = DateTimeOffset.UtcNow;
            var offerId = body?["offerId"]?.GetValue<string>();
            var actionId = body?["actionId"]?.GetValue<string>();

            // Checked first: a repeat of an accepted approval answers with the job as it is and changes nothing,
            // whatever has happened since.
            if (job.Accepted.Contains($"{offerId}|{actionId}"))
            {
                return Results.Ok(Describe(jobId, job, now));
            }

            if (body?["confirmed"]?.GetValue<bool>() != true)
            {
                return Problem(StatusCodes.Status400BadRequest, "CONFIRMATION_REQUIRED", "Confirm the approval.");
            }

            Advance(jobId, job, now);
            if (job.Stage is not (SupervisedStage.AwaitingApproval or SupervisedStage.AwaitingEligibility))
            {
                return Problem(StatusCodes.Status409Conflict, "NOT_WAITING", "This job is not waiting.");
            }

            if (offerId != job.OfferId)
            {
                return Problem(StatusCodes.Status409Conflict, "OFFER_CHANGED", "The offer has changed.");
            }

            var allowed = job.Stage == SupervisedStage.AwaitingApproval
                ? actionId is WhenFree or AllowCost
                : actionId == AllowCost;
            if (!allowed)
            {
                return Problem(StatusCodes.Status409Conflict, "ACTION_NOT_ALLOWED", "That action is not offered.");
            }

            if (actionId == AllowCost && body?["acknowledged"]?.GetValue<bool>() != true)
            {
                return Problem(StatusCodes.Status400BadRequest, "ACKNOWLEDGEMENT_REQUIRED", "Acknowledge the cost.");
            }

            if (_jobs.Values.Any(other => other != job && other.Stage == SupervisedStage.AwaitingEligibility))
            {
                return Problem(
                    StatusCodes.Status409Conflict, "APPROVAL_LIMIT_REACHED", "Another approval is already pending.");
            }

            var overriding = job.Stage == SupervisedStage.AwaitingEligibility;
            job.Accepted.Add($"{offerId}|{actionId}");
            job.ActionId = actionId;
            job.ApprovedAt = now;
            job.ExpiresAt = now + approvalWindow;
            job.ChecksRemaining = ChecksPerApproval;
            job.Record(
                overriding ? "overridden" : "approved", now, actionId, actionId == AllowCost, Cost(_cost),
                observedCost: null, "Approved.");
            job.NextOffer();
            job.Stage = SupervisedStage.AwaitingEligibility;
            RunCheck(jobId, job, now);

            return Results.Ok(Describe(jobId, job, now));
        }
    }

    public IResult Check(string jobId, HttpResponse response)
    {
        lock (_sync)
        {
            if (!_jobs.TryGetValue(jobId, out var job))
            {
                return Results.NotFound();
            }

            var now = DateTimeOffset.UtcNow;
            Advance(jobId, job, now);
            if (job.Stage != SupervisedStage.AwaitingEligibility)
            {
                return Problem(StatusCodes.Status409Conflict, "NOT_WAITING", "This job is not waiting for a check.");
            }

            var wait = job.LastCheckedAt + checkSpacing - now;
            if (job.ChecksRemaining == 0 || wait > TimeSpan.Zero)
            {
                response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.GetValueOrDefault().TotalSeconds))
                    .ToString(CultureInfo.InvariantCulture);
                return Problem(StatusCodes.Status429TooManyRequests, "CHECK_NOT_AVAILABLE", "Try again later.");
            }

            job.ChecksRemaining--;
            RunCheck(jobId, job, now);
            return Results.Ok(Describe(jobId, job, now));
        }
    }

    public void Cancel(string jobId)
    {
        lock (_sync)
        {
            if (_jobs.TryGetValue(jobId, out var job) && job.Stage is not (SupervisedStage.Cancelled or SupervisedStage.Expired))
            {
                job.Record("ended", DateTimeOffset.UtcNow, job.ActionId, null, null, null, "Cancelled.");
                job.Stage = SupervisedStage.Cancelled;
            }
        }
    }

    public void Remove(string jobId)
    {
        lock (_sync)
        {
            _jobs.Remove(jobId);
        }
    }

    /// <summary>Test control: what the pretend source now counts. A change withdraws offers that showed the old value.</summary>
    public bool SetCost(string state)
    {
        if (state is not ("none" or "incurred" or "unknown"))
        {
            return false;
        }

        lock (_sync)
        {
            if (_cost != state)
            {
                _cost = state;
                foreach (var job in _jobs.Values.Where(job => job.Stage == SupervisedStage.AwaitingApproval))
                {
                    job.NextOffer();
                }
            }
        }

        return true;
    }

    /// <summary>Test control: withdraws every pending approval, as a stricter provider policy would.</summary>
    public void Invalidate()
    {
        lock (_sync)
        {
            foreach (var job in _jobs.Values.Where(job => job.Stage == SupervisedStage.AwaitingEligibility))
            {
                job.Record(
                    "invalidated", DateTimeOffset.UtcNow, job.ActionId, null, null, null,
                    "The approval is no longer permitted.");
                job.Stage = SupervisedStage.AwaitingApproval;
                job.NextOffer();
            }
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _cost = "incurred";
            _jobs.Clear();
        }
    }

    private void Advance(string jobId, SupervisedJob job, DateTimeOffset now)
    {
        if (job.Stage != SupervisedStage.AwaitingEligibility)
        {
            return;
        }

        if (now >= job.ExpiresAt)
        {
            job.Record("ended", now, job.ActionId, null, null, null, "The approval expired.");
            job.Stage = SupervisedStage.Expired;
            job.NextOffer();
        }
        else if (now >= job.NextCheckAt)
        {
            RunCheck(jobId, job, now);
        }
    }

    private void RunCheck(string jobId, SupervisedJob job, DateTimeOffset now)
    {
        job.LastCheckedAt = now;
        if (job.ActionId != AllowCost && _cost != "none")
        {
            job.NextCheckAt = now + stage;
            return;
        }

        job.Record("submitted", now, job.ActionId, job.ActionId == AllowCost, null, Cost(_cost), "Download started.");
        job.Stage = SupervisedStage.Submitted;
        job.NextOffer();
        transfers[jobId] = new SampleJob(Candidate, now, stage);
    }

    private object Describe(string jobId, SupervisedJob job, DateTimeOffset now)
    {
        Advance(jobId, job, now);

        var transfer = job.Stage == SupervisedStage.Submitted ? transfers.GetValueOrDefault(jobId) : null;
        var state = job.Stage switch
        {
            SupervisedStage.AwaitingApproval or SupervisedStage.AwaitingEligibility => "waiting",
            SupervisedStage.Submitted => transfer?.State(now) ?? "failed",
            SupervisedStage.Expired => "failed",
            _ => "cancelled"
        };
        var waitingForCondition = job.Stage == SupervisedStage.AwaitingEligibility;

        return new
        {
            jobId,
            state,
            phase = job.Stage switch
            {
                SupervisedStage.AwaitingApproval => "awaiting-approval",
                SupervisedStage.AwaitingEligibility => "awaiting-eligibility",
                SupervisedStage.Submitted => transfer?.Phase(now),
                _ => null
            },
            pollAfterSeconds = state is "waiting" or "running" ? (int?)1 : null,
            interaction = state != "waiting" ? null : new
            {
                type = waitingForCondition ? "external-action" : "approval",
                message = waitingForCondition
                    ? "Waiting until this copy no longer counts. Complete the action at the source."
                    : "Choose how this copy may be downloaded.",
                offerId = job.OfferId,
                // State one only when the administrator must confirm a fact: it stops a one-press approval.
                confirmation = (string?)null,
                link = new { url = "https://source.example.test/items/salt-orchard", label = "Open the item page" },
                nextCheckAt = waitingForCondition ? job.NextCheckAt : null,
                check = new
                {
                    available = waitingForCondition && job.ChecksRemaining > 0,
                    availableAt = waitingForCondition ? job.LastCheckedAt + checkSpacing : null,
                    remaining = waitingForCondition ? (int?)job.ChecksRemaining : null
                },
                actions = Actions(waitingForCondition)
            },
            authorization = new
            {
                state = job.Stage switch
                {
                    SupervisedStage.AwaitingEligibility => "active",
                    SupervisedStage.Submitted => "submitted",
                    SupervisedStage.AwaitingApproval when job.ApprovedAt is null => "none",
                    _ => "ended"
                },
                actionId = job.ActionId,
                allowsCost = job.ActionId is null ? (bool?)null : job.ActionId == AllowCost,
                approvedAt = job.ApprovedAt,
                expiresAt = job.ExpiresAt
            },
            events = job.Events.ToArray(),
            error = job.Stage != SupervisedStage.Expired ? null : new
            {
                code = "AUTHORIZATION_EXPIRED",
                message = "The approval expired before the copy became eligible.",
                retryable = false
            }
        };
    }

    private object[] Actions(bool overrideOnly)
    {
        var allow = new
        {
            id = AllowCost,
            label = "Download now and count it",
            allowsCost = true,
            cost = Cost(_cost),
            warnings = new[] { "Account limits are not checked by this software." },
            acknowledgement = (string?)$"I accept that up to {SizeBytes} bytes may count against my allowance."
        };
        if (overrideOnly)
        {
            return [allow];
        }

        return
        [
            new
            {
                id = WhenFree,
                label = "Approve when eligible",
                allowsCost = false,
                cost = Cost(_cost),
                warnings = Array.Empty<string>(),
                acknowledgement = (string?)null
            },
            allow
        ];
    }

    private static object Cost(string state) => new
    {
        state,
        summary = state switch
        {
            "none" => "Nothing is counted.",
            "incurred" => $"Counts up to {SizeBytes} bytes.",
            _ => $"The cost cannot be read. Assume up to {SizeBytes} bytes count."
        },
        bytes = state == "none" ? 0 : SizeBytes
    };

    private static IResult Problem(int status, string code, string message) =>
        Results.Json(new { code, message, retryable = false }, statusCode: status, contentType: "application/problem+json");

    private enum SupervisedStage
    {
        AwaitingApproval,
        AwaitingEligibility,
        Submitted,
        Expired,
        Cancelled
    }

    private sealed class SupervisedJob
    {
        private int _offer = 1;
        private int _event;

        public SupervisedStage Stage { get; set; }
        public string OfferId => $"offer-{_offer}";
        public string? ActionId { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }
        public DateTimeOffset? NextCheckAt { get; set; }
        public DateTimeOffset? LastCheckedAt { get; set; }
        public int ChecksRemaining { get; set; }
        public HashSet<string> Accepted { get; } = new(StringComparer.Ordinal);
        public List<object> Events { get; } = [];

        public void NextOffer() => _offer++;

        public void Record(
            string type, DateTimeOffset at, string? actionId, bool? allowsCost, object? cost, object? observedCost,
            string message) =>
            Events.Add(new
            {
                id = $"event-{++_event}",
                at,
                type,
                origin = "client",
                actionId,
                allowsCost,
                acknowledged = allowsCost,
                cost,
                observedCost,
                message
            });
    }
}
