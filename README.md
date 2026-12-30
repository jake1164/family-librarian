<!-- Codex: Read and follow the repository's AGENTS.md before proposing or changing code. -->

# Family Librarian Planning Documents

This repository contains the current design documents for **Family Librarian**, a self-hosted family ebook and audiobook request-management platform.

## Documents

1. [Product & Architecture Specification](docs/01-product-architecture-spec.md)
2. [Domain Model & Workflow Specification](docs/02-domain-workflows.md)
3. [Provider Architecture & Internal Contracts](docs/03-provider-api-contracts.md)
4. [External Provider HTTP Protocol (v2)](docs/04-external-provider-http-protocol.md)
5. [Deployment, Backup, and Recovery](docs/06-deployment-and-recovery.md)
6. [UI Conventions](docs/07-ui-conventions.md)

Release history is in the [Changelog](CHANGELOG.md).

These documents are intended to be living specifications and should be updated as technical spikes and implementation decisions resolve open questions.

## Development startup

Family Librarian targets .NET 11/C# 15 and runs locally through Docker Compose.

```bash
cp .env.example .env
# Edit .env with strong local development passwords.
docker compose up --build
```

The application is then available at `http://localhost:8080`. Compose applies the
checked-in EF Core migration and creates the configured bootstrap administrator on
the first successful start.

## Signing in

There is no sign-up page. The first account is created from the two values you
put in `.env`; everyone else joins by invitation from an administrator:

```bash
ADMIN_EMAIL=you@example.test
ADMIN_PASSWORD=Your-Local-Dev-Pass1!
```

Sign in at `http://localhost:8080/login` with exactly those values. The password
policy requires at least 8 characters; there is no digit/case/symbol requirement.
Five failed attempts lock the account for 15 minutes.

This bootstrap check runs on every start but creates the account **only while
no administrator exists**. So:

- Adding or changing `ADMIN_*` after an admin already exists has no
  effect — the existing account keeps its original password.
- Leaving them blank on the very first start seeds the `User` and `Admin` roles
  but no account, leaving nothing to sign in with. Fill them in and restart; the
  first-admin creation will then run.

To check which account exists, or to confirm it actually ran:

```bash
docker exec family-librarian-postgres-1 \
  psql -U family_librarian -d family_librarian -c 'SELECT "Email" FROM identity.users;'
```

If that returns no rows, no account was created — check that `.env` has both
`ADMIN_*` values and restart the stack. To start over completely, use the
force-rebuild debug configuration below, which drops the database volume.

If you lose the administrator password and no other administrator exists, there
is no self-service recovery: the bootstrap will not re-run. Another administrator
can reset it from the Accounts page, which is a good reason to invite a second
one.

## OIDC and Authentik

The default development and self-hosted stack uses local Identity only; it does
not require Authentik or any other identity provider. Generic OIDC is an
implemented, optional integration. Authentik is a documented/tested target, not
a runtime dependency—the same design supports any standards-compliant OIDC
provider.

When OIDC is enabled, it supplements rather than replaces local sign-in so an
IdP outage or configuration error cannot remove the administrator's **IdP-outage
recovery path**. This does not provide self-service recovery for a lost sole
administrator password; the local-account recovery limits above still apply.
Family Librarian maps validated claims from the configured issuer to its own
`User` and `Admin` roles; it does not put Authentik-specific roles into the
domain model.

Use a separate OIDC client registration, ID/secret, and redirect/sign-out URI for
development, staging, and production. These registrations may be on one shared
Authentik server. The public callback URI must be browser-reachable, and the
configured issuer's discovery, token, and signing-key endpoints must also be
reachable by the Family Librarian host/container. Keep client secrets in the
environment's secret store or local developer-secret mechanism, never in the
repository or browser configuration.

Developers do not need their own Authentik installation. Local Identity is the
normal path; OIDC work may use a shared development client or a disposable IdP.
The ordinary automated test suite uses controlled test identities and must never
depend on Authentik or a reachable OIDC service. A separate opt-in OIDC
integration suite using a disposable provider remains the production-confidence
test to add.

## Adding family members

Go to **Accounts** (administrators only), enter an email address, and create an
invite link. **The link is shown once and cannot be retrieved afterwards** — only
a hash of it is stored — so copy it before leaving the page. If you lose it,
withdraw the invitation and issue another.

Send the link however you normally reach that person. Following it lets them set
their own name and password, which creates their account and signs them in from
then on. Invitations work once, expire after seven days, and can be withdrawn
before they are used.

