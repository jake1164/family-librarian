# External Provider HTTP Protocol Reference

**Status:** Protocol version **2** — the implemented wire contract for new
external providers of any kind.
Family Librarian's HTTP client and the reference sample provider negotiate and
speak v2. Protocol version 1 is preserved verbatim in **Appendix A** only for
legacy-provider compatibility.

**What changed from v1, in one paragraph:** v1 modeled a single author, a
single ISBN, a binary health check, and a hard 90-second acquisition budget
ending in exactly one file. v2 adds structured multi-author/series/
identifier evidence, pagination, real protocol-version negotiation,
provider-instance identity, an idempotent long-lived job model with a small
lifecycle state plus an open-string phase (including a `waiting`/
user-interaction state for browser-gated or otherwise stalled acquisitions),
structured retryable errors, multiple generic outputs with checksums and
retention, explicit cancel-vs-cleanup semantics, richer coarse health, and a
namespaced extension point — all designed to be additive going forward
rather than requiring another full version bump.

**Audience:** someone building a standalone HTTP service (any language, any
runtime — a Docker container is the expected shape) that Family Librarian
will register as an *external provider* and call over the network.

A complete, working, cross-checked reference implementation lives at
[`samples/FamilyLibrarian.SampleProvider`](../samples/FamilyLibrarian.SampleProvider) —
read its source if anything here is ambiguous; that project's own conformance
tests (`ExternalProviderClientTests`) run the real client in this repository
against it.

---

## 1. The trust model

Unchanged from v1. Family Librarian never runs your code. It only ever sends
HTTP requests to your service and reads HTTP responses. Your service, in
turn, never receives Family Librarian's database, other providers'
credentials, or the destination library — it receives only the request's
work/edition metadata, and returns candidate **evidence** and, eventually,
one or more outputs.

Concretely:

- You run as a separate process — a container, VM, or any host reachable over
  HTTP from Family Librarian's server. There is no in-process plugin model.
- Family Librarian treats your search results with real skepticism: it
  independently re-verifies your candidates' evidence (title/author/
  identifiers) before ever calling `/acquire`. A plausible-looking wrong
  match does not get fetched silently — either it corroborates strongly
  enough to auto-acquire, or an administrator must explicitly confirm it
  first.
- You supply evidence; Family Librarian decides identity. You produce
  outputs; Family Librarian decides how those outputs enter its trusted
  validation pipeline (malware scanning, archive safety, real file-type
  validation, and the rest). Nothing you report replaces that pipeline.
- An admin registers you by base URL (plus an optional API key) through
  **Admin → External providers**.

---

## 2. Base URL and routing

Unchanged from v1. The admin-entered base URL is used as-is; every endpoint
below is a path relative to it. Every call — manifest, health, search, and
every step of acquire — uses ordinary HTTP networking to that URL. The provider
separately owns and enforces the network route for its Internet traffic.

---

## 3. Authentication

Unchanged from v1. If the admin configured an API key for your registration,
every request carries `Authorization: Bearer <api-key>`. Reject
unauthenticated/mismatched requests with `401`.

---

## 4. `GET /manifest`

Called on registration, whenever an admin clicks "Test Connection," and
periodically thereafter (the independent background health check also reads it, about every 15 minutes, to keep the displayed `version` current).

Response:

```json
{
  "protocolVersions": ["2"],
  "protocolVersion": "2",
  "instanceId": "b3f2c9de-...-stable-across-restarts",
  "id": "your-provider-id",
  "name": "Your Provider Name",
  "version": "1.0.0",
  "capabilities": {
    "mediaTypes": ["ebook"],
    "operations": ["search", "acquire"],
    "features": ["pagination", "checksums", "waiting-interaction", "waiting-interaction-control", "interaction-view"]
  },
  "outputRetentionSeconds": 86400,
  "managementUrl": "http://provider.local/admin",
  "documentationUrl": "https://example.invalid/docs"
}
```

