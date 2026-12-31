# Family Librarian — Deployment, Backup, and Recovery

Family Librarian runs as three Compose services:

```text
postgres             persistent PostgreSQL data
migrate              one-shot EF Core migration job
family-librarian     ASP.NET Core API and hosted Blazor WebAssembly application
```

`migrate` must finish successfully before `family-librarian` starts. It uses the
same application image with the `--migrate` command, so the schema reviewed in
source control is the schema deployed by Compose. Do not replace it with
`EnsureCreated`, and do not run migrations from every application replica.

## Project Gutenberg catalogue refreshes

On **Sources**, **Refresh now** queues a server-owned catalogue refresh and returns
immediately. Closing the browser does not cancel accepted work. Manual, startup
and daily checks share the same importer and ordered fallback sources for the full
archive, daily feed and individual book records. A gap beyond the daily feed's
coverage triggers a full import; the newest successful full or incremental check
determines that gap. A full import counts only up to the date of the archive it
used. A daily feed older than the coverage window also leads to the full-archive
path.

A mirror can stop updating while it stays reachable. If the archive a source
offers is not newer than the imported one, nothing is downloaded and the page
reports **Source not updated**. The last successful check does not move, and
later checks try again.

The page reports the current phase, source host, download bytes and import counts.
A download that receives no bytes for two minutes fails with an explanation;
active transfers may run longer. The previous validated snapshot remains searchable
until a replacement is validated. A refresh cannot overlap another refresh or a
catalogue deletion. On application startup, queued work is picked up, while an
operation interrupted after starting is marked failed with a retry instruction.
No manual database status reset is needed after upgrading from a stuck refresh.

## Resumable audiobook archive downloads

An in-progress LibriVox audiobook archive is kept under
`Storage__RootPath/acquisition-work/librivox/<request-format-id>` as one
partial ZIP plus a small sidecar containing the provider result, final download
URL, entity validator, and expected byte count. In the default Compose setup,
`Storage__RootPath` is `/data/family-librarian`, backed by the
`family-librarian-data` volume. Keep that volume mounted across container
recreation; the partial archive is not stored in PostgreSQL or the container's
temporary directory.

After restart, Family Librarian sends an HTTP byte-range request from the saved
file length and uses `If-Range` with a strong ETag or Last-Modified value. It
appends only when the response confirms the requested range and matching
representation. If the source redirects to a different mirror, ignores the
range, changes the archive, or provides no stable validator, Family Librarian
discards the partial file and downloads the archive from the beginning. A
completed archive remains available through extraction and quarantine staging.
It is removed after staging finishes, including a handled rejection. A
connection interruption, retryable server response, or host shutdown releases
the lock and retains the ZIP for the next attempt. Other failed attempts and
invalid or corrupt archives are deleted immediately. Any leftovers from an
unclean process termination are pruned at startup after 30 days.

Range support varies by final download host, so a particular transfer may safely
restart from zero even though the resume path is implemented. A download that
receives no bytes for two minutes is treated as interrupted; automatic
fulfillment schedules a retry while the request remains pending. A completed
ZIP is re-used after restart and is fully read during extraction before it is
accepted.

## Acquisition limits and pausing

