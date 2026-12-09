# Family Librarian — Provider Architecture & Internal Contracts

**Status:** Maintained architecture and policy reference  
**Last reviewed:** 2026-09-21

---

## 1. Goal

Family Librarian should remain useful as external services change.

The application should define stable contracts for capabilities while allowing implementations to be replaced, added, or disabled.

This document defines Family Librarian's internal provider boundaries, safety
policy, and integration responsibilities. The external-provider HTTP wire
contract is exclusively [04-external-provider-http-protocol.md](04-external-provider-http-protocol.md).
This document does not define its fields, endpoints, or version negotiation.

The initial contract families are:

```text
IBookMetadataProvider
IAvailabilityProvider
IStoreOfferProvider
IOwnedLibraryProvider
ILibraryDestination
IAcquisitionProvider
IMalwareScanner
INotificationProvider
IDeliveryProvider
```

Not every contract must support third-party dynamic loading in the initial
release. The important requirement is that core workflow code depends on the
contract rather than a specific vendor.

---

## 2. Provider Design Principles

External acquisition retrieval and local confidence are separate. A provider
may search broadly by title and persisted title aliases, retaining results with
missing or imperfect authors. FL evaluates structured author evidence and the
remaining release-name evidence after its existing title, series, narration,
language and packaging checks. It does not guess that text before a dash is an
author.

Review labels retain source claims separately from catalog context. A source
that supplies only a release name does not acquire the requested author as
its own metadata. Its raw release leads the administrator review, while
unconfirmed release-only fallback identity choices require a librarian; they
cannot be accepted through the requester edition-choice endpoint. Explicit product
questions continue through their independently verified consent path. Media
fact deduplication must preserve differences in title, author and release name.

Local author affinity uses the existing Unicode KC word normalizer, invariant
case, punctuation/whitespace boundaries, comma-order handling, and harmless
Jr/Sr/II/III/IV suffix removal. Its ordered supporting weights are exact full
name (100), compatible full name or first initial plus exact surname (90),
fuzzy first plus exact surname (80), surname only (70), exact first plus fuzzy
surname (60), context-corroborated structured spelling (55), first only (50),
both fuzzy (40), unknown (0), conflict (-100).
Typo evidence permits one insertion, deletion or substitution per component
only when both tokens have at least five and at most 64 characters. There is no substring
matching or arbitrary initial matching.

An observed credit is compared with every author of the Work, not only the
first: credits with an author, co-author or unstated role count, narrators and
translators do not. Naming any one of them, or several together (`A & B`,
`A, B`), agrees with the Work; a name belonging to none of them still conflicts.
Post-download file verification accepts the same authors.

These weights order candidates after categorical identity evidence and before
release/format/quality tiebreakers. They are not an additive download threshold.
The external acquisition resolver produces a server-side
`CandidateIdentityAssessment`: requested and source bibliographic metadata,
unchanged raw release title, Unicode KC/invariant word tokens, local title
window (whose indices refer to the retained partless identity tokens), author
affinity, comparable series positions, language evidence,
structural/edition conditions, multipart evidence, unclassified descriptors,
contradictions, reasons and a categorical decision. The separate work-identity property remains `Match` for `MatchWithConditions`;
acquisition suitability holds the unresolved conditions. Operational acquire tokens
and administrator origin summaries are excluded from this assessment.

The decisions are `Match`, `MatchWithConditions`, `Mismatch` and
`Ambiguous`. Unknown is not conflict; extra descriptors are neutral and retained.
Exact contiguous normalized title phrases are strong evidence anywhere in a
release name. Ordered significant-token comparison varies only grammatical
words. Local fuzzy comparison permits one character edit in one title token,
requires an exact distinctive anchor and strong author support, and never fuzzes
single-word or very short titles. Very short exact titles also need independent
author support. Structured work titles take precedence; unexplained structured
subtitles remain reviewable rather than becoming exact work assertions.

A candidate with no structured title is assessed from its release name. Clearly
unrelated names are a `Mismatch` and are not offered for review. Unresolved word
boundaries and nearby spellings, other writing systems, matching series labels,
explicit collection containment, or independent agreement from a series position,
ISBN-13, or publication year and publisher keep uncertain results reviewable.
These exceptions never establish the positive title evidence needed for automatic
acquisition. Article omission tolerates normal edition descriptors such as
`A Novel`, `Abridged` and `Unabridged`; an unsupported phrase embedded in a longer
title still does not establish identity.

`&` marks a possible combined work unless it joins two of the Work's authors or
belongs to the requested title. HTML character references in provider titles,
author, series and release names are decoded before matching.
Release fingerprints retain the original provider spelling and byte size so
decoding does not re-admit a previously failed release under another result ID.

`StrictTitle` establishes external work identity without an author prerequisite;
strong full/compatible/one-component-typo author support yields
`StrictTitleAuthor`. Author credits and supporting local name tokens are used;
arbitrary residual descriptors are never compared as a whole author name.
Explicit author conflicts prevent strict identity. Owned-library/destination
matching keeps its separate policy and is unchanged by the release matcher.

Context corroboration permits up to two edits per structured author name component,
with the same first letter and component count, only with an exact title and
independent catalog agreement: series name and position, an edition ISBN-13, or
publication year and publisher. It records Weak author evidence; it does not
relax explicit release-name author credits or other contradictions.

Series positions conflict only when catalog and candidate contain comparable
positions for the same series. Numeric positions compare invariantly (`03`
and `3` agree; `3.5` and `4` disagree). Inferred release prefixes retain
unknown requested positions without rejecting them. A single catalog series
also allows comparison with an explicit `Book N` label. Joined trailing format
packaging such as `Book.1m4b` remains supported. Malformed book/part numbering
requires structural review, independently of title identity.

Acquisition suitability is separate: `EligibleForChecks`, `IdentityReview`,
`NeedsCompanionParts`, `EditionReview`, or `Blocked`. Collections, samples,
abridgements, graphic/dramatized editions and incomplete parts retain positive
work evidence but carry typed conditions that prevent unattended individual
acquisition. Explicit language, format, DRM, narration, quality, destination,
scan and artifact-identity checks remain deterministic. A language assertion
is not discarded because it appears in brackets. Unclassified publisher/uploader
labels do not imply an edition change by themselves.

The deterministic identity layer does not depend on a model; deterministic
operation is a complete supported mode. Existing candidate/artifact semantic
assessments remain advisory shadows. Optional search guidance changes bounded
search inputs only and does not enable candidate triage.

The separate, off-by-default `CandidateTriage` role consumes these facts before
automatic submission. It preserves the assessment and uses only server-supplied
candidate/evidence IDs. Independent server rules allow a grounded veto, a true
tie preference, or a corroborated author-only variant at Standard/Liberal
confidence. Strict is unchanged. This requires no provider protocol extension:
the selected candidate is retrieved and verified again through the existing
query/reference flow, and altered source facts invalidate the decision.
Triage cannot invent acquisition targets, preconfirm artifact identity or
bypass any security, edition, completeness or delivery check.

The optional `ArtifactValidationDecision` role is a host-side pre-approval
review of in-memory verifier and profile-comparison evidence. It needs no
provider protocol change. Its hold-call contract cannot accept a collection or
release a file.
Only a grounded concern can add `identity.hold.model_concern`; model errors
leave the deterministic verdict unchanged. Automatic declines caused by this
hold begin with `[model]` and consume the existing source attempt budget.

