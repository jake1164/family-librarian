# UI conventions

Curated conventions for the Blazor client (`FamilyLibrarian.Web.Client`). Keep this
file current when a convention changes; it is the reference `AGENTS.md` points
agents to before they add or edit a chip, status indicator, or similar
small recurring UI element.

## Status color vs. media type

A recurring shape in this app is "one Ebook or Audiobook format, in one
status" — a book request, a provider lookup, a stored file. Two independent
facts are always in play: **which media type** (Ebook vs. Audiobook) and
**what status** it's in. They must never be drawn with the same visual
channel, or a viewer cannot tell "which format is this" from "does this need
my attention" at a glance.

The rule:

- **Chip color always means status**, and only status, everywhere in the app:
  - grey / default — inactive (Cancelled)
  - blue (`Color.Info`) — waiting / in progress, no attention needed
  - amber (`Color.Warning`) — needs attention (NeedsReview, AwaitingApproval,
    SecurityReviewRequired, IdentityReviewRequired, SubmissionUnknown, ...)
  - green (`Color.Success`) — available / done / resolved
  - red (`Color.Error`) — failed / not available (SecurityCheckFailed,
    PublishingNeedsAttention, NotAvailable, ...)
- **Media type is conveyed by icon**, never by color: a book icon for Ebook,
  headphones for Audiobook. Pair the icon with a `MudTooltip` naming the media
  type so the distinction isn't icon-only for screen readers.

Security scan/storage statuses use the same `MediaTypeVisuals` mapping and
`RequestStatusChip`: scanning/waiting is blue, interrupted/stalled/review-required is
amber (a stalled scan replaces the "Processing" storage chip rather than sitting beside it), passed/trusted is green, and failed/deleted is red.

This mapping lives in one place —
[`Theme/MediaTypeVisuals.cs`](../src/FamilyLibrarian.Web.Client/Theme/MediaTypeVisuals.cs)
— and nowhere else. Do not re-derive a `status switch` that maps to `Color` in
a page's `@code` block; call into `MediaTypeVisuals` (directly, or through one
of the shared components below) instead. If a new status value is added to
`RequestStatus`, `RequestFormatStatus`, or a progress code, update
`MediaTypeVisuals` once and every page picks it up.

Kindle chips use `Delivery/KindleStatusChip.razor`, backed by
`MediaTypeVisuals.KindleLabel` and `MediaTypeVisuals.KindleColor`: Pending/Submitting and
Submitted without receipt confirmation are blue; confirmed receipt is green;
failed or reported missing is red; `SubmissionUnknown` is amber; cancelled is
neutral. Unknown submissions show **Resend (may create a duplicate)** so the
explicit action communicates its consequence. Do not label an acknowledged
submission as confirmed receipt.

## Downloadable copies

A copy that needs approval carries one chip: **↓ Downloadable** (green) when its source marked it so at search time,
otherwise **Not downloadable yet** (blue). Labels, colors and icons are in `MediaTypeVisuals.DownloadLabel` /
`DownloadColor` / `DownloadIcon`. Say "downloadable", not "free", for this.

## Health chips

Every settings card with something to check shows one chip beside its title,
using `Settings/HealthChip.razor`, with labels and colors in
`MediaTypeVisuals.HealthLabel` / `HealthColor`. Do not add a second set of
labels for one page.

| Chip | Color | Meaning |
| --- | --- | --- |
| **Healthy** | green | The saved settings passed the check. |
| **Issue** | red | The check failed. Say why next to it. |
| **Checking…** | blue | A check is running. |
| **Needs setup** | amber | Required settings are missing. |
| **Off** | neutral | Switched off, so nothing was contacted. |
| **Not checked** | neutral | No result for the saved settings, or the check could not run. Never show it as healthy. |

Opening the page checks everything that is on and configured, after the page has
rendered. `Settings/HealthCheckState.cs` holds one check's state, and
`Settings/HealthDetail.razor` shows when it ran, what it said, and that unsaved
edits are not covered.

Opening a page must have no side effect beyond refreshing health: it sends no
message, changes no switch, and never records a pass that would unlock another
action (turning email on or local sign-in off). A card with nothing outside the
application to reach, such as web chat, has no chip.

