# Family Librarian — Product & Architecture Specification

**Status:** Draft v0.1  
**Date:** 2026-08-08  
**Purpose:** Define the product, scope, architecture, and deployment model for a self-hosted family book request, tracking, acquisition-orchestration, security, and delivery platform.

---

## 1. Problem Statement

The current manual workflow is:

1. Family emails a list of books they want.
2. The administrator searches to identify the exact intended books because requests are often ambiguous or incomplete.
3. The administrator sources the requested Kindle ebook(s).
4. While sourcing, the administrator looks for:
   - related books in the same series;
   - other books by the same author that may be of interest.
5. The ebook is copied into Calibre.
6. Metadata is updated in Calibre, including description, author, and other details.
7. The ebook is transferred to Kindle using Calibre.

The proposed system should replace as much of this workflow as practical while improving book discovery, series tracking, user notifications, security, audiobook support, and delivery.

---

## 2. Product Vision

Create a self-hosted, open-source, multi-user web application that allows family members to:

- sign in;
- search for books accurately;
- request ebooks, audiobooks, or both;
- see the status of their requests;
- receive recommendations related to series and authors;
- receive batched notifications when requested media is ready;
- receive or transfer approved media to supported reading/listening targets.

The system should also help solve a broader problem: remembering what users are reading, where they are in a series, which authors they follow, and when new books become available.

---

## 3. Core Product Principles

### 3.1 Open-source core

The core application must be usable without proprietary infrastructure.

A minimal installation should support:

- local user accounts;
- public metadata providers;
- manual acquisition;
- local malware scanning;
- email notifications;
- manual or generic delivery.

Optional providers may add Authentik, commercial malware scanning, push notifications, automated acquisition, audiobook servers, and e-reader integrations.

### 3.2 Standards over vendor lock-in

Where possible, integrations should use standard protocols.

Examples:

- OIDC/OAuth 2.0 for authentication;
- REST/HTTP for acquisition providers;
- provider interfaces for metadata, security, notifications, and delivery.

### 3.3 Core owns workflow; integrations provide capabilities

The application should own:

- users;
- book/work identity;
- authors;
- series;
- editions;
- requests;
- history;
- approval;
- security state;
- delivery state;
- recommendations/following.

Family Librarian is not a permanent ebook or audiobook store. It may hold media
only in short-lived quarantine, processing, and outbound-staging areas while it
checks and publishes an artifact. The enabled external library destination is
the permanent media store after verified import. Family Librarian retains the
request/history, bibliographic metadata, checksum, security/approval evidence,
and opaque destination reference needed to prove what happened, not a second
media copy.

External tools should remain replaceable. CWA and Audiobookshelf are the initial
destinations, not core assumptions: a future destination may support either or
both media types without adding vendor-specific fields to Work, Request, or
asset-provenance records.

### 3.4 Manual workflow remains valid

Automated acquisition is not required for the first useful release.

A manual provider should allow the administrator to upload a file into the same pipeline used later by automated acquisition.

---

## 4. Primary Users

### Regular User

Can:

- sign in;
- search books;
- request ebook, audiobook, or both;
- view active request status;
- view completed/history items;
- follow authors and series;
- accept or decline recommendations;
- manage notification preferences;
- manage permitted delivery targets.

### Administrator

Can additionally:

- view all requests;
- correct metadata;
- resolve ambiguous book matches;
- upload manually acquired assets;
- review acquisition candidates;
- review security results;
- approve/reject assets;
- configure providers and integrations;
- manage users/roles;
- inspect failed jobs;
- manage system settings.

---

## 5. Functional Scope

### 5.1 V1 Required Features

#### Authentication

- Local authentication must work out of the box.
- Generic OIDC support is optional and follows the proven local request loop;
  it must not block local development, self-hosting, or ordinary tests.
- Authentik should be a documented and opt-in tested OIDC configuration.
- Roles:
  - User
  - Admin

#### Book Search and Identification

- Search by title, author, ISBN, and loose user-entered text.
- Query one or more external metadata providers.
- Normalize results into the application's internal model.
- Present one unified search surface: users must not have to choose between a
  search of the family's catalogue and a search for a new title.
- Before rendering a result, match its canonical Work and editions against the
  local catalogue and active request/acquisition records. Each result must
  distinguish Ebook and Audiobook availability independently, including owned,
  requested, waiting, acquiring/processing, and deliverable states.
- Display:
  - cover;
  - title;
  - author;
  - description;
  - publication date;
  - series;
  - series position;
  - clear Ebook and Audiobook indicators;
  - the appropriate simple action for each format: for example, **Get Ebook**,
    **Get Audiobook**, **Read**, **Listen**, or **Send to device**.
- Preserve work identity separately from the edition title matched by a provider.
- Explain source-supported version differences (novel, study guide or criticism,
  graphic adaptation, retelling, shortened version, collection); unknown version
  and language remain explicit. Contributor lists do not imply author roles.
- Never hide a novel behind a collection or adaptation with the same short title.
  Compatible grouped editions remain available for comparison.
- Loading more results carries prior raw candidates into server-side grouping and
  ranking. Search continuations are bound to the requesting user and query.
- Identified related versions default to an explicit edition request for librarian
  review; they do not borrow general-title availability badges.
- Allow admin correction when provider data is wrong or ambiguous.

The family catalogue is a catalogue of Works, not separate search-result rows
for each edition or media type. A Work may have an owned Ebook while its
Audiobook is still being acquired. Ownership is distinct from delivery: an owned
asset might not yet be imported into the user's configured library or device.

#### Requests

Users can request:

- Ebook
- Audiobook
- Both

Users can view active requests and status.

Completed items should not be deleted; they should move to History.

A request records a user's intent to obtain one Work in one format. It does not
by itself imply manual administrator approval: policy may fulfill an already
owned or automatically acquirable format immediately. The user-facing UI should
not expose provider selection, indexer search, or release selection unless an
administrator is resolving an exception.

#### Series Intelligence

When a user requests a book in a series:

- show series name and position;
- identify previous/next books where known;
- warn when the requested title appears to be in the middle of a series;
- offer related series books;
- allow following a series.

#### Author Tracking

- Associate books with authors.
- Allow a user to follow an author.
- Store enough information to support future new-release monitoring.

#### Manual Acquisition

- Admin can attach/upload an acquired ebook or audiobook to a request.
- The upload is bound to the request's `Ebook` or `Audiobook` format; arbitrary
  files and cross-media uploads are rejected.