EPUB/KEPUB hold review may include transient copyright/chapter/last-page
`BOOK_TEXT` blocks, explicitly untrusted and bounded to 1,200 characters each.
Unknown excerpt IDs can support only their corresponding deterministic fact;
they cannot justify a hold or release alone. Sample and abridgement cues are
Condition, conservative prose-language cues Weak, and printed/catalog ISBN
agreement Positive. Excerpts never appear in payloads sent to acquisition providers, persisted
artifact evidence, semantic claims, ledger, audit, exceptions, logs or API
responses. Only cited IDs, safe model notes and an input digest persist. Notes
that copy eight consecutive excerpt words are rejected. Extraction and model
execution share the existing maximum 45-second deadline. Role off means no
extraction; cloud without `AllowCloudExcerpts` receives no excerpts or file
values. Audio has no excerpts. Provider errors cannot echo excerpt text into
stored findings. No acquisition-provider protocol or trust change is needed.

The separate administrator setting `AllowModelHoldRelease` defaults to false.
The existing authenticated/antiforgery-protected
`PUT /api/v1/admin/model-gateway/` accepts nullable `allowModelHoldRelease`
(omission preserves its value), and GET/settings responses expose the saved
boolean. Changes use the existing `ModelGatewaySettingsChanged` audit with the
new permission value. Members cannot read or change this administrator surface.
Providers cannot enable release or submit a finding for approval.

`GET /api/v1/admin/model-gateway/failures` is administrator-only and never calls a
model. Optional `role` selects a known role name, `days` is 1–90 (default 1), and
`page` is 1–2000 (default 1). Optional `category` selects `RejectedReply`, `ProviderError`,
`Cancelled` or `Unknown`; unsupported values are rejected. The category filter is applied
before pagination and combines with the feature/time filters. Rejected replies cover response
validation (including schema/evidence and repeated searches); provider errors cover transport,
timeouts and unavailable/unsupported models. A cancellation reason takes precedence over its
broad outcome, so cancellation never inflates either category. Unrecognized outcomes remain
unclassified. Omitting category returns all diagnostic categories as individual rows, without
a combined failure statistic. Responses contain at most 50 diagnostic calls, newest
first with a unique ID tie-breaker, plus `hasMore` and UTC window bounds. Pass the
returned `untilUtc` as `until` when paging to exclude newly started calls. Accepted
and pending calls are excluded. Each row exposes only call ID, feature, configured
model, local/cloud placement, broad outcome, optional fixed reason code, safe
explanation, time and latency. File calls are optionally associated with
`mediaAssetId`; when the file still exists, `artifact`
contains only its file/work IDs, allowlisted format, bundle ID and track number/count.
No original or stored filename is included. Historical rows without a diagnostic code remain
explicitly unknown at that level; separate assessment findings are not guessed
to be the same call. No user identifiers, credentials, prompts, replies or book
excerpts are returned. Retention is up to 90 days; the endpoint is read-only and
does not retry or change a book decision.

Saved AI decisions are administered through five routes under
`/api/v1/admin/model-gateway/capture`, each administrator-only, with an anti-forgery token
required for state changes: `GET /` and `PUT /` read and change the two switches and the
retention limits; `POST /preview` reports how many records the next cleanup would remove under
proposed limits; `GET /insight` returns counts, dates and approximate byte sizes per feature and
per table and never saved content; `POST /purge` deletes the saved decisions for one captured
role, or for all when no role is given, and audits counts only. `PUT /` and `POST /preview`
reject any value outside the fixed ranges.

The administrator-only `GET /api/v1/admin/model-gateway/usage` preserves per-feature
counts while distinguishing the actual `model`, local/cloud placement, safe `reasonCode`
and optional `workflowEffects` on grouped call rows. Null effects mean untracked; fixed
effect names describe application observations, never model claims. Atomic monotonic
updates on successful invocations make reuse/retries idempotent without double-counting
a call. Semantic findings carry an optional exact invocation ID for later consumer use;
no timestamp-based correlation or foreign-key deletion coupling is introduced.
`recommendations` separately aggregates allowlisted validated verdicts by role/model/placement.
These are saved recommendations, not applied actions or measured accuracy. Responses do not
include prompts, reply bodies, claims/notes, credentials or user IDs. Historical calls are
not backfilled with inferred effects. No endpoint accepts arbitrary browser-authored impact.
`usage` accepts `days` of 1 (default), 7, 30 or 90 and any other value is a validation error; the response states the
`days` used and adds `latency` rows per role, model and placement (median and 95th percentile, nearest rank, and reported
tokens). Opportunity flags (`opportunities` on a row) describe the situation a call was made in and are separate from
`workflowEffects`; a row with only opportunity flags still has null `workflowEffects`. `GET .../usage/trend?weeks=` (1 to
156, default 52) returns the weekly counts kept after the 90-day prune, and `GET .../usage/effectiveness?days=` returns,
per role, how many calls changed something and how many of those decisions later had a good-only, bad-only or mixed
result and how many an administrator decided after seeing the model's note. All three are administrator-only, return
counts only, and the full purge of saved decisions also clears the weekly counts.

With both role and permission enabled, a separate artifact-decision/1 release
call may propose `release` with a grounded `supports_declared_identity` claim,
or `contains_requested` citing tier-B contents for an already accepted collection.
The host checks deterministic eligibility before/after the model and again in
ApprovalService. Arbitrary Negative observations, model-concern holds, forged
citations and model failures never release a file. Applied releases use
`model-hold-release-v1`, audit `asset.identity_released_by_model` with no user
actor, model/finding ids, and evidence source `model`. These are internal host
decisions; no external-provider protocol or acquisition trust changes.

Numbered audiobook fragments (`Part 2`, `1.of.2`, `2 of 2`) are completeness
evidence distinct from work identity and from tracks inside one complete
release. A one-file report does not make a numbered fragment the complete
audiobook. The local evaluator retains the part number and declared total and
routes fragments to completeness review, with missing/duplicate numbers and
companion availability described separately. Companion assessment uses the
requested work, numbering and a compatible normalized release base (prefix through the matched title, with supporting
author tokens removed), without requiring each member to repeat author, format
or genre metadata. Explicit candidate series positions must also agree across
parts even if the requested position is unknown. Known language, format,
reader and edition-marker conflicts prevent a set from being described as compatible. A set containing
every number remains review evidence by default: numbering alone cannot
establish the same audiobook edition. It must not claim a partial or
ambiguous set is a complete audiobook.

An enabled provider whose effective download confidence is not Suggest only may
have a complete set fetched without review, but only when one provider returns exactly one
compatible record for every number `1..N` (`2 <= N <= 8`), each record's only
release concern is that it is a fragment (no sample, collection, abridged or
DRM concern, no language confirmation), each has a plausible title and no
author conflict. Every member has decisive title evidence; author support cannot
substitute for an unresolved title. Each part is submitted as its own provider job (`PartSetId`, `PartNumber`, `PartTotal`) and re-derived on the
server from a fresh search, so a stale or tampered member list is refused. Each
part must arrive as exactly one file, is scanned on arrival, and is staged as
track `n` of `N` in one bundle. Nothing is approved until every part is staged
and passes, then all are approved together and published as one ordered
audiobook. Each file's own tags are identity-checked after download. If any
part fails, the remaining jobs are cancelled, staged parts are destroyed and the
request goes to review naming the part; there is no automatic fallback to a
different set. Parts that yield several files, mixed providers and sets larger
than eight remain review-only.