A passed check is not evidence of book import, mail delivery or device receipt.
Keep the results of separate capabilities separate.

## Publishing capability checks

Audiobookshelf's readiness list (`Publishing/PublishingReadinessChecks.razor`,
colors and labels in `MediaTypeVisuals.ReadinessCheckColor` / `ReadinessCheckLabel`)
keeps four results apart: **Connection and sign-in**, **Library access**, **Upload
permission** and **Publishing** (the latest real outcome). Passed is green, failed
is red, **Unverified** is amber, and not checked is neutral. Unverified means the
server did not state the answer; never show it as passed. A passing read check does
not imply upload permission, and nothing is uploaded to find out.

The CWA ebook panel uses the same list with five results: **Ingest connection
and sign-in**, **Ingest folder access**, **Write permission**, **Catalog (OPDS) read**
and **Publishing** (the latest real import). Only the first two come from the
automatic read-only checks, so **Write permission** shows **Unverified** until an
administrator presses **Test write access**, the only action that writes to the
ingest folder. A passing catalog read is labelled as reading only. The list
describes the saved settings and never replaces the real publish result.

Delivery rows in Publishing activity use `MediaTypeVisuals.AudiobookshelfDeliveryColor`
/ `AudiobookshelfDeliveryLabel`. **Needs review** (amber) means an upload may have
reached Audiobookshelf, so nothing is sent again automatically. A failed delivery
offers **Retry publishing**; a delivery awaiting verification or needing review
offers **Recheck**, and a needs-review item may also offer **Retry publishing…**,
which states that the item could be uploaded twice before it can be confirmed.

### Current work and publishing history

The Publishing activity page (`Pages/Admin/LibraryPublishing.razor`) shows **Current work** first and
**Publishing history** below it (`Publishing/PublishingHistoryPanel.razor`). The split is one rule, defined once in
`Infrastructure/Delivery/KindleResolution.cs` and the repositories: a record is *current* until it is resolved (a CWA
import is Available, an Audiobookshelf delivery is Delivered, a Kindle delivery's latest attempt is Received, Sent with the
receipt unconfirmed, or Cancelled; or its Kindle was deleted and no send is still in progress), and *history* afterwards. Every record is in exactly one of the two. Current work is
never paged or filtered, so a failure, a held delivery or a send whose outcome is unknown cannot be pushed off the page by
newer history.

The history is a filterable, paged list, not a table of chips: newest first, 25 per page with 25/50/100 offered in a
**Per page** select, **Destination**, **Status** and **Title** filters (the status choices follow the destination; a status the
chosen destination never has is dropped), a count ("Showing 1–25 of 132 records") announced politely, and a
`MudPagination` only when there is more than one page. Any filter or page-size change returns to the first page. Rows reuse
the same status chips (`MediaTypeVisuals.LibraryImportColor`, `AudiobookshelfDeliveryColor`, `KindleStatusChip`) and a
Kindle row is the same `Delivery/KindleAttemptCard.razor` as in current work, so **Resend to Kindle** asks for the same
confirmation in both places. A history row never offers **Retry publishing** or **Recheck**: those belong to unresolved work.

## Needs attention

Tasks and the request queue share one definition of "this format needs an administrator". It is decided on the server,
per requested format, by `RequestFormatLifecycle` (extending `RequestFormatProgress`) from facts already stored; nothing is
persisted and no page derives it. A format is counted once however many candidates it has, and an ebook and an audiobook
are always separate. The queue's **Needs attention** filter and the Tasks **Needs approval** / **Needs attention** counts
read the same projection, so a count and its list agree.

Reasons (the queue's reason filters): **Approval** (a copy or provider offer waits for approval), **Review** (a person must
choose or identify a copy), **Publishing** (a received file failed to publish; retrying reuses it) and **Source action** (a
provider step only a person can take, or a paused/failed acquisition). Each reason has one supported action, drawn by
`Requests/FormatAttentionLine.razor`.

An approval already given that the source reports as held until a person acts (**Approved, needs you**) is a **Source
action**.