- An extension and declared MIME allowlist are only early filters. Content-type
  inspection and a media-specific validator must confirm that an ebook is an
  approved ebook format and an audiobook is an approved audiobook format before
  it can be published.
- The file enters quarantine, never a permanent Family Librarian library.

#### Linked Ebook Libraries

- A configured **Calibre-Web** instance is an optional linked ebook-library
  source. Its existing library is queried as part of the normal Ebook request
  flow; it is never bulk-imported into Family Librarian.
- A linked-library match means the ebook is available to stage for the request;
  it is not a trusted Family Librarian asset until the selected file completes
  the same quarantine, validation, malware-scanning, and approval pipeline as a
  manual upload.
- **Calibre-Web Automated (CWA)** is the first opt-in automated ebook-library
  destination and permanent ebook store. After approval, Family Librarian copies
  the staged artifact into a completed outbound staging file and atomically hands
  it to CWA's configured ingest directory. It verifies the imported book through
  the library's normal catalog surface before reporting it ready, then removes
  its staging/outbound copies according to retention policy.
- Plain Calibre-Web is initially a linked-library source and user-facing reading
  surface, not an assumed automated write API. Directly writing its database or
  automating its browser upload form is out of scope.
- A library destination is separate from an optional Family Librarian-managed,
  user-specific delivery target. CWA/Calibre-Web may make a book browsable,
  readable, downloadable, or independently sendable to an e-reader through its
  own features; Family Librarian does not duplicate that capability by retaining
  a permanent file.

#### Security Gate

Every acquired asset must pass:

- checksum generation;
- file type detection;
- format validation;
- malware scanning;
- approval policy.

No acquired file may enter a trusted delivery target before passing the security gate.
When malware is confirmed, the staged bytes are destroyed immediately and only
the security/audit evidence remains. A failed format check is retained in the
administrator security queue until it is explicitly deleted, so a bad artifact
can be reviewed without treating it as trusted content.
If a required malware scanner is unavailable or unhealthy, Family Librarian must
fail closed: it must not accept uploads, start provider downloads, or stage a
linked-library file. Existing user requests remain recorded and move to a
scanner-waiting state for backfill once scanner health is restored. Catalog
search remains available. The current pilot implementation also prevents
creation of a request for a format whose required scanner or destination has
not passed its readiness check; it explains that safe failure in the request
UI rather than creating work that cannot yet be fulfilled.

#### Audiobook Delivery

- Audiobookshelf is the first supported audiobook-library destination and
  permanent audiobook store.
- It must be implemented behind a generic library/delivery interface. Future
  destinations may support ebook, audiobook, or both.
- Audiobookshelf is not the authority for Family Librarian's request or
  bibliographic history. A verified destination reference establishes that the
  particular artifact was published there; the library supplies listening.

#### Ebook Delivery

V1 may support:

- authenticated download;
- manual transfer;
- optional Send-to-Kindle-style provider if practical.

Browser/PWA device delivery should be prototyped separately before becoming a hard dependency.

#### Notifications

- Authenticated in-app notifications for ready/failure and administrator
  attention are the initial implementation.
- An optional SMTP outbound provider may send selected request-status messages
  once configured. Invitation email, user/event routing preferences, retries,
  and batching are opt-in post-pilot work unless a deployment explicitly makes
  email a pilot requirement.
- Pluggable notification providers.
- Support future actionable push notifications.

---

## 6. Stretch Goals

- Automated acquisition providers.
- Multiple acquisition providers with priority/policy.
- Future publication queue.
- New release monitoring for followed authors/series.
- Recommendation ranking using local AI.
- PWA/browser-based USB/filesystem e-reader transfer.
- Desktop device agent fallback.
- Kobo, PocketBook, generic EPUB device support.
- Alternative ebook, audiobook, or combined media-library servers.
- Pushover, ntfy, web push, Home Assistant, Discord, or other notification providers.
- Multiple malware engines and policy-based aggregate verdicts.
- Device-aware format conversion.
- User reading progress and "next in series" recommendations.

---

## 7. Recommended Technology Stack

### Core

- .NET 10 / C# 14 / ASP.NET Core
- Hosted Blazor WebAssembly with MudBlazor
- Entity Framework Core
- PostgreSQL

### Deployment

- Docker / Docker Compose
- Reverse proxy compatible
- HTTPS required for any external deployment and browser APIs

### Optional Supporting Services

- ClamAV
- Provider-managed VPN/private-egress gateway, where a source requires it
- Audiobookshelf
- Calibre-Web or Calibre-Web Automated (CWA)
- Authentik
- ntfy
- SMTP provider
- LiteLLM/local LLM endpoint
- acquisition provider containers

---

## 8. Application Architecture

Start as a modular monolith.

Suggested solution structure:

```text
FamilyLibrarian.sln

src/
  FamilyLibrarian.Web
  FamilyLibrarian.Web.Client
  FamilyLibrarian.Contracts
  FamilyLibrarian.Application
  FamilyLibrarian.Domain
  FamilyLibrarian.Infrastructure

tests/
  FamilyLibrarian.Domain.Tests
  FamilyLibrarian.Application.Tests
  FamilyLibrarian.IntegrationTests
```

The default runtime deployment contains only:

```text
family-librarian
postgres
```

Add services only when their planned slice requires them:

```text
family-librarian-worker
clamav
audiobookshelf
cwa
ntfy
acquisition-provider-* (separate provider deployments own any VPN gateway)
```

---

## 9. High-Level Architecture

```text
                  Optional Identity Provider
             Generic OIDC / Authentik target
                            |
                            v
                  +------------------+
                  |    Family Librarian    |
                  | Blazor + API     |
                  +---------+--------+
                            |
                  +---------+----------+
                            |
                            v
                       PostgreSQL
```

Future slices may add a worker and optional metadata, acquisition, security, and
delivery providers behind the same application boundary.

---

## 10. Authentication Architecture

Authentication must not require Authentik.

Production modes are deliberately limited to:

```text
Local
Local + OIDC
```

Local Identity remains enabled in both modes as the first-start and recovery
path. Do not offer a deployable OIDC-only mode until a separately designed,
tested recovery mechanism proves that an IdP outage or bad registration cannot
permanently lock out the household administrator. A test-authentication scheme
may exist only in the test host/development composition; it must not be enabled
through ordinary deployment configuration or exposed by a production image.

OIDC is provider-agnostic and should be generic enough for:

- Authentik
- Keycloak
- Entra ID
- Okta
- other standards-compliant providers