1. Providers declare capabilities.
2. Providers do not receive database credentials.
3. Secrets belong to the provider/integration configuration that needs them.
4. Provider failures must not corrupt workflow state.
5. Providers should expose health/status.
6. Core records the provider ID and version involved in important decisions.
7. Contracts should be versioned.
8. HTTP-based providers should be language-agnostic.
9. External providers should be independently containerizable where practical.
10. Bundled providers are individually enableable; bundling is not a requirement
    to contact a provider.
11. Provider enablement, authorization to use a provider, and policy preference
    are separate decisions.
12. A store offer, availability/borrow action, owned copy, and staged artifact
    are distinct outcomes.

---

## 3. Capability model and normalized options

A provider declares one or more capabilities instead of being forced into a
single acquisition-provider type:

```text
Metadata
Availability
StoreOffer
FreeContent / DirectAcquisition
Acquisition
OwnedLibrary
LibraryDestination
Delivery
```

Examples: a library integration may offer availability and an external borrow
action without yielding a file; Calibre-Web may report a linked ebook; CWA may
act as a library destination; Audiobookshelf may report owned content and act as
a library/delivery backend; and a public-domain provider may expose metadata and
direct acquisition. The UI offers only actions supported by the capability.

The unified search read model uses a neutral `FulfillmentOption` for results
from all of these capabilities. It carries provider/result identity, media type,
edition/format/language when known, ownership or availability state, cost and
currency, DRM/license facts when reported, acquisition method, external action
URI, and opaque provider data. Its acquisition methods include
`DirectDownload`, `Borrow`, `Purchase`, `ExternalAction`, `ProviderManaged`,
`ManualImport`, and `OwnedImport`.

`FulfillmentOption` must not be named `AcquisitionCandidate`: the latter remains
the job-scoped record representing a concrete artifact candidate after an
`AcquisitionJob` begins. This prevents a purchase link or a library hold from
being mistaken for a file the application controls.

Provider configuration defines whether and how a provider may run: enabled
state, allowed manual/automatic use, available users/roles, scoped credentials,
rate limits, and deployment-controlled network route. Policy later ranks only
permitted options. It may recommend an option but cannot silently purchase,
borrow, or download without a separately authorized supported action.

---

## 4. Metadata Provider

Conceptual interface:

```csharp
public interface IBookMetadataProvider
{
    string Id { get; }
    string Name { get; }

    Task<IReadOnlyList<BookSearchResult>> SearchAsync(
        BookSearchQuery query,
        CancellationToken cancellationToken);

    Task<BookMetadataResult?> GetWorkAsync(
        ExternalBookReference reference,
        CancellationToken cancellationToken);
}
```

Provider capabilities may include:

```text
TitleSearch
AuthorSearch
IsbnSearch
Series
Covers
Descriptions
PublicationDates
UpcomingReleases
EditionData
```

Candidate providers:

```text
Google Books
Open Library
Hardcover
```

### Metadata normalization

Provider responses must be normalized before persistence.

Core should preserve:

```text
ProviderId
ExternalId
Raw payload/version where useful
```

but internal Work/Author/Series IDs remain authoritative.

### Read-only source discovery

A metadata integration may also implement the optional `IBookMetadataDiscoveryProvider` (same provider instance and credential
pipeline, never a second registry). It answers five bounded, read-only questions: the series a book is stated to belong to
(`FindSeriesClaimsForBookAsync`, each claim with that book's own position; `FindSeriesForBookAsync` is a projection of the same
single read), the members of a series by the source's own series id, resolving an author, an author's works, and series reached
from an author. Rules that every implementation keeps:

- **Identity.** A source id is used as given; a name alone never selects an author (it yields choices, or needs an anchor book the
  source itself credited it on); a label is never promoted to a source id; an author-to-series relationship computed from works
  is marked derived and page-scoped.