What never counts: routine waiting, an approval already recorded (**Approved, waiting**), a hold the source clears by itself
(**Approved, held**), an automatic condition the source explains, an uncertain submission being reconciled (**Confirming with source**), copies all blocked by source policy
(**Blocked by source policy**, with reasons and no action), and a requester's open question. These stay blue or neutral.
Chip colour keeps its single meaning: amber is an administrator action, blue is the system working. A requester only ever
sees generic wording (**A librarian is reviewing this** or **This is being arranged**); approval, policy, hold and source
facts are administrator-only and travel only in the administrator's responses.

## Request page: decisions first, provider activity second

The administrator's request page (`Pages/Admin/RequestDetail.razor`) is ordered by what a person has to do. The request's
own status and why it needs a person come first, then approval, candidate review and copies awaiting approval, then
**Where each source stands**, then the rarely used actions (**Review action**, **Files**, **Librarian note**), the status
timeline, and last the collapsed **Advanced diagnostics** (the live-search debug tool; nothing in it is saved or acquired).
`Pages/Admin/ProviderActivityPanel.razor` draws the two provider-activity parts; the host decides everything they show
(`ProviderActivityProjection`, served by `GET /api/v1/admin/requests/{id}/provider-activity`), so the page never re-derives it.

**Where each source stands** is one compact row per source, requested format and search mode (a source that needs your approval
is its own **Approval source** row beside the same source's normal one). It is never filtered, paged or collapsed, so an
actionable state cannot be hidden by what the history is showing. The row's outcome uses `ProviderAttemptChip`; the times
keep two facts apart:

- **Last attempt** is when the newest row was recorded. A failure, a block or a "nothing found" that was not confirmed
  complete is an *attempt*.
- **Last complete answer** (shown as **Answered** when the newest row is itself one) is when the source last answered a search
  to the end: it offered copies, started a download, or was searched completely and had nothing eligible. The last case is
  recorded either as "nothing found" or, when every offered copy was tried and none worked, as **Failed** with the ledger's
  `FoundNoEligibleSource` flag; both count, and the outcome shown stays **Failed** because a finished search is not a successful
  acquisition. A failed, blocked, paused or partial row without that flag is never an answer, and a newer one never replaces
  the last answer; "no complete answer on record" is said plainly.
- **Earliest next check** is shown only when the newest ledger row stored a next-eligible time, and says it is the earliest the
  schedule allows, not a promised run. A supervised search shows its stored retry time, or that it is not repeated
  automatically. A lookup row with no stored time says "No next check time is recorded"; a time is never inferred from an
  interval, a cooldown the row does not hold, or a page refresh.

**Provider history** is a native `<details>` disclosure, collapsed by default. Inside it: **Source**, **Format** and **Outcome**
filters (their choices come from the whole history, so a filter can always be changed) and **Per page** (25 by default, 25/50/100),
newest first, with a polite count line and a pager only when there is more than one page. Any filter or page-size change returns
to the first page; **Clear filters** appears while one is set. Identical consecutive results for one source and format (same
outcome, same words, same completeness) are folded into one line, "repeated N times"; a different result in between ends the
run, and another source's rows do not. A history page carries at most 25/50/100 lines and **no** members: a line gives its
count, its time span and its two end records. **Show the N lookups** reads the members one page at a time (25 a page, newest
first, its own pager) from `GET /api/v1/admin/requests/{id}/provider-activity/groups/{groupId}/entries?through={lastEntryId}`,
which reads one page and a count straight from the database by (format, source, time) range and returns 404 for records that
are not the same request, format and source. So every individual record stays reachable and nothing is truncated, whatever
the group's size. The raw ledger (`/provider-attempts`) is unchanged and still holds every row. Supervised searches keep one
record per source and format, so they appear in the latest rows and not in the history.

What is bounded, and what is not: the *response* is (lines per page, members per page). Finding the lines is not yet bounded
in the database: `GET .../provider-activity` still reads the request's own ledger rows once (one indexed, untracked query over
one request), because a line is a run of consecutive rows with the same *display* outcome and a row's display outcome depends
on later rows and on its download job's current state (`ProviderAttemptDisplay`), so it cannot be paged in SQL without porting
that rule to SQL or storing the run key on the row. That is deliberate remaining scope (see the delivery plan), not a claim of
database-bounded history.