| Field | Required | Notes |
|---|---|---|
| `protocolVersions` | **yes** | Array of version strings you support, e.g. `["2"]` or `["1", "2"]` during a transition. Version strings are positive base-10 integer major versions (`"1"`, `"2"`, ..., `"10"`) compared **numerically**, never lexicographically — `"10"` is higher than `"2"`. Family Librarian computes the highest value present in both its own supported set and yours. If there is no overlap, Family Librarian refuses to call `/search` or `/acquire` at all — it will not silently guess a version — but will still call `/manifest`/`/health` for diagnostics and surface the mismatch to the admin. |
| `protocolVersion` | no | Deprecated single-string form, kept for a transitional read by older clients. Set it equal to the highest value in `protocolVersions`. Defaults to `"1"` if both fields are omitted, for backward compatibility with a v1 manifest. |
| `instanceId` | recommended | A string identifying *this deployed instance*, stable across ordinary restarts (persist it to disk/env, don't regenerate it per process start). Distinct from `id`/`providerId`, which identifies the provider *software*. Lets Family Librarian detect that a container has been replaced mid-job (a new `instanceId` under the same `id`) rather than assuming an old job reference is still valid. Omitting it is tolerated — Family Librarian just can't detect instance replacement for you. |
| `id`, `name`, `version` | no | `id` is the provider software/type identity (e.g. `example-source`), not this specific deployment. Default to empty string if omitted. Purely informational: `version` is shown as a "Version" chip on the admin Sources page and is refreshed on Test Connection and by the periodic health check, which also reads `/manifest`. Use your own release number. |
| `capabilities` | no | A structured object: `mediaTypes` (open list, e.g. `ebook`/`audiobook`), `operations` (open list, e.g. `search`/`acquire`), `features` (open list of *optional* behavior — see the baseline-vs-optional note below). All three lists may be empty or omitted; Family Librarian does not gate which endpoints it calls based on this today, but declare accurately anyway — that is expected to matter more as capability-based gating lands. A legacy flat array (`["ebook", "search", "acquire"]`, the v1 shape) is also tolerated and parsed as best-effort `mediaTypes`/`operations`. |
| `outputRetentionSeconds` | no | How long you guarantee a completed job's outputs remain fetchable after completion, if you don't specify a per-job `retention.expiresAt` (§8a). Omit if you have no fixed policy. |
| `managementUrl` | no | Link to your own admin/configuration UI, if you have one — Family Librarian shows it as a link rather than modeling your configuration itself (§12). This is often *not* the same address Family Librarian uses to reach you (e.g. a Docker-internal hostname isn't browser-reachable by the admin) — if that's the case for you, set this to a separately browser-reachable address, even if it points at the same service. |
| `documentationUrl` | no | Link to your own documentation, shown the same way. |

Existing providers may still include the former `egressPolicy` manifest field.
Family Librarian ignores it; providers manage their own outbound networking.

**Baseline vs. optional features.** Everything else in this document —
`Idempotency-Key` handling, the `/outputs` endpoints, the `state`/`phase`
job model, structured errors, and `/cancel`+`DELETE` — is v2 baseline: any
provider declaring `protocolVersions: ["2"]` is expected to support all of
it (cancel/cleanup are cheap to support trivially, since a no-op `204` is a
valid response for a provider with nothing to actually cancel). `features`
in `capabilities` is for behavior a provider may or may not implement on
top of that baseline: `pagination`, `checksums`, `waiting-interaction`,
`waiting-interaction-control`, `interaction-view`, `fallback-search`, and
`approval-control` today. `account-readiness` (§8d) is optional too.
`fallback-search` (§6) and `approval-control` (§8c)
are independent of each other and of the interaction-control features.
`waiting-interaction-control` is required before Family Librarian can offer
an administrator a brokered remote interaction at all; its `start`/`fallback`
control routes are a separately negotiated addition to the waiting
descriptor, not a browser use of `actionUrl`. `interaction-view` is a further
addition on top of it — a provider may support `start`/`fallback` without
`interaction-view` (Family Librarian then offers only "use fallback," never
"verify," for that provider), but must not declare `interaction-view` without
`waiting-interaction-control`. Don't declare `idempotency` or `outputs` as features — they aren't
optional.

Once a version is negotiated, every subsequent call (health, search, every
acquire step) carries:

```
Family-Librarian-Protocol-Version: 2
```

A provider that only ever declares `protocolVersions: ["1"]` never receives
this header — Family Librarian falls back to speaking v1 (Appendix A) to it
entirely.

---

## 5. `GET /health`

Response body now carries real information instead of relying on the status
code alone:

```json
{
  "status": "degraded",
  "operations": {
    "search": "available",
    "acquire": "unavailable"
  }
}
```

| Field | Required | Notes |
|---|---|---|
| `status` | no (defaults to `healthy` if body omitted and status is `2xx`) | One of `healthy`, `degraded`, `unhealthy`. Coarse overall judgment — a provider is free to report this loosely; Family Librarian treats `operations` as the more specific signal when the two disagree. |
| `operations.search` / `operations.acquire` | no | One of `available`, `degraded`, `unavailable`. A missing key inherits from `status` under this fixed mapping: `healthy` → `available`, `degraded` → `degraded`, `unhealthy` → `unavailable`. This split exists because a provider's local search can keep working while its upstream acquisition path is down — for example, a metadata-index provider whose local database answers searches while its upstream retrieval path is rate-limited or offline. Report it accurately; don't collapse to a single boolean. |

### Optional: explaining *why* (`issues`)

A `degraded` or `unavailable` result tells an administrator *that* something is
wrong, not *what*. A provider may add one optional top-level array so Family
Librarian can show the cause next to the status:

```json
{
  "status": "degraded",
  "operations": { "search": "degraded", "acquire": "unavailable" },
  "issues": [
    { "operation": "search", "code": "no-sources-configured", "message": "No search source is enabled." },
    { "operation": "acquire", "code": "downloader-auth", "message": "The configured download client rejected the credentials." }
  ]
}
```

| Field | Required | Notes |
|---|---|---|
| `issues` | no | Array of reasons. Omit it (or send `[]`) when there is nothing to explain. |
| `issues[].operation` | yes | `search`, `acquire`, or `general` (the provider as a whole). An entry with any other value is ignored. |
| `issues[].code` | no | Short, stable, provider-defined identifier (open string, e.g. `downloader-auth`). Family Librarian never branches on it; it is shown to the administrator as-is. |
| `issues[].message` | yes | Human-readable **plain text**. An entry without a non-blank string `message` is ignored. |

Rules:

- **Entirely optional and additive.** A provider that omits `issues` behaves
  exactly as before. This is not a protocol version bump, a v2 provider without
  it stays valid, and no manifest capability flag is needed: Family Librarian
  calls `/health` regardless and simply shows nothing when the field is absent.
- Unknown fields and unknown `operation` values are ignored, never an error. A
  malformed `issues` value (not an array, non-object entries, non-string text)
  is dropped without affecting the rest of the health result.
- **Never put secrets in `message` or `code`**: no credentials, API keys,
  tokens, signed URLs, or URLs that embed credentials. State the cause ("the
  key was rejected"), not the value.
- Family Librarian treats the text as untrusted. It keeps at most **5** issues,
  truncates each `message` to **300** characters and each `code` to **64**,
  removes control and invisible-formatting characters, shows the result to
  administrators only, renders it strictly as text (never markup), and does not
  write it to logs. Keep messages short and actionable.
- The reasons are replaced on every health check, so a later response without
  `issues` clears any previous reason.

Respond `2xx` whenever you can meaningfully answer the question at all —
including `{"status": "degraded", ...}` — and describe the actual trouble in
the body. Reserve a non-`2xx` response (or a connection failure) for "I could
not produce usable health information," which Family Librarian treats as
unhealthy/unknown, distinct from a deliberately reported `degraded`/
`unhealthy` body. A bare `2xx` with no body (the v1 shape) is still accepted
and treated as `{"status": "healthy"}`. Called as part of "Test Connection"
and, independently of that registration's recheck schedule (which governs
candidate-lookup retries only), on Family Librarian's own fixed background
interval (currently 15 minutes) for every enabled provider — bounded and
predictable, not continuous, but no longer gated on whether a request
happens to be pending or on that provider's own recheck cadence.

---

## 6. `POST /search`

Request:

```json
{
  "requestId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "mediaType": "ebook",
  "work": {
    "title": "Debt of Honor",
    "subtitle": null,
    "authors": [
      { "name": "Tom Clancy", "role": "author" }
    ],
    "series": [
      { "name": "Jack Ryan", "position": "6" }
    ],
    "identifiers": [
      { "scheme": "openlibrary-work", "value": "OL...W" }
    ]
  },
  "edition": {
    "language": "en",
    "publicationYear": 1994,
    "publisher": null,
    "identifiers": [
      { "scheme": "isbn13", "value": "9780000000000" }
    ]
  },
  "constraints": {
    "languages": ["en"],
    "formats": ["epub", "azw3"],
    "excludeCollections": true
  },
  "pagination": {
    "limit": 50,
    "cursor": null
  }
}
```

| Field | Required | Notes |
|---|---|---|
| `mediaType` | yes | Always `"ebook"` or `"audiobook"` (lowercase) today; treat as an open string going forward. |
| `administratorInitiated` | no | `true` only when an administrator explicitly asked for this search: the administrator's own search of one provider for a request, or the search that re-checks a copy inside an acquisition the administrator started. Family Librarian omits it, and never sends `false`, for everything else: browsing and search badges (whose results can be shared between users), automatic fulfillment, scheduled rechecks, upgrade scans and search suggestions. Treat a search without it as automatic. A provider with sources it may use only at an administrator's request can offer them to these searches alone; it must still apply its own checks at `/acquire`, because this field says who asked to search, not that any download was approved. Older providers can ignore it. |
| `fallback` | no | `true` asks you to search **only** the sources you reserve for use after normal options are exhausted. Family Librarian omits it, and never sends `false`, for every other search, and sends it **only to a provider that declares the `fallback-search` feature**. It is not sent while browsing, for search badges, for scheduled rechecks as such, for upgrade scans or search suggestions, or for any model-suggested query. It grants no permission to download. With `administratorInitiated` also `true`, an administrator asked for this search; without it, Family Librarian is looking for an alternative to an actual acquisition request that its normal sources have not filled. Which of your sources answer each case is your policy. |
| `work.title` | yes | |
| `work.authors` | no (array, possibly empty) | Each entry `{name, role}`. `role` is an open string (`author`, `editor`, `narrator`, `translator`, `contributor`, `other`, ...) — an unrecognized role must not break your parsing. Do not assume exactly one author. |
| `work.series` | no (array, possibly empty) | Each entry `{name, position}`. `position` is a flexible string — expect `"6"`, `"1.5"`, `"0"`, `"prequel"`, `"novella"`, etc., never a constrained numeric. A book may belong to more than one series. |
| `work.identifiers` | no (array, possibly empty) | Each entry `{scheme, value}` for identifiers of the *canonical work*, independent of any specific edition — e.g. an Open Library work id or a series-level identifier. `scheme` is an open string and extensible; an unrecognized scheme must be safely ignored, not rejected. |
| `edition.language` | no | A BCP-47-style tag (`en`, `en-US`, `fr`, ...) when known. |
| `edition.publicationYear` / `edition.publisher` | no | |
| `edition.identifiers` | no (array, possibly empty) | Each entry `{scheme, value}` for identifiers of a *specific edition* — `isbn13`/`isbn10`/`asin` and similar belong here, not under `work.identifiers`, since an ISBN identifies one particular published edition, not the work in the abstract. One request may list several `isbn13` entries, one for each known edition of the requested work; a match on any of them counts. Replaces v1's fixed `identifiers.isbn13` field — a request with no known identifiers omits the array or sends it empty. **Content hashes are not a work or edition identifier** — they identify a specific *file/release*, not the book; a provider keying by content hash should use it as its `providerReference` (below) and, once a file is actually downloaded, as an output checksum (§8a), never as an `edition.identifiers` scheme. |
| `constraints` | no | Provider-side filtering hints (`languages`, `formats`, `excludeCollections`, etc.) — entirely optional to honor. Family Librarian validates results independently regardless of what you filter. Within this object, FL **omits** a hint it does not have; providers must treat an omitted hint as unconstrained, and must not require clients to send JSON `null` in place of a list. You may report which hints you actually applied via a top-level `appliedConstraints: ["language", "format"]` in the response; omitting it is fine. |
| `pagination.limit` / `pagination.cursor` | no | Cursor-based. Omit `pagination` entirely (or support only `limit`) if you don't implement paging — see the response shape below for what that looks like. |

Response:

```json
{
  "candidates": [
    {
      "providerReference": "abc123",
      "candidateRevision": null,
      "acquireToken": null,
      "inspectionUrl": "https://provider.example.test/item/abc123",
      "sourceSummary": "Example indexer · usenet · 679 grabs",

      "work": {
        "title": "Debt of Honor",
        "subtitle": null,
        "authors": [{ "name": "Tom Clancy", "role": "author" }],
        "series": [{ "name": "Jack Ryan", "position": "6" }]
      },
      "edition": {
        "language": "en",
        "publicationYear": 1994,
        "publisher": "Putnam",
        "identifiers": [{ "scheme": "isbn13", "value": "9780000000000" }]
      },
      "release": {
        "name": "Tom.Clancy.Debt.of.Honor.RETAIL.EPUB",
        "format": "epub",
        "drm": "none",
        "sizeBytes": 1452821,
        "isCollection": false,
        "partCount": 1,
        "isSample": false,
        "isAbridged": null,
        "isUnabridged": null,
        "qualityTags": ["retail"],
        "ageDays": null
      },

      "extensions": {}
    }
  ],
  "nextCursor": "opaque-token",
  "totalEstimate": 342
}
```

| Field | Required | Notes |
|---|---|---|
| `providerReference` | **yes** | A candidate missing this is silently dropped by the client. Must be an opaque, stable string you can resolve again in `/acquire` — it does not need to mean anything to Family Librarian, and it does **not** need to be a download URL. It can be a content hash, a release GUID, or any other stable identifier you can look up later. |
| `candidateRevision` | no | Opaque version marker for this candidate's underlying record. See §8's staleness-conflict behavior. Most providers can omit this — see the note there. |
| `acquireToken` | no | Opaque state you want carried forward unchanged to `/acquire`, for a provider that cannot cheaply re-derive everything from `providerReference` alone at acquire time (e.g. a stateless scraper that captured ephemeral session data during search). A provider backed by a local index or a queryable GUID index typically does not need this — it can simply re-resolve by `providerReference` when `/acquire` is called. Family Librarian stores and returns this value unchanged, never inspects or logs it. |
| `inspectionUrl` | no | Stable, browser-viewable candidate detail page for an administrator to inspect before a review decision. It must be an absolute `http` or `https` URL with no embedded credentials, and must **not** be a download, interaction, signed, or bearer-token URL. FL validates and persists it only for an administrator-only review projection; it never appears in family/requester APIs and never participates in acquisition. Omit it when no safe page exists. |

A candidate's `acquisition.cost.observedAt` is the provider's optional cost
observation time. FL keeps it distinct from when it finished the search.

A registration can restrict browser links under **Settings → Sources → Browser link settings**.
For those registrations the URL remains server-side. A saved candidate can offer an internal opening
link when the administrator is on a configured trusted browser network and the destination is the
approved HTTP(S) origin and record path prefix followed by the exact provider reference. Use a single
URL-safe record segment made of ASCII letters, digits, dots, hyphens and underscores. Restricted
inspection pages may have no query, fragment or escaped path. Cost observation
times come from `acquisition.cost.observedAt` when supplied and are separate from
when FL finished the search. FL checks access again when the
administrator opens the link and sends a temporary, no-store redirect. Live diagnostic searches
without saved records and approval action URLs remain withheld for restricted sources.
| `sourceSummary` | no | Short provider-authored origin description: plain text only, no markup or URLs, at most 120 characters. FL trims it, collapses whitespace (including newlines) to single spaces, strips other control characters, truncates to 120 characters and treats an empty result as absent. It is shown only to administrators in the review projection, never in requester or family APIs. It is never used for matching, ranking, verification, or any acquisition decision. Omit it when there is nothing to say; an absent field (including on older providers/rows) behaves exactly as before. Older clients safely ignore this additive field. |
| `work`, `edition`, `release` | no, but populate what you have | Structured evidence, not a trusted verdict — Family Librarian performs its own match decision using this evidence (§7). `work`/`edition` mirror the request shape (structured authors/series/identifiers). `release` carries release-level facts distinct from the canonical book: original release/file name, format, DRM state, size, whether it's a multi-book collection or a sample, part count, abridged/unabridged status, free-form quality tags, and age. This is what lets Family Librarian reject a 20-book collection when one book was requested, a sample, an encrypted artifact, or a mismatched abridgement, without you having to make that judgment yourself. |
| `release.format` | no, but report it when known | Bare source-format token such as `epub`, `azw3`, or `mobi`. FL currently accepts `epub`, `azw3`, `mobi`, `azw` as Safe sources and `fb2`, `fbz`, `kepub`, `prc`, `docx` as review-required Possible sources. It rejects all other stated ebook formats (here or in the release name) before acquisition. Omit it rather than guess: a candidate with no stated format is judged on the file actually delivered. An ebook candidate still needs a `release` object. |
| `release.drm` | required for unattended FL ebook acquisition | One of `none`, `encrypted`, or `unknown`. Omit it only when unknown. `encrypted` is rejected without acquisition. A strict-equivalent candidate with a Safe or unstated format and `unknown` DRM may be submitted once by an administrator-enabled automatic route only when the provider validates the actual downloaded bytes before exposing an output; if protected, it must discard the artifact and fail the job. A provider must report only what its own metadata/index or inspection can establish; it must not guess that a release is DRM-free. |
| `acquisition` | no | What this candidate needs before it may be acquired (§8c). Omit it for a candidate that needs nothing: it then behaves exactly as before. |
| `extensions` | no | Namespaced provider-specific data — see §11. |

| Envelope field | Required | Notes |
|---|---|---|
| `candidates` | yes (array, possibly empty) | **No matches:** return `{ "candidates": [] }` with `200 OK` — still exactly correct and expected, no distinct "not found" status. **Ambiguity:** if you can't tell which of several results is right, return all of them rather than guessing one; Family Librarian's re-verification only ever trusts a single, corroborated candidate. |
| `nextCursor` | no | Present when more results exist beyond `limit`; pass it back as the next request's `pagination.cursor`. Omit or `null` when there are no more results. |
| `totalEstimate` | no | May be omitted entirely if you don't know or don't want to compute it. |
| `incomplete` | no | `true` when you could not search everything you normally would (an upstream was down, refused you, timed out, or was skipped). Candidates you did find are still used. |

**An empty answer is a claim.** Family Librarian releases a request's outstanding capacity when every source reports that
it has nothing. It does not treat a response as that claim when `incomplete` is `true`, when `nextCursor` is present
(it reads only the first page), or when `candidates` is missing. It also asks `GET /health` immediately afterwards and
accepts the empty answer only if `operations.search` is `available`. If your search cannot run, return an error status,
or set `incomplete`, rather than `200` with an empty list.

---

## 7. How your results get used before `/acquire`

Unchanged in principle from v1, now with richer evidence to work with.
Family Librarian never fetches purely on your say-so. After `/search`
returns, it independently checks your candidates' evidence — identifiers
first, then title/author/series/language — against what was actually
requested, and assigns its own internal decision (auto-accept, requires
review, or reject) with an explainable evidence list. A provider-side
ranking score, if you supply one via `extensions`, may help you order results
but is never treated as Family Librarian's match confidence.

If none of the candidates gains identifier or strict title-and-author
corroboration, Family Librarian's review reason says that the title could not be
confirmed as the requested work. It does not describe this as an edition
preference or ask the requester to choose a record; an administrator can inspect
provider evidence where available.

Implication for you: the more accurately and completely you populate
`work`/`edition`/`release` evidence, the more often a correct result can be
used without friction. There's no benefit to guessing a single "best" result
when you're unsure — return everything plausible (§6's ambiguity note).

### 7.0a If all you have is a release name

A source that indexes releases rather than books often cannot populate `work`
at all. That is a supported shape, and you should **not** invent a
`work.title` to fill the gap — populating a field from something the source
did not establish is worse than leaving it absent.

When `work.title` is absent or empty, Family Librarian uses `release.name`
as identity evidence. A separate structured title is optional and its absence
never forces review by itself. Exact contiguous normalized title phrases are
strong evidence; ordered grammatical variants and conservative local typo
windows provide additional evidence. A local typo needs strong author support.
Very short titles require independent supporting author evidence and never use
substring or fuzzy matches.

Clearly unrelated release names mark a candidate as a different book. Unresolved
spelling or word boundaries, other writing systems, series labels, explicit
collection containment and independent metadata agreement remain reviewable.
They do not establish automatic-download confidence. Put the book's real title
in the name or in `work.title`.

Any of the book's authors, alone or together, agrees with it. HTML character
references such as `&amp;` in titles and names are decoded.
The original release-name spelling is retained for compatibility with stored
failed-release fingerprints.

Title and author comparisons ignore accents on Latin letters, so `Cafe` and
`Café` are the same word. Marks in other writing systems are kept. Family
Librarian sends the requested title as its catalogue spells it; a provider
whose source matches text literally should also search the unaccented spelling.

Release words not classified as identity or known structure remain neutral
unclassified descriptors. They are retained alongside the raw name and tokens
for explanation and future optional semantic resolution. There is no requirement
to explain every word, and no broad genre/uploader ignore dictionary.

Missing authors and unknown series positions are not contradictions. Explicit
author conflicts or comparable conflicting series positions prevent automatic
identity confirmation. Language names, even in brackets, remain assertions:
`Spanish` is not discarded as packaging on an English request.

Title identity is distinct from acquisition suitability. `Part 2 of 2`,
collections, samples, abridgements, graphic adaptations and dramatizations can
contain the requested work but require completeness or edition review. Separate
compatible numbered audiobook records can form a complete logical candidate
through the existing all-or-nothing multipart acquisition flow. Every part must
have decisive title evidence; duplicate numbers, incompatible release bases,
series positions, totals, languages, formats or edition markers block automatic
grouping. Each part need not repeat the author or format metadata.

Structured work/edition evidence takes precedence over inference whenever it is
available. Source metadata remains evidence rather than acquisition authorization:
normal format/DRM/language/narration/quality and post-download validation gates
still apply. Administrator live-search diagnostics expose the categorical work
identity, suitability, individual evidence and unresolved conditions; family APIs
do not expose raw provider diagnostics or operational acquire handles.

### 7.1 Candidate evidence and selection loop

This is deliberately a conversation, not a provider-side verdict:

1. FL sends the requested work/edition evidence and optional search
   constraints.
2. The provider returns every plausible candidate with candidate-specific
   `work`, `edition`, and `release` evidence, plus its opaque selection
   handles (`providerReference`, and optionally `candidateRevision` and
   `acquireToken`).
3. FL evaluates every candidate independently. A unique corroborated
   identifier match, or one deterministic strict title-and-observed-author
   equivalence against the canonical Work title or a title recorded on one of
   that Work's catalog editions, can be auto-acquired only when the administrator has
   explicitly enabled auto-acquisition and FL finds no language or release
   concern. For ebooks, that means a Safe source format or none stated. The
   delivered format is still checked: unsupported types are refused, and
   Possible formats require an administrator's review before conversion and
   publishing, including KEPUB files that pass embedded identity checks. `drm: "none"` is
   immediately eligible; `drm: "unknown"` may use one acquisition only when
   the provider's acquisition path inspects the bytes and fails without
   output if protected. Broad title/author matches, conflicting identifier
   matches, Possible formats, samples, collections, and other policy concerns
   remain reviewable. Encrypted and rejected-format candidates are removed
   before FL can create an acquisition job.
4. For reviewable candidates, FL presents the candidate labels to the
   requester or librarian. It does not ask a provider to repair FL's title
   normalization or to choose a winner.
5. Once a candidate is chosen, FL re-searches/revalidates it if necessary and
   calls `/acquire` with that exact `providerReference` and its current
   opaque revision/token. The provider must acquire that selection or return
   `CANDIDATE_CHANGED`/`404`; it must never silently substitute a different
   release.
6. If that acquisition later fails its post-download checks — your job
   reports a terminal failure, the file fails a security scan, or the bytes
   turn out not to be the requested book — FL rules that one
   `providerReference` out and submits the **next** candidate from its own
   ranking, up to a per-provider attempt limit an administrator configures
   (default 3). More than one acceptable candidate existing is never by itself
   a reason for FL to stop and ask a person; only running out of attempts, or
   running out of untried candidates, is.

   Two further things are worth knowing. FL also skips a record that is the
   same release as one that failed — the same normalized release name and the
   same size — so a source that lists one posting twice does not cost a second
   attempt on bytes certain to fail the same way; populate `release.name` and
   `release.sizeBytes` honestly and this works without any provider support.
   And when a copy fails, FL starts the next one at once rather than waiting
   for its next scheduled pass.

   Two things follow for a provider. First, a job in `waiting` with an
   `interaction` object is **not** a failure and never consumes an attempt —
   FL keeps waiting for the administrator action you asked for, so a source
   whose unmetered path needs human intervention is not penalized for using
   it. Second, if your source has a limited download allowance, say so in
   your documentation: FL cannot see your remaining quota (§8 keeps that your
   business) and an administrator is expected to set the attempt limit to 1
   for such a source.

Provider ranking may order a response for usability, but it is discovery
information only. It never changes FL's evidence decision. Conversely, FL
does not require a provider to duplicate its validators: provider metadata is
search evidence, while file safety and identity checks occur after download.

---

## 8. `POST /acquire` and the job lifecycle

Request:

```json
{
  "requestId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "candidateReference": "abc123",
  "candidateRevision": null,
  "acquireToken": null,
  "mediaType": "ebook"
}
```

Header, **required**:

```
Idempotency-Key: 6f2c1e6a-...-client-generated-uuid
```

Family Librarian generates one key per logical acquisition attempt and
resends the same value on any retry of that same attempt (e.g. after a lost
response). If you have already accepted this key, return the existing job's
current representation — same status code as the original accept — rather
than starting a second, duplicate acquisition. Remember a key for at least
as long as you retain the job/outputs it produced. If the same key is
reused for a request that is materially different from the one you first
accepted it for, reject with `409`.

`candidateRevision` and `acquireToken`, if you returned them from `/search`,
are sent back unchanged. If you never return them, you will never receive
them here either, and nothing about this section applies to you.

Provider-specific acquisition policy (for example which of a provider's own
subscription, quota, or transport paths to prefer) is **not** part of this
request. It is the provider's own setting, edited in the provider's own admin
UI (see `managementUrl`, §4). A provider that cannot use a path because its own
quota is exhausted should keep the job queued or running and provide a
suitable `pollAfterSeconds`. It must use `waiting` with an `interaction` object
only when an administrator must perform a human action.

### Staleness: `candidateRevision` mismatch

If `candidateRevision` is present and no longer matches your current record
for that candidate, respond synchronously:

```
409 Conflict
Content-Type: application/problem+json
```

```json
{
  "code": "CANDIDATE_CHANGED",
  "message": "The candidate has changed since it was returned by search.",
  "retryable": false
}
```

`retryable: false` here means *don't retry this exact acquire call with this
stale revision* — it does **not** mean the requested book is unobtainable.
Family Librarian's own behavior on receiving this is to invalidate the
candidate and re-search, not give up. The same `CANDIDATE_CHANGED` code is
equally valid inside an async job's `error` object (below) if you only
discover the staleness after already accepting the job. This entire
mechanism is opt-in: if you never send `candidateRevision`, you are not
expected to detect or report this condition at all.

An unrecognized `candidateReference` (stale or never valid) that isn't a
revision conflict should still return a plain `404`.

### Policy refusal: `POLICY_BLOCKED`

If your own policy does not allow this exact copy to be acquired — an excluded release, a title you never
download, a source rule that binds one item — answer synchronously, before creating any job:

```
403 Forbidden
Content-Type: application/problem+json
```

```json
{
  "code": "POLICY_BLOCKED",
  "message": "Excluded by this source's policy: the title ends with a marker it never downloads.",
  "retryable": false
}
```

This is a definite refusal. Family Librarian settles that attempt: it records neither a download failure nor a
source problem, does not count it against its automatic attempt limit, stops polling it, and tells its
administrator your reason. That copy is not requested again on its own. `message` is plain text shown to an
administrator, so keep it free of credentials, links and account detail, and short enough to read.

Only this exact `403` is read as a refusal. Any other status, any other `code`, or a body that is not a JSON
object is an unknown outcome: it may have reached you and created a job, so Family Librarian replays the same
`Idempotency-Key` rather than settling. As everywhere else in this section, that replay must resolve to the
original job and never start a second acquisition.

### Accepting the job

Any `2xx` status containing a `jobId`:

```json
{ "jobId": "a1b2c3", "state": "queued" }
```

`202 Accepted` is the convention — use it unless you have a reason not to.

An initial response or an idempotent replay may report the job's current
terminal state. Family Librarian keeps that job locally pending until its
completion or failure bookkeeping finishes. Provider-originated `cancelled`
counts as an unsuccessful acquisition: the failed copy is excluded from the
automatic retry loop and fulfillment is woken to try the next candidate or
request librarian review. This is distinct from an administrator cancelling
tracking locally.

### Polling: `GET /acquire/{jobId}`

```json
{
  "jobId": "a1b2c3",
  "state": "running",
  "phase": "downloading",
  "pollAfterSeconds": 5,

  "progress": {
    "percent": 62.4,
    "bytesCompleted": 628000000,
    "bytesTotal": 1000000000,
    "message": null
  }
}
```

| Field | Required | Notes |
|---|---|---|
| `state` | yes | One of exactly six values: `queued`, `running`, `waiting`, `completed`, `failed`, `cancelled`. Small and closed on purpose — Family Librarian validates this set strictly. Case-insensitive. |
| `phase` | no | An **open string** describing what's actually happening — `resolving`, `downloading`, `repairing`, `extracting`, `user-interaction`, or anything else meaningful to you. Never validated against a fixed list on either side; an unrecognized phase is simply displayed as-is. A provider can expose source-specific work such as `checking` or `browser-queue` without changing the protocol. |
| `interaction` | required when `state = waiting` and the wait is on the user | `{type, message, expiresAt, resumeSupported, actionUrl}`. `type` is an open string (`browser`, `login`, `mfa`, `captcha`, `approval`, `device-code`, `other`, ...). `resumeSupported: true` means you'll pick the job back up automatically once the human step succeeds — Family Librarian does not send a separate "resume" call. `actionUrl` is a legacy provider-control reference, not a browser-facing URL: Family Librarian never returns it to a requester or directs an administrator's browser to it. It must contain neither a provider cookie nor an authenticated/session bearer token. A provider that needs an administrator-operated remote view must negotiate `waiting-interaction-control` and `interaction-view`; FL then authorizes and brokers a separate, expiring browser route rather than using `actionUrl` for anything browser-facing. |
| `progress` | no | `percent`/`bytesCompleted`/`bytesTotal`/`message`, any or all of which may be omitted if you don't know them. |
| `pollAfterSeconds` | no | The body-level form of the polling-cadence hint described just below — equivalent to a `Retry-After` header when you'd rather put it in the JSON. Provide either, both, or neither. |
| `error` | present when `state = failed` | See below. |

For an operational pause, keep the job nonterminal (`running` or `queued`),
set `phase` to `paused` or `paused-<reason>`, and supply a short, secret-free
plain-text `progress.message`. For example, `paused-disk-space` can report
available space and the configured minimum. This is separate from a `waiting`
job requiring human verification. Family Librarian shows the diagnostic only
to administrators, shows requesters a generic paused status, and records pause
and recovery transitions in provider activity without repeating every poll.
When the pause clears, report the current phase and clear the stale message.

There is no fixed end-to-end time budget. A job may legitimately run for
minutes or hours (large transfers, repair/extract work, a slow browser-gated
download, a large audiobook) — design for that rather than assuming a short
window. Control-plane HTTP calls still have their own short transport timeout
(§9) independent of how long the *job* takes overall; interactive search is
the exception because its lifetime belongs to the browser request that asked
for optional catalog enrichment.

**Polling cadence:** respond with a `Retry-After` header (seconds) and/or a
body-level `pollAfterSeconds` when you know your own job doesn't need to be
checked again immediately — e.g. `2` for an active direct download, `30`
for a browser waiting-queue, much longer for a step waiting on a human.
Family Librarian enforces its own reasonable minimum/maximum bounds around
whatever you suggest; it will not poll faster than a sane floor even if you
ask for less, and will not wait indefinitely even if you ask for more. Today
the hint is clamped to 1–900 seconds; zero, negative, or non-numeric values
never make a job "always due".

A response whose `state` is missing or not one of the six values above is a
protocol error: Family Librarian fails that job (`PROVIDER_PROTOCOL_ERROR`)
rather than guessing a state and polling it indefinitely.

### Optional interaction control

A provider declaring `waiting-interaction-control` supports these
server-to-server operations for a job currently in
`waiting`/`user-interaction`:

```text
POST /acquire/{jobId}/interaction/start
POST /acquire/{jobId}/interaction/fallback
```

Both requests use the ordinary provider API authentication and return the
normal job-status representation. They are idempotent for the current waiting
offer: repeated `start` requests must not create another browser session, and
repeated `fallback` requests must not select another candidate or transfer
bytes twice. Return `409` when the job is no longer waiting for that
interaction and `404` for an unknown job.

`start` asks the provider to prepare its private, canonical interaction
session. It does not return a browser, VNC/noVNC endpoint, cookie, signed URL,
or bearer token. Family Librarian separately authorizes and brokers any
administrator view. `fallback` makes the provider apply its declared
alternative path (or report that none is available); it is never inferred from
the passage of time alone.

### Optional interaction view (browser broker leg)

A provider declaring `waiting-interaction-control` **and** the
`interaction-view` feature also exposes a WebSocket-upgrade endpoint for a
job currently in `waiting`/`user-interaction`:

```text
GET /acquire/{jobId}/interaction/view
```

Requested with the ordinary provider API `Authorization: Bearer {apiKey}`
header on the HTTP upgrade request — this is a server-to-server call Family
Librarian makes itself with a WebSocket client, never a URL handed to an
administrator's browser or to any other channel (Matrix included).

Once upgraded, the socket carries binary frames only: the provider's
constrained remote-desktop protocol bytes, opaque to Family Librarian, which
relays them without parsing, altering, or storing them. There is no text-frame
control channel on this connection; any text frame received by either side is
a protocol violation, and the receiver closes the connection with WebSocket
close code `1003` (unsupported data).

Return `404` (plain HTTP, not upgraded) for an unknown job, and `409` (plain
HTTP) for a job not currently `waiting`/`user-interaction`, using the same
`problem+json` shape as other control calls. A provider must accept **at most
one concurrent view connection per job** — reject a second concurrent upgrade
attempt for the same `jobId` with `409`, mirroring the "one session at a
time" rule already implicit in `start`'s idempotency.

The provider closes its end of the socket (a WebSocket close, not a TCP-level
abort where avoidable) when:

- the job leaves `waiting` (fallback selected, the interaction resolves,
  completion, failure, or cancellation), or
- `interaction.expiresAt` is reached, or
- the provider's own browser session is torn down for any internal reason.

Family Librarian independently enforces its own copy of the same rules on the
administrator-facing leg (its own expiry clock, its own `waiting`-state
check, its own cancellation) rather than trusting the provider's close alone.
This call is exempt from the 20-second control-plane transport timeout (§9):
its lifetime is the interaction's own TTL, the same exemption already given
to `GET .../outputs/{outputId}`.

Family Librarian may also notify administrators out of band (for example, a
chat message with a single-use link) when a job has been waiting long enough
to need a person; a provider sees no protocol difference either way — the
same brokered view above is what the notified administrator's browser
connects to once Family Librarian has verified and authorized that specific
click, never a direct path to this endpoint.

### Structured failure

```json
{
  "state": "failed",
  "error": {
    "code": "RATE_LIMITED",
    "message": "Provider temporarily rate limited the request.",
    "retryable": true,
    "retryAfterSeconds": 300,
    "details": {}
  }
}
```

`code` is an open string on the wire — Family Librarian recognizes at least:
`NOT_FOUND`, `AUTH_REQUIRED`, `AUTH_FAILED`, `RATE_LIMITED`,
`UPSTREAM_UNAVAILABLE`, `NETWORK_FAILURE`, `VPN_UNAVAILABLE`,
`DOWNLOAD_FAILED`, `HASH_MISMATCH`, `UNSUPPORTED_FORMAT`,
`CONTENT_UNAVAILABLE`, `TIMEOUT`, `CANCELLED`, `CANDIDATE_CHANGED`,
`PROVIDER_INTERNAL_ERROR` — but an unrecognized code must still parse
cleanly; treat the vocabulary above as the currently-understood subset, not
a closed enum. `VPN_UNAVAILABLE` is deliberately distinct from the more
generic `UPSTREAM_UNAVAILABLE`/`NETWORK_FAILURE` — use it for a
fail-closed deployment (e.g. a source where all outbound
acquisition traffic is required to traverse a VPN) when the VPN itself, not
the upstream source, is the reason acquisition can't proceed; this is a
first-class, expected operational state for such a provider, not an
arbitrary network error. `retryable` and
`retryAfterSeconds` tell Family Librarian whether and when retrying the
*same* acquisition attempt is worth it; they say nothing about the
underlying book request's viability beyond that one attempt.

### HTTP status alignment

Prefer real HTTP semantics over a bespoke scheme:

| Status | Meaning |
|---|---|
| `401` | Authentication failure |
| `403` | Authorization failure |
| `404` | Unknown candidate/job |
| `409` | Candidate changed / idempotency-key conflict |
| `429` | Rate limited |
| `503` | Temporarily unavailable |

For any synchronous failure of this kind, prefer
`Content-Type: application/problem+json` with a body containing at least
`code` (from the vocabulary above), so a client that wants more than the
bare status code can get it without guessing.

---

## 8a. Outputs

Once `state = completed`, fetch the job's outputs:

```
GET /acquire/{jobId}/outputs
GET /acquire/{jobId}/outputs/{outputId}
```

`GET .../outputs` response:

```json
{
  "outputs": [
    {
      "id": "primary",
      "kind": "file",
      "role": "ebook",
      "filename": "Debt of Honor.epub",
      "contentType": "application/epub+zip",
      "sizeBytes": 1452821,
      "checksums": [
        { "algorithm": "sha256", "value": "..." }
      ],
      "retention": { "expiresAt": null }
    }
  ]
}
```

| Field | Required | Notes |
|---|---|---|
| `kind` | yes | `file` (bytes you serve directly via `GET .../outputs/{outputId}`), `uri` (a URI Family Librarian does not fetch bytes from you for — see `uri` below), or `descriptor` (bytes representing a pointer for another system to act on, e.g. a provider-specific descriptor file — served the same way as `file`, via `GET .../outputs/{outputId}`). Prefer returning descriptor/file bytes over an arbitrary external URL where you reasonably can; it keeps the trust boundary simple and avoids handing Family Librarian a URL to blindly fetch. |
| `uri` | **yes when `kind = uri`** | The actual provider-specific URI, e.g. `"custom-scheme:opaque-reference"`. There is no `GET .../outputs/{outputId}` call for a `uri`-kind output — nothing to fetch from you; the value lives entirely in this field. |
| `uriScheme` | **yes when `kind = uri`** | e.g. `custom-scheme`. Family Librarian dispatches a `uri` output only to a handler it has explicitly registered for that scheme — there is no generic "fetch whatever URI the provider gives us" behavior, deliberately, to avoid handing an SSRF-shaped fetch primitive to a third-party provider. An unregistered/unrecognized scheme means the output is surfaced but not automatically acted on. |
| `role` | no | An open string — `primary`, `ebook`, `audio-part`, `cover`, `metadata`, `checksum`, `archive`, `supplementary`, `descriptor`, `other`, or anything else meaningful. An unrecognized role must not break the client. |
| `sequence` | no | Positive, one-based integer defining the playback order of a `kind: "file"`, `role: "audio-part"` output. Its scope is all audio parts in one completed job, with no numbering reset within that job. Providers omit it for every other kind or role, including descriptors. When supplied, every audio part has it and the values are unique and contiguous from 1. Clients tolerate its absence but reject invalid or partial sequences rather than substituting another order. |
| `filename` / `contentType` / `sizeBytes` | no, but populate for `file`/`descriptor` kinds | |
| `checksums` | no (array, possibly empty) | `{algorithm, value}` pairs, extensible — not a fixed field per hash type. Family Librarian independently computes its own checksum of whatever it actually downloads; yours is a cross-check, not a substitute. Checksums prove file identity/integrity, not book identity. |
| `retention` | no | `expiresAt`, if this specific output has a different retention window than the manifest-level `outputRetentionSeconds`. |

A job may report more than one output — an ebook plus a cover plus a
metadata sidecar, or the individual tracks of an audiobook, or a descriptor
descriptor alongside nothing else. This replaces v1's assumption of exactly
one file per job. A legacy single-artifact `GET /acquire/{jobId}/artifact`
endpoint may still be exposed for a transitional period if convenient, but a
v2-negotiated client always prefers `/outputs`.

For multi-track audiobooks, providers should return one `audio-part` file per
track and should include `sequence` on every track. A provider that cannot
establish the complete membership and safe order must not report a prepared
audiobook. The client rejects a mixed, duplicate, zero-based, or gapped sequence
without staging any track; the provider must not substitute filename or listing
order after reporting invalid values. Listing order, output IDs, file size,
and lexical filename order are not playback-order signals. Clients may display
outputs in the order received but must not treat that order as playback order.
Older clients ignore the additive field. Providers must keep the sequence stable
for the completed job and across retries/restarts.

For legacy jobs with no `sequence` on any audio part, Family Librarian accepts
only filenames whose basename begins with an ASCII positive integer followed
immediately by `-` or `_` and a nonempty title (for example, `01-Chapter.mp3`).
The numbers must form a unique contiguous set starting at 1; they are parsed
numerically, never sorted lexically. This is a narrow compatibility fallback,
not a provider ordering method. A provider that sends complete `sequence`
values never depends on it. Other unsequenced sets are rejected rather than
guessed from `Part N` labels or incidental numbers in filenames.

**Fetching a `file`/`descriptor` output's bytes:**
`GET /acquire/{jobId}/outputs/{outputId}` responds `200 OK` with the real
`Content-Type`, `Content-Disposition: attachment; filename="..."`, and
`Content-Length` when known — the same header contract as v1's `/artifact`
endpoint (Appendix A.4). An unknown `outputId` (or one that names a `uri`
output, which has no bytes to fetch) returns `404`. This call is exempt from
the 20-second control-plane transport timeout — see §9.

---

## 8b. Cancel vs. cleanup

```
POST /acquire/{jobId}/cancel
```

Means: try to stop active work. The job may still transition to `cancelled`
or, if it was too far along to stop cleanly, `failed` — either is
acceptable, and Family Librarian does not require this call to succeed
synchronously.

```
DELETE /acquire/{jobId}
```

Means: Family Librarian is finished with this job; release whatever you were
retaining for it (downloaded artifacts, browser session state, temporary
directories, downloader entries). The job and its outputs may no longer be
queryable afterward. This is distinct from cancel — a completed job that
Family Librarian has already fetched outputs from still gets a `DELETE` to
release your copy.

Both are idempotent and best-effort: respond `204 No Content` whether or not
there was anything to actually do, and expect repeat calls.

---

## 8c. Supervised acquisition (optional)

> **Implementation status:** this section is the agreed contract, being
> implemented in stages. Family Librarian reads these fields, never starts a
> `requiresApproval` copy except for an administrator, and holds competing
> automatic downloads while a job's `authorization` is `active` or `uncertain`.
> It sends `fallback` for supervised searches and shows what they find to
> administrators, who can request a copy. Its request page shows an offer to an
> administrator, who can approve one of its actions or ask for a check; nothing
> else in the application ever calls either route. One card follows that copy
> through approval, download, checks, publishing and delivery or withdrawal.
> It also negotiates and reads persistent approvals (below).
> `interaction.link` is accepted but not currently shown (see below). The sample provider
> simulates the provider side. A provider must enforce approval itself, as it
> must anyway.

Some candidates may be downloaded only after an administrator approves that
specific one, sometimes after a condition outside both applications is met.
This section lets a provider describe that without Family Librarian knowing
anything about the source: you supply the choices, the costs and the words;
Family Librarian shows them and returns the administrator's choice. All of it
is optional and additive, with no protocol version bump.

A provider using approve and check declares the `approval-control` feature.
**You must enforce your own rules.** Family Librarian's checks govern its own
administrators; they are not your security boundary, and anyone holding your
API key can call these routes.

### Candidate

```json
"acquisition": {
  "requiresApproval": true,
  "availability": "conditional",
  "reason": "Waits until this copy no longer counts against your download allowance.",
  "cost": { "state": "incurred", "summary": "Counts 1.2 GB against your allowance now.", "bytes": 1288490188 }
}
```

| Field | Notes |
|---|---|
| `requiresApproval` | A candidate carrying an `acquisition` object is treated as requiring approval unless this is exactly `false`. A candidate requiring approval must never be acquired without an administrator. |
| `availability` | `available`, `conditional`, `blocked` or `unknown`. Anything else reads as `unknown`. |
| `reason` | Plain text, up to 300 characters. |
| `cost` | `state` is `none`, `incurred` or `unknown`; anything else, and an unreadable cost, reads as `unknown`, never as free. `summary` is plain text up to 300 characters; `bytes` is optional. |

### Job

`POST /acquire` for such a candidate **downloads and requests nothing**. It
returns a job that is `waiting`. Approval is a separate call. A job status may
then carry:

```json
{
  "jobId": "a1b2c3",
  "state": "waiting",
  "phase": "awaiting-approval",
  "pollAfterSeconds": 60,
  "interaction": {
    "type": "approval",
    "message": "Choose how this copy may be downloaded.",
    "offerId": "offer-1",
    "confirmation": null,
    "link": { "url": "https://source.example.test/items/abc123", "label": "Open the item page" },
    "nextCheckAt": null,
    "check": { "available": false, "availableAt": null, "remaining": null },
    "actions": [
      { "id": "when-free", "label": "Approve when eligible", "allowsCost": false,
        "cost": { "state": "incurred", "summary": "Waits until nothing is counted." }, "warnings": [] },
      { "id": "allow-cost", "label": "Download now and count it", "allowsCost": true,
        "cost": { "state": "incurred", "summary": "Counts up to 1.2 GB." },
        "warnings": ["Account limits are not checked by this software."],
        "acknowledgement": "I accept that up to 1.2 GB may count against my allowance." }
    ]
  },
  "authorization": { "state": "none" },
  "events": []
}
```

| Field | Notes |
|---|---|
| `interaction.type` | `approval` while a choice is needed; `external-action` while approved and waiting for a condition. |
| `phase` | Suggested: `awaiting-approval`, `awaiting-eligibility`, `held`. An open string, as everywhere. |
| `interaction.offerId` | Names the offer on screen. **Change it** after every approval, whenever an authorization ends, and whenever the item, a cost, a warning or the set of actions changes. |
| `interaction.actions[]` | At most 5. Send an empty list while no choice can be offered, for example at an account limit, and say why in `message`; when choices return, Family Librarian alerts administrators once. `id`, `label` (80 characters) and a boolean `allowsCost` are required. `allowsCost: true` means choosing it permits a download that costs something or whose cost cannot be read; say so in its text. An action never permits more than it shows. |
| `acknowledgement`, `warnings`, `confirmation` | Text the administrator agrees to: at most 500 characters each, at most 5 warnings. **An action with consent text that is too long or unreadable is not offered at all**; an unreadable `confirmation` withdraws the whole offer. Nothing is shortened, because shortened text would hide part of what is being accepted. Send a `confirmation` only when the administrator must confirm a fact: when there is none, and the only choice without `allowsCost` has no `warnings` or `acknowledgement`, Family Librarian's one-press download approves it. Otherwise the choice waits on the copy's card. |
| identifiers | `offerId`, action `id`, `actionId`, event `id`, `type` and `origin` use only letters, digits, `.`, `_`, `:` and `-` (offer and event IDs up to 128 characters, the others 64). Two actions with one `id` withdraw the whole offer. |
| `interaction.link` | Optional page where an external action is carried out. `http` or `https`, with no embedded credentials, **query string or fragment**, and never a download address. For administrators only, and treated as untrusted. A link that breaks a rule is dropped. This is not `actionUrl`, which never reaches a browser, nor the candidate's `inspectionUrl`. **Withheld from browser responses.** Describe what the administrator must do in `message` without adding URLs to the prose. |
| `interaction.check` | Whether to offer "check now": `available`, with optional `availableAt` and `remaining`. |
| `authorization` | `state` is `none`, `active` (approved, not yet handed to a downloader), `submitted`, `uncertain` (you cannot yet say whether the download started) or `ended`. Also `actionId`, `allowsCost`, `approvedAt`, `expiresAt`, and for persistent approvals `profile`, `maxCostBytes` and `hold` (below). **While `active` or `uncertain`, Family Librarian holds other automatic downloads of the same requested format.** A present but unreadable state is read as `uncertain`, so report it carefully; omit the object if you do not use this section. |
| `events[]` | Your append-only record, oldest first: `id`, `at`, `type` (for example `approved`, `invalidated`, `submitted`, `ended`) and optionally `origin`, `actionId`, `allowsCost`, `acknowledged`, `cost` (what was shown), `warnings`, `observedCost` (what that check read) and `message`. Record every check attempt as a `checked` event, including a failed or rate-limited one, and give `observedCost` only when the cost was actually read. Include approvals made in your own interface, so Family Librarian can record them. Keep IDs stable; only the newest 100 are read. No secrets. |

Ending a job for expiry, a block or a refused download is an ordinary `failed`
status with a code of your own. It says nothing against the copy.

A provider that stops waiting for a download to be allowed should pause rather
than end. Keep the job `waiting`, set `phase` to `paused` (or `paused-<reason>`),
report `authorization.state` `ended`, and offer the choices again under a new
`offerId`, labelled so that choosing one reads as resuming. Keep reporting
`paused` until a person resumes or cancels the job, even while no choice can be
offered: a job that leaves the phase and returns to it is announced again. Family
Librarian shows the copy as paused, tells administrators once when the pause
begins, and offers the choices and a cancel. Nothing is counted as a failed attempt.

A `failed` or `cancelled` status that still reports `authorization.state`
`uncertain` contradicts itself, so Family Librarian does not end the job: it keeps
the format held, releases nothing at your end, records no failure and keeps
polling until you report a state that settles it. Report `ended` (or
`submitted`) once you know.

While a job awaits approval, suggest a `pollAfterSeconds` of about 60 so an
approval made in your own interface is noticed promptly.

### Persistent approvals (optional)

An approval with no expiry, which stays until it is used or withdrawn. Declare
both `persistent-approval` and `acquire-withdrawal` (§4). Family Librarian asks
for it only when you declare both **and** the chosen candidate has a
`candidateRevision`, by sending on `POST /acquire`:

```
Family-Librarian-Features: acquire-withdrawal, persistent-approval
```

The choice is made once, when the job is created, and every retry of that
`Idempotency-Key` repeats it, even if your manifest has changed meanwhile.
Decide the job's terms then and report them as `authorization.profile` on every
status: `persistent-approval`, or `finite`. Family Librarian goes by what you
report: a missing `expiresAt` is not persistence, an absent profile reads as
`finite`, and an unrecognised one gets the persistent restrictions below without
the account confirmation.

For a persistent job:

| Field | Notes |
|---|---|
| `actions[].maxCostBytes` | Required on every action with `allowsCost: true`: a positive integer, the most that may be counted. Without it that action is not offered. |
| `authorization.maxCostBytes` | The ceiling of the approval given. |
| `authorization.hold` | Why an `active` approval cannot proceed: `code`, a boolean `automatic`, and optionally `message` and `since`. `automatic: false`, and a hold that cannot be read, ask an administrator for attention. |
| `actions[].acknowledges` | The `code` of the current non-automatic hold. Such an action confirms one fact for the approval already given: `allowsCost: false`, with an `acknowledgement`. Apply it without changing the approval's action, ceiling or time. |

While an approval is `active`, `uncertain` or `submitted`, Family Librarian
offers no action except such a confirmation, so nothing replaces the terms
already agreed. Rejecting or withdrawing is still cancel (§8b).

A cost reading (`observedCost`) is `state` plus optionally `summary`, `bytes`,
`countedFraction` (0 to 1) and `observedAt`. A fraction outside that range, or
evidence that contradicts itself, reads as `unknown`.

### Approve

```
POST /acquire/{jobId}/interaction/approve
```

```json
{ "offerId": "offer-1", "actionId": "when-free", "confirmed": true, "acknowledged": false }
```

Answer `200` with the job's current status. The same route changes a job
already waiting for a condition: offer the new action under the new `offerId`.

| Status | `code` | When |
|---|---|---|
| `400` | `CONFIRMATION_REQUIRED` | `confirmed` is not `true`. |
| `400` | `ACKNOWLEDGEMENT_REQUIRED` | The action has an `acknowledgement` and `acknowledged` is not `true`. |
| `404` | | Unknown job. |
| `409` | `OFFER_CHANGED` | `offerId` is not the current one, or a different action is sent for an offer already used. |
| `409` | `ACTION_NOT_ALLOWED` | The action is not permitted. |
| `409` | `APPROVAL_LIMIT_REACHED` | Another approval is already pending. Say in `message` what is waiting. |
| `409` | `NOT_WAITING` | The job is not waiting for anything. |

**Replay is mandatory.** An approval is identified by job, `offerId` and
`actionId`. Repeating one you accepted returns the job's current status. It
must never start a new approval window, take another pending slot or submit a
second download, even after that approval has expired or been withdrawn.

### Check now

```
POST /acquire/{jobId}/interaction/check
```

No body. Answer `200` with the job's status after checking, `429` with
`Retry-After` when you will not check yet, or `409 NOT_WAITING`. Apply your own
limits, and join a check already running rather than starting another.

### How Family Librarian reads the answer

A `4xx` other than `408` means **not applied**. A timeout, a connection
failure, `408`, any `5xx` or an unreadable success body leaves the outcome
**unknown**: Family Librarian assumes the approval may have been applied until
a later status says otherwise. Only an administrator's own action calls either
route; no background task, assistant or message reply does.

Cancel (§8b) is how an approval is rejected or withdrawn. Cancelling before the
download is handed over must download nothing.

---

## 8d. Account information (optional)

Declare the `account-readiness` feature to serve `GET /accounts` (Bearer
authenticated, no body). Family Librarian calls it only on an enabled provider
that declares the feature, only when an administrator looks, and holds the
answer in memory for at most 60 seconds. Nothing is stored. Answer from your own
cache or database: the request must not cause a read of any upstream service.

Family Librarian uses this response for display. A provider can use local
account evidence for its own capacity checks and report the resulting decision
in job status (§8c), where Family Librarian reads approvals and holds.

```json
{
  "total": 1,
  "accounts": [{
    "accountId": "acct-3f9c",
    "label": "Example source account",
    "sources": ["Example indexer"],
    "observation": { "state": "current", "observedAt": "2026-12-04T15:02:11Z",
                     "staleAfterSeconds": 3600, "provenance": "example-account-service" },
    "facts": { "freeDownloadAllowances": 9,
               "obligations": { "openCount": 2, "limit": 20, "observedAt": "2026-12-04T14:40:00Z" },
               "session": "valid", "warnings": [] },
    "capacity": { "pendingApprovals": 1, "pendingApprovalLimit": 5, "uncertainSubmissions": 0,
                  "observedAt": "2026-12-04T15:05:00Z" }
  }]
}
```

| Field | Rule |
|---|---|
| `total` | Required: how many accounts you have. If it is more than you send, the rest are disclosed as not shown. |
| `accountId` | Required, opaque and stable. An entry without one is not shown. |
| `label`, `sources` | Plain names: label up to 80 characters, up to 5 sources. Send `sourceCount` when the list is shortened. |
| `observation.state` | `current`, `stale`, `unavailable` or `not-configured`. Anything else reads as `unavailable`. `facts` are read only for `current` and `stale`. |
| `observation.observedAt` | Your last **successful** read of the facts. A failed attempt never moves it. |
| `observation` (optional) | `lastAttemptAt`, `nextRefreshAt`, `lastErrorCode`, `staleAfterSeconds`, `provenance`. Family Librarian applies no freshness cut-off of its own. |
| `facts` (all optional) | `uploadedBytes`, `downloadedBytes`, `bonusPoints`, `freeDownloadAllowances`, `obligations.openCount`/`limit` (non-negative integers); `ratio` (number, or null with `ratioUnbounded: true`); `connectable` (`yes`/`no`/`unknown`); `session` (`valid`/`invalid`/`unknown`); `warnings` (up to 5 `{code, message}`, with `warningCount` when there are more). |
| `capacity` | Your own local counts, with the time you counted them. Useful even when no account service is configured. |

**How old the obligations are: `facts.obligations.observedAt`** (optional, UTC).
It is when `openCount` and `limit` were true, and it dates nothing else: not the
other facts and not `observation`. It is often older than your last read.

- Send it only when you can establish it for a complete count and limit. Omit it
  when it is unknown, incomplete or in the future. Never substitute the time you
  read your cache.
- Reading the same data again must not move it. Keep the last complete values
  with their original time when a read fails or returns an older or incomplete
  summary. The provider can report the reason in `facts.warnings`.

Family Librarian shows the age and exact time beside the count and limit, and
**Observation time unknown** when it is absent, unreadable or more than five
minutes ahead of the viewer's clock. `observation.observedAt` never stands in
for the count's timestamp. Family Librarian displays the provider's warning
when one is available.

A missing or invalid value is shown as unknown, never zero. Other keys are
ignored. Never send usernames, credentials or addresses, except `homeAddress` as
described below; text containing `://`, `@` or `www.` is withheld.

**VIP standing: `facts.vip`** (optional). `{ "active": true, "until": "2027-01-31T00:00:00Z" }`:
`active` is a boolean judged when you answer, and `until` may be omitted. Omit the
whole object when you do not know. Family Librarian shows it with the other
account facts and decides nothing from it. Report what a release costs this
account in its `cost`, whatever its VIP standing.

**The home connection: `facts.homeAddress`** (optional). One public IPv4 or IPv6
address in its usual form, for the account's own connection to the source when it
goes out over the home internet connection. Omit it for a proxied or VPN
connection and whenever you cannot tell. Family Librarian shows it only in its
browser link settings and uses it only when an administrator has turned on
**Trust my home connection automatically**: a browser reaching Family Librarian
from that address may then open restricted source links. A private, shared or
malformed address is ignored. It is read like other facts, only for a `current`
or `stale` observation.

**Beside an approval: `accountId` on the job status.** A job status (§8, §8c,
including the answers to approve and check) may carry an
optional top-level `accountId` naming the `GET /accounts` row the job belongs
to:

```json
{ "jobId": "job-91", "state": "waiting", "accountId": "acct-3f9c" }
```

It is opaque and **case-sensitive**: 1 to 128 ASCII letters, digits, `.`, `_`,
`:` or `-`, the same rule as the row's own `accountId`. Anything else reads as
absent. Send it on **every** status while it applies: Family Librarian keeps
only what the latest accepted status said, so a status without it withdraws it.

A waiting copy shows an account's facts only when exactly one row of the same
provider registration's answer has that id. A shortened list is enough if it
holds the row. A missing or repeated id shows nothing. The id belongs to the
provider instance that created the job, so declare `instanceId` in your
manifest (§4); without it, or after it changes, nothing is shown for the job.
Source names and `sourceSummary` are display text and never select an account.
A provider that sends no `accountId` works as before, with no account facts
beside its approvals.

---

## 9. Timeouts and size limits, at a glance

| What | Limit |
|---|---|
| JSON control-plane calls (manifest, health, acquire-POST, job-status GET, `GET .../outputs` listing, accounts, approve, check, cancel, delete) | 20 seconds total, connect through full response body |
| Interactive `POST /search` | No independent wall-clock timeout. It runs until the browser/API caller cancels or the provider responds, so a slow valid search is not presented as an empty result. Scheduled background searches have a separate two-minute worker budget and record expiry as a provider failure. |
| Manifest/search/job-status/outputs-listing JSON response body | 10 MB |
| `GET .../outputs/{outputId}` (the actual binary file/descriptor bytes) | **Not** subject to the 20-second total-call timeout above — a multi-gigabyte audiobook cannot complete in 20 seconds. Connect and response-header timeouts still apply (20 seconds to start responding); once streaming begins, only an inactivity timeout applies (no data for an extended period is treated as a stalled transfer), not a wall-clock cap on the whole transfer. No overall size cap in the HTTP client itself (downstream validation/quarantine steps apply their own limits). |
| Acquire job, end to end | No fixed budget — bounded only by your own declared/implied retention. Design for jobs that may run minutes to hours. |
| Poll cadence | Driven by your `Retry-After`/`pollAfterSeconds` hint, within Family Librarian's own sane floor/ceiling |
| Idempotency-Key retention | Remember a key at least as long as you retain the job/outputs it produced |

---

## 10. Error handling summary

Superseded by §8's structured-error and HTTP-status-alignment content — that
is the authoritative behavior now. In short: synchronous failures should use
the HTTP status table in §8 plus a `code`-bearing `problem+json` body where
practical; asynchronous job failures use the `error` object in the job
status response. Unknown `code` values, unknown `phase` strings, and unknown
JSON fields anywhere in this protocol must always be tolerated, never treated
as a parse failure.

---

## 11. Extensions and additive-compatibility rules

Provider-specific data that doesn't fit anywhere above goes in a namespaced
`extensions` object — available on search candidates, the manifest, and job
status — rather than as a new top-level field or an unstructured shared
`metadata` dumping ground:

```json
{
  "extensions": {
    "com.example.source": { "collection": "example", "originalPath": "..." },
    "org.example.indexer": { "categoryIds": [7020] }
  }
}
```

Use a reverse-DNS-ish namespace as convention, not an enforced format.

**The hard rule:** unknown namespaces, unknown fields, unknown enum/role/
scheme/phase values, and unknown extension content must always be tolerated
— round-tripped or safely ignored, never a parse failure — by both sides.
And `extensions` content must **never** be used by Family Librarian to
influence a matching or trust decision. It is inert diagnostic/provider data,
not a signal the core protocol depends on. If something in `extensions`
turns out to be broadly useful across provider types, it can graduate to a
standardized field in a future additive revision without anyone's existing
integration breaking.

This additive-compatibility principle applies throughout the whole document:
unknown JSON fields, missing optional fields, unknown capability/phase/role/
scheme/output-role/health-component values must always be tolerated. Only a
genuinely incompatible wire-semantics change should ever require another
major protocol version bump.

---

## 12. What's intentionally not covered here

Deferred, not because they're unimportant forever, but because nothing in
any currently deployed provider actually requires them yet, and building them speculatively
risks guessing wrong:

- **A public `/metrics` endpoint or a protocol-specific distributed-tracing
  scheme.** Conventional operational instrumentation (Prometheus/
  OpenTelemetry-shaped) is fine to run on your own side, but is not part of
  this wire contract, and Family Librarian does not need to receive it. In
  particular, a metadata-index provider's own internal search/import stage
  timing (useful for e.g. an eventual SQLite-vs-PostgreSQL decision) is
  entirely that provider's own implementation concern.
- **Batch search or batch acquisition.**
- **HTTP Range/resumable transfer** for large file outputs.
- **Full collection-member enumeration** (a provider *may* still describe
  that a release is a collection via `release.isCollection`/`partCount` —
  just not required to list every member's own title/author).
- **A provider-configuration-schema or administrative-actions API.** Provider
  settings are owned by the provider, which is their only source of truth.
  Expose your own `managementUrl`/`documentationUrl` (§4) for your admin
  surface; Family Librarian links to it and neither stores nor renders your
  settings.
- **Provider concurrency-limit negotiation.**

Each of these has a reachable path in later via the `extensions` namespace
or an additive field if real usage ever justifies it — nothing here forecloses
them, they're just not required now.

---

# Appendix A: Protocol version 1 (legacy)

Frozen, reference-only. This is the contract actually implemented by
`samples/FamilyLibrarian.SampleProvider` and `ExternalProviderClient` as of
this writing; it will be retired once both are upgraded to protocol version
2 above.

## A.1 `GET /manifest`

Response:

```json
{
  "protocolVersion": "1",
  "id": "your-provider-id",
  "name": "Your Provider Name",
  "version": "1.0.0",
  "capabilities": ["ebook", "search", "acquire"]
}
```

| Field | Required | Notes |
|---|---|---|
| `protocolVersion` | no | Defaults to `"1"` if omitted. Not enforced — a mismatched value is stored and displayed to the admin but does not block calls. |
| `id`, `name`, `version` | no | Default to empty string if omitted. Purely informational. |
| `capabilities` | no | Free-form strings, purely informational — not used to gate which endpoints are called. |

## A.2 `GET /health`

Any `2xx` means healthy; anything else (or a connection failure) means
unhealthy. No required body.

## A.3 `POST /search`

Request:

```json
{
  "requestId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "mediaType": "ebook",
  "work": {
    "title": "Example Book",
    "authors": ["Example Author"],
    "identifiers": { "isbn13": "9780000000000" }
  }
}
```

Response:

```json
{
  "candidates": [
    {
      "providerReference": "abc123",
      "title": "Example Book",
      "author": "Example Author",
      "format": "epub",
      "sizeBytes": 123456789,
      "metadata": {}
    }
  ]
}
```

| Field | Required | Notes |
|---|---|---|
| `providerReference` | **yes** | A candidate missing this is silently dropped. Opaque, stable, resolvable again in `/acquire`. |
| `title` | no (defaults to `""`) | Used directly in match verification. |
| `author` | no | Same. |
| `format`, `sizeBytes` | no | Informational only. |
| `metadata` | no | Opaque JSON, round-tripped as a string; not interpreted. |

No matches → `{ "candidates": [] }` with `200 OK`. Ambiguity → return all
plausible candidates rather than guessing one.

## A.4 `POST /acquire`

Request:

```json
{
  "requestId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "candidateReference": "abc123",
  "mediaType": "ebook"
}
```

`candidateReference` is exactly the string returned from `/search`.

Response: any `2xx` status containing a `jobId`:

```json
{ "jobId": "a1b2c3", "status": "InProgress" }
```

`202 Accepted` is the convention. An unrecognized `candidateReference`
returns `404`.

### Polling: `GET /acquire/{jobId}`

```json
{ "jobId": "a1b2c3", "status": "InProgress" }
```

`status` is one of `InProgress`, `Completed`, or `Failed`
(case-insensitive). On `Failed`, an optional `failureReason` string is
surfaced as the error message:

```json
{ "jobId": "a1b2c3", "status": "Failed", "failureReason": "Upstream source is down." }
```

Family Librarian polls every **2 seconds**, for up to **90 seconds total**
from the initial `/acquire` call. If the job hasn't reached `Completed`
(or `Failed`) within that budget, Family Librarian gives up, best-effort
sends `DELETE /acquire/{jobId}`, and reports a timeout.

### `GET /acquire/{jobId}/artifact`

Called once `status` is `Completed`. Response: the file as a binary stream,
`200 OK`, with `Content-Type` set to the real MIME type and
`Content-Disposition: attachment; filename="..."` set to the filename
Family Librarian will use downstream (omitting it falls back to
`{candidateReference}.bin`, which is unlikely to pass content-type
validation). The file must be genuinely valid for its declared format —
validation inspects actual bytes, not just headers/extension.

### `DELETE /acquire/{jobId}`

Best-effort cancellation. Respond `204 No Content` regardless of whether the
underlying work actually stopped. Never used to fetch a partial file.

## A.5 Timeouts and size limits

| What | Limit |
|---|---|
| Any single HTTP call | 20 seconds |
| Manifest/search/job-status JSON response body | 10 MB |
| Acquire job, end to end | 90 seconds total budget |
| Poll interval while `InProgress` | 2 seconds |
| Artifact download | No size cap in the HTTP client itself |

## A.6 Error handling summary

| Situation | What to return | What happens |
|---|---|---|
| No search matches | `200` + `{ "candidates": [] }` | Shows no external option for that provider. |
| Unknown `candidateReference` on acquire | `404` | Hard failure; no job created. |
| Acquire job fails after being accepted | `status: "Failed"` (+ optional `failureReason`) | Surfaces `failureReason`; no artifact fetched. |
| Any other unexpected failure | Any non-`2xx` | Hard failure; status code not otherwise distinguished. |
| Malformed/missing required JSON field | — | Also a hard failure. |

## A.7 What v1 intentionally didn't cover

- Automated discovery/catalog install (`manifestUrl`-based one-click
  install) — prototyped, then removed. Providers are deployed by the
  administrator and registered by base URL; there is no provider catalog.
- Capability-based call gating and protocol-version negotiation — both
  fields existed on the manifest but were informational only. (Resolved in
  protocol version 2, above.)