- **Honest results.** A result states its outcome (found, empty, ambiguous, partial, no usable items, throttled, timed out,
  unavailable, unsupported, unverified), how far the checked scope was read, the continuation, and stable note codes. "Empty"
  means the stated scope held nothing, never that the source knows of nothing. Each operation also carries a declared capability:
  *supported*, *unverified* (implemented against the source's documentation but not yet confirmed against its live service) or
  *unsupported*. Only an unsupported operation is refused without a request; an unverified one is offered and called like a
  supported one, and its answer is then reported as it was observed (including `unverified` when it could not be confirmed), so a
  declared-unverified operation does make requests.
- **Bounded.** Every physical attempt is reserved from a server-owned budget before it is dispatched (at most 5 attempts, one retry,
  5 pages and 15 s per operation; 12 attempts and 30 s per journey), a provider's own `Retry-After` is honoured in full or
  reported, never shortened, and caller cancellation is never turned into an answer.
- **Read-only.** Discovery changes no catalog, request, follow or notification row; its results live only in the requesting user's
  short-lived, size-limited browse context in host memory. Reading or rendering a browse or discovery window that is already held
  never contacts a provider. A provider is contacted only when an authenticated user takes an explicit, anti-forgery-protected
  action: a source lookup, or expanding a window into a book's series, a series' members or an author's works or series. Each such
  action is bounded by the budgets above and a per-user start limit.
- **Dates and titles.** A publication date keeps its precision and whether it describes the original or one edition; unstated stays
  unstated. Hardcover's published-date guidance lets a year-only date be recorded as January 1 and a month-only date as that month's
  first day, so a Hardcover `release_date` is never reported as more precise than that allows: January 1 is a year, another
  first-of-month a month, any other full date a day. The stated value is kept; the bound is not a claim that a given value was a
  placeholder, and the same rule applies to the ordinary Work and Edition mapping.
  A title keeps the source's reported form, any explicit normalization with its rule, and any alternate titles the source
  states with their field, language (when stated) and Work-or-Edition scope.

Current integrations: Open Library implements all five (series-author listings derived, never native); Hardcover implements all five
and declares them supported after one bounded live run (a single author and series; the author-series listing covers the primary
author only, and no completeness is claimed for any author or series); Google Books implements only the book-to-series
read (volume-level series ids without names, declared unverified) and declares the series, author and bibliography operations
unsupported. Throttling is remembered per integration: Hardcover reads its documented `RateLimit` header; Open Library, which
publishes no quota, refuses further requests locally after a 429 for the response's full `Retry-After` (seconds or HTTP-date), or an
application default when it sends none that is usable. How long one operation is willing to wait is a separate, per-operation
decision: a wait that does not fit is reported, and it never shortens when later callers may ask again.

### Catalog identity, evidence and enrichment

The catalog stays authoritative for Work, Edition, Author and Series identity; a provider supplies observations, never
identity. Nothing is saved by searching or browsing. Provider data reaches the saved catalog only through two actions, both
handled by one observation service that runs each change as one attempt, one PostgreSQL transaction and one cross-process
advisory lock, with at most one clean retry. Provider calls happen outside the transaction and are never repeated by a retry.

**Resolve** (`POST /api/v1/catalog/candidates/{providerId}/{externalId}/resolve`, signed-in user, anti-forgery protected)
saves the one record the user picked. A reference that is already saved returns its Work with no provider call and no write.
Otherwise only that provider, and only while it is enabled, is asked once:

| Result | Meaning |
| --- | --- |
| `201 Created` + `Location` | A new Work was created (this also covers a record whose proof was contested; its detail is kept as evidence) |
| `200 OK` | The reference was already saved, or the record attached to the one Work its ISBN proof names |
| `404` `catalog.provider_unknown` / `catalog.candidate_not_found` | No such source, or the source has no such record |
| `409` `catalog.provider_not_enabled` / `catalog.conflict` | The source is switched off; or a concurrent writer contested the rows twice and nothing was added |
| `503` + `Retry-After` `catalog.busy` / `catalog.unavailable` / `catalog.outcome_unknown` | Lock wait expired; database unreachable; or the commit outcome could not be confirmed (check before repeating). A lost reply is settled from PostgreSQL's own record of the attempt's transaction, never from clock times: committed means the effects are reported as they are; rolled back means one retry, but only if no other writer has changed that source record's evidence since, otherwise the outcome is reported unknown so an older record never overwrites a later one |

A record attaches to an existing Work only when the ISBN-13s of its *compatible* editions belong to exactly one saved Work and
the record also passes the identity checks: version class, language, a shared author where both sides credit one, the title (or
an equal edition title), and an original-publication year within one year where both sides state one. A shared source id never
waives a check. Anything else creates a separate Work and keeps the contested ISBNs only in the observation snapshot, so the
global ISBN uniqueness is never what decides. Translations, abridgments, adaptations, study guides and collections are separate
Works; each edition is also gated on its own class and language, so a rejected edition can neither be written nor supply proof.
A record that names no language and whose editions state several with no strict majority (for example one English and one German
edition) has no coherent language view: every edition that states a language is kept as evidence only (`LanguageConflict`), so it
supplies no proof and is written to no Work, and no translation is chosen. An edition that states no language is judged as before.
Title and author resemblance alone is never proof: such a record is only a tentative proposal.

Authors are added only when a Work is created. A credited name matched by several existing authors, and no source id, gets its own
provisional Author for that Work; a series name matched by several series stays an unbound claim. Neither attaches to a namesake.

**Evidence.** Every size below is a budget of serialized UTF-8 bytes, measured as PostgreSQL returns the JSON, not a character count;
anything shortened to fit is cut between whole characters, stays valid JSON and says `"truncated": true`. Each observation keeps a
normalized snapshot (at most 64 KiB, never a raw payload or a credential): the first, plus
the latest three, per source record. Each attributed statement about a series position, a publication date, a description, a
cover or a page count is a *claim* (at most 16 KiB; at most 11 rows per source key: current, selected, first and the latest eight
superseded). A claim does not reference a snapshot, so pruning cannot remove a selected value's source. Series positions and dates
are selected deterministically from the current claims (disagreement is always visible; sources are never assumed independent);
a description, cover or page count is first-accepted and moves only when the same source changes its own statement. A year-only or
month-only date stays that precise; a Google date is an edition-derived fallback that an original date replaces. A future date is
never "published". Legacy values stay as they were and participate as one unattributed claim once any source states something; a legacy date keeps its
unknown precision, basis and status until a genuine original date replaces it, and a fallback never gives it an exact day. A series
name that cannot be bound is kept as an unbound claim even when the source gives no position (none is invented); once a source id
later binds it, that statement stops being current but stays as history.

**Administrator routes** (role `Admin`, anti-forgery on every state change):

| Route | Purpose |
| --- | --- |
| `POST /api/v1/admin/catalog/works/{workId}/refresh` | Refreshes each stored reference of an enabled provider (at most one fetch each, re-validated under the lock) and looks for other sources (at most six providers, one search and three detail fetches each, 60-second overall deadline). Each provider commits on its own; the response lists every step (`Refreshed`, `Unchanged`, `Attached`, `Contradiction`, `Collision`, `NoProof`, `Tentative`, `NotFound`, `ProviderUnavailable`, `ProviderNotActive`, `DeadlineReached`, ...) and any tentative proposals. The 60-second deadline covers waiting for the catalog lock and every database step, not only provider calls: when it ends, no further observation starts, steps that already committed are kept, and nothing commits after the response. A contradicting record keeps only an evidence snapshot; nothing is merged, moved, deleted or announced |
| `GET /api/v1/admin/catalog/works/{workId}/sources` | Read-only: references (a reference from before evidence existed shows `NoSnapshotRetained`; a provider that is no longer installed shows `NotConfigured`), at most 50 snapshots and 100 claims, each fact's selected value beside every claimed one; a snapshot is returned only if it fits 8 KiB as sent (JSON escapes included), otherwise it is withheld and flagged |
| `GET /api/v1/admin/catalog/issues?category=&cursor=&take=` | Read-only, bounded pages of possible duplicates, same-name authors or series, provisional credits, unbound series claims, conflicted positions and contested observations; `nextCursor` is an opaque, versioned key of that category (duplicates continue from title and first author, so a group larger than one scan window is reported once); a cursor that is not a key of the requested category is a 400. A cursor is lossless for every key the catalog can store (a title or series name up to 1,000 characters, an author name up to 512, any Unicode), so it is never shortened and never silently restarts a page; the longest is about 6 KB and the host accepts exactly that |

Disabling or removing a provider's configuration deletes no reference, claim or snapshot, and a saved reference keeps resolving
with the provider off. Refresh, discovery, attachment and corrections never notify followers or reset read receipts; only the
creation of a new Work does, as a catalog addition ("may be an older title"), not a release. How many Works two providers actually
share by ISBN is unmeasured, so completeness of cross-source matching is not claimed.

---

### Unified search enrichment

The host composes the user-facing search response; a metadata provider does not
decide local ownership or delivery state. For every normalized provider result,
the application must:

1. resolve or match the canonical Work and relevant Editions;
2. match local assets using retained internal/provider identifiers and ISBNs
   before considering title/author fuzzy matching;
3. load active request/acquisition state and the current user's delivery state;
4. return one Work result with independently enriched Ebook and Audiobook
   availability.

Interactive metadata searches run enabled providers concurrently and publish
each provider's results and safe status independently. The requester receives
an opaque, owner-scoped search-run ID and polls the accumulated result snapshot;
a slow or unavailable provider must not hold back completed providers. A newer
search cancels the prior run. The legacy aggregate search endpoint may remain
for compatibility, but the browser's primary search flow uses the progressive
run protocol. Provider identifiers are included only in the authenticated
requester's catalog response; availability-run responses retain their separate
topology-hiding contract.

The response must be able to represent `Owned`, `Requested`,
`WaitingForAvailability`, `Acquiring`, `Processing`, and delivery availability
for each media type. It should offer product actions such as `GetEbook`,
`GetAudiobook`, `Read`, `Listen`, and `Deliver`, rather than exposing
acquisition-provider mechanics to ordinary users. Matching logic must retain an
ambiguity outcome for alternate titles, translations, boxed sets, editions, and
abridged versus unabridged recordings.

---

### Linked ebook-library providers

`IOwnedLibraryProvider` supplies catalog/source capabilities; it does not make
an external library's database authoritative for Family Librarian's workflow
records. A conceptual
Calibre-Web implementation searches the server-side configured OPDS/catalog
surface, returns a `LibraryItemReference`, and stages a specifically selected
format into Family Librarian quarantine only after request authorization.

```csharp
public interface IOwnedLibraryProvider
{
    string Id { get; }
    OwnedLibraryCapabilities Capabilities { get; }

    Task<IReadOnlyList<LibraryItemReference>> SearchAsync(
        LibrarySearchQuery query,
        CancellationToken cancellationToken);

    Task<StagedArtifact> StageAsync(
        LibraryItemReference item,
        CancellationToken cancellationToken);
}
```

`StageAsync` returns only to controlled quarantine. It must not return a
browser-visible credential-bearing URL, create a trusted `MediaAsset`, or bypass
the file-safety and approval pipeline. Matching uses identifiers and ISBN first;
title/author matching remains explicitly ambiguous when it cannot prove the
edition/format.

**Missing capability: retrieving an already-owned artifact.** Everything above
covers finding and staging a book from a *linked, not-yet-trusted* library.
There is a second, currently unmet need: fetching the bytes of a book that is
already the family's own trusted CWA artifact (an `OwnedImport`
`FulfillmentOption`, or a `LibraryImport` with `Status = Available`), so it can
be delivered without re-acquisition. Neither `IOwnedLibraryProvider` nor
`ICwaCatalogClient` can do this today — `ICwaCatalogClient.FindBookIdAsync`
only resolves an ID. This blocks Send-to-Kindle-from-an-existing-copy,
direct-device transfer, and browser download for any book already in CWA,
and it blocks them identically for local and remote CWA, since neither
should depend on filesystem or SFTP access to read a book back out.