State follows the record, not the position: rows and groups are keyed (a group by its oldest record, which does not change when
an identical result joins it), the filters, page and which lines are open survive a live refresh (an open line reads again only
when it grew), and moving to another request clears all of them and the data of the previous one. A slower earlier response,
for the history or for one line's members, never replaces a newer one.

## One approval card per chosen copy

A copy that needs approval has one card in the request page's Approval section,
and that card stays with the same provider job from review to delivery or
withdrawal. The host decides the stage; the page does not re-derive it.

- Reviewing a copy sends nothing. Asking the source for its choices is a separate,
  explained button, because it makes the source hold a waiting job. Asking again
  returns that job.
- Closing the choices approves nothing and clears what was ticked. Ticks belong to
  one offer and are never carried to a changed one.
- The status chip is the shared `FormatStatusChip`, with the host's status,
  progress code and wording.
- A fact the source did not give is written as “Unknown” or left out. Progress,
  last-check and next-check times appear only when reported. A delivery link
  appears only once the library reports the item.
- **Last checked** is the newest check attempt; **Cost last read** is when the
  source says it read the cost. They are separate facts, and a check that read
  nothing moves only the first.
- A counted choice shows its exact ceiling before consent. An approval is said to
  have no end only when the source reports it as persistent.
- An automatic hold, a hold that needs an administrator and an unconfirmed
  submission are all shown on the same card. A confirmation the source asks for
  is its own block, apart from the approval choices, and says it approves
  nothing new.
- While a copy is active, the format's other copies are collapsed. When nothing
  else may start they keep their start button, disabled, with a tooltip saying
  why; an approved copy still waiting leaves the button enabled, followed by the
  existing competing-copy acknowledgement. Blocked copies stay inspectable by
  reason, with no action.
- The review draft shows the same administrator-only provider inspection page
  as the search result, when allowed by the host's browser link policy.

## Availability badges are a separate vocabulary from status

A search-result availability badge (`AvailabilityBadges` in
[`FamilyLibrarian.Web.Client/Catalog/`](../src/FamilyLibrarian.Web.Client/Catalog/))
shows whether a raw catalog candidate — not yet a request, not yet a Work —
was found in CWA, on Project Gutenberg, in Audiobookshelf, or via a custom
provider. Its color is driven by `FulfillmentOptionResponse.OptionKind`
(`Owned`, `DirectAcquisition`, `Availability`, `StoreOffer`, `ExternalAction`),
**not** by the request-status vocabulary above — a search candidate has no
request lifecycle yet. This mapping has its own functions on
`MediaTypeVisuals`, `OptionKindColor`/`OptionKindLabel`, kept deliberately
separate from `StatusColor`/`StatusLabel` rather than folded into that
switch. Media-type icon still comes from the shared `MediaTypeVisuals.Icon`.

Only a public-domain copy (Project Gutenberg, LibriVox) is called **free**. A
`DirectAcquisition` option from anywhere else reads **Copies found**: a source
quoting no price is not a claim that the copy is free.

### A book already in the library

The household's own libraries are checked first. When either holds the book, no
acquisition source is contacted for it, in either format.

The book pages then lead with `LibraryCopyPanel`: **Send to Kindle** is the main
action, with links to read or open the copy. Wherever a user picks Kindles, use
`Delivery/KindleChoices`: one Kindle is a single yes/no, several are listed by
name with the defaults already ticked. The request form is closed. It
opens only from the small text buttons under the panel: one for a wrong or
different version, which becomes a specific-version request for librarian
review, and one for a format the library does not have.

## Provider activity outcomes

The Sources page's catalogue phase uses `Gutenberg/GutenbergCatalogStatusChip`,
with labels and colors defined in `MediaTypeVisuals.GutenbergCatalogLabel` and
`GutenbergCatalogColor`. Queued/checking/downloading/decompressing/importing are
blue, retries and "Source not updated" are amber, completed is green and failed
is red. "Source not updated" means a source answered but had nothing newer than
the imported catalogue; it must not read as current or as failed. Download progress
shows bytes and uses a determinate bar only when the source supplies a total;
record counts are shown during checking/importing rather than during download.