Authentik is a recommended and tested target, not a dependency or source of
bespoke domain behavior. Use the standard ASP.NET Core confidential OIDC code
flow with PKCE, backed by the host's cookie session. The WebAssembly client does
not receive an OIDC client secret or perform authorization decisions.

Application authorization and role names remain internal. Map validated claims
from the configured issuer to Family Librarian roles using an explicit
allowlist; do not create Authentik-specific roles or grant administrative access
merely because a provider emitted an unreviewed claim.

A successful OIDC sign-in from an identity the household has never seen before
activates its account immediately -- there is no secondary administrator
approval step for OIDC-originated accounts. The identity provider's own
application/group assignment is the access-control decision (only identities it
lets reach this application's OIDC client can obtain a token at all); a second
gate inside Family Librarian would be redundant friction inconsistent with how
self-hosted OIDC integrations are normally expected to behave. The Admin-role
allowlist above still applies on every sign-in, so an account activating does
not by itself grant Admin. (Local, invite-based account creation is unrelated
and keeps its own pending-approval workflow.)

External claims/groups may map to:

```text
User
Admin
```

Local administrator bootstrap must be available for first startup.

### OIDC environment and operational contract

Each development, staging, and production deployment should use a distinct OIDC
client registration, client ID/secret, and redirect/sign-out callback URI. They
may share one Authentik (or other) server, but must not share a registration:
separate registrations prevent a development callback or secret rotation from
changing production behavior.

The configured issuer/authority must be the canonical issuer reachable by both
the browser and the Family Librarian host/container. The browser needs the
public application callback URI; the host/container must also be able to fetch
OIDC discovery, token, and signing-key/JWKS endpoints. Split-horizon DNS or a
reverse proxy is acceptable only when both views resolve the same issuer safely.

Client secrets are deployment secrets. Keep them in an environment-specific
secret store or development user-secret/.env mechanism, never in source,
checked-in appsettings, browser configuration, logs, audit events, or API
responses. Configure redirect and sign-out callback paths in the OIDC client
registration as well as the application.

Developers do not need a personal Authentik deployment: local Identity is enough
for ordinary development. An OIDC contributor may use a shared development
client, a disposable IdP, or the isolated OIDC test environment. The normal unit,
application, and web/API test suite must inject controlled user/admin identities
and must not require Authentik, a network IdP, or OIDC credentials. A separate,
opt-in integration test may use a disposable standards-compliant provider
(Authentik in Docker is an acceptable target) to exercise discovery, redirect,
callback, external-login linking, and claim mapping.

---

## 11. Metadata Strategy

The application should not depend on one external catalog.

Potential metadata providers:

- Google Books
- Open Library
- Hardcover

The system should expose an internal provider abstraction such as:

```csharp
IBookMetadataProvider
```

The application database becomes authoritative after normalization.

Avoid using external provider IDs as the sole identity of a Work.

---

## 12. Acquisition Architecture

Acquisition is separate from the main Family Librarian application.

The acquisition engine may:

- be a separate project/repository;
- expose a REST API;
- host multiple providers;
- use providers implemented in any language;
- run providers in separate Docker containers.

Example provider categories:

- Manual upload
- Local folder
- Library availability
- Public domain
- Commercial provider
- custom external provider

Provider capabilities should declare whether the provider supports:

- ebook;
- audiobook;
- search;
- availability lookup;
- automated acquisition;
- account/API credentials.

The core application should not grant acquisition providers database access.

Future external sourcing integrations should be managed as configured, versioned
acquisition providers. Administrators can manage approved installed providers and
their server-side configuration, while search and acquisition preserve provenance
and still pass through the normal authorization, audit, and file-safety workflow.
This deliberately leaves room for future sources without making arbitrary plugins
or automated acquisition part of V1.

---

### 12.1 Linked ebook-library integration

Family Librarian separates a linked library's three roles:

```text
Library catalog/source     find an existing ebook
Library destination        publish an approved ebook to a library
Reader delivery            make an ebook available on a user's Kindle/device
```

The first supported catalog/source is Calibre-Web. Its server-side configured
OPDS/download surface is used with a least-privilege account; provider
credentials and library download URLs are never returned to the browser. A
canonical Work/Edition is matched using retained identifiers and ISBN first,
with title/author matching retained as an ambiguity-aware fallback. A match is
displayed as available in the linked library, not as an already-trusted local
asset.

The first automated ebook-library destination is CWA's ingest directory. The
destination contract receives an approved staged artifact. Family Librarian
copies it outside the watched directory and atomically moves/renames the completed
copy into the configured CWA ingest directory. It then verifies the expected
book and format are visible before the request becomes ready, records the
external library reference, and removes local media copies after the configured
short retention period. A retry must not create an unreviewed duplicate.

CWA's optional post-ingest conversion, metadata rewriting, EPUB fixing, and
automatic e-reader send features are disabled for the initial integration.
They can be supported only when their completed output and status can be
verified under the Family Librarian security and notification workflow. CWA's
managed Calibre library, rather than its transient ingest folder, is the
permanent ebook store and must be backed up accordingly.

Plain Calibre-Web remains supported as a source and reading frontend. It is not
treated as an automated destination until it exposes a supported, versioned
write mechanism. Family Librarian never writes `metadata.db` directly and never
depends on browser-form automation.

Calibre-Web/CWA user accounts and permissions remain their own authorization
boundary. A Family Librarian ready notification may contain a deep link only
after the user can independently authenticate to the linked library; it must not
leak a service account's credentials or grant access through a shared URL.

#### 12.1.1 CWA connectivity is independent of ingest transport

CWA integration has two independent concerns that must never collapse into one:

```text
CWA catalog/query connection    one HTTP(S)/OPDS endpoint + account, used for
                                 ownership lookup, post-ingest correlation, and
                                 (once implemented) canonical artifact retrieval

CWA ingest transport            how a newly acquired, approved file is handed to
                                 CWA's watched ingest folder: local/shared
                                 filesystem, or SFTP to a remote host
```

Whether CWA runs on the same host as Family Librarian (a shared filesystem is
available) or on separate hardware (a NAS, a remote server) only changes which
ingest transport is configured. It never changes how Family Librarian talks to
CWA's catalog: every ownership check, every post-ingest verification, and every
future artifact retrieval goes over the same OPDS/HTTP connection in both
topologies. A shared filesystem is at most an optimization for the ingest
handoff itself, never a substitute for the catalog connection, and SFTP
directory contents are never read as evidence of what CWA owns.

```text
Local CWA                                Remote CWA
  FL --shared filesystem--> ingest          FL --SFTP--> ingest
  FL --HTTP(S)/OPDS-------> catalog         FL --HTTP(S)/OPDS-------> catalog
```

This is already how the implementation is built: `CwaSettings` holds one
`OpdsBaseUrl`/OPDS credential pair alongside an independently selectable
`TransportMode` (`Local` or `Sftp`), `ICwaCatalogClient` performs only OPDS
reads, and `ICwaIngestTransport`/`ICwaIngestTransportFactory` perform only the
file handoff. Neither depends on the other. This document is being updated to
make that separation an explicit, documented requirement rather than an
implicit consequence of how the settings happened to be modeled.

**Resolved implementation gap (2026-08-28):** CWA cannot be enabled unless its
OPDS URL and credentials are configured and the currently saved configuration
has passed the persisted connection test. Any settings or credential change
invalidates that pass. An ingest-only CWA deployment is therefore rejected as a
misconfiguration rather than silently reporting every ownership/verification
lookup as not found.

After handoff, a Trusted artifact whose canonical catalog lookup misses may be
confirmed by downloading its offered format over OPDS and comparing its byte count
and SHA-256. This supports approved byline variants without weakening ownership
matching. The bounded verification stream is discarded and is not exposed as an
artifact-retrieval or model-input API.

**Known gap:** there is currently no general API to retrieve an existing artifact's
bytes back out of CWA. `ICwaCatalogClient.FindBookIdAsync` resolves only a book ID
for ownership display; the exact-file verification fallback does not return content
to callers. This blocks every flow that
needs to act on an already-owned book — direct-device transfer, browser
download, or Send-to-Kindle from an existing copy — for both local and remote
CWA. Local CWA read access to the Calibre library's files could serve as an
optimization once this exists, but the primary mechanism should be an
OPDS/HTTP download so remote CWA works identically without SFTP. See
§15 (Delivery Architecture) and `docs/03-provider-api-contracts.md` §4
("Linked ebook-library providers") for the proposed contract shape.

### 12.2 Private acquisition egress

Family Librarian **SHALL NOT** depend on a specific commercial VPN provider.
Private acquisition networking is optional and configured by each provider's
deployment through a generic VPN/private-egress gateway. The application must
not contain provider-specific logic for Proton VPN, Mullvad, PIA, NordVPN,
Surfshark, IVPN, or any other commercial VPN service.

The host and each external provider have separate network paths:

```text
Family Librarian --> provider's API over LAN / normal network
Provider        --> its own VPN/private-egress gateway --> Internet
Family Librarian --> metadata, OIDC, notifications, and other services
```

The main Family Librarian container uses its ordinary network and does not
need VPN access. A provider that is configured to require private egress
must route its complete interaction through its own configured gateway:
authentication, search, result and detail retrieval, artifact and download-URL resolution, and the
artifact download itself. It must never protect only the final file transfer.

Supported integration mechanisms are gateway-neutral:

- HTTP proxy;
- SOCKS5 proxy;
- deployment-provided container/network-namespace routing; or
- router-level or custom WireGuard/OpenVPN gateway routing.

Gluetun is the documented reference implementation because it can provide a
VPN tunnel, DNS and leak handling, firewall/kill-switch behavior, HTTP and
SOCKS5 proxies, and shared Docker network namespaces. It is not a dependency:
another gateway with one of the mechanisms above is equally valid. Selecting or
switching the VPN provider is a gateway/deployment concern and must not require
a Family Librarian application release. A gateway that supports custom
WireGuard or OpenVPN configuration also provides an escape hatch for VPN
providers outside its built-in provider list.

A provider requiring private egress must fail closed if its route is
unavailable. It reports a waiting, unavailable, or failed operation through its
API; it must not silently retry through normal Internet egress.

The component that makes an external request owns its privacy boundary. When
Family Librarian calls an isolated provider over an internal API, that provider's
own authentication, discovery, artifact resolution, and transfer requests still
need the required private egress. Routing only the main application through a
VPN does not protect those separate containers.

Preferred deployment examples are:

```text
No VPN
  Family Librarian --> normal Internet
  Suitable for metadata, public-domain sources, manual imports, and
  legitimate store integrations.

Provider-managed private acquisition
  Family Librarian --> external provider API over the normal network
  external provider --> its VPN gateway --> Internet
```

For Docker deployments, a provider commonly places the external acquisition
container in the gateway's shared namespace (for example,
`network_mode: "service:gluetun"`). The gateway then governs that container's
egress using its own firewall/kill switch, while Family Librarian can still use
an internal Docker/LAN API path. Keep tunnel privileges isolated to the gateway:

```text
family-librarian: normal container privileges
vpn-gateway:      NET_ADMIN, /dev/net/tun, and VPN-specific privileges
```

Family Librarian itself must not require `NET_ADMIN`, `NET_RAW`, privileged
mode, or direct WireGuard/OpenVPN tunnel management. Future higher-risk or
untrusted providers may run out of process behind the same gateway boundary;
that is an available isolation direction, not a V1 VPN prerequisite.

### 12.3 Provider, availability, and policy model

Family Librarian is a legal-first discovery, ownership, acquisition, and
delivery platform. A useful default installation must not depend on external
community providers: metadata, manual import, legitimate free content,
owned-library detection, and store/library discovery are all independent
capabilities. Official providers remain individually enableable or disableable.

The core distinguishes metadata, availability, store offers, direct legal
acquisition, owned libraries, library backends, and delivery. A unified Work
result combines the permitted outcomes as format-specific options so users can
ask “How can I get this?” without needing separate local-library, store, or
library-service searches. An offer or library availability is not an asset, and
an owned asset is not necessarily delivered to a target.

Provider configuration answers whether an installed capability may run and for
whom; policy answers which permitted option is preferred for a user and media
type. Start with explainable profiles and simple ordering only after multiple
real options exist. More complex rules (price/wait limits, author/series/title
overrides, or automatic actions) require separate evidence and authorization
design. A recommendation never silently completes a purchase, borrow, or
download.

External providers use a versioned, language-neutral protocol and are isolated
from the core database, unrelated credentials, destination-library storage, and
Docker socket. Every artifact returns to Family Librarian-controlled staging
before the security pipeline publishes it to an enabled destination. There is no
provider catalog, marketplace, or automatic container-management system: an
administrator deploys a provider and registers its base URL.