The shape should mirror the pattern `IDirectAcquisitionProvider.FetchAsync`
already establishes for a different capability — fetch a stream for a
previously returned, provider-opaque reference:

```csharp
public interface IOwnedLibraryProvider
{
    string Id { get; }

    Task<IReadOnlyList<FulfillmentOption>> FindOwnedMatchesAsync(
        Guid workId, RequestMediaType mediaType, CancellationToken cancellationToken);

    /// <summary>
    /// Fetches the canonical artifact bytes for a previously returned
    /// <see cref="OptionKind.Owned"/> option (or an equivalent
    /// <c>LibraryImport</c> reference). Implementations should prefer an
    /// HTTP/OPDS download mechanism so remote deployments work without
    /// filesystem or SFTP access; local deployments may use direct filesystem
    /// access as an optimization behind the same contract.
    /// </summary>
    Task<OwnedArtifact> FetchOwnedArtifactAsync(
        FulfillmentOption ownedOption, CancellationToken cancellationToken);
}

public sealed record OwnedArtifact(Stream Content, string Filename, string Format);
```

For CWA specifically, this means adding an OPDS/HTTP download call to
`CwaCatalogClient` (Calibre-Web's OPDS feed exposes acquisition/download
links per entry — the same links `CwaCatalogClient` already parses to extract
a book ID) rather than reading the Calibre library's files or `metadata.db`
directly, and rather than any SFTP-based retrieval. This is required before
any direct-device or browser-delivery work can proceed for an already-owned
book; see `docs/01-product-architecture-spec.md` §15.1.

**OPDS integration stability.** `CwaCatalogClient` is identifier-first,
2026-08-31: for each ISBN-13 known for the requested Work, it queries CWA's
`/opds/search/{query}` endpoint using the ISBN itself as the query string,
and accepts the result only when that query returns exactly one distinct
book ID — a numeric ISBN string does not suffer the title-collision ambiguity
a substring match does. Whether CWA's search actually indexes ISBN is
unconfirmed (CWA does not expose a richer machine-readable ownership API);
if it doesn't, the ISBN query simply returns zero or many results and this
falls through to the title/author fallback, so there is no correctness risk
in trying it regardless. The title/author fallback uses the shared
deterministic matcher: it normalizes Unicode, punctuation, and leading/trailing
article placement, accepts an observed title with an additional subtitle, and
matches author tokens independent of display order. This permits a CWA catalog
title such as `Moby-Dick; or, The Whale` to correlate with the requested
`Moby Dick` without changing the work identity rule. CWA's installed OPDS
search currently uses literal substring matching, so a punctuation-rewritten
catalog title can produce an empty result before the matcher sees it. The client
therefore retries up to four punctuation-independent title tokens only after
the exact title query has no match; those broad queries discover candidates,
but never decide identity. If those searches have no match, it also reads CWA's
authenticated, timestamp-descending `/opds/new` feed once and applies the same
matcher to its entries; an unavailable Recent Books feed is treated as no match.
Language eligibility is checked at every matching tier. Generic ownership checks
use English-or-unspecified; verification of an accepted request format compares
the normalized declared language to its accepted language. The presence of an
accepted-language value never bypasses the language check. Ambiguous and
language-excluded results carry diagnostic candidates internally but do not
become actionable `Owned` options.