The Tasks dashboard's **Sources now** panel uses `Operations/SourceStatusChip`,
backed by `MediaTypeVisuals.SourceStateColor`/`SourceStateLabel`. Idle and disabled
are neutral; searching/checking/downloading/processing/queued/working/waiting are
blue; action needed, incomplete setup and limited operations are amber;
unavailable is red. Availability and current work are shown separately: disabling
a source does not hide an existing job. Concurrent stages retain their own counts.
These are current host activity and durable job states, never inferred from an
old `Submitted` ledger row. Last recorded request activity is a ledger timestamp,
not evidence of a current search or a connection check.

The compact **Source status** dashboard card jumps to the panel below Requests.
The six summaries form a compact strip: six across on wide screens, three on
medium screens and two on phones. Use small icons and inline labels/counts,
with the source breakdown beneath. Preserve readable wrapping and click/keyboard
section jumps. Use the shared MudBlazor grid and compact card sizing; do not
expand every card or row to fill the page's width or height. Browser checks must
verify column counts and total strip height, not just equal card dimensions.
Both render the same source snapshot. Its number is configured sources, with
active/idle/attention counts beneath; disabled sources are counted separately.
Attention takes color precedence over active work using the same centralized
source-state mapping. A failed refresh shows status unavailable, never a false
zero or stale idle state. Download statistics count received acquisition jobs
over retained history once each, not files, ledger rows or books available in
the library. Search statistics count calls started since the displayed app-start
time, including failed/cancelled calls. Last request action uses historical
wording such as Download requested rather than an In progress chip inferred
from an old Submitted outcome.

The provider-activity ledger (a request's admin detail page and the Tasks
dashboard) records one row per automatic lookup. Its outcomes are their own
vocabulary — they are not a request or format status — so they have their own
mapping on `MediaTypeVisuals` (`AttemptOutcomeColor`, `AttemptOutcomeLabel`,
`AttemptOutcomeHint`, `AttemptOutcomeIcon`) and are drawn only through
`ProviderAttemptChip`. They follow the same colour rule as everything else:

| Outcome | Chip | Meaning |
| --- | --- | --- |
| `Submitted` | blue, "In progress" | A copy is being fetched. Nothing needs doing. |
| `Retrying` | blue, "Trying next copy" | A copy failed its checks and the next best one is already being tried. Nothing needs doing. |
| `Acquired` | green | A copy was fetched and sent to the security checks. |
| `CandidatesFound` | blue | Possible copies were found; a librarian chooses. |
| `NoMatch` | grey, "Nothing found" | The source had nothing; it is asked again later. |
| `Blocked` | amber | A setting stopped the lookup; check the source's configuration. |
| `Failed` | red | A real failure that needs a librarian. |
| `Paused` | amber | The source slowed or paused downloads; it is asked again after the wait it named. |
| `Finished` | grey | *Display only.* A "submitted" row whose download has ended; the row after it says how. |
| `MovedOn` | grey | *Display only.* A "trying next copy" row that a later step has replaced. |

The ledger is append-only, so a `Submitted` or `Retrying` row is never updated when its download ends or the next
copy is tried. The server works out what each row means *now* when the list is loaded (`ProviderAttemptDisplay`, using
the job the row is linked to, or a later row for the same source when the row predates the link) and sends it as
`DisplayOutcome`; pages draw `DisplayOutcome ?? Outcome`. `Finished` and `MovedOn` exist only there: they are never
stored and never count as an issue. The administrator's request page reads the ledger through the provider-activity
projection described next, not row by row.

The rule worth protecting is that **red means a person must act**. The retry
loop deliberately moves on from a bad copy by itself, so that step is
`Retrying`, never `Failed`; only an exhausted attempt budget, or a failure
outside the automatic loop, is `Failed`. Drawing the intermediate step in red
taught administrators to ignore red. Each chip also carries an icon and a
tooltip that says in words whether anything needs doing, so the state is not
carried by colour alone.

The requester-safe format chip follows the same idea: while an automatic job
has failed but the request is still in the automatic queue, the progress code
is `AcquisitionRetrying` (blue, generic text) rather than `AcquisitionFailed`
(red). `AcquisitionFailed` remains for a failed job that is not being retried.