**Settings → Acquisition limits** (`/settings/acquisition-limits`) holds the household limits, the default allowance
for each account, the quota time zone and two pause switches; **Accounts** holds per-person allowances. Changes apply
immediately, need no restart and are kept across upgrades. There are no environment variables for them. The rules are in
[the workflow specification](02-domain-workflows.md#acquisition-limits-capacity-and-pauses).

| Setting | Factory default |
| --- | --- |
| Global request quota | 200 per day |
| Global outstanding requests | 100 |
| Concurrent acquisition workflows | 5 |
| Default user request quota | 50 per day |
| Default outstanding requests per user | 50 |
| Quota time zone | UTC |

These are starting points, not measured capacity figures. **Reset all limits to defaults** fills in the five limits;
nothing changes until you save. It leaves the pause switches, the time zone, account allowances and requests alone.

The capacity panel (also on **Tasks**) counts requested formats and separates *actionable* work, which uses capacity,
from work *awaiting source availability*, which does not, and shows unresolved failures.

A book is only classed as awaiting a source when every automatic source has answered completely. These keep it counted:
an enabled source that is failing, degraded or not ready (including a catalogue that has not finished importing), a
search with more result pages than were read, or having no automatic source for that format. If capacity does not free
up for books nobody has, check **Sources** and disable sources you do not intend to use. External sources on a Manual
schedule are not part of this decision.

### Upgrading to acquisition limits

The migration only adds tables and columns. The factory defaults apply at once, including the limit of five concurrent
workflows. Existing open requests count against the outstanding limits until a complete search classifies them, which
can take one recheck cycle of your slowest source. If an installation already has more open requests than a limit,
nothing is cancelled; new requests wait for room. The quota ledger starts empty. The settings-only archive does not
include acquisition limits or allowances; a PostgreSQL backup does.

Reversing this migration discards the saved limits, allowances, pause switches and quota ledger.

## Disk space and automatic clean-up

Family Librarian cleans up after itself so an installation that runs unattended does not fill its disk. Administrators can
see the result on **Storage** (free space, files by stage, files held and why, files on disk no record accounts for, and
database table sizes). The page shows no book titles or file names and deletes nothing.

A clean-up pass runs about every six hours. It removes only files nobody needs:

| Kept for | Removed after |
| --- | --- |
| Rejected (failed a security check) | 14 days |
| Held copy the automatic search has already moved past | 7 days |
| Held ebook waiting for a person | 30 days |
| Held audiobook waiting for a person | 14 days |
| Received or being checked, never finished | 7 days |
| File with no record at all (not in the trusted zone) | 24 hours after it appeared |

Copies waiting for a person are also capped at 10 GB in total; beyond that the oldest go first, audiobooks before ebooks.
Administrators get a notification when a waiting copy is half way to removal, with the removal date, and when a copy is
removed the request is left open to another automatic search. A file that is trusted or part of a set with a trusted track
is never removed. Each removal is recorded in the audit log (counts and ids only, never names).

When free space falls below the larger of 5 GB or 10% of the volume, new downloads wait, administrators are alerted once a
day, and rejected and ruled-out copies are kept for one day instead of their usual period. Copies waiting for a person are
never removed early, because one may be the only copy.

Administrators change them on **Storage > Clean-up** (Admin menu): every period is a labelled field showing its allowed range and
default, a value outside its range is refused with the reason (never quietly changed), **Restore defaults** undoes any change, and the
same section shows when each clean-up last ran, what it did and when the next pass is due. The saved values win; until someone saves,
the configured defaults apply. The **Security queue** and the Storage page show the date a held file will be removed (by age; the size
limit or a low disk can remove it sooner, and releasing it keeps it). Operators can still set the defaults with `Storage__Retention__RejectedDays`, `RuledOutDays`, `WaitingEbookDays`,
`WaitingAudiobookDays`, `StuckDays`, `HeldBytesCap`, `OrphanGraceHours`, `BatchSize` and `PressureDays`. Values are clamped
to fixed limits (for example an ebook always gets at least 7 days) so a typing mistake cannot switch clean-up off or make
it aggressive. Container logs are rotated by the Compose file (three 10 MB files per service).

### Database clean-up

Once a day the database is trimmed of rows that only ever grow and explain nothing still in use:

| Kept for | Removed after |
| --- | --- |
| Detailed file-check evidence for a file that was removed, or for a delivered copy that a newer delivery has replaced (never the copy currently in the library, never an identity-override record, never while a review of that request is open) | 90 days |
| Advisory AI findings | 180 days |
| Per-source attempt history of a finished (in the library or cancelled) request | 180 days |
| Search wordings tried for a finished request | 30 days |
| In-app notifications and their read receipts | 90 days |
| Closed source-interaction alerts | 90 days |
| Chat or e-mail messages already sent (an unsent message is never removed) | 90 days |
| Chat message ids already handled (kept so a redelivered message is answered once; request keys are kept) | 30 days |
| Audit log | 2 years |

Open requests, files that still exist, and unresolved reviews keep all of their history. Each pass is bounded and each
table is handled separately, so one failure never stops the rest. The configured defaults (used until an administrator saves values on **Storage > Clean-up**) are
`Storage__DatabaseRetention__EvidenceDays`, `SemanticFindingDays`, `AttemptDays`, `SearchMemoryDays`, `NotificationDays`,
`AlertDays`, `CommunicationDays`, `AuditDays`, `ConversationEventDays` (configuration only, never less than 7), `BatchSize` and `MaxBatchesPerTable`; values are clamped (the audit log is
never kept for less than a year). Model usage and saved AI decisions have their own, shorter retention.

## Better copies of delivered books

A copy that was delivered but whose recorded checks showed it may be incomplete (a sample marker in its metadata, table-of-contents
or reading-order entries pointing at missing content, duplicate reading-order items, or a gap or duplicate in an audiobook's track
set) is looked at again about every 30 days. A copy a person chose (a manual upload, or a file an administrator released over a
hold) is never touched.

When a strong candidate that was not tried before turns up, administrators are notified ("A better copy of X may be available")
and, **by default**, the upgrade is carried out when the library can be changed safely:

1. The better copy is fetched and goes through every normal check.
2. It is delivered **next to** the old copy: to CWA as a second book, to Audiobookshelf under a temporary title ("Title (upgrade
   1a2b3c4d)") so it cannot merge with or overwrite the old item.
3. It is confirmed in the library. Only then is the old copy removed (CWA: the book is deleted; Audiobookshelf: the item and its
   files are deleted and the new item is given the real title).
4. Anything unexpected at any step leaves both copies as they are and notifies administrators.
   The better copy is recorded as delivered as soon as it is confirmed, before the old one is touched, and a step that is interrupted
   (for example by a restart) is simply repeated on the next pass: an old copy that is already gone counts as removed.
5. If the better copy never arrives (the source gives up, or the copy fails its checks or is removed), the upgrade is closed, the
   copy in the library stays, administrators are notified, and the book is looked at again on the next pass.
6. The system cleans up after itself: an unused extra copy a stopped upgrade left in the trusted zone is removed automatically a
   day later, and the removal is audited and noted in the request's history. Held copies removed by storage clean-up are noted there too.

It only starts when the destination can remove the old copy: for audiobooks the Audiobookshelf token must have the *delete*
permission; for ebooks the CWA e-reader service account must be configured and allowed to delete books. Otherwise the proposal
stays an alert. Administrators see every proposal on **Better copies** (Admin menu) and can start one (**Replace**) or set it aside;
the same page has the **Replace incomplete books automatically** switch. The saved switch wins; before anyone changes it,
`Upgrades__AutoReplace` (default true) applies. The API behind the page is `GET /api/v1/admin/upgrades`, `POST .../{id}/approve`,
`POST .../{id}/dismiss` and `GET`/`PUT .../settings`. With it off every proposal waits for an administrator; `Upgrades__ScanIntervalDays`
(default 30, minimum 7) and `Upgrades__BatchSize` tune the search. An item replaced in Audiobookshelf is a new item, so listening
progress on the old one is lost.

## Optional linked ebook libraries

Calibre-Web and Calibre-Web Automated (CWA) are optional integrations, not
services in the default Compose deployment. A configured Calibre-Web source is
reached over the server-side catalog/OPDS interface with a least-privilege
account; its credentials belong in the deployment's secret mechanism and are
never supplied to the browser.

CWA is the initial automated ebook-library destination. Its three main volumes
must remain distinct: CWA configuration, the Calibre library, and the watched
ingest directory. The managed Calibre library is the permanent ebook store.
Family Librarian uses only short-lived quarantine/processing/outbound storage
and gets write access only to a dedicated outbound staging location plus the CWA
ingest directory. It must not mount or write CWA's `metadata.db` directly.

The application copies a complete approved file to outbound staging and then
atomically hands it to the ingest directory. Do not download directly into that
watched directory: CWA documents that partial files can create duplicate imports
or database corruption. Disable CWA's automatic conversion, metadata rewriting,
EPUB fixing, and auto-send for the initial integration; enable them only after a
future adapter can verify the final processed result.

Back up the complete Calibre library directory (`metadata.db` and all book
folders) and CWA configuration separately from PostgreSQL. Test restoring those
volumes together before relying on CWA as the household's ebook library. On
network shares, use CWA's documented network-share mode and prove ingest and
recovery behavior in the deployment-specific compatibility test.

CWA ingest transport (local/shared filesystem, or SFTP for a CWA host that
does not share a filesystem with Family Librarian) is configured independently
of the HTTP(S)/OPDS catalog connection that Family Librarian also needs
against the same CWA instance for ownership lookup and post-ingest
verification. Both are required in every deployment topology, local or
remote: configure the OPDS base URL and account alongside whichever ingest
transport applies, and confirm the OPDS connection test succeeds, not only the
ingest connection test. A deployment with a working ingest transport but no
reachable OPDS endpoint will keep re-acquiring books CWA already has and will
never confirm that an ingested file actually imported successfully.

In **Settings → Publishing**, enter the shared server address under **CWA
connection**. Configure the ingest transport under **Publish ebooks to CWA**
and catalog credentials under **CWA catalog / OPDS**. The publishing switch
requires saved ingest and OPDS settings and a passing combined check. Each
section saves only its own fields and credentials. Ingest, OPDS and Kindle
have independent check results and timestamps; changing a connection or
credential invalidates the checks that depend on it. The ingest check, which
runs when you save, enable, open the page and on the periodic health pass, only
reads: it reaches the destination, signs in and opens the ingest folder, and it
never writes to it, so permission to add files stays **Unverified**. **Test write
access** is the one check that writes (a small temporary file, removed again) and
runs only when an administrator presses it. Neither an ingest check nor a write
probe proves that a book imported, and an OPDS check does not test Kindle.

Audiobookshelf is the initial permanent audiobook store. Back up its persistent
configuration and library volumes separately from PostgreSQL, and test their
restore with the same care. These are initial adapters, not an exclusive list:
each future ebook, audiobook, or combined-library destination must document its
own isolated credentials, import verification, format support, and backup/
recovery procedure.

## Required malware scanner for file acquisition

ClamAV is optional only for deployments that do not acquire or accept ebook or
audiobook files. Once manual upload, a linked-library stage, or an acquisition
provider is enabled, the deployment must configure a required scanner and include
its health in the acquisition readiness check.

An unavailable required scanner fails closed: the host continues catalog search
and request creation, but rejects uploads before accepting file bytes and does
not begin provider downloads or linked-library staging. Existing requests remain
in `WaitingForSecurityScanner` for automatic, auditable backfill after scanner
health recovers. If the scanner fails during ingress, retain the affected file in
quarantine and do not publish it to CWA, Audiobookshelf, a download endpoint, or
a notification.

### ClamAV size and time limits

The shipped `compose.yaml` raises clamd's defaults so large audiobooks scan
successfully. Keep these values if you supply your own ClamAV configuration:

| clamd setting | Value | Why |
| --- | --- | --- |
| `StreamMaxLength`, `MaxFileSize`, `PCREMaxFileSize` | `2000M` | ClamAV cannot scan files over about 2 GB. Family Librarian caps accepted audiobook files at 1996 MiB (`ExternalProviderOutputPolicy`) so every accepted file is scannable. |
| `MaxScanSize` | `4000M` | Bounds total work across archive expansion; keep it above the input limits. |
| `MaxScanTime` | `600000` (ms) | The 120 s default cuts off a 1-2 GB file. Keep it under the 15-minute abandoned-scan threshold. |
| `AlertExceedsMax` | `yes` | A limit hit is reported as `Heuristics.Limits.Exceeded.*`, which Family Librarian treats as a scanner error (held for review), never as malware. |

A file that exceeds a limit, or a scan that cannot finish, stays in Quarantine
with the reason shown on **Security scans**. Administrators can use **Retry
security scan** (queued server-side, so closing the browser does not cancel it)
or **Rescan** for a scan that could not complete. A scan left pending for more
than 15 minutes is treated as abandoned and returned to Quarantine.

## Deploy or upgrade

1. Back up PostgreSQL before changing the image, Compose configuration, or
   application version.
2. Fetch the selected immutable application image/tag and the matching Compose
   configuration.
3. Supply production values through the deployment's secret mechanism. At
   minimum, set the PostgreSQL password and bootstrap credentials if the
   installation has not created an administrator yet. Never commit these
   values.
4. Start the stack:

   ```bash
   docker compose up -d
   ```

5. Confirm the migration job completed and the application is healthy:

   ```bash
   docker compose ps
   docker compose logs migrate
   curl --fail http://localhost:8080/health/live
   curl --fail http://localhost:8080/health/ready
   ```

The `migrate` service is intentionally expected to be exited with status zero.
The application waits for that successful completion and the PostgreSQL health
check. A failed migration is a deployment failure: leave the application
stopped, retain the logs and backup, and investigate before attempting another
upgrade.

EF Core records each applied migration in its migration history table, so the
one-shot job applies only pending migrations. Family Librarian tests the forward
upgrade path from the M5 request-workflow schema to the current schema. As with
all EF Core migrations, do not downgrade a production database casually: a
rollback executes migration `Down` operations and may lose data. See
[Microsoft's migration deployment guidance](https://learn.microsoft.com/ef/core/managing-schemas/migrations/applying).

### Upgrading to Alpha 7.16

1. Record the current image tags and take a PostgreSQL backup. The release adds two
   migrations. One lets an external source that has download history be archived.
   The other marks wrong-copy reports that were already acted on, so they show as
   Resolved.
2. The application and migration images move to .NET 11. No configuration changes
   are needed. A companion provider does not have to be updated at the same time.
3. If you build the image or run the tests from source, install the .NET 11 SDK.
4. Browsers only offer some security functions over HTTPS, and the .NET 11 browser
   loader expects one of them. The application works around that, so a home
   network address over plain HTTP still loads. HTTPS remains the recommendation;
   see [Reverse proxy and secrets](#reverse-proxy-and-secrets).
5. If a rollback is needed, restore the pre-upgrade backup with the previous
   immutable image. Do not reverse these migrations in place.

### Upgrading to Alpha 7.8

1. Record the current image tags and take a PostgreSQL backup. The release adds two
   migrations: `ProviderHoldRelease` and `MultipleKindles`. The provider protocol
   only loosens (`release.format` is now optional), so an existing companion
   provider keeps working.
2. `ProviderHoldRelease` drops the two history columns from `external_providers`
   (the "I restored this source from a backup" flag) and adds
   `request_status_history.is_note`. The dropped flag has no replacement: a source
   no longer needs an administrator to vouch for its history. Provider holds that
   can never be confirmed are now released automatically after 48 hours, with a
   note in the request's history; see the withdrawn-download paragraph in
   [the domain workflows](02-domain-workflows.md).
3. `MultipleKindles` keeps each saved Kindle and its delivery history; see
   [Upgrading to several Kindles per person](#upgrading-to-several-kindles-per-person).
4. If a rollback is needed, restore the pre-upgrade backup with the previous
   immutable image. Do not reverse these migrations in place: the old schema holds
   one Kindle per request, and the dropped columns are not restored with data.

### Upgrading to Alpha 7.7

1. Record the current image tags and take matching backups of PostgreSQL and any
   companion provider's database, configuration and staged files. Keep existing
   downloader jobs and seeding data in place.
2. Upgrade Family Librarian before or together with the reviewed companion
   provider. Alpha 7.7 recognizes an explicit provider policy refusal during
   acquisition submission. Verify each service's health and inspect existing
   approvals and deliveries after migration.
3. Before enabling persistent approvals, verify the provider's shared check
   budget and account grouping. Check approval, withdrawal and recovery in both
   applications. Automatic account capacity is a provider setting that starts
   off for saved-session connections.
4. Enable restricted candidate inspection links only after verifying the actual
   browser ingress, trusted reverse proxy and client ranges. Test an allowed
   network and a denied network. Native release actions and direct provider job
   shortcuts are deferred for this release.

The PostgreSQL migrations add publishing diagnostics and upload context, provider
withdrawal and approval state, reviewed release and account information, and
browser-link settings. If a rollback is needed, pause new acquisitions and
publishing, reconcile any submissions or uploads made since the backup, and use
the previous immutable images with the matching pre-upgrade backups. Restore
PostgreSQL to an empty database using [Restore a backup](#restore-a-backup).

### Catalog evidence migration

The catalog-evidence migration is additive: two new tables (`catalog.source_observations`, `catalog.metadata_claims`) and nullable
columns on existing catalog tables. No existing value is rewritten and nothing is back-filled, so books saved before the upgrade
simply show no provenance. Its `Down` step drops only what it added and so discards every observation and claim written since the
upgrade; after the application has written evidence, recover with a restore from backup or a forward fix, not `Down`.

Catalog writes (resolving a book, an administrator refresh, and the start-up sweep that retires orphaned Works) take a
transaction-scoped PostgreSQL advisory lock, key `(831705, 0)`, with a five-second `lock_timeout`; request creation uses a separate
lock. The lock is released by commit, rollback or the connection ending. A refresh or resolve that cannot get it in time answers
`503` and writes nothing; it is safe to try again. If a commit's reply is lost, the outcome is settled from PostgreSQL's own record of that transaction (`pg_xact_status`, PostgreSQL 13 or later; the bundled image is 17), not from timestamps; where it cannot be settled the request reports an unknown outcome instead of repeating the write. There is no scheduler: metadata is refreshed only when an administrator asks.

## Versions

The running Family Librarian version is shown in the status footer for every
signed-in user. Release images take it from the git tag (`v1.0.0-alpha.5` shows as
`1.0.0-alpha.5`, passed to the Dockerfile as the `APP_VERSION` build argument);
a local build shows the `Version` in `Directory.Build.props`, so bump that value
when you start a new release line.

Each external provider's own version, as declared by its manifest, appears as a
"Version" chip on **Sources**. It refreshes on **Test Connection** and on the
periodic background health check (about every 15 minutes), so a provider
upgrade shows up without any manual step.

## First-time setup for family members

A new member who opens the home page is offered a short **setup guide** (`/welcome`)
for format preferences, Kindle delivery and **Message the Librarian** (the member
name for [Matrix messaging](#matrix-messaging-message-the-librarian)). Every step
can be skipped.

- Only what is set up is offered. The format step appears when audiobooks are
  enabled, Kindle when [Kindle delivery](#targeted-kindle-delivery) is configured,
  and messaging when the Matrix bot connection is enabled. With nothing to offer,
  the guide does not open.
- **Listen to your audiobooks** appears when Audiobookshelf is enabled, its saved
  connection test passes, a suitable phone-facing URL exists, and its public
  login status advertises local or OIDC authentication. The optional step offers
  AudioBooth for iPhone/iPad and Absorb for Android, with locally generated store
  QR codes on wider screens and tappable store links on phones. Members may skip
  installation, skip the step, or continue after reviewing the guide. Completion
  records that the guide was reviewed, not that a phone has authenticated.
- It opens by itself once, and only from the home page; a link to any other page
  goes where it says. **Setup guide** in the settings menu reopens it.
- Afterwards, and for accounts that existed before this feature, a dismissible
  reminder mentions Kindle delivery or messaging that is available but not set up,
  including something you turn on later. Dismissals are saved to the account.

Two cards hold what members are told. Everything in them is visible to **every
signed-in user**, so never enter a password or registration token. Neither card
changes how books are sent or messages delivered.

**Settings → Publishing → Send to Kindle through CWA → Set up Kindle delivery
→ Kindle setup help for family members**

- **Kindle sender address:** the From address in CWA's email settings, which each
  member approves in Amazon. While it is blank, members are told to ask an
  administrator.
- **Amazon store:** a domain such as `amazon.co.uk`, or any pasted link from the
  store; blank means `amazon.com`. Only the form of the address is checked, not
  whether Amazon runs that domain, so open the links shown under the field
  after saving. Amazon can also move its account pages.

**Settings → Communications → Message the Librarian: help for family members**

- **Sign-in instructions** and an optional **help link:** how a person gets a
  messaging account and signs in. This is the place for anything specific to your
  server, such as which single sign-on button to choose and who to ask for access.
  Family Librarian does not create messaging accounts or grant access to them.
- **Messaging server name:** the part after the colon in members' IDs. Blank uses
  the bot ID's. Members then type only their username. This is not the homeserver
  URL above, which only has to work from the container and is never shown.
- **Web app address:** an optional browser client to offer. With the setting
  below on, it is listed last, for people who would rather not install anything.
- **Walk people through installing Element X:** on by default. Phones get open
  and app store buttons. Wider screens get a QR code to scan with a phone, app
  store links and a link to Element's Mac and Windows download. The code and
  **Open Element** button use Element's `mobile.element.io` link, which sends
  your server name to that site. Turn it off if your server cannot be used with
  Element X, which needs Simplified Sliding Sync.

Before inviting the family, walk through the guide once yourself with a new test
account on a real phone.

### Audiobook app setup and sign-in

In **Settings → Publishing → Audiobookshelf**, save the address members can use
from their phones under **Public URL**. A root or subpath is supported. If this
is blank, the guide can reuse an HTTPS API address with a qualified DNS hostname;
single-label, `.internal`, `.local`, IP and plain-HTTP API addresses need an
explicit public URL. Credentials, query strings, fragments and loopback addresses
are never offered by this guide. Check reachability from the phone's network.

Family Librarian reads Audiobookshelf's unauthenticated `/status` on the server;
only the enabled authentication methods and OIDC button label reach members.
Successful results are cached for 30 seconds, failures for 5 seconds, with a
three-second request timeout. When both methods are enabled, the guide prefers
SSO. Local-only installations are told to use their Audiobookshelf credentials.
No Family Librarian password, API token or account list is shared with the apps.

Family Librarian's own OIDC sign-in links by issuer and subject, with its
configured matching claim used as email for initial account matching. That
creates or links **Family Librarian** accounts only. Audiobookshelf and CWA
manage their own OIDC accounts and registration policies separately. Seeing
the audiobook guide does not grant access to Audiobookshelf.

For mobile SSO, an administrator must verify the following outside Family
Librarian; the guide does not change these settings:

1. In **Audiobookshelf → Settings → Authentication**, enable native OIDC against
   the household identity provider. Add `audiobooth://oauth` and `absorb://oauth`
   to **Allowed Mobile Redirect URIs**. These custom schemes belong in ABS.
2. In the identity provider's ABS client, allow the HTTPS callbacks formed from
   the external ABS address: `/auth/openid/callback` and
   `/auth/openid/mobile-redirect` (include the deployment's subpath if used).
   Authentik uses strict authorization redirect entries for these addresses;
   keep its separate logout settings appropriate to its installed version.
3. Check **Match existing users by** before the first SSO login. With username
   matching, ABS usernames must equal Authentik's `preferred_username`; with
   email matching, verify the email values and verification claims. Keep the
   identity provider's stable subject mode. Linking should retain the existing
   account, listening history and restrictions.
4. ABS **Auto Register** can create an account at the first successful OIDC
   login. It is not Family Librarian provisioning. Confirm identity-provider
   application access, default permissions, library/tag restrictions and child
   account access before relying on it. An unmatched login with registration
   disabled needs an administrator; do not create a second unrestricted account
   to work around matching. Disabling a Family Librarian account does not revoke
   a separate ABS account or ABS-issued mobile session.

See the [ABS OIDC documentation](https://audiobookshelf.org/docs/documentation/server-management/oidc-authentication/)
and [Authentik integration guide](https://integrations.goauthentik.io/media/audiobookshelf/).
The public status cannot establish the configured issuer, registration policy,
matching rule, mobile allowlist or a particular member's permissions. Members
are therefore told to ask the librarian if they lack access or sign-in fails.

Before inviting members, test both apps on real devices: store installation,
browser-to-app SSO return, an existing restricted account retaining its ID and
permissions, the intended first-login registration policy, offline downloads
and listening-progress sync. These external app and identity-provider flows
are not proven by Family Librarian's automated UI tests.

## Chat assistant

Chat lets signed-in members ask for books in plain language, on the web or by
messaging the Matrix bot. It is off on a new installation.

An administrator opens **Settings → Chat assistant** (`/settings/chat`) and turns
on **Web chat**, **Matrix chat**, or both. The change applies to the next message
without a restart, and **Chat** appears in the menu while web chat is on.

- Matrix chat also needs the Matrix bot connection below, and each member needs to
  link their own Matrix ID.
- Chat works without AI. Setting up AI models does not turn chat on.

For automated lab and test installations only, `Conversation__Enabled=true` with
`Conversation__WebEnabled=true` or `Conversation__MatrixEnabled=true` presets the
switches. These apply only until a choice is saved on the settings page.

## Search by cover photo

Members can choose **Use a cover photo** on the Search page to find a book from a
picture of its cover. The button is hidden until an administrator sets it up.

Open **Settings → AI models** (`/admin/model-gateway`), turn on **Identify books
from cover images**, and choose a model that can read pictures. Chat does not
need to be on.

If the role uses a cloud model, the photo leaves your server. The button then
also needs:

- **Allow roles to use cloud models**;
- the permission below it, which covers details from downloaded files and cover
  photos; and
- cloud daily request and token limits above zero.

Photos are never stored. The browser sends a smaller copy without embedded
details such as location. Some browsers cannot open an iPhone's HEIC photos;
choosing a JPEG works everywhere.

With **web chat** on, the same setting adds a camera button to **Chat**, where a
member can write a question with the photo. The Search page and Chat share a limit
of 10 photos a minute per member.

Members can also send a photo to the bot when **Matrix chat** is on; see
[Matrix messaging](#matrix-messaging-message-the-librarian). If photos are not
set up, the bot asks for the title instead. The homeserver must support Matrix
1.11 or later (authenticated media). Photos are answered in turn with other chat
messages, so a slow model also delays replies to other members.

## Matrix messaging (Message the Librarian)

Members see this feature as **Message the Librarian**; administrator pages call it
Matrix. Matrix is an optional second notification channel beside SMTP. Every notification
Family Librarian sends reaches a member through each channel they have set up.
Nothing here is required; local sign-in and SMTP keep working without it.

### Administrator setup

1. Create a dedicated Matrix account for Family Librarian on your homeserver
   (not a person's own account) and generate an access token for it, for example
   in Element under **Settings → Help & About → Advanced**.
2. Open **Settings → Communications** and fill in the **Matrix bot connection**
   card: the homeserver URL (for example `https://matrix.example.org`), the bot's Matrix ID,
   and the access token. The token is encrypted at rest like the SMTP password and
   is never shown again; leave the field blank to keep the stored one.
3. Choose **Save settings**, then turn the card's switch on. If the saved
   settings have not passed a connection test, turning the switch on runs one
   first; it only signs the bot in and does not message anyone. If it fails, the
   switch stays off and shows why. **Test Matrix connection** checks the values on
   screen at any time.
4. To let people chat with the bot, also turn on **Matrix chat** under
   **Settings → Chat assistant**. This is a separate switch.
5. Fill in **Message the Librarian: help for family members** on the same page; see
   [First-time setup](#first-time-setup-for-family-members).

The bot account must be able to open direct-message rooms with your members and
receive replies, so do not restrict it to a closed room list. Use a homeserver
reachable from the Family Librarian container.

### Member setup and use

Each member opens **Settings → Message the Librarian** (`/settings/matrix`), or
reaches the same steps in the setup guide. They sign in to their messaging app
first, since a new account may not exist until then, choose **I've signed in**,
enter their username (a full ID also works), and choose **Send my code**. The bot
starts a conversation and sends a one-time code. Accepting that invitation and
replying with the code completes the connection, and the page updates by itself.
Each new code comes in a new conversation, so use the newest invitation. The bot
only reads conversations it started, and cannot read encrypted messages. A member
can send **5 codes in any 15 minutes**; after that the page says the limit is
reached and how long to wait, and the newest code already received still works.
Only sends that reach the homeserver count, and a restart clears the count.
**Disconnect messaging** removes the connection.

With Matrix chat on, a member can send a photo of a book cover to find the book,
with a question as its caption if they like: "how many books are in this series?".
One photo per book works best. Photos in encrypted conversations cannot be read.

Once linked, notifications arrive as chat messages. A "did your book arrive?"
question after a Kindle send can be answered by replying `yes` or `no` in chat
instead of the web page; answering twice is harmless. A bare reply answers the
latest question only, so when a book went to several Kindles, confirm the others
on the web page. Quiet hours, which hold
these messages overnight, are described under
[Reverse proxy and secrets](#reverse-proxy-and-secrets). Administrator human-check
alerts also use this channel.

### Troubleshooting

- **Test fails:** check the homeserver URL (include `https://`), that the Bot
  Matrix ID matches the token's account, and that the token has not been logged out.
- **No verification code arrives:** the member must accept the bot's invitation;
  confirm the username, and the messaging server name in the help card. A new
  account must have signed in at least once.
- **The code gets no answer:** the reply must go in the conversation the bot
  started (the newest one), not in a conversation the member started. If the
  conversation is encrypted the bot says it cannot read it; if your server
  encrypts new direct messages by default, turn that off for the bot's rooms.
- **Replies are ignored:** replies are matched from the bot's sync loop; confirm the
  Matrix bot connection is still enabled and the application log shows no sync errors.

## Hardcover metadata provider

Hardcover is an optional book-information source that adds series, author, and
edition details. It does not download files.

Hardcover has no application-level API key, so Family Librarian uses an
**administrator's own personal access token** for household lookups. Individual
members do not need Hardcover accounts.

1. Sign in to Hardcover and create a token on its API settings page.
2. Grant only the `read:catalog:search` and `read:catalog:data` scopes. Do not
   grant `all`; that gives full account access this integration never uses.
3. In Family Librarian open **Metadata providers**, paste the token into the
   Hardcover entry, save, and enable it. The token is encrypted at rest and
   included in database backups.
4. Use **Test connection** to confirm it works.

Hardcover's free tier allows about 5,000 requests per day. Family Librarian
caches lookups and backs off when Hardcover returns a rate-limit response, so a
busy day degrades to the other metadata providers rather than failing searches.
Placeholder or compilation entries in Hardcover's community catalog are filtered
out. Series memberships and completion status feed the **Following** page.

You can disable Hardcover at boot with `MetadataProviders__Hardcover__Enabled=false`.

## Targeted Kindle delivery

Family Librarian uses CWA to send a specific library book to the opted-in
recipient. CWA library availability, submission to CWA, and arrival on a
Kindle are separate facts. CWA's SMTP settings send books; Family Librarian's
Communications SMTP settings serve a different purpose.

### Administrator setup

1. Configure CWA's mail server under its administrator email settings, including
   the provider's required encryption and authentication. Check CWA's email test
   and task/log output. Keep CWA **Auto-Send disabled for every relevant user**:
   its automatic distribution on import would bypass Family Librarian's per-user
   intent and attempt history. See the upstream [CWA email and Auto-Send
   guide](https://github.com/crocodilestick/Calibre-Web-Automated/wiki/Auto-Send-System).
2. Create a dedicated CWA login for Family Librarian. It does not need admin
   privileges. Grant **Allow Downloads**, access to the intended books, and
   **Allow additional eReader email addresses** so the request's recipient can
   differ from the service account's own saved address. These checks are
   enforced by CWA's [targeted-send route](https://github.com/crocodilestick/Calibre-Web-Automated/blob/main/cps/web.py).
   Labels vary by installed CWA release; verify those permissions after an upgrade.
3. In Family Librarian **Publishing settings**, save the site root under **CWA
   connection**. Open **Send to Kindle through CWA → Set up Kindle delivery**
   and save the dedicated service account username/password. This save changes
   only the Kindle account. Catalog OPDS credentials are separate.
   CWA ingest configuration is also separate from sending an existing book.
   The e-reader account requires a reachable form-login endpoint; an interactive
   SSO-only login is not sufficient for this integration.
   Until Kindle is enabled with a saved base URL, username and password, **Ebook delivery**
   says Kindle delivery isn't available: users can't add a Kindle address or
   run the sign-in test, and book pages offer no Kindle sends. An address saved
   earlier is kept and can still be edited or disabled.
4. In that Kindle section, fill in **Kindle setup help for family members**; see
   [First-time setup](#first-time-setup-for-family-members).
5. Use **Test service sign-in** in the Kindle section to verify saved credentials,
   then enable **Send to Kindle**. Enabling also checks the saved sign-in.
   This does not verify send permissions, mail delivery, or on-device arrival.
   Make the first actual send with one intended recipient and one suitable book,
   then confirm it on the device before broad use.

The Kindle switch is independent of ebook publishing and is enforced by the
host when determining availability and dispatching a send. Turning it off
retains credentials, member targets and attempt history; new sends are refused.
An already dispatched CWA mail task cannot be recalled by turning the switch
off. New installations start with Kindle off. The upgrade preserves availability
for installations that already had all three required Kindle connection fields;
it does not label those credentials as tested. The setup checklist marks CWA
mail configuration, permissions and Amazon approval as manual checks. The
background health check tests sign-in for enabled Kindle delivery even when
ebook publishing is off, and never sends a book.

### Recipient setup and use

The setup guide and **Ebook delivery** walk members through this, using the sender
address and Amazon store from **Kindle setup help**. Find the device's
Send-to-Kindle address in Amazon's Content and Devices / Personal Document
Settings. Add the **CWA outgoing sender address** to Amazon's approved
personal-document senders. Add the Kindle address in Family Librarian **Ebook
delivery**. Each Kindle device or Kindle app has its own address: add up to ten,
give them names, and turn **Send my ebook requests here by default** on for every
one that should normally receive a book. Family Librarian
cannot check that Amazon accepted the sender; only an arriving book shows that.
Amazon
lists EPUB among supported document formats; an unsupported or protected book
may still fail. Follow [Amazon's sending instructions](https://digprjsurvey.amazon.co.uk/csad/help/node/G5WYD9SAF7PGXRNA)
and [error guidance](https://digprjsurvey.amazon.co.uk/csad/help/node/T48rsVm3gY7KeGkKUk).

Choose Kindle delivery when requesting an ebook, or use **Send to Kindle** on
an existing library book. With several Kindles, tick the ones that should get it;
each is sent to, tracked and confirmed separately. Open **My Kindle deliveries** to inspect all attempts,
including sends without an acquisition request. Answer **Received** or **Not
received** after a submitted send. Reporting missing does not itself resend.
A notification opens that specific delivery; superseded attempts link to the
latest one. Repeated retry commands on an old attempt cannot create another send.

A Kindle can be switched off, which keeps it for later, or **deleted** under
**Ebook delivery** (administrators: **Accounts**). Deleting erases the
address and stops anything still waiting to go to it. It cannot be undone; add the
address again to use it. Past deliveries stay in history under the Kindle's name,
offer no retry or resend, and leave current publishing work unless a send is
still in progress.

### Troubleshooting and support

| Displayed state | Meaning and next step |
| --- | --- |
| Waiting to send / Sending | Durable work exists. The worker recovers pending work at startup and every five minutes. |
| Delivery failed | Read the reason. Login/configuration problems require correction; safely retryable failures show their earliest retry time or exhaustion. Recipient eligibility is rechecked before dispatch. |
| Sent — receipt unconfirmed | CWA acknowledged the queued submission. Check CWA's mail task/logs, Amazon rejection/verification messages, the approved sender and recipient address, and the device's connectivity/sync. This is not proof of successful SMTP delivery or arrival. An administrator can choose **Resend to Kindle**, then **Confirm resend** after checking for a possible duplicate. |
| Sent, but not received | The recipient reported missing. The latest attempt offers Retry to the owner and administrator after investigating the cause. |
| Received | The recipient confirmed arrival; no retry is offered. |
| Send outcome unknown | Submission may have succeeded. Check receipt and CWA activity before choosing a resend and confirming the possible duplicate (**Resend to Kindle** in Publishing activity). This state never automatically retries. |
| Cancelled / Superseded | No send will be resumed from that row. Inspect the latest attempt and current target/account/participation settings. |

#### Audiobookshelf deliveries that need review

A delivery is **Needs review** when an upload may have reached Audiobookshelf but the answer was lost (a timeout, a dropped
connection, a server error) or could not be trusted. Nothing is uploaded again by itself. **Recheck** looks for the item in the
library, and only an item stored in exactly the folder that upload created, in the library and folder it was sent to, counts: the
same title elsewhere does not. If the server address, library or upload folder has been changed since, or the title or author
contains characters Audiobookshelf may rewrite in a folder name, or the library listing cannot be read completely, the delivery stays
held and says why; restore the original destination and Recheck, or check Audiobookshelf yourself. A delivery recorded before the
upload's destination was kept (an older "uploading" row) is held the same way. **Retry publishing…** uploads again only after you
confirm a possible duplicate, only to the original destination, and only if the library is read completely and holds no such item.

Use **Check upload status** on an uploading row to check for an interrupted upload. For **Needs review**, use **Link existing
audiobook** when you have found the correct edition in Audiobookshelf. Copy the item ID from its address and confirm you checked
the edition. FL reads that specific item and checks the destination library and folder, playable audio, title, author and accepted
language before marking the delivery complete. For an older delivery without a recorded upload destination, FL uses the currently
configured library and folder. If the item cannot be verified, the delivery stays held and the trusted files are retained. Linking
an item sends no upload to Audiobookshelf.

Only one publisher may work on an asset or bundle at a time, across hosts that share the database: an upload in progress on another
host is left alone, and an "uploading" delivery nobody is working on is held for review rather than guessed at. This uses a
PostgreSQL session lock, so the application must connect to PostgreSQL directly (a transaction-mode connection pooler such as
PgBouncer does not keep it). If the database connection is lost during an upload, the delivery can be held for review while the
upload finishes; Recheck then finds it.

**Publishing activity** has two parts. **Current work** lists everything not yet
resolved, in full and never paged or filtered: a CWA import that is not yet
available, an Audiobookshelf delivery that is waiting, failed or held for review,
and a Kindle delivery whose latest attempt is waiting, failed, of unknown outcome
or reported missing. **Publishing history** lists finished publishing below it,
newest first, 25 records per page with 25, 50 and 100 as the choices, and can be
filtered by destination, status (Available, Delivered, Received, Sent — receipt
unconfirmed, Cancelled) and title. The host counts, filters and pages in the
database, so a long history costs one page, not the whole table. Paging and
filtering only change what is shown: nothing is deleted or hidden from current
work, and the retention of publishing records is unchanged. A Kindle send CWA
accepted whose arrival nobody has confirmed counts as finished, so it is found in
the history (filter **Sent — receipt unconfirmed**, or search its title), where
**Resend to Kindle** remains available.

In **Publishing activity → Ebooks → Kindle**, administrators see the stored book
title (or library reference for older untitled rows), recipient identity, attempt
number, submission and receipt states, receipt time, supersession and automatic
retry timing/exhaustion. **Send details and attempt history** includes earlier
attempts and their failures, queued/started/completed times, format, conversion
choice and library reference. The current saved Kindle address is shown for
support; historical attempts did not retain the address used, so it is not proof
of a past send's destination. CWA's later SMTP task outcome is not available to
Family Librarian. A `Name or service not known` mail-task error points to hostname
resolution: check CWA's SMTP hostname and DNS from its container before retrying.
Only the latest eligible attempt offers Retry or Resend. Confirmed receipt is
never overwritten by an administrator's resend. Open
pages refresh on committed delivery changes and reconnect; one participant's
receipt does not broadcast to other participants of the shared request.

Live health checks update publishing status without replacing unsaved form
values. Save explicitly to apply a draft; reload the page to load configuration
changes made by another administrator.

Existing-copy matching is not a suitability guarantee. The current path does
not establish edition, language, DRM or conversion suitability. Resolve those
requirements before reusing a questionable copy; sending or receiving a test
book does not establish that every matched copy is suitable.

### Kindle delivery upgrade and interrupted sends

`HardenKindleDelivery` preserves existing delivery rows and IDs, assigns a
stable delivery identity, and normalizes attempt numbers before enforcing
unique initial request/user deliveries and unique attempt numbers. Legacy
standalone history is grouped per user, target, provider and external book;
new standalone sends have independent delivery identities.

Earlier retryable failures could represent accepted sends whose acknowledgement
was lost. The migration changes those rows to `SubmissionUnknown` and stops
automatic resends. After upgrading, review the **Ebooks → Kindle** queue in
Admin → Library publishing. For an unknown submission, check whether the book
arrived before choosing **Resend (may create a duplicate)**. Known configuration
failures retain the ordinary Retry action after the configuration is corrected.

The worker runs at startup and every five minutes. It releases saved eligible
intent for already verified ebooks and resumes Pending attempts. Superseded
legacy Pending rows are cancelled instead of dispatched. Submitting
attempts older than five minutes become unknown and require review; restarting
the host never automatically repeats those uncertain sends. A missing receipt
confirmation notification alone is not evidence that delivery failed.

### Upgrading to several Kindles per person

The `MultipleKindles` migration keeps every saved Kindle, its default setting,
delivery history and the Kindle each existing request had chosen. Take a backup
before upgrading. To go back, restore that backup with the previous image: the
old schema holds one Kindle per request, so reversing the migration in place
drops extra choices and is refused once two Kindles have been sent the same
request.

## Back up PostgreSQL

Use the versioned full-backup tooling in `scripts/backups/` for every normal
backup. It creates an atomic, permission-restricted backup set containing the
PostgreSQL custom-format dump, selected CWA/Audiobookshelf configuration and
library archives, a versioned manifest, and SHA-256 checksums. The PostgreSQL
password stays inside the Compose container rather than appearing in shell
history.

Copy `scripts/backups/backup.env.example` to a directory outside the repository
that only the backup operator can read. Configure each installed permanent
library as `directories` and supply the host-visible configuration and library
paths; set a library to `disabled` only when that integration is not installed.
The secret recovery reference is a runbook/secret-manager identifier, never a
raw certificate, password, or access token.

```bash
install -d -m 700 /etc/family-librarian
cp scripts/backups/backup.env.example /etc/family-librarian/backup.env
chmod 600 /etc/family-librarian/backup.env
# Edit the copied file, then create and verify a backup set:
scripts/backups/create-backup.sh --config /etc/family-librarian/backup.env
scripts/backups/verify-backup.sh --backup /var/backups/family-librarian/family-librarian-YYYYMMDDTHHMMSSZ
```

The scripts intentionally run on the deployment host rather than inside the web
container. A web-container scheduler would need Docker-daemon access to run
`pg_dump` and reach arbitrary CWA/Audiobookshelf directories, effectively
granting the browser-facing app host-level control. For a remote library, mount
or otherwise expose the directories through a trusted host path, or use that
library's own backup facility and do not call the resulting set complete until
it is included and verified.

Protect every backup set with the same care as the database: it contains account
emails, request history, provider configuration ciphertext, and the persisted
Data Protection key ring. Store at least one encrypted copy away from the host
running the application, and verify restores periodically.

### Schedule daily or weekly backups

The scheduler is opt-in and host-managed. Generate the cron line for the chosen
frequency, inspect it, then add it to the backup operator's crontab. Daily runs
at 02:15 local server time; weekly runs at 02:15 every Sunday. The script only
prints a line—it never edits a crontab itself.

```bash
scripts/backups/print-cron-entry.sh \
  --frequency daily \
  --repository /srv/family-librarian \
  --config /etc/family-librarian/backup.env \
  --log /var/log/family-librarian-backup.log

# Use --frequency weekly for the weekly alternative.
```

Test a backup manually before enabling a schedule, monitor the generated log,
and arrange off-host replication/encryption separately. Scheduling a backup is
not evidence that it can be restored.

The Compose volume is durable only while the Docker volume exists. `docker
compose down` preserves it; `docker compose down -v` destroys it. Do not use
the latter as an upgrade or troubleshooting step unless a complete local reset
is intended.

## Restore a backup

Restoring replaces PostgreSQL. The restore tooling requires an explicit
`--confirm-replace-postgres`, verifies every checksum first, and refuses to
write CWA/Audiobookshelf data into a non-empty target directory. Stop the
external CWA/Audiobookshelf services before restoring their files; the script
does not control containers outside this Compose project.

```bash
scripts/backups/restore-backup.sh \
  --backup /var/backups/family-librarian/family-librarian-YYYYMMDDTHHMMSSZ \
  --confirm-replace-postgres \
  --cwa-configuration-target /srv/restore/cwa-config \
  --cwa-library-target /srv/restore/cwa-library \
  --audiobookshelf-configuration-target /srv/restore/audiobookshelf-config \
  --audiobookshelf-library-target /srv/restore/audiobookshelf-library
```

Restore into an empty PostgreSQL database (a new volume or a freshly created database). `pg_restore --clean` only drops
objects that are in the dump, so restoring an older backup over a database that already has newer tables fails (for example,
it cannot drop `catalog.works` while the evidence tables, added later, still reference it); the restore then needs a clean
target, after which the migration job brings the schema forward again.

Omit a destination pair only if the backup manifest records that integration as
disabled. The destination directories must be new or empty; after the restore,
attach them to the appropriate external services according to their own
deployment documentation. Use a backup created from the same PostgreSQL major
version or a compatible newer `pg_restore` client. The script starts the
one-shot migration job and Family Librarian, but do not reopen the deployment
until the migration logs and both health endpoints have passed.

## Initial-product full backup and recovery milestone

The backup/restore tooling above implements the repeatable backup-set format,
integrity verification, explicit PostgreSQL replacement, and safe external-file
restore targets. It is not a completed recovery milestone until an operator has
configured it for the real household topology and proved a disposable restore.
Before Family Librarian's initial product is considered complete, the operator
must be able to create and restore a full backup covering:

- PostgreSQL, including the persisted Data Protection key ring and stored
  configuration ciphertext;
- CWA configuration and its complete Calibre library;
- Audiobookshelf configuration and its complete library; and
- the deployment-specific secret and certificate recovery procedure, without
  placing raw secrets in the backup manifest or repository.

The shipped procedure or tooling must identify the component versions and
backup time, preserve integrity information, and be proven by restoring all
components together in a disposable environment. The recovery proof includes
the migration job and health checks, one CWA ownership/OPDS lookup, and one
Audiobookshelf library lookup. A settings-only archive may speed up development
or lab setup, but it is not a substitute for this full recovery capability.

## Reverse proxy and secrets

Place a TLS-terminating reverse proxy in front of port 8080 for an internet
reachable deployment. The application uses cookie authentication, so ensure the
proxy forwards the canonical scheme and host and does not cache API responses.
Use the public HTTPS URL consistently in browser bookmarks and, when optional
OIDC is enabled, in the registered callback and sign-out URIs.

Set `ReverseProxy__TrustedNetworks` to the proxy's own address or network in
CIDR notation. The forwarded-headers middleware only honors `X-Forwarded-For`/
`X-Forwarded-Proto` from an address in that list — unconfigured, only loopback
is trusted, so a proxy running elsewhere (a separate host, a separate
container) is silently ignored rather than trusted by default. Do not point
this at a network wider than the actual proxy: any address inside it can then
spoof its own client IP into request logs and the invitation rate limiter's
per-caller partitioning.

Browser networks for restricted source inspection are configured separately in
**Settings → Sources → Browser link settings**. Enter the actual administrator
browser IPv4 or IPv6 CIDRs, enable the restriction on the intended registration,
and review its exact inspection page prefix. Empty browser ranges keep restricted
links closed. Behind a reverse proxy the gate accepts one forwarded client IP
from a known immediate proxy, which must replace the inbound client header with
the address it observes. Verify the ingress and direct-access paths before
enabling this policy. The check uses the client address FL sees and cannot
establish which route the browser uses for external traffic.

**Trust my home connection automatically** does not count the gateway of FL's own
container or host as local. With Docker Desktop, and some other Docker setups,
every browser that uses the published port arrives from that gateway, including
browsers outside the home. Put a reverse proxy in front as described above, or
list the gateway as a trusted network only when nobody outside can reach the port.
FL cannot detect another machine or container that relays visitors without a
forwarded header, so leave the setting off in that case.

Set `RemoteView__AllowedOrigins__0` (and `__1`, `__2`, ... for more than one)
to this deployment's own public HTTPS origin(s) before enabling any
provider's administrator-brokered remote view (HUMAN-ACQ-1 Phase 3).
WebSocket upgrades are accepted only from an origin in this list —
unconfigured, every upgrade is rejected, never "any origin," to close the
cross-site WebSocket hijacking gap the framework's own default otherwise
leaves open. This mirrors `ReverseProxy__TrustedNetworks` immediately above:
both fail closed until explicitly set for the real deployment topology.

Set `Interaction__PublicOrigin` to this deployment's own public HTTPS origin
(e.g. `https://fl.example.com`, no path/query/fragment) to enable HUMAN-ACQ-1's
Matrix verification alert — the magic link an administrator taps from chat to
open a provider's remote-verification view without signing in first. It must
also already be listed in `RemoteView__AllowedOrigins` above: the magic-link
page opens the same brokered WebSocket, so an origin the WebSocket upgrade
would reject can never actually work, and the application refuses to start if
the two settings disagree. Left unset, the application still starts normally
— it only disables this one alert (a warning is logged at startup) — every
other notification path and the existing in-app "needs you" queue keep
working. `http` is accepted only in the Development environment.

The same origin lets a Matrix chat answer about a book or series already in the
family catalog end with one "Open in Family Librarian" link to that record's
page (`/works/…` or `/series/…`). The link is built only from the catalog's own
id, never from a metadata source, and opening it still requires signing in.
Without `Interaction__PublicOrigin`, chat answers in Matrix carry no links; the
web chat always links saved records.

Each administrator connects their own account at **Settings → Message the
Librarian** (`/settings/matrix`) to receive this alert; an administrator with no
verified connection simply receives none.

Any user can set quiet hours (a time zone and daily window) at **Settings →
Quiet hours** (`/settings/quiet-hours`). Their queued email and Matrix
notifications, and an administrator's verification alerts, wait until the window
ends instead of being dropped. Books are still found and delivered, including
Kindle sends, and in-app notifications are unaffected. Messages a user is waiting
for, such as a messaging code or a chat reply, are not held. A
typed Matrix "yes", "no", "take" or "keep looking" only answers a message that
has already been sent. The page is disabled until email or Matrix delivery is
switched on.

**My Kindle deliveries** appears in the side menu once Kindle delivery is set up,
or for a user who already has delivery history. **Settings → Format preferences**
(`/settings/formats`) sets which formats a user's request forms start with
(ebook, audiobook or both) and their audiobook narration choice; choices for a
format that isn't set up are disabled. Chat requests still state their format.

Until an administrator saves a homeserver and access token and enables Matrix
under **Communications**, that page says messaging isn't available and nobody
can start a connection. An existing one is kept and can still be removed.

Keep PostgreSQL credentials, bootstrap credentials, OIDC secrets, and provider
credentials outside the repository. Provider credentials entered through the
administrator UI are encrypted using the persisted Data Protection key ring in
PostgreSQL; that is why a database backup is required for both credential and
session continuity after recovery.

Set `DataProtection__KeyEncryptionCertificate__Path` (and `__Password` if the
PFX is protected) to encrypt that key ring at rest. Without it, the key ring
itself is stored in PostgreSQL unencrypted — meaning the credentials it
protects and the key that unlocks them live in the same backup, which makes
the encryption decorative against anyone who obtains one. The application logs
a warning at startup when this is unset rather than refusing to start, since a
first deployment has no certificate to provide yet; treat that warning as a
todo, not routine output, once real provider credentials are in use.

## Settings-only archive

An administrator can create an encrypted settings-only archive from **Settings
backup** in the application. It contains current integration, provider, OIDC,
acquisition-policy and family setup-help configuration, including Data Protection
ciphertext for the supported credentials. **Excluded:** CWA e-reader service-account
username/password, the Matrix bot connection, personal Kindle targets, members'
setup progress and all delivery/receipt history.
After import, re-enter the service credentials in Publishing settings and have
users set up their Kindle addresses again. The service sign-in test only checks
login; verify an intended book send separately. It does not contain accounts,
catalogue data, requests, audit history, notifications, jobs, files, or the
Data Protection key ring. It is not a replacement for the PostgreSQL backup
and restore procedure above. Older settings archives may include the removed
Family Librarian private-egress gateway section. Import ignores that section;
external providers manage their own Internet routes. The schema migration drops
the old FL gateway settings and per-provider policy columns.

Import is intentionally create-only: use it only to seed a fresh instance with
none of those settings configured. Before import, the target validates that all
credential ciphertext can be opened by its Data Protection key ring. An archive
with secrets can therefore be imported only when the target has the matching
key ring; copying only the key-encryption certificate is not sufficient. Keep
the archive and passphrase separate, restrict access to both, and use the full
PostgreSQL backup for disaster recovery or a complete migration.