It still collects every
matching entry rather than the first: a single distinct book ID is accepted,
while more than one distinct ID is treated as ambiguous and returns "not found"
rather than guessing. It also rejects an otherwise-matching entry whose title
carries a known derivative/combined-work marker (e.g. "Summary of Debt of
Honor", "Debt of Honor / Executive Orders"): a title-substring match is grounds
for further comparison, never automatic identity. This guard
is a fixed, non-exhaustive keyword list, not the fuller
`ExpectedBookProfile`/`CandidateMatchResult` evidence model that was sketched
early on for the separate acquisition-provider matching pipeline — that
remains future work if CWA correlation needs it. Still weaker than full
identifier-first matching: a missing `<author>` element on a CWA entry is not
treated as a mismatch (CWA's OPDS template does not reliably include one),
and no per-edition ISBN is threaded through — any ISBN known for the Work is
tried, not specifically the edition being published. Both are accepted,
documented gaps rather than oversights.

**Approved-file destination confirmation.** An approved artifact can have a byline
that differs from the canonical author, or no creator. After handoff, and only for
a Trusted asset whose ordinary lookup returned NoMatch, `FindImportedFileAsync`
discovers title-compatible, language-eligible entries through title queries and the
recent-books feed. It downloads an explicitly offered format through the configured
OPDS endpoint and requires the approved asset's exact byte count and SHA-256. One
matching book ID confirms the import; multiple matching IDs remain ambiguous.
Ownership and pre-handoff duplicate checks retain their existing matching rules.
This adds no model call or identity decision and never releases a held asset.

The fallback checks at most eight distinct candidate IDs, with a 45-second deadline
covering discovery and streaming. Candidate overflow, HTTP/read failure, changed bytes,
or an unavailable format leave the import unconfirmed for a later recheck. Reads stop
after at most one byte beyond the approved size; content is neither persisted nor
sent to a model. Acquisition URLs must equal the expected same-origin OPDS download
route. Requests include a neutral User-Agent for CWA download compatibility; HTTP/read
failures produce a diagnostic log without file content or credentials. This fallback
depends on CWA preserving original bytes, including on download; metadata embedding,
fixing or conversion can make it fail safely.

`ILibraryDestination` publishes an already approved staged artifact and verifies
the result. The destination becomes the permanent store for the media; Family
Librarian retains only provenance and transient staging bytes. It is deliberately
distinct from `IDeliveryProvider`: publishing a book to a shared library does
not mean that it has been delivered to a particular user or Kindle.

```csharp
public interface ILibraryDestination
{
    string Id { get; }
    LibraryDestinationCapabilities Capabilities { get; }

    Task<LibraryImportResult> ImportAsync(
        ApprovedAsset asset,
        LibraryImportRequest request,
        CancellationToken cancellationToken);

    Task<LibraryImportStatus> GetImportStatusAsync(
        LibraryImportReference reference,
        CancellationToken cancellationToken);
}
```

The first destination implementation is CWA. Family Librarian writes a complete
copy from controlled staging to a private outbound staging location and performs
an atomic handoff to CWA's configured ingest directory; it never streams a
partially written acquisition into the watched directory. The adapter records
the result only after finding the expected book/format in the CWA catalog, then
the host removes the local media copies according to retention policy.

The initial CWA integration disables CWA post-ingest conversion, metadata
rewriting, EPUB fixing, and auto-send. They may become supported only when their
final output and completion status can be verified by the integration. A CWA
destination is opt-in. Plain Calibre-Web is a source/catalog frontend in this
scope, not an assumed write API; direct `metadata.db` writes and HTML-form
automation are prohibited. Future ebook or audiobook destinations (including a
combined media library) implement the same capability contract and own their
own import, verification, format, and deep-link behavior.

---

## 5. Acquisition Provider

External acquisition providers are standalone HTTP services. The complete,
implementer-facing versioned wire contract is
[04-external-provider-http-protocol.md](04-external-provider-http-protocol.md);
that document, not this architectural overview, is authoritative for fields,
endpoints, error codes, and version negotiation.

The boundary is intentionally asymmetric:

- Providers discover and return all plausible candidates with structured
  work/edition/release evidence and opaque selection handles. They can rank
  candidates for usability, but never make FL's trust decision.
- Family Librarian evaluates that evidence centrally, applies its identity,
  language, and release policies, and either auto-acquires one explicitly
  eligible candidate or presents reviewable candidates for a requester or
  librarian to choose.
- The chosen provider reference (and, when supplied, its opaque
  revision/token) travels back to the provider for acquisition. A provider
  must acquire that selection or report that it changed; it must not silently
  substitute another release.
- Every returned file then passes FL's independent safety, structural, and
  asset-identity pipeline. Provider metadata is evidence, not a substitute
  validator.

### Scheduled provider checks

An installed provider must not acquire automatic polling merely by advertising a
manifest capability. The core configuration is the authority for whether an
otherwise-approved provider may be checked automatically and how often. The
initial policy vocabulary is deliberately small:

```text
ONCE     A stable/public-domain source is checked once per requested format.
DAILY    A changing, approved source may be checked no more than once per day.
WEEKLY   A lower-priority approved source may be checked no more than once per week.
MANUAL   No background lookup; an administrator explicitly checks it.
```

The bundled Project Gutenberg and LibriVox implementations have effective
`ONCE` behavior. Newly registered external providers default to `DAILY`; an administrator may select
`MANUAL` or `WEEKLY` for each enabled provider. Existing providers retain their saved
schedule. The application owns that policy, not the provider manifest.

Enabled sources download candidates permitted by the source's effective download
confidence. Strict permits strong identity; Standard adds
corroborated close calls; Liberal also permits incomplete author metadata on a
plausible title. Suggest only (`SuggestOnly` in the admin API) finds copies for
review and requires a librarian's selection before downloading, including multipart
audiobooks. Ebook and audiobook overrides optionally replace the source
level. New sources default to Strict; migrated sources default to Standard with
an administrator review notice until their levels are saved. The confidence
setting is local administration policy and adds nothing to the provider protocol.

When no candidate qualifies individually, same-work collapse can produce a
pool-level CloseCall at Standard or Liberal. Every reviewable candidate must
reduce to the requested title core, carry no conditions or other release/language
concerns beyond unknown DRM, and have no author conflict; at least one needs
strong or fuzzy author support. Ranking chooses one copy only after that whole-pool
check. Presentation deduplication cannot hide a different work or derivative from
the check. Acquisition repeats the confidence decision against fresh source
evidence; content validation still uses the catalog identity.

Optional search guidance uses the existing structured search request and adds
no provider capability or protocol field. Each `AiSuggestion` changes only the
specified title or author dimension; a series-name proposal uses the existing
series-position search shape. Its server-stored key identifies the reason and
normalized value so acquisition can repeat the search against fresh source
results. Provider IDs, candidate references, acquire tokens and download URLs
are never model-selected targets. Only independently verified source results
can enter the existing acquisition or requester-consent paths. See the
[domain workflow](02-domain-workflows.md) for guidance eligibility and limits.

Each automatic lookup creates an append-only, administrator-only
provider-attempt entry containing provider ID, request format, attempt time,
outcome (`match`, `no-match`, `ambiguous`, `blocked`, or `failed`), a safe
summary, and next eligible check time. It must not record credentials, complete
untrusted provider payloads, or downloadable artifact URLs. Family Librarian calls the provider over its registered API URL. The provider
controls the network route for its own source interactions.

The newest attempt for each provider is also projected into the administrator's
in-app attention summary when its outcome is `failed` or `blocked`. This is a
safe operational indicator, not a replacement for the append-only ledger: it
contains only provider display name/ID, the bounded safe summary, and the time.
It must never expose credentials, provider payloads, requesters, or artifact URLs.

Provider availability is not page availability. Catalog metadata renders before
optional availability, store-offer, direct-acquisition, owned-library, or
external-source enrichment. Each enrichment call is isolated per provider and
continues until it returns or the browser/API caller cancels or supersedes the
search; a short server-side wall-clock cutoff must not turn a slow valid source
into a false “no result.” Unattended background lookups use a separate bounded
worker lifetime and surface expiry/failure in the provider-attempt ledger and
administrator attention projection.

**Progressive availability.** An authenticated requester starts an opaque,
cancellable availability run. The card polls that run and receives accumulated
availability facts as each provider completes, without receiving provider
identifiers or topology. A replacement search cancels its outstanding runs.

### External provider network boundary

Family Librarian calls each external provider through its registered HTTP API
using ordinary host networking. It has no VPN configuration or egress policy for
that connection. The provider deployment owns and enforces any VPN or private
route needed for its own Internet requests, including authentication, search,
artifact resolution, and download. A failed provider route must not fall back
to an unintended public route; the provider reports the resulting failure or
unavailability through its API.

### External provider boundary

An administrator may enable and configure approved external providers alongside
built-in providers. The integration model preserves these boundaries:

- a provider has a stable ID, protocol version, declared capabilities, and a
  server-side configuration schema;
- an administrator may enable, disable, configure, and test an installed provider,
  but stored provider credentials and sensitive connection details are never sent
  back to the browser after submission;
- search results remain candidates with provider provenance and must not
  automatically create, download, or import an asset;
- acquisition remains an explicit, authorized workflow step with audit history,
  policy checks, and malware/file validation before an item can enter the trusted
  library; and
- external implementations communicate over the versioned HTTP protocol or run in
  isolated containers. The main application does not load arbitrary provider code.

Provider implementations configure and enforce their own outbound network
routes at deployment. Family Librarian reaches them through their registered
API URL over the ordinary network.

This creates a clear administration/settings surface for source management
without requiring a plugin marketplace or support for unreviewed sources.

---

## 6. Acquisition Provider Isolation

Preferred long-term deployment:

```text
family-librarian-acquisition
  |
  +--> provider-a container
  +--> provider-b container
  +--> provider-c container
```

Benefits:

- provider language independence;
- failure isolation;
- tighter filesystem access;
- secrets scoped per provider;
- easier third-party distribution.

A trusted built-in Manual Provider may exist in the acquisition engine.

For an external component that actually contacts private services, prefer
putting the entire component behind the private-egress gateway rather than
relying only on an application-level proxy setting inside that provider. The gateway's firewall
and fail-closed network policy should govern that component's outbound traffic.

Family Librarian may call those components over internal APIs, but that does not
protect the components' own outbound traffic: each provider's complete
interaction, including authentication, discovery, artifact resolution, and
transfer, must be routed by the gateway when required. The main application
retains normal LAN/Internet networking and must not need
`NET_ADMIN`, `NET_RAW`, privileged mode, or tunnel-management responsibility.

The external-provider deployment follows this model:

```text
Family Librarian --> provider API over the normal network
Provider container --> its VPN/private-egress gateway --> Internet
```

The provider configures and verifies the second path independently of Family
Librarian.

External providers receive only the minimum scoped configuration, credentials,
network route, and temporary staging access they require. They never receive the
Family Librarian database, user-account data, OIDC credentials, unrelated
provider credentials, a final-library filesystem path, or Docker-socket access.
The provider returns an artifact to controlled staging; it never selects the
destination-library path. Trusted bundled .NET providers may use in-process
dependency isolation where appropriate, but that is not a security sandbox and
must not be offered for arbitrary community code.

Family Librarian has no provider catalog, marketplace, or binary registry.
Installing a provider is an explicit administrator deployment step followed by
registering its base URL. Family Librarian must not mount or control the Docker
socket merely to install or update external providers, and the host does not
fetch provider listings from administrator-supplied URLs.

---

## 7. Malware Scanner Provider

Conceptual contract:

```csharp
public interface IMalwareScanner
{
    string Id { get; }
    string Name { get; }

    Task<MalwareScanResult> ScanAsync(
        Stream asset,
        AssetScanContext context,
        CancellationToken cancellationToken);
}
```

Result:

```text
Status:
  Clean
  Detected
  Error
  Unavailable

EngineVersion
SignatureVersion
ThreatName
Details
Duration
```

Initial provider:

```text
ClamAV
```

Potential future providers:

```text
Commercial multi-engine scanner
Private malware analysis service
YARA-based local scanner
```

### Policy

Scanner configuration must support:

```text
RequiredScanners
OptionalScanners
PassPolicy
OnUnavailable
OnDetected
```

Example:

```yaml
security:
  required_scanners:
    - clamav

  pass_policy: all-required-pass
  on_unavailable: hold
  on_detected: quarantine
```

`on_unavailable: hold` is fail-closed acquisition policy, not merely a later
approval result. When any required scanner is unhealthy, the host rejects manual
file uploads before reading file bytes and prevents acquisition providers and
linked-library adapters from downloading or staging files. It records a
`WaitingForSecurityScanner` request/job state instead. Metadata/catalog search
remains permitted. The pilot implementation also refuses creation of a request
format that is not ready because its scanner or destination is unhealthy; it
does not create a request that cannot be processed safely.

If a scanner becomes unavailable after an ingress operation has started, the
asset stays quarantined and no destination, download, or notification operation
may use it. Scanner recovery triggers a controlled, auditable retry; it never
causes an unscanned fallback or requires the user to re-request the book.

---

## 8. Format Validator Contract

Separate malware detection from format validation.

Conceptual:

```csharp
public interface IAssetValidator
{
    string Id { get; }

    bool Supports(MediaType mediaType, string format);

    Task<AssetValidationResult> ValidateAsync(
        AssetContext asset,
        CancellationToken cancellationToken);
}
```

Initial validators:

```text
FileTypeValidator
EpubValidator
AudioValidator
```

Potential checks:

- MIME sniffing;
- archive structure;
- EPUB manifest;
- unexpected embedded file types;
- ffprobe parsing;
- file-size limits;
- duration sanity;
- extension/type mismatch.

---

## 9. Notification Provider

Conceptual:

```csharp
public interface INotificationProvider
{
    string Id { get; }
    NotificationCapabilities Capabilities { get; }

    Task<NotificationResult> SendAsync(
        NotificationMessage message,
        CancellationToken cancellationToken);
}
```

Capabilities:

```text
Email
Push
ActionButtons
DeepLinks
DeliveryReceipt
Batch
```

Implemented provider:

```text
SMTP outbound email (optional)
```

Possible future providers:

```text
ntfy
Pushover
Web Push
Home Assistant
Discord
Telegram
```

---

## 10. Actionable Notification Security

Never embed permanent service credentials in a notification.

Use a short-lived action record:

```text
NotificationAction
  ActionId
  UserId
  ActionType
  EntityId
  TokenHash
  ExpiresAt
  UsedAt
```

Example URL:

```text
https://family-librarian.example/action/<opaque-token>
```

Actions should be classified:

```text
OneTapSafe
Authenticated
AdminOnly
```

Examples:

### OneTapSafe

- request next book;
- accept recommendation;
- request whole series.

### Authenticated

- approve normal acquisition candidate;
- change delivery preference.

### AdminOnly

- override malware warning;
- accept malformed file;
- change provider security policy.

---

## 11. Delivery Provider

Use one generic delivery contract.

Conceptual:

```csharp
public interface IDeliveryProvider
{
    string Id { get; }
    DeliveryCapabilities Capabilities { get; }

    Task<DeliveryPreparationResult> PrepareAsync(...);
    Task<DeliveryResult> DeliverAsync(...);
}
```

Provider categories:

```text
Device
Cloud
MediaLibrary
```

Capabilities may include:

```text
Ebook
Audiobook
Streaming
Download
UsbFilesystem
CloudSend
MediaLibraryImport
OfflineSync
UserMapping
DeepLink
```

`MediaLibraryImport` is a delivery capability for a media service such as
Audiobookshelf. It is not the `ILibraryDestination` contract used to publish an
ebook to CWA before any user-specific delivery occurs. A provider may implement
either capability, or both, for ebook, audiobook, or both media types.

---

## 12. Audiobookshelf Provider

Implementation responsibilities:

1. Determine configured library.
2. Stage approved audio.
3. Atomically move/copy into library path.
4. Trigger library scan.
5. Locate imported item.
6. Record external item ID.
7. Return a deep link if practical.
8. After verified import, allow Family Librarian to delete its transient staging
   copies while retaining checksum, validation/approval evidence, and the
   provider reference.

Family Librarian should not store Audiobookshelf-specific fields in core
Work/Request entities. This rule applies equally to CWA and every future
destination.

Store external references against Delivery/DeliveryTarget.

The provider reports whether a specific owned asset is available in its library;
it does not determine ownership. The application may therefore import an owned
audiobook that is not in Audiobookshelf, or directly offer a deep link for one
that is already present, while retaining the option to support another
media-library provider later.

---

## 13. E-Reader Device Providers

Possible providers:

```text
KindleBrowserFilesystem
KindleSendTo
KoboBrowserFilesystem
GenericMassStorage
DesktopAgent
FutureEbookOrAudioLibrary
```

Do not expose a core method named:

```text
SendToKindle()
```

Core should request:

```text
Deliver(asset, target)
```

The provider decides the mechanism.

**Current implementation:** `IEbookDeliveryProvider` and
`CwaEreaderDeliveryProvider` implement CWA-mediated Send-to-Kindle. The concrete
browser/filesystem/desktop providers below remain future work. The CWA adapter's
`Delivered` outcome denotes a submission acknowledgement only; the application
persists it as `Submitted` and records user-confirmed receipt separately.
`TransportFailure` is safe to retry only before the send is dispatched. Lost,
malformed or unrecognized acknowledgements after dispatch return
`SubmissionUnknown`, which requires an explicit duplicate-aware resend.
See [domain workflows](02-domain-workflows.md#deliveryattempt-implemented-2026-09-09--cwa-send-to-kindle-only)
for recovery and attempt history.

The caller's own Kindles are listed by `GET /api/v1/me/delivery/kindle` (an
array), added with `POST`, and changed or removed under `/{targetId}`; changes
and `DELETE` carry the row version. Administrators have the matching routes under
`/api/v1/admin/accounts/{userId}/delivery/kindle`. Request creation and
send-existing accept `deliveryTargetIds`; without it, send-existing uses the
default Kindles, or the only one.

The host exposes owner-scoped `GET /api/v1/me/delivery/kindle/attempts` and
`GET /api/v1/me/delivery/kindle/attempts/{id}` with explicit DTOs; another owner's
ID returns 404. Send-existing responses include `attemptId` and `attemptIds`
when work was created. Retry and receipt changes remain cookie-authenticated, anti-forgery
protected POST actions. The admin publishing queue exposes receipt and retry
policy data, while the personal projection omits other users' identity and all
credentials. Live messages carry invalidation topics only.

A destination such as a Kindle should support more than one `IDeliveryProvider`
implementation (`KindleSendTo`, then later `KindleBrowserFilesystem`), with a
per-user preferred/fallback ordering resolved the same way
`ProviderPolicyProfile` already resolves acquisition preference (§3 above) —
this is a second, independent policy scope (`delivery`), not a reuse of the
acquisition ranking rules, since "prefer the free acquisition source" and
"prefer Send-to-Kindle over a manual download" are unrelated decisions.

`DeliverAsync` must report a status that separates *submitted* from
*confirmed*: Amazon's Send-to-Kindle path only ever gives a submission
acknowledgement, never proof the file reached the device. A provider that
cannot confirm delivery should return a status such as `SubmittedToAmazon`
rather than `Delivered`, so the request/history UI can offer "Didn't receive
it" -> retry or fall back to another method without losing the original
request. Each attempt (provider, method, timing, status, failure reason)
should be retained rather than overwritten, mirroring how `AcquisitionJob`
already lets one request accumulate multiple acquisition attempts.

A browser/WebUSB device detector is a future capability of a
`DirectDevice`-style provider specifically, not a new core contract: it
changes which delivery method is *offered* (and can move a delivery attempt to
an `AwaitingDevice` status while the artifact finishes acquisition/processing
with no device connected), but it must not change how acquisition or CWA
publishing work. `PrepareAsync`/`DeliverAsync` already give a provider room to
implement that without a new interface.

---

## 14. Authentication Provider Boundary

Authentication differs slightly from the other provider types because ASP.NET Core middleware will own much of it.

Production application modes:

```text
Local
Local + OIDC
```

`Local` remains available in `Local + OIDC` as the administrator recovery path.
There is intentionally no ordinary deployment setting for OIDC-only or an
authentication bypass. Test hosts may register a deterministic test scheme that
issues only fixture User/Admin identities; that scheme is test-only and must not
be selectable from normal application configuration.

OIDC configuration is generic and uses a confidential authorization-code client
with PKCE plus the host's cookie session. Authentik is a recommended/tested
target, but it is not a dependency and no Authentik-specific group or role is
stored in the domain. A configured issuer's validated claims/groups map through
an explicit allowlist to Family Librarian's own `User` and `Admin` roles.

Authentik gets:

- tested documentation;
- example claim/group mappings;
- sample Docker/reverse-proxy configuration.

It should not receive bespoke business logic unless unavoidable.

Every development, staging, and production environment uses a separate OIDC
registration, client ID/secret, and redirect/sign-out URI. One IdP installation
may host all of those registrations. The configured canonical issuer must be
reachable both by the browser and by the Family Librarian process/container: the
browser follows authorization redirects and returns to the public callback URI,
while the host uses discovery, token, and signing-key/JWKS endpoints. Do not
paper over this distinction with different issuer values; use safe DNS/reverse
proxy routing instead.

Client secrets belong only in the environment's secret provider (or a local
developer secret mechanism). They are never checked in, returned to the browser,
or logged. Normal automated tests use injected identities and never require an
Authentik instance. An opt-in integration suite may run a disposable,
standards-compliant OIDC provider to validate discovery, callback, external-login
linking, and claims mapping; Authentik in Docker is an acceptable test target.

---

## 15. Service-to-Service Authentication

For Family Librarian-owned services:

Preferred mechanisms:

```text
OAuth2 client credentials
or
scoped service tokens
```

If an external OIDC issuer is configured, service identities may use it.

The application should also have an open-source-friendly fallback so Authentik is not required.

Service credentials should be scoped.

Example:

```text
acquisition.read-jobs
acquisition.submit-result
delivery.report-status
```

---

## 16. Versioning

External-provider HTTP protocol versioning, manifest negotiation, and
compatibility rules are defined exclusively in
[04-external-provider-http-protocol.md](04-external-provider-http-protocol.md).
Internal contracts in this document evolve through normal application versioning
and require implementation and conformance-test updates when their behavior
changes.

---

## 17. Provider Configuration UX

Configuration and operational administration should be separate. Settings must
be organized into dedicated areas, rather than a single Integrations screen that
links between unrelated concerns:

```text
Metadata providers
Sources
Security
Notifications
Publishing destinations
Linked ebook libraries
Authentication
```

Operational pages belong in the administrator workspace: queue, security, and
publishing activity/delivery history. A settings page configures a destination;
it does not also contain its activity log.

For each integration:

```text
Enabled
Status
Version
Capabilities
Configuration
Test Connection
Last Successful Use
Last Error
```

Secrets must never be returned to the browser after storage.

Family Librarian has no Private Acquisition Network setting. Each external
provider configures its own tunnel, DNS, fail-closed networking, leak prevention,
and reconnection. Its health response should report when those dependencies
make search or acquisition unavailable, without exposing credentials.

### Credential lifecycle

The normal self-hosted setup path for a provider API key or token is its
Admin-only, concern-specific settings UI backed by same-origin host API commands. A newly entered
secret necessarily exists transiently in the administrator's browser while being
submitted over HTTPS; the host must never send a stored secret back to the client.

The UI and API must follow these rules:

- require server-side Admin authorization and anti-forgery protection for enable,
  disable, create, replace, clear, and test-connection operations;
- accept a secret only as a write-only value, clear the input after submission,
  and return only state such as `NotConfigured`, `Configured`, or
  `ExternallyManaged`, plus a last-changed timestamp;
- never place secrets in URLs, browser storage, API response DTOs, validation
  messages, logs, audit payloads, health output, or raw provider snapshots;
- encrypt application-managed secrets at rest with a deployment-specific,
  persistent protection key and use purpose separation per provider/secret type;
- persist and back up the protection key independently of the application
  container. If ASP.NET Core Data Protection is used, its key ring must survive
  container replacement and be protected at rest; losing the key ring makes
  protected provider secrets unrecoverable;
- audit who changed, cleared, enabled, disabled, or tested an integration without
  recording the secret value;
- perform connection tests on the server and return a redacted, actionable status;
  and
- support deployment-provided secrets as a read-only alternative. When an
  environment/secret-manager value takes precedence, show `ExternallyManaged` and
  do not allow the UI to reveal or overwrite it.

Replacing a credential is the rotation operation. Clearing one disables provider
calls that require it until a new credential is configured. Provider adapters
receive only their scoped configuration and never database or unrelated provider
credentials.

For the .NET 10 host, the protection-key persistence and encryption design must be
reviewed against the current
[ASP.NET Core Data Protection guidance](https://learn.microsoft.com/aspnet/core/security/data-protection/configuration/default-settings?view=aspnetcore-10.0),
especially for Docker deployments.

---

## 18. Testing Strategy for Providers

Every contract should ship with a provider conformance test suite.

Examples:

```text
MetadataProviderContractTests
AcquisitionProviderProtocolTests
MalwareScannerContractTests
NotificationProviderContractTests
DeliveryProviderContractTests
LinkedLibraryProviderContractTests
```

A third-party external-provider author should be able to verify:

```text
"My provider conforms to the supported version of the external-provider HTTP protocol."
```

without requiring Family Librarian's internal source code or database.
The protocol conformance surface is defined by
[04-external-provider-http-protocol.md](04-external-provider-http-protocol.md);
internal provider contracts require their corresponding application-level tests.