`AwaitingSource` (blue) marks a format no source has yet. It is waiting, not failed and not closed, and its wording says
the request stays open. Acquisition limits show an explicit **No limit** checkbox, never a special number, and their
number fields do not clamp: the host refuses an out-of-range value and says why. A member at a limit sees why beside the
request button; the button stays usable because joining an existing request is still allowed.

Ledger wording for the retry loop lives in `AutomaticAttemptNarrative`, not in
the pages: each line says which attempt it is ("Attempt 2 of 3"), whether
anything needs doing, and what happens next. A fetch row names the release
(provider-supplied, so it is cleaned, length-bounded and only ever rendered as
text, and it appears in the administrator-only ledger, never to a requester).

## Use the shared components, not a hand-rolled `MudChip`

Four components in
[`FamilyLibrarian.Web.Client/Requests/`](../src/FamilyLibrarian.Web.Client/Requests/)
cover every case:

| Component | Use for | Shows |
| --- | --- | --- |
| `FormatStatusChip` | One request format (Ebook/Audiobook + its status) | icon (media type) + chip colored by status + tooltip; clickable once a safe `ExternalActionUri` is set |
| `RequestStatusChip` | A whole request's status (no single media type) | chip colored by status, short label by default |
| `MediaTypeChip` | A media type with no status attached (e.g. a provider lookup) | neutral/outlined chip + icon + tooltip |
| `ProviderAttemptChip` | One provider-activity ledger row's outcome | chip colored by outcome + icon + tooltip saying whether anything needs doing |

```razor
@* One request's format list *@
@foreach (var format in request.Formats)
{
    <FormatStatusChip MediaType="@format.MediaType" Status="@format.Status"
                       ProgressCode="@format.ProgressCode"
                       ProgressDescription="@format.ProgressDescription"
                       ExternalActionUri="@format.ExternalActionUri" />
}

@* The request's overall status *@
<RequestStatusChip Status="@request.Status" />
```

`ExternalActionUri` is reserved for a safe, ordinary external-library action
such as opening an already-owned copy. It must never carry an external
provider's interaction/control URL, signed URL, bearer capability, or remote
browser destination. Those remain server-side and, when needed, are exposed
only through a separately authorized administrator broker.

`RequestStatusChip` defaults to a short, scannable label
(`MediaTypeVisuals.StatusLabel`, e.g. "Needs review"). Pass `Label="@request.StatusDescription"`
only where a full sentence is the right register — the family-facing pages
(`MyRequests`, `WorkDetail`, `BookDetail`) address the person who made the
request directly ("A librarian is reviewing this request."), which reads fine
there. On admin surfaces (`Tasks`, `RequestQueue`, `RequestDetail`) the viewer
*is* the librarian, so the same sentence reads as narration — use the short
label instead (the default).

For administrator request surfaces, a pending format may override the shared
chip label with a server-reported active acquisition stage (such as
"Downloading and preparing files via LibriVox" or "Processing files") and otherwise say
"Awaiting next check." The underlying `Requested` status and its blue color
remain unchanged. The active stage is transient host activity, not a durable
request transition or evidence that a queued provider has already been asked.
Only the administrator endpoint exposes provider identity and current work.
When an external provider is waiting for a human action, the admin-only chip
may say "Provider action needed" using the amber `AwaitingProviderAction`
progress code. Show the provider-supplied reason in adjacent admin-only text
or an attention panel; keep the shared requester progress sentence generic.
When saved review candidates identify a particular request format, its admin
chip says "Source review needed" and uses the existing amber
`AwaitingApproval` progress color. Other formats on the same request retain
their own status and color.

## Review-decision language

A review category is routing metadata, not an explanation a person can act
on. Requester and administrator review panels must render the host-provided
plain-language review reason. In particular, an external search whose title
could not be corroborated as the requested Work must say so; it must never be
headed or described merely as a “preference review.” Do not manufacture a
quality recommendation from byte count, publication year, provider ordering,
or free-form quality tags. When there is no meaningful requester-visible
difference between multiple records, tell the requester that a librarian will
compare them and expose the provider/source inspection evidence only in the
administrator panel. Do not collapse source records before persistence: the
administrator must see every record, its human-facing source and record
identifier, and the neutral media facts needed to compare it.