The page separates **Pending invitations** from a collapsed **Past invitations**
list, so what is still outstanding stays readable. If a link is lost or has
expired, use **New link** on that invitation: it issues a fresh token and
withdraws the old one, so the mislaid link stops working immediately. Inviting an
address that already has an outstanding invitation does the same thing.

Two optional settings, both validated at startup:

```bash
FL_INVITATION_LIFETIME_DAYS=7          # 1-90
FL_INVITATION_RATE_LIMIT_PER_MINUTE=10 # 1-10000
```

The second one rate-limits the redemption endpoint, which is anonymous by
necessity. Everyone behind a shared public address counts as one caller, so raise
it if a household trips the limit.

There is deliberately no self-registration: for a household, an invitation *is*
the approval, and open signup would add an unauthenticated account-creation
endpoint plus a queue of strangers to sift through. The optional SMTP outbound
provider can send selected request-status messages once configured, but it does
not yet send invitations. Until a separately designed invitation-email workflow
exists, the copy-paste link is the invitation delivery mechanism and remains the
fallback afterwards.

From the same page you can disable or re-enable an account and grant or remove
the administrator role. Disabling takes effect immediately, including on any
session that account already has open. You cannot disable or demote your own
account, and the last remaining administrator cannot be removed — the bootstrap
only runs while no administrator exists, so that would leave no way back in.

### What you can do once signed in

Search the catalog, open a book, save it to the family catalog, then request it as
an ebook, an audiobook, or both, and follow it under **My requests** — where you
can withdraw your interest or ask again. Ordinary requests for the same book
share one request and one acquisition per format. Each participant sees their
own formats and private note; librarians can see all participants. Withdrawing
leaves the shared request open for everyone else. Asking again joins an existing
shared request, or reopens the previous request when no current one exists.

For a different language, edition, narrator, accessibility requirement, or an
unsuitable existing copy, choose the version difference and describe what is
needed. These requests go to librarian review and remain excluded from automatic
acquisition and bulk rechecks. Version details guide human selection; they do
not add automatic edition/language matching. Historical overlapping requests
found during upgrade retain their IDs/files/history and are held for review.

For ebooks, the built-in public-domain Project Gutenberg source is enabled by
default after its local RDF catalogue has finished its first sync: when it finds one high-confidence title-and-author match, Family
Librarian automatically downloads it, applies the security and identity checks,
and sends a clean verified copy to CWA. **My requests** and the book page refresh
while open so the requester can follow safe, plain-language progress without
seeing provider diagnostics.

For audiobooks, the built-in LibriVox source is also enabled by default. It
searches LibriVox's public catalog by title, keeps each recording as a separate
candidate, and acquires the selected whole-book ZIP into Family Librarian's
normal quarantine, audio-validation, and approval flow before Audiobookshelf
delivery. Both built-in sources can be disabled independently under **Sources**.