---

### Shared browser updates

Each authenticated WebAssembly tab owns one shared SignalR connection at
`/api/v1/live`. Pages and layout components subscribe through the scoped client
service; they do not create connections or run independent data polling loops.
The service coalesces overlapping refresh requests for each subscriber, retries
initial failures and dropped connections with capped backoff, and refreshes all
active subscriptions after reconnect. A common connection indicator and Refresh
action apply across the application. Navigating away disposes that page's
subscription without closing the tab's connection; sign-out stops the connection.

SignalR messages carry only topic flags for requests, scans, publishing,
notifications, sources, communications settings and system readiness. Personal
communications changes are scoped to the affected user. Existing HTTP APIs
provide snapshots and perform actions, retaining their authorization, input
validation and anti-forgery rules. The server resolves request owners and current
active users, roles and security stamps before sending. Private notifications
target their recipient; admin topics target current admins. Disabled or revoked
sessions are closed. Clients cannot select another user's audience or subscribe
themselves to privileged server groups.

EF save and transaction interceptors capture affected records. Implicit saves
notify after SaveChanges succeeds; explicit transactions buffer notifications
until commit and discard them on rollback. Publishers read committed state in a
fresh scope and isolate notification failures from business writes. Source-catalog
progress and persisted readiness settings use this same path. Server acquisition,
verification and catalog workers retain their operational schedules; SignalR
changes browser refresh delivery, not those workflows.

These are best-effort invalidations, not a durable event log: reconnect and manual
Refresh recover missed notifications from the APIs. The architecture targets the
existing single-host modular monolith; multiple application replicas would require
a shared SignalR backplane and a corresponding connection/revocation design.

## 13. Security Architecture

All acquired media begins untrusted.

Suggested storage zones:

```text
/data/family-librarian/
  quarantine/
  processing/
  outbound/
```

These are transient working areas, not a library. Rejected content may be kept
in quarantine only for an explicit, time-limited investigation/cleanup policy;
approved content is deleted locally after the destination verifies import.

Minimum pipeline:

```text
Acquire
  ->
Quarantine
  ->
Hash / identify file type
  ->
Malware scan
  ->
Format validation
  ->
Metadata/content verification
  ->
Automatic approval when every required check passes; administrator review only for exceptions
  ->
Approved staged artifact
  ->
Publish to enabled library destination
  ->
Verify destination reference
  ->
Remove local media copy
```

Malware scanning must be provider-based.

Initial implementation:

```text
ClamAV
```

Future implementations might include commercial or multi-engine services.

The security policy should support:

- required scanners;
- optional scanners;
- all/any pass policy;
- scanner unavailable behavior;
- detected threat behavior.

For any deployment that enables manual or automated file acquisition, required
scanner unavailability blocks the whole acquisition boundary—not merely trusted
asset approval. The host checks scanner readiness before accepting an upload or
starting a download/stage operation. If scanner health changes during transfer,
the incomplete or completed file remains quarantined and the request waits for
scanner recovery; it must not be retried through an unscanned path.

### 13.1 Baseline hardening requirements

Beyond the acquisition pipeline above, the application must provide:

- anti-forgery protection for all cookie-authenticated state changes, and
  OIDC state/nonce validation for the federated sign-in path;
- secure cookie flags (`HttpOnly`, `Secure`, `SameSite`) for the authentication
  session;
- least-privilege, narrowly scoped service tokens for service-to-service and
  external-provider calls, and encrypted at-rest storage for provider secrets;
- upload size limits, MIME sniffing/content-type verification, and zip-bomb and
  path-traversal protection for archive-based formats (EPUB), with any archive
  extraction sandboxed away from the trusted filesystem;
- rate limiting and replay protection on unauthenticated or action-token
  endpoints (for example, invitation redemption and notification actions);
- audit logging for authorization-sensitive and status-transition events;
- dependency and container image scanning in the build pipeline, and non-root
  containers where the base image and tooling support it.

---

## 14. Notification Architecture

Notifications should use a provider abstraction.

Candidate providers:

- Email
- ntfy
- Pushover
- Web Push
- Home Assistant
- Discord
- others

Notifications fall into two categories:

### Immediate

- user decision required;
- admin/security attention;
- failed workflow requiring intervention.

### Batched

- books ready;
- recommendations;
- new author/series releases;
- routine status updates.

Actionable notification support should use short-lived, scoped, single-use action tokens rather than permanent API credentials.

---

## 15. Delivery Architecture

Delivery must be generic.

Suggested top-level contract:

```text
IDeliveryProvider
```

Provider families may include:

```text
Device
Cloud
MediaLibrary
```

Examples:

```text
Device:
  Kindle USB
  Kobo USB
  Generic Mass Storage

Cloud:
  Send to Kindle

MediaLibrary:
  Audiobookshelf
  future alternatives

Ebook library frontend:
  Calibre-Web
  Calibre-Web Automated (CWA)
```

Audiobookshelf should be the first audiobook delivery provider.

Kindle should be the first e-reader target but must not be hardcoded into the domain model.

### 15.1 Kindle/e-reader delivery model

**Implementation status (2026-09-09).** The `SendToKindle` path described in
this section is implemented for CWA-mediated delivery: `DeliveryTarget`,
`DeliveryAttempt`, and a `CwaEreaderDeliveryProvider` exist and are wired into
the acquisition/publish flow, plus a manual retry action and admin/requester
visibility. The actual shape differs from this forward design:

- `DeliveryTarget` has no `ProviderType`/`ConfigurationReference` fields —
  today it only models one provider (`CwaKindleEmail`), so those were not
  needed yet. Its real fields are `Id`, `UserId`, `Provider`, `Name`,
  `Address`, `IsEnabled`, `SendByDefault`, `DeletedAtUtc`, plus timestamps/`Version`.
- A user may have up to ten Kindles (one per device or app), and any number of
  them may be a default (`SendByDefault`). A request or an existing-book send
  can go to several; each gets its own `DeliveryAttempt`. Deleting a Kindle
  erases its address and stops further sends, keeping only the row and name that
  delivery history refers to.
- `DeliveryAttempt` has no `Method` field and none of `AwaitingDevice`,
  `SubmittedToAmazon`, `Delivered`, or `UserReportedMissing` below — those
  belong to the still-unimplemented `DirectDevice`/`BrowserDownload` methods
  and to Amazon delivery confirmation. Its real status set is `Pending` ->
  `Submitting` -> `Submitted`/`Failed`/`SubmissionUnknown`, with cancellation
  before dispatch. `Submitted` means CWA acknowledged the send. A separate
  `DeliveryConfirmationStatus` records the user's answer to the receipt prompt.