For a release-only source, lead the administrator candidate card with the raw
release name, or "Unnamed source record" when none was supplied. Never lead
with the catalog fallback title/author as though they were source claims.
Keep media details and language separate, and state that author/work identity
still need verification even when a title phrase appears in the release.
Fallback rows saved by older versions may contain an inherited catalog author;
omit that author from review projections because its source provenance is unknown.
Ordinary release-only fallback identity reviews show no requester acquisition
choices; only a librarian can resolve them. Independently verified product questions retain
their existing requester consent flow. Distinct source titles, authors and raw
release names must survive media-fact deduplication. Source text uses normal
Razor encoding and wraps on narrow screens.

Administrator request-review provenance may include the optional provider-authored
`sourceSummary` beside the source name and record identifier. It is bounded plain
text, rendered with normal Razor HTML encoding; it is never a decision signal or
requester/family content. Inspection anchors use primary color and an underline
so they remain visibly recognizable as links. Show the search's recorded time and
the provider's explicit cost observation as separate facts. A missing cost time
stays unavailable. The approval timeline reports the provider's last check and
next scheduled check separately from cost observations.

For a legacy review saved before those records were retained, suppress any
one-row requester action rather than presenting a false choice; the admin view
may show a stable built-in-catalogue record page when the stored record ID is
validated.
Where a built-in source has a narrow deterministic tie-breaker, show its
stored decision evidence (the metric, threshold, and runner-up) rather than
calling the result “better.” Do not turn that source-specific evidence into a
general-purpose quality badge or color.

Audiobook format priority is a deterministic acquisition rule, not a status or
quality signal. Do not display M4B/MP3/etc. in status colors or describe the
selected container as “better”; surface the format as ordinary media evidence
when explaining an automatic decision or a genuine same-format tie.

Audiobook narration (Human/Synthetic/Unknown) is the requester's own stated
preference applied to meaningful evidence, not a quality score either. Show it
by kind (e.g. “Human narration — Stewart Wills”, “Computer-generated
narration”) as ordinary media evidence alongside format/size/parts, never in
status colors, and never phrased as one recording being generally “better”
than another. An `Unknown` classification is a valid, expected result — do not
imply it as a defect or guess a kind the provider's own evidence did not state.

## On/off switches

Every `MudSwitch` sets a color and shows a label; without a color, a switch that
is on looks inactive.

### Turning something on or off saves at once

Use [`Settings/SettingSwitch.razor`](../src/FamilyLibrarian.Web.Client/Settings/SettingSwitch.razor)
for every on/off setting. Do not use a plain `MudSwitch` with `Value` and
`ValueChanged` for this: `MudSwitch` moves on click and only moves back when the
value it is given changes, so a refused save leaves it looking on.

- The switch saves when clicked. It never waits for a Save button.
- It ends up showing the saved state, whatever happened to the click.
- If turning it on needs a check (a connection test, a test email), the host runs
  that check as part of turning it on. Nobody has to press a test button first.
- A check uses the saved settings. If the card has unsaved edits, refuse and say
  to save first.
- When it cannot turn on, call `SettingSwitchChange.Refuse`. The reason stays
  beside the switch, and the page opens whatever setup needs attention.
- Privacy and risk permissions set `ConfirmOn`, which asks before turning on.
  Turning something off never asks.
- Turning a permission off must always succeed. Switch off whatever depended on
  it rather than refusing.
- A switch that changes how data is deleted, and so needs a preview first, or one
  that only filters a view, is not an on/off setting and stays a plain `MudSwitch`.

### Color and label