New members are walked through their format preferences, audiobook app setup, Kindle delivery and
**Message the Librarian** (optional Matrix messaging) the first time they open the
home page; every step is optional, and only what you have set up is offered. Fill
in the family help cards and check audiobook sign-in as described in [First-time
setup](docs/06-deployment-and-recovery.md#first-time-setup-for-family-members) so
people see the right addresses and sign-in steps.

Administrators enable **Settings → Publishing → Send to Kindle through CWA**
and complete its setup guide, including CWA's outgoing mail and the family
sender instructions. Kindle delivery has its own switch and sign-in status,
separate from ebook publishing and OPDS. Members add each of their Kindle devices or apps under
**Ebook delivery**, mark which receive books by default, then opt in on an ebook
request or choose **Send to Kindle** for a book already in the library.
**My Kindle deliveries** includes both paths, receipt confirmation, failures,
and retry history. Receipt notifications link to the particular attempt.
Administrators can see receipt reports and retry the latest eligible attempt
in **Publishing activity**. Follow the [Kindle setup and troubleshooting
runbook](docs/06-deployment-and-recovery.md#targeted-kindle-delivery) before the
first send; the service sign-in test does not send a book.

Administrators also get:

- **Queue**, to review family requests and act on them (add a note, mark
  needs-review/unavailable, or cancel). A persistent in-app admin alert and the
  Queue navigation label show any requests that need review;
- **Tasks**, with a compact summary strip whose metrics jump to their sections,
  including **Source status**, which jumps to **Sources now** below Requests.
  The panel shows every configured acquisition source, live work,
  disabled or unavailable sources, and the last request action. Downloads received
  count retained acquisition records once per acquisition, including multi-file
  downloads; received files may still be undergoing checks. Actual search starts
  include browsing and reset on app restart, with the counting start time shown.
  Idle means no active work, not a successful connection test. Source activity
  updates are administrator-only;
- **Metadata providers**, for enabling book-information providers and storing a
  Google Books key;
- **Sources**, for reviewing the built-in Project Gutenberg and LibriVox sources and configuring
  external acquisition sources, their private network, and a per-source manual,
  daily, or weekly recheck schedule. The page also shows the latest safe
  automatic-source failure directly, so an operator does not have to trace a
  request timeline to discover it. Project Gutenberg searches use the daily RDF
  catalogue imported into PostgreSQL; LibriVox searches its live audiobook API.
  Project Gutenberg ebook downloads use configured mirrors.
  Catalogue refreshes run on the server after being queued, so leaving the page
  does not cancel them. Sources shows the download bytes, source host, current
  phase, import counts and last successful check. Manual and daily refreshes use
  the same fallback sources when the primary catalogue service is unavailable.
  Source failures remain visible to administrators but
  do not prevent Work or request pages from loading;
- **Security scans**, for the latest 25, 50 (default), or 100 imported/acquired
  files, including completed scans and deleted-file records. The shared
  SignalR connection delivers admin-only scan updates as they happen; the page shows start,
  completion, and individual check timestamps and reloads after reconnecting.
  Administrators can download a clean ebook held for identity review and inspect
  it on their device before deciding. Retry, review, and deletion actions appear
  where appropriate.
  Confirmed malware bytes are deleted automatically; clean, matching EPUB imports
  proceed automatically;
- **Publishing settings**, for configuring CWA and Audiobookshelf; and
- **Publishing activity**, for reviewing each handoff after an approved file was
  sent to CWA, Audiobookshelf or a Kindle. Anything waiting, failed or held for
  review is listed first, in full, with its **Retry publishing** or **Recheck**
  action. Finished publishing is a **Publishing history** below it: newest first,
  25 per page (25, 50 or 100), filtered by destination, status or title.

The browser maintains one authenticated SignalR connection per tab. My requests,
My Kindle deliveries, book request status, admin Queue/Tasks/request details, Security scans, Publishing
activity, source catalog progress, the notification tray, and navigation indicators
subscribe to it instead of polling. The shared connection indicator shows when
updates are unavailable and offers **Refresh**. Initial connection failures retry
with capped backoff; reconnection reloads the open views to recover missed updates.
Data and actions still use the existing authorized HTTP APIs. Private request
updates go only to request participants and current admins; personal notifications remain
private. Kindle attempt updates reach only the recipient and current admins,
including on shared requests; source/security/publishing diagnostics remain admin-only.

Each admin request detail page puts what needs a decision first (approvals, candidate
review, copies awaiting approval), then **Where each source stands**: one compact row
per source, format and search mode with its latest outcome, when it was last attempted,
when it last gave a complete answer, and any stored next-check time. The append-only
provider-activity history (no-match, found-candidate, blocked, failed and acquired
outcomes) is collapsed beneath it, newest first, filterable by source, format and
outcome, with identical consecutive results folded into one line whose individual
records are read 25 at a time when it is opened (nothing is truncated or removed). New external sources default to **Daily** discovery rechecks; an admin
can choose Manual or Weekly instead. Existing sources retain their saved schedule.
Enabled sources download candidates permitted by the source's download confidence
level, with optional ebook and audiobook overrides. **Suggest only** keeps a source
available for discovery and review while a librarian chooses each download. Every downloaded copy passes
the normal security and content checks; other candidates go to review.

In VS Code, the Run and Debug selector provides three Compose-backed container
modes:

- `Containers: Debug Web GUI (Docker, refresh application)` preserves the
  database and support containers, but always recreates the web container from
  the newly built application image. It refreshes the local
  `family-librarian:debug-base` image only when that image is missing or was
  built on a previous UTC date.
- `Containers: Debug Web GUI (Docker, force image rebuild)` rebuilds the cached
  prerequisite base and the full debug application image while preserving the
  PostgreSQL and application-data volumes.
- `Containers: Debug Web GUI (Docker, force rebuild / fresh start)` explicitly
  does the same forced image refresh and also removes the database volume. It
  deletes all local users, catalog records, and requests, so use it only when a
  clean database is intended.

Ending any Docker debug session stops the Compose stack but preserves its
containers and database. The next reuse launch starts those same containers.
Use `compose: down (preserve data)` only when you also want to remove the
stopped containers.

All three preLaunch tasks apply `compose.debug-attach.yaml` on top of `compose.yaml`,
which builds the application container from the Dockerfile's `debug` stage. That
stage copies the latest application onto a reusable `debug-base` stage containing
`vsdbg` at `/remote_debugger`. The base is tagged locally and refreshed at most
once per UTC day during ordinary reuse launches. Application source changes sit
above it, so they no longer rerun `apt-get` or download the debugger. A force
image rebuild bypasses the prerequisite cache and refreshes both layers.

This replaced an earlier approach that bind-mounted the host's own `~/.vsdbg`
folder into the container. It worked, but VS Code still ran its copy check on
attach and, when it decided to copy, wrote the entire debugger back out through
that mount: thousands of small files crossing the Docker Desktop filesystem
bridge, which took minutes on Windows. Baking it into a layer removes the copy,
and with it the host-architecture detection the tasks used to need — the stage is
built for the same platform as the container that runs it.

All three attach configurations set `netCore.debuggerPath` to `/remote_debugger/vsdbg`,
and that setting is **required, not cosmetic**. The Containers extension only
takes the fast path when it is present: left unset, the extension downloads vsdbg
to the host, probes the container for it, and prompts *"Attaching to container
requires .NET debugger in the container. Do you want to copy the debugger to the
container?"* — the copy that took minutes. With the path set, it skips acquiring,
probing, and copying entirely and pipes straight to the debugger already in the
image. Baking the debugger in without setting this path is not enough; you need
both.

The debug image is tagged `family-librarian:debug`, separate from
`family-librarian:dev`, and the `debug` stage is declared *before* `final` in the
Dockerfile so that a plain `docker build` — and therefore every release image —
can never pick up the debugger. The matching `compose:` tasks remain available
under **Tasks: Run Task** when you want to start the stack without a debugger.

If a debug session ever hangs with no terminal output, stop it with **Shift+F5**
and check what the container is actually running:

```bash
docker ps --filter name=family-librarian-web --format "{{.Image}}"
```

It must say `family-librarian:debug`. If it says `family-librarian:dev`, the
preLaunch task did not complete, so the container has no debugger in it and the
attach will stall or prompt.

The `watch` task and the server debug launch both load server-side configuration
from the ignored `.env` file, including provider credentials.

### Cross-platform development

The VS Code tasks and launch configurations support Windows, macOS, and Linux
hosts. Install Docker Desktop (Windows/macOS) or Docker Engine (Linux), and use
Linux containers. Container debugging uses the Microsoft Container Tools and C#
extensions; their debugger matches the Linux architecture selected by Docker
(including Apple Silicon).

For Blazor WebAssembly client-side breakpoints, install Google Chrome. Safari
isn't supported by the Blazor VS Code debugger. The `Full stack: server + Blazor
WASM` configuration must run from VS Code on the host OS; Microsoft doesn't
support this client-side debugging scenario from a VS Code Remote WSL session.
Server-side and Docker-container debugging continue to work from WSL.

## Tests

Tests use MSTest (pinned in `global.json`) with .NET 11's Microsoft Testing Platform.
For routine development, run the fast lane, which needs no PostgreSQL or Docker:

```bash
dotnet test --solution tests/FastTests.slnx -- --filter "TestCategory!=Live&TestCategory!=LiveLab"
```

In VS Code's Test Explorer, run the affected tests or classes while editing.
`FamilyLibrarian.Web.Client.Tests` contains client logic and HTML-render tests;
Domain and Infrastructure tests complete the fast lane. The default **test** task
runs that lane. **test: Web class** prompts for a host test class, and
**test: full regression** runs all deterministic tests with Docker required.
Test Explorer's **Run All** still selects the entire main solution.

Full deterministic regression (also run by PR CI):

```bash
dotnet test --solution FamilyLibrarian.slnx -- --filter "TestCategory!=Release&TestCategory!=Live&TestCategory!=LiveLab" --timeout 10m
```

Web integration tests share a disposable PostgreSQL container and clone migrated,
seeded databases for isolation. Test connections use pooling with a short idle
lifetime; production pooling is unchanged. Set
`FAMILY_LIBRARIAN_REQUIRE_POSTGRES_TESTS=1` when Web tests are required: missing
Docker then fails setup instead of reporting integration tests as skipped. CI
and the full-regression/Web-class tasks set it automatically. Tests tagged
`Migration` retain historical upgrade and data-preservation coverage.

Full-catalogue Gutenberg integration tests also run the native `bzip2` decoder,
which is included in the application image. For workstation tests, install it on
`PATH`; Git for Windows includes it in its `usr/bin` directory.

Run affected host tests before handing off a feature change. Authentication,
startup/DI, shared harness and cross-cutting changes require full deterministic
regression; database changes also require affected migration and concurrency
checks. Browser tests (`Release`) and real-service tests (`Live`/`LiveLab`) remain
separate opt-in runs. `--no-build` is useful only after building the changed code.

### Opt-in browser E2E

The request-to-queue browser test runs against a separately started, **clean**
Compose deployment. After building the test project, install Chromium once using
the Playwright script copied to its output directory:

```bash
pwsh tests/FamilyLibrarian.Web.Tests/bin/Debug/net11.0/playwright.ps1 install chromium
```

Start `docker compose up --build` with a bootstrap administrator, then provide
the public base URL and those administrator credentials only as process
environment variables. The test creates a temporary invited family member,
requests a book through the UI, and verifies that the administrator can review
it in the Queue. It is intentionally inconclusive unless all three variables
are set, so everyday unit and host-integration runs do not require a browser or
credentials.

Browser tests are tagged `TestCategory("Release")`. Checkin CI excludes them
(`-- --filter "TestCategory!=Release"`) so every push stays a fast regression run.
The release-tests workflow runs on release tags or on demand: it installs Chromium,
starts an isolated Compose deployment with CI-only bootstrap credentials, and runs
this test together with the local browser regressions. The local command remains
opt-in because a developer machine may not have Chromium installed or a free
Compose port.

The workflow runs at most two browser test classes at once and fails any single
test after three minutes, using
`tests/FamilyLibrarian.Web.Tests/release-tests.testconfig.json`. Release browser
execution also has a twenty-minute test deadline, a twenty-two-minute step limit,
and a forty-minute job ceiling. If nothing finishes for five minutes, the test
runner writes a hang dump. The workflow uploads TRX results, any hang dump,
test-runner diagnostics, and Compose logs as `release-browser-diagnostics` even
when a test fails or times out; artifacts are retained for seven days. Completed
checks are printed as they finish so a stalled run can be distinguished from a
slow test.

```bash
FAMILY_LIBRARIAN_E2E_BASE_URL=http://localhost:8080 \
FAMILY_LIBRARIAN_E2E_ADMIN_EMAIL=admin@example.test \
FAMILY_LIBRARIAN_E2E_ADMIN_PASSWORD='replace-with-bootstrap-password' \
dotnet test --project tests/FamilyLibrarian.Web.Tests/FamilyLibrarian.Web.Tests.csproj
```

`FamilyLibrarian.Domain.Tests` begins by enforcing the domain dependency boundary.
Add focused unit tests beside the layer they exercise; use disposable PostgreSQL
integration tests for persistence behavior rather than EF Core's in-memory provider.

### Opt-in approval workflow browser E2E

`ProviderApprovalBrowserE2ETests` walks an administrator through a copy that needs approval: find it, request it,
approve it, let the source end it, approve it again, have the source withdraw it, cancel it, and check that a family
member can reach none of it. It needs the same clean Compose stack as above plus the repository's sample provider with
its supervised fixtures and a short approval window, for example as an extra Compose file:

```yaml
services:
  sample-provider:
    build: { context: ., dockerfile: samples/FamilyLibrarian.SampleProvider/Dockerfile }
    environment:
      SAMPLE_PROVIDER_SUPERVISED_FIXTURES: "1"
      SampleProvider__ApprovalWindowMilliseconds: "30000"
      SampleProvider__CheckSpacingMilliseconds: "2000"
      SampleProvider__JobStageMilliseconds: "2000"
    ports: ["18081:8080"]
```

Set `FAMILY_LIBRARIAN_E2E_SUPERVISED_PROVIDER_URL` to the sample provider as the application reaches it
(`http://sample-provider:8080`) and `FAMILY_LIBRARIAN_E2E_SUPERVISED_CONTROL_URL` to the same provider as the test
process reaches it (`http://localhost:18081`). The book is requested once, so use a fresh stack for each run. It is
inconclusive unless every variable is set, and the release workflow does not set them.

### Shared live-update browser regression

With a compatible Playwright Chromium installed, run the isolated regression:

```bash
FAMILY_LIBRARIAN_LIVE_BROWSER_TESTS=1 dotnet test \
  --project tests/FamilyLibrarian.Web.Tests/FamilyLibrarian.Web.Tests.csproj \
  --filter 'FullyQualifiedName~LiveUpdatesBrowserTests'
```

It starts a disposable PostgreSQL database and a local Kestrel test host, verifies
one WebSocket across client-side navigation, then disconnects the browser and
checks that reconnect restores a missed notification. It also checks the Sources
page's queued refresh, live catalogue phases, download bytes and phone layout.
It does not use lab or
production credentials. `FAMILY_LIBRARIAN_E2E_CHROMIUM_EXECUTABLE` optionally points
to an existing compatible Chromium executable instead of Playwright's default.