- Each delivery has a stable `DeliveryId` shared by its attempts. Database
  uniqueness and row-version claims prevent concurrent release/retry calls
  from sending the same attempt twice. Automatic retries consider only the
  latest attempt, up to three attempts with 2/10-minute cooldowns.
- The worker reconciles saved, verified library availability with unreleased
  recipient intent and resumes pending work. A send interrupted after dispatch
  becomes `SubmissionUnknown`; it requires an explicit resend acknowledging
  the possibility of a duplicate. Target, account and participation eligibility
  are checked again before dispatch. See [domain workflows](02-domain-workflows.md#deliveryattempt-implemented-2026-09-09--cwa-send-to-kindle-only).


`DirectDevice`, `BrowserDownload`, and the device-presence-triggered
`AwaitingDevice` flow below remain forward design only, tracked as P1-3. This
section still records that intended design so that when direct-device work
starts, it has a documented target rather than being designed from scratch.

**Destination vs. method.** A user's e-reader (for example, "Jason's Kindle
Paperwhite") is a `DeliveryTarget`. Getting a book to it can use more than one
method:

```text
SendToKindle       Amazon's Send-to-Kindle email/API path
DirectDevice        browser-mediated transfer (WebUSB/File System Access, once
                     Spike C determines viability) or a desktop-agent fallback
BrowserDownload      authenticated manual download
```

These methods are not separate destinations, and CWA/SFTP/local-folder ingest
are not delivery methods at all — they remain purely how a file reaches the
library backend, described in §12.1.1.

**Preference and fallback.** A user should be able to configure a preferred
method and a fallback per destination (for example, prefer `SendToKindle`,
fall back to `DirectDevice`). A request may override the default for one
delivery. `Automatic` means "apply the user's configured policy."

**Submitted vs. confirmed.** Amazon's Send-to-Kindle path gives Family
Librarian a submission acknowledgement, never proof the book appeared on the
device. The domain must keep these distinct — `SubmittedToAmazon` is not
`Delivered`/`ConfirmedOnDevice` — so a silent Amazon failure can be recognized
and offered a fallback (`Didn't receive it` -> resend or direct transfer)
without the request needing to be recreated.

**Delivery attempts, not one mutable status.** A request/asset may accumulate
more than one delivery attempt (an `Amazon` submission the user never
received, then a successful `DirectDevice` transfer). The design must retain
each attempt's method, timing, status, and failure reason rather than
overwriting a single delivery field, mirroring how `AcquisitionJob` already
allows a request to accumulate more than one acquisition attempt.

**Existing-artifact fast path.** When a search shows a book as already owned
(today, via `FulfillmentOption`/`CwaOwnedLibraryProvider`), choosing a
delivery method must be able to skip acquisition, scanning, and CWA ingest
entirely and go straight to retrieving the canonical artifact and delivering
it. **Implemented for `SendToKindle` (2026-09-08):** `DeliveryAttemptService.SendExistingBookAsync`
resolves the CWA book id via `IOwnedLibraryProvider` and sends directly,
creating a `DeliveryAttempt` with no `BookRequest` at all — no separate
artifact-retrieval step was needed because CWA already holds the file and its
own send route accepts a book id, not raw bytes. `DirectDevice`/`BrowserDownload`
still need the broader artifact-retrieval capability noted as a gap in §12.1.1
(fetching the actual file bytes out to the browser), which remains open.

**Device presence changes offered choices, not acquisition.** If a browser
detects a connected Kindle while a book is still being acquired, the request
should be able to reach an `AwaitingDevice` state once the artifact is ready,
and complete a direct transfer later without the user repeating the request.
Device connectivity must never be coupled to acquisition duration or a live
browser session.

**Naming conflict — resolved 2026-09-07.** `Domain.Publishing.Delivery` meant
"one attempt to publish an approved audiobook `MediaAsset` to Audiobookshelf"
(`DeliveryStatus`: `Uploading`/`Verifying`/`Delivered`/`Failed`, one row per
asset) — a `MediaLibraryImport`-style concept (moving a file into a shared
library), not the user/device-specific delivery-attempt concept described
above. It has been renamed to `AudiobookshelfDelivery` (`DeliveryStatus` ->
`AudiobookshelfDeliveryStatus`, and its `DeliveryResponse`/`DeliveryView`/
`IDeliveryRepository` contracts likewise), freeing up `Delivery`/
`DeliveryTarget`/`DeliveryAttempt` for the user-facing concept described
above when that work starts. This was a CLR-name-only rename — the backing
`publishing.deliveries` table, its columns, and its enum member names are
unchanged, so that rename needed no EF migration. The implemented delivery
model above uses one row per attempt, a stable delivery identity across retries,
and participant-specific intent. Each user has an independent delivery history
with receipt/retry actions, including requestless existing-book sends; the admin
support view adds recipient identity and retry policy information. Committed
attempt changes invalidate only the recipient's views and the admin workspace.

---

## 16. AI Usage

AI should augment, not replace, structured bibliographic data.

Good AI uses:

- rank ambiguous search results;
- explain series context;
- summarize recommendations;
- rank related books;
- infer likely intended title from messy input.

Structured metadata should remain authoritative for:

- ISBN;
- release dates;
- author identities;
- series position;
- publication status.

Local AI should be callable through a replaceable API layer such as an OpenAI-compatible endpoint.

**Phase 8 implementation status (2026-10-20):** the scoped downloaded-file review,
narrow hold-release permissions and bounded tier-C EPUB excerpt support are complete.
Acceptance covers deterministic fallback, grounding, privacy and release safeguards, with
the related lab regressions passing. It does not certify a configured model's accuracy or
usefulness. A model can respond reliably while every reply is rejected by validation.
Prompt/schema/evidence alignment, review frequency for audiobook tracks and shared-budget
use remain explicit follow-up work. Tuning must preserve the existing safety gates and be
assessed with representative inputs, independent call/result/impact metrics and affected
regressions. Completion of this scope does not imply a completed release-hardening or
comparative model evaluation program.

Settings forms with explicit Save actions warn before internal navigation, browser back,
reload or leaving the application while edits remain unsaved. Successful saves accept only
their saved fields; failed saves and unrelated credential actions leave other edits protected.
Instant-save controls do not create an unsaved draft by themselves.

Administrators can view AI activity below source status on Tasks: per-role model calls,
accepted replies, rejected replies, provider errors and pending calls over a period the administrator chooses (24 hours, 7, 30 or 90 days), alongside current enablement.
Cancelled and unclassified calls have separate counts when present; there is no combined failure count.
Accepted replies passed response validation, including valid hold, negative or uncertain assessments.
Rejected replies include invalid JSON, unsupported evidence and repeated searches; provider errors
include connection/credential errors, timeouts and unavailable models. These categories describe
execution and response validation, independently of the book assessment and workflow impact.
These use the durable gateway usage ledger, survive restarts, include historical calls to
roles now off, and exclude cached decisions and attempts blocked before a provider call.
Successful calls alone do not establish that a model changed an acquisition or file decision.
Each feature also shows a plain status computed by fixed rules from those counts (failing when more than half of at
least twenty evaluated calls were rejected or errored; too little data under twenty accepted calls; doing work when a
workflow action was applied or advice was saved; otherwise safe but idle), each with its reason. The status says what the
feature is doing, never whether it is right, and household volume is small, so it states when it has too little data.
A speed-and-tokens table gives the median and 95th percentile of finished calls per feature and model. Alongside the
observed effects, each triage, hold-review and search-guidance call records the situation it was made in (for example that a
tie existed), written once and kept apart from what the model did, so "kept the choice" can be told from "never had a
chance to move". Weekly per-feature counts (no people, books or text) are kept when the 90-day call history is pruned so a
trend survives, and administrators can see, for calls that changed something, how many of those decisions later had a
recorded good, bad or mixed result. These are counts of decisions, not accuracy: most decisions never get a result,
and a result that an administrator reached after reading the model's note favors that model.
Quality signals separate recorded provider replies from accepted replies: provider reliability is
responses received / (responses received + provider errors), while reply acceptance rate is
validated responses / responses received. Pending and explicitly cancelled calls are excluded;
no responses means no quality data. Provider errors and response-rejection reasons accompany
the rates independently; their counts are never collapsed into one failure statistic.
An expandable breakdown groups by the actual model alias, role and local/cloud placement,
with persisted validated recommendation counts. Accepted JSON/evidence is an operational proxy,
not proof of model intelligence or accuracy; prompts, limits and evidence affect it too, and
track-level/repeated calls are not independent evaluations.

Workflow impact is recorded by consumers using exact invocation references, including cached
findings. It distinguishes advisory findings saved, no-change/abstaining answers, intent used
for response planning, cover catalog searches, completed extra searches (and whether they returned
results), candidate veto/selection use, and applied file holds/releases. A proposal alone is not
an applied effect. Holds are observed after saving/auditing; releases after the guarded transaction
commits. Repeated observations accumulate idempotently per call; counts mean calls used at least
once, not action totals. Effects on calls started in the selected window can include later reuse.
Legacy or missing observations remain untracked, not zero impact. Tracking is best effort and
cannot change a workflow outcome. Applied use does not establish correctness, successful delivery
or net benefit. No extra model calls or automatic model changes are triggered by these metrics.
A rejected-reply, provider-error, cancelled or unclassified count links to administrator-only
AI response diagnostics, filtered to that feature and category before pagination. The page
can change either filter independently and shows individual calls, time, configured model/placement,
category, outcome, safe reason and duration, with paginated 24-hour/7-day/30-day/90-day history.
New file calls also carry a trusted file reference; diagnostics can show the book link,
format, bundle reference and track number/count without exposing filenames. Individual
audiobook tracks are separate calls, so call counts do not equal book counts. Missing
historical references remain explicitly unknown; calls are not guessed from timestamps.
Usage history is retained for up to 90 days. Fixed reason codes distinguish provider problems,
invalid responses and evidence-validation failures without storing arbitrary provider errors,
prompts, replies or book excerpts. Older calls retain their recorded broad outcome; missing
detailed reasons are shown explicitly. These are call outcomes, not book outcomes: a valid
recommendation to hold a book is still an accepted reply. The page does not retry calls.

Administrators can have Family Librarian keep a record of each real decision made by the six
scored AI features, so that other models can later be compared on the household's own cases.
Saving is on by default for book decisions and off for chat messages; both have switches on the
Limits & usage tab. What is saved is an allow-listed copy of the facts the model was shown (never
book excerpts, file names, hashes, storage references, provider data, download links or tokens),
which model answered and how, and later facts about what happened. It can reveal reading
interests and is included in database backups. Storage is capped per feature and by age within
fixed ceilings, administrators can see counts and approximate sizes (never content), and
everything can be deleted at any time, including while AI is off. There is no export. Replies
are not saved. Saving is added one AI feature at a time, and the counts on that tab show which
features have saved decisions. A saved decision records the exact request that was sent as a hash, so a
later replay can show whether it reproduces the original; a decision that cannot (for example because
the model was shown book text, or a release name that looks like a file name was withheld) is kept and
marked as not exact rather than hidden or altered. When something later happens to what a model looked at (a file is approved, rejected, overridden or deleted by an
administrator, a candidate copy downloads and verifies or fails its checks, a person says "keep looking", a
model-suggested search finds the chosen copy or comes back empty), that fact is attached to the saved decision, once.
Facts are not labels: they record what happened, never a conclusion, and silence is never recorded. A fact an
administrator made after seeing the model's note is marked as such, because it favors that model. Saving stays within
its limits without an administrator doing anything: after a save, an occasional cleanup (at most every ten minutes)
removes expired and over-cap decisions, oldest first, beginning with decisions that have no known result, then weak
ones, then strongly labeled ones (taken evenly across kinds so a rare kind survives), and keeping decisions with
conflicting facts longest; it also trims old calls and removes AI findings past their retention. This is separate
from, and does not change, the rule that the usage ledger and findings store no prompts, replies or excerpts.

Chat interpretation keeps the title best-effort. It supplies an author only when
stated in the message or applicable previous search; otherwise it uses a title-only
catalog query, and the person still chooses a real catalog result.

The optional `SearchGuidance` role is off by default. After scheduled external
sources exhaust deterministic searches without an eligible download or product
question, it may propose up to five bounded bibliographic searches. Proposed
title, author and series strings are search hints; every result is evaluated
against the requested catalog work and the source's effective confidence level.
Evidence IDs and acquisition targets must come from supplied data. Guidance
never authorizes a download or changes security, containment or content checks.
Disabled or failed guidance preserves deterministic operation. Candidate and
artifact semantic assessments remain advisory shadows; search guidance does
not enable AI candidate triage or artifact release decisions.

The separate `CandidateTriage` role is also off by default. When enabled, it
can veto an automatic candidate, choose between equally ranked eligible
candidates, or resolve an author-only conflict with independent bibliographic
corroboration. For a tied current pick, the prompt says to keep it unless another
tied candidate has clearly stronger supplied Positive evidence, then prefer that
candidate; an equal tie alone does not justify moving. The server enforces each
move against supplied candidates and evidence; Strict never gains an AI confidence upgrade. Every submission checks
fresh source facts, and downloaded files still pass all security, identity and
delivery checks. Candidate triage does not enable artifact release decisions.

The separate `ArtifactValidationDecision` role is off by default. For otherwise
matching provider EPUB/KEPUB/M4B/MP3/OGG files, it may add a grounded identity
hold before approval and publishing. A hold requires a cited contradiction or
a concern grounded in Negative, Weak or Condition evidence; Positive-only
citations and uncertainty cannot hold. Its hold-call contract cannot release or
accept collection contents. A separate default-off administrator setting,
`AllowModelHoldRelease`, permits a release call only for deterministic eligible
holds: attested-only external or inconclusive with no Negative observations;
an author-only difference with Positive title, language and independent series
or identifier agreement; or contents confirmation for an already accepted
collection. Other Negative facts and model-concern holds cannot be released.
Tier-B TOC/heading facts support the collection exception. Tier-C EPUB excerpts
are available only to the hold review: bounded copyright, first-chapter and
last-page text, framed as untrusted `BOOK_TEXT`. Audio has no excerpts. Excerpt
IDs have Unknown polarity and need a corresponding deterministic fact to support
a concern; they cannot ground a hold or release alone. Printed ISBN matches are
Positive before the call. Excerpts never enter stored evidence, semantic claims,
usage records, audit, logs, exceptions or API responses. Notes are at most 200
characters; a note copying eight consecutive excerpt words is rejected. Administrators
see cited excerpt IDs and safe notes only. Extraction is role-gated and shares the
existing 45-second maximum review deadline. Cloud roles need `AllowCloudExcerpts`;
without it they receive tier A/B with file values withheld and no text blocks.
Eligibility is rechecked after the call and on persisted evidence by
`ApprovalService`, the sole path to Trusted. Its model policy is
`model-hold-release-v1`, with a system audit action and source=model release
evidence. Model failures preserve the deterministic outcome. File
metadata is bounded untrusted input, and cloud sharing requires explicit opt-in.
Existing artifact assessment shadows remain advisory.

Per-file review roles (`ArtifactValidationAssessment` and
`ArtifactValidationDecision`) make one call per file or audiobook track, so
together they may use at most half of the background installation allowance
(requests and tokens) each day; the remainder is kept for candidate triage,
candidate assessment and search guidance. A refused review leaves the
deterministic outcome unchanged. For diagnosis only,
`ModelGateway:Debug:CaptureRejectedReplies` (off by default) writes each reply
that Family Librarian's own validation rejected to the application log as one
bounded line with the evidence ids, polarities and reason codes the model could
cite. It never logs prompts or a reply to an exchange that carried book text,
and it is intended to be removed once reply quality is resolved.

To keep that allowance for files that need it, the advisory assessment of a
multi-track audiobook runs a few times per bundle (three, or six when a track
has concern evidence) rather than once per track, and the hold review is not
asked at all when none of its evidence could ground a hold. Advisory roles
(file assessment, candidate assessment) leave one concurrent call slot free so a
decision-bearing call is not turned away behind them. A model that refuses a
role's setting three times in a row (for example the "no reasoning" request) is
paused for that role and setting for fifteen minutes without using any of the
allowance; changing the setting tries it again at once. Each role's reasoning
setting is Provider default, Ask for no reasoning, or Ask for low reasoning
(for models that cannot switch reasoning off). A search-guidance reply that
mixes already-tried names with new ones keeps the new names; a reply with
nothing new is still rejected.

---

## 17. Competitive / Reference Projects

The standing comparison set is:

1. Shelfarr
2. Shelfmark
3. BookLore
4. LazyLibrarian
5. Listenarr
6. Readarr
7. Calibre-Web Automated
8. Audiobookshelf

Family Librarian's intended differentiation includes:

- first-class series/author tracking;
- future-release awareness;
- security/quarantine workflow;
- pluggable acquisition boundary;
- independent pluggable delivery;
- family-oriented request UX;
- provider-neutral architecture.

---

## 18. Initial Success Criteria

A V1 release is useful when:

1. A family member signs in.
2. They search for a book.
3. Family Librarian identifies the correct Work and series context.
4. They request ebook, audiobook, or both.
5. An administrator sees the request.
6. The admin manually provides a media file.
7. The file passes quarantine/security validation.
8. A clean, valid file is approved by policy; the admin only handles exceptional results.
9. The audiobook can be delivered to Audiobookshelf, while an approved ebook can be published to a configured CWA library or downloaded/delivered through an available provider.
10. The user receives an authenticated in-app ready notification. Email or
    batching is optional until a deployment elects to make it a pilot gate.
11. The request appears in completed history.
12. Family Librarian retains the information needed for future series/author recommendations.
13. An operator can create a complete backup and restore PostgreSQL, CWA, and
    Audiobookshelf in a disposable environment using the documented recovery
    procedure; the restored deployment passes its health checks before it is
    returned to service.

---

## 19. Non-Goals for V1

- Reimplement all of Calibre.
- Build an audiobook streaming server.
- Build a native mobile app.
- Implement every acquisition source.
- Support every reader device.
- Depend on AI for factual book metadata.
- Require Authentik.
- Require any paid service.
- Implement full automated new-release monitoring before the request workflow works.

---

## 20. Open Questions

- Public name availability/trademark checks before a broad public release.
- Exact metadata provider ranking/merge algorithm.
- How robustly series metadata can be resolved across providers.
- Browser/PWA viability for Kindle/Kobo transfer.
- Exact Audiobookshelf deep-link/user mapping behavior.
- Calibre-Web OPDS matching fidelity, CWA ingest idempotency, and CWA/Family
  Librarian user-account/deep-link mapping.
- Transient-media retention/cleanup policy and destination-backup verification.
- Plugin discovery/installation UX.
- Whether third-party providers are HTTP-only or whether trusted in-process .NET providers are also supported.