- **Turning a feature, source or connection on or off:** `Color.Primary`, with a
  label that follows the state: `Enabled` / `Disabled`. Where no title sits beside
  the switch, name the feature in the label and still follow the state ("Model
  testing is enabled" / "Model testing is disabled"). If the title beside it is
  the only thing naming the feature, also set `aria-label` to that name.
- **Options and view filters:** `Color.Primary`, with a fixed label describing
  what turning it on does ("Needs attention only").
- **Risky permissions** (widening what can leave the server or be released
  without a person, or restricting how people sign in): `Color.Warning`.

## Save, test and remove on settings pages

- **Save** stores everything typed on its card or section, passwords and keys
  included. Do not add a second Save button for a secret.
- **Test** checks the values on screen and changes no settings. The host records
  the result only when those values are the saved ones, because a recorded pass is
  what lets a feature turn on without testing again.
- **Remove** and delete ask first, with `Dialogs.ConfirmRemovalAsync`, or an
  inline confirmation where the consequence needs explaining.
- Every form that has a Save button includes a `SettingsDraftGuard`.
- Results appear in the same places everywhere: a test result in an alert beside
  its button; a switch refusal beside the switch; a save or removal as a
  notification through `Snackbar.Saved` or `Snackbar.Failed`. A failure stays
  until dismissed. A page that could not load says so inline.

## Names members see

Pages and messages for family members call Matrix messaging **Message the
Librarian** and talk about a "messaging app", "username" and "conversation". They
name Element only when Element setup help is on. Administrator pages say
**Matrix**, and note that members know it as Message the Librarian. Routes, code
and database names keep "matrix". Do not call the feature "chat" or "alerts":
**Chat** is the web assistant, and messaging goes both ways.

Setup instructions live in `Setup/` components shared by the setup guide and the
matching settings page, so the two cannot drift apart. Add to those components
instead of writing the steps again in a page.

## Release sizes and blocked candidates

**Sizes** shown for a release or candidate use binary units and name them: bytes, KiB, MiB, GiB, TiB, one decimal
(`79,272,345` bytes is `75.6 MiB`). Never label a 1024-based value "MB". The wire and storage keep exact bytes; only
the label is rounded. A missing, zero or negative size is "Size not provided", not `0`. Server text uses
`Application/Formatting/BinarySize.cs` and the browser uses `Web.Client/Formatting/BinarySize.cs` (the client cannot
reference Application, so the two implement one convention and run the same boundary table). Do not add another size
formatter for release sizes.

**Policy-blocked candidates** are collapsed by default under an accurate count, using
`Pages/Admin/BlockedCandidateGroup.razor` (a native `<details>`/`<summary>` disclosure, so it is keyboard and
screen-reader operable) and `BlockedCandidateReason.razor`. Only an explicit `Blocked` availability counts; a missing
or unknown availability is never hidden. A blocked row keeps its source, release details and the source's reason, shows
the time the source reported it, and has **no** request, approval or acquire control (not a disabled one). The reason
is an observation, not current policy: do not word it as "currently blocked". The host refuses a blocked acquisition
regardless of what is shown. Today only supervised-search results can carry a blocked copy to a screen (the normal
review path filters blocked copies out before they are stored); a new screen that lists candidates should reuse these
two components. This is not a chip; blocked is a list state, so no status color is involved.

## Adding a new status or media type

1. Add the color/label mapping to `MediaTypeVisuals` — not to the page.
2. If it's a new media type beyond Ebook/Audiobook, add its icon to
   `MediaTypeVisuals.Icon` first; every chip that renders a `MediaType` string
   picks it up automatically.
3. Update this file's status-color list above if the new status doesn't fit
   an existing bucket.

## Candidate identity diagnostics

Administrator live-search diagnostics display identity and acquisition evidence
separately in a keyboard-accessible disclosure with semantic definition lists.
Unknown series positions are written as “unknown”; unclassified descriptors,
contradictions and conditions are shown as encoded text. This diagnostic
projection excludes operational acquire tokens and arbitrary provider extensions.

## Search version explanations

Search and book details share `CandidateVersionSummary`: neutral text describing
source-supported version differences, language (including unknown), and missing
author metadata. These descriptions are not status chips or identity approvals.
A novel label does not promise an unabridged edition. Multiple supplied names
are labelled Contributors when roles are not reported. Editions show their
reported language/publisher alongside title, format and ISBN. Collections retain
the work title even when a matched edition has a shorter title.

Guides, adaptations, shortened versions and combined volumes default to the
existing edition-review request flow. Generic availability is not shown for
these identified related versions. Unknown records stay visible for inspection.
