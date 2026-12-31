# Changelog

All notable changes to Family Librarian are documented here. Newest release at the top.

## [Unreleased]

### Changes

- **Use a cover photo** on the Search page finds a book from a picture of its cover. The title and author are read from
  the photo and searched like any typed search. It works with Chat off.
  - It appears after an administrator turns on **Identify books from cover images** under **AI models**, using a model
    that can read pictures. See [Search by cover photo](docs/06-deployment-and-recovery.md#search-by-cover-photo).
  - Photos are never stored, and location details are removed before the photo leaves the browser.
- Members can also send a photo of a book cover to the Librarian in Matrix chat, or attach one with the camera button in
  web **Chat**. It needs that chat turned on and the same **AI models** setting.
  - Write a question with the photo, such as "list this series", "how many books are in this series?", "what else has
    this author written?" or "do we have this?", and it is answered when the photo clearly matches one book. Otherwise you
    pick the book first.
  - "Get the audiobook" always waits for you to pick the book. A photo alone never requests anything.
  - A cloud model also needs the existing permission to send file details to cloud models. That permission now says it
    covers cover photos; if you already turned it on, it applies to them too.
- In chat, "how many are in this series?" and "what else has this author written?" now work after any book you looked up,
  with or without a photo.

### Fixes

- A chat list with one book no longer suggests "details 2".
- A malformed message in a Matrix room can no longer stop the bot from reading the messages after it.

## [v1.0.0-alpha.7.16] — 2026-12-30

Sources you have used can now be removed, held ebooks can be downloaded for review, and the application moves to
.NET 11. The database is upgraded, so back it up first: see
[Upgrading to Alpha 7.16](docs/06-deployment-and-recovery.md#upgrading-to-alpha-716).

### Fixes

- **Remove provider** works for a source you have downloaded from. The source is switched off, its stored key is
  deleted, and it moves to **Archived sources** on the Sources page, so your download history stays readable.
  Before, such a source could only be switched off and stayed in the list for good.
  - A source nothing was downloaded from is deleted, as before.
  - A source with a download still in progress cannot be removed until that download finishes or is cancelled.
  - Registering the same provider id again brings an archived source back with its history. It starts with default
    settings, switched off and without a key.
- A wrong-copy report that has been acted on shows as **Resolved** instead of **Cancelled**, including reports
  handled before this update. Request lists label each one **Wrong-copy report**.
- A damaged EPUB whose contents fail their checksums is rejected.

### Changes

- Administrators can use **Download for review** in **Security scans** to inspect an
  ebook on their own device after it passes security checks. The ebook stays on
  identity hold while they review it.
- Family Librarian runs on .NET 11. The release image includes it, so there is nothing to install. Building from
  source needs the .NET 11 SDK. Opening the application over plain HTTP on your network still works.

## [v1.0.0-alpha.7.15] — 2026-12-29

Searches give slow sources more time to respond. No database upgrade.
FLP-Fetch 0.51.6 is recommended for faster searches with many results.

### Fixes

- The **Files** section on the admin request page shows when it is searching for copies.
  Live updates to the same request let the search finish.
- The request page warns when a search fails or a source does not answer. It shows any
  copies found by other sources and tells you how to retry.
- Each search variant in a background recheck gets its own time limit, so a slow early
  search leaves time for later variants within the overall limit.

## [v1.0.0-alpha.7.14] — 2026-12-28

Plain book titles, fewer repeated searches, English search results, and source
warnings that mean something. No database upgrade. FLP-Fetch 0.51.5 is
recommended; either app can be updated first.

### Fixes

- A book is shown and saved under its own title, not one printing's packaging such as "Movie Tie-in Edition".
  Books already saved keep their title until you edit it.
- A search card no longer takes its title from an unlabelled edition with another name, or calls a book with
  English editions "Dutch" or another language.
- A source search sends every ISBN at once instead of searching the same title once for each. Extra titles are
  searched only when they could find the book.
- Source warnings count only sources that are switched on and have a problem of their own. A book whose copy
  failed is no longer counted against its source, and the Tasks page lists the sources it counts.
- A source that is switched off no longer shows the result of its last check, and its **Test** button is off.

### Changes

- Search shows English results, and those with no stated language. **Include other languages** shows the rest.
- An administrator can change a book's title from the request page. Waiting requests are then searched again.

## [v1.0.0-alpha.7.13] — 2026-12-17

Fixes for choosing and following copies that need approval. Update FLP-Fetch to
0.51.4 at the same time. No database upgrade.

### Fixes

- A download the source has finished but that cannot be collected now says "Finished, not collected" and why,
  instead of "Confirming with source". It is still tried again.
- A copy's card links to the source's record, and no longer prints "Unknown" for a title the source did not send.
- A copy whose received file was removed, rejected or marked as the wrong book now shows "Not used" and no longer
  blocks the other copies, including while those wait for approval.
- While another copy of a format is in progress, the other copies keep their download button, disabled, with a
  tooltip saying why. It used to be hidden.
- The warning asking you to choose a copy now clears once you have chosen one. It returns if that copy fails or is
  withdrawn.

## [v1.0.0-alpha.7.12] — 2026-12-16

Copies that need approval show what can be downloaded, take one press when they
cannot count against the account, and pause instead of failing when the source
does not allow them in time. Replacing a wrong copy works from the original request.

The database is upgraded, so back it up first. Update a companion provider that
needs approvals at the same time.

### Changes

- **A copy that is not allowed to download in time is now paused, not ended.**
  Its card and the request show **Paused** with **Resume waiting** and cancel, and
  administrators are told once, in the app and by email or Matrix. The provider
  decides how long to wait, and must support pausing.
- **The "Ask me when a restricted copy exists" switch saves as soon as it is
  clicked**, with no Save button, and its explanation now says that the ordinary
  copy is held even when the restricted one cannot be downloaded yet.
- **Administrators are told by email and Matrix when an approval ends.** It
  was only shown inside Family Librarian. Each administrator gets it through the
  channels set up for them, after their quiet hours. The change and its alert are
  saved together, so a restart between them can no longer lose the alert. A
  source's own words are repeated as one short line, and left out if they contain
  a link.
- **Administrators are told when a waiting copy can be chosen again.** If a
  source could not offer a copy for a while, for example because the account was
  at its unsatisfied limit, one alert per request says when it can be approved or
  resumed. Nothing is approved by itself.
- **Trust your home connection for source links.** Under the browser link
  settings, an administrator can turn on **Trust my home connection
  automatically**: browsers on the local network, or coming from the home
  address a source reports, may then open restricted source links without a
  typed network list. It is off until you turn it on, and the settings say
  whether your current browser is trusted. A VPN or proxy that reaches Family
  Librarian from a local address counts as local. The server's own network
  gateway does not, because Docker can make every visitor, outside ones
  included, appear to come from it.
- **VIP status on source accounts.** When a source reports it, the account
  information shows whether the account is VIP and when that ends.
- **Copies that need your approval show what can be downloaded.** Each copy is
  marked "Downloadable" or "Not downloadable yet", downloadable ones are listed
  first, and copies blocked by the source's policy are listed openly below them.
  One button does the rest: **Download**, or **Download when available**. It
  asks the source and approves only a choice that cannot count against the
  account, so no separate review and tick is needed. A choice that counts still
  waits on the copy's card, and so does one where the source asks you to confirm
  something, so nothing is agreed to that you were not shown. The
  companion provider needs its matching update for one press to approve.
- **Ratio before you choose.** A copy that could count against the account shows
  what the ratio would become, with a warning when it would drop below 1.0. It
  appears when the source reports one account and its upload and download totals.
- **Fix a wrong copy from the user's request.** An administrator can remove a
  delivered copy that is the wrong book and search again, on the request of the
  person who asked for it. From that book's record, the administrator is sent
  to that request instead of filing a report under their own name, including
  from the page opened from search results.
- **Requesters are told when a wrong copy is removed**, whether they reported it
  or an administrator found it.
- **One box instead of a list of reasons.** A book in the library has two
  actions: **Wrong book?**, which asks what is wrong and can be approved as a
  replacement, and **Need a different version?**, which the librarian handles by
  hand. Reports filed earlier as another language or edition have no approve
  button; use **Wrong copy delivered?** on the original request.

### Fixes

- **A wrong copy the library will not delete no longer stops the replacement.**
  Delete it in your library, then choose **I've removed it - continue**.
- **Replacing both formats no longer loses one when the second cannot be
  removed.** The first is already being looked for again, and only the other is
  left to do. Approving an older report no longer removes a copy that has
  replaced the wrong one since.
- After a delivered copy was removed, the request no longer says a file was
  removed "before delivery". It shows what happens next.
- **Buttons missing after a replacement.** A format that was back to being looked
  for no longer hides the buttons on every found copy.
- **Language tags no longer hold a release.** In a tag such as `[ENG / M4B]`, the
  code is read as the release's language instead of as an unexplained word, so a
  foreign-language tag is also recognized as one.
- **Replacing a copy checks delete permission correctly**, including for an
  Audiobookshelf administrator account that is not allowed to delete, and a
  refused approval now shows the reason.

## [v1.0.0-alpha.7.11] — 2026-12-15

A delivered copy that turns out to be the wrong book can be replaced. Audiobook and
ebook files are now checked the same way whatever their file type, and ambiguous
copies are left for a person to choose.

### Changes

- **Replace a wrong copy.** An administrator can approve a "wrong book" report
  from its request page. Family Librarian removes the delivered copy from
  Calibre-Web Automated or Audiobookshelf, rules that release out, and puts the
  book back in the queue. If the library will not confirm it can remove the
  copy, the approval is refused with the reason and nothing changes.
- **Open the book record from a request.** The request page links back to the
  book's catalog record.
- **Check Kindle-format books.** MOBI, AZW, AZW3 and PRC files are now checked
  against the requested title, author and language. Before, they were accepted on
  the source's word alone.

### Fixes

- **Check every audiobook and ebook the same way.** The file type no longer
  changes whether a copy is accepted. MP3, OGG, M4B and M4A audiobooks share one
  check, and EPUB, MOBI and the other Kindle formats share another.
- **Hold copies whose title has extra words.** A file titled "Dune Messiah" no
  longer passes for "Dune", and a different product such as an audio-immersion
  season is held for an administrator instead of being accepted. A classic
  "Title; Or, Another Title" is still accepted.
- **Stop accepting the wrong language edition.** Release names written in the
  language itself, such as "Svensk Utgåva", are now read as another language, so
  the copy goes to the requester's pick list instead of downloading by itself.
- **Choose between copies with unexplained words.** A release known only by its
  name, with words beside the title that cannot be placed, is offered to the
  requester to choose instead of downloading automatically. Restricted-source
  copies still wait for an administrator.

## [v1.0.0-alpha.7.10] — 2026-12-13

Administrators can see why an acquisition is stuck, open the affected copy or
file review, and choose another copy from the same request.

### Changes

- **Compare ordinary copies before downloading.** The request page lists the
  available copies for each format. Open the exact Project Gutenberg or
  LibriVox record when a link is available. Restricted results and their
  approval review also show the provider record link where permitted.
- **See what a batch recheck will do.** Selecting a source filters which
  requests are returned to the queue. The next pass can search all eligible
  sources for those requests.

### Fixes

- **Recover an acquisition from its request.** A stale result links back to
  the format's search results. If another acquisition blocks the choice, open
  its job card to see why, finish checking a saved copy, or cancel it when
  cancellation is available.
- **Finish checking files after the source releases a job.** When a source
  has already released a job and Family Librarian has saved the files, the
  app can finish checking those files and record the outcome. If a built-in
  download returns the wrong book, Provider activity reports the failure and
  the file is held for review. The next automatic search skips that copy.
- **Resume LibriVox downloads safely.** A matching partial audiobook archive
  can resume after a restart. If the source supplies a replacement archive,
  Family Librarian starts that download from the beginning.

## [v1.0.0-alpha.7.9] — 2026-12-13

Book requests compare eligible copies across sources, and administrators can
decide when a restricted match should pause an automatic download.

### Changes

- **Restricted copies appear on the admin request page.** Eligible restricted sources
  are searched when a book is requested. Their results appear as they arrive, even
  if an ordinary copy has already downloaded.
- **Choose when to wait.** Under **Settings → Acquisition policy**,
  **Ask me when a restricted copy exists** is on by default. When on, the app waits
  for ordinary and restricted searches to finish, fail, or time out. A verified,
  usable restricted match then holds the download for the administrator. When off,
  the app waits for ordinary searches and downloads the best eligible copy it
  found. With zero eligible restricted sources, both settings use the ordinary flow.
- **Automatic downloads compare eligible built-in and external copies.** The app
  compares sources due for the requested format in one bounded search round.

### Fixes

- Release-name matches need strong title evidence to hold a download. The admin
  can still review uncertain matches.
- Turning off the policy or disabling the last restricted source releases requests
  held by that policy on the next pass. Re-enabling a source triggers a fresh search.
  **Let the ordinary copy download** applies to the requested format for that
  request cycle, including if another restricted source answers later.

### Security

- Updated Identity Entity Framework Core, Identity Core, BCL Cryptography, and
  Extensions Validation to their .NET 10.0.16 security releases.

### Upgrading

- [Back up PostgreSQL](docs/06-deployment-and-recovery.md#back-up-postgresql) before
  upgrading. The `RestrictedCopyChoice` and `RestrictedCopyHoldMarker` migrations
  add the policy setting and record hold releases, deferred attempts, and the
  source configuration used by restricted searches. To roll back, use the
  previous image with its database backup.

## [v1.0.0-alpha.7.8] — 2026-12-09

People can add several Kindles, book pages lead with the copy the library already has,
and provider matching, held downloads and the settings health chips are more reliable.

**Read before upgrading.** Back up PostgreSQL first. This release adds two PostgreSQL
migrations: `ProviderHoldRelease` (drops the two restored-source columns from
`external_providers` and adds `request_status_history.is_note`) and `MultipleKindles`
(keeps every saved Kindle, its default setting, its delivery history and the Kindle each
request had chosen). To go back, restore the backup with the previous image: reversing
`MultipleKindles` in place drops extra Kindle choices and is refused once two Kindles
have been sent the same request. See
[the upgrade and rollback notes](docs/06-deployment-and-recovery.md#upgrading-to-alpha-78).

### Changes

- **Add more than one Kindle.** Under **Ebook delivery**, add up to ten Kindle devices or apps (each has its own address), name them, and turn on **Send my ebook requests here by default** for each one that should normally get a book. A request or a send of an existing library book can go to several Kindles; each is sent to, tracked and confirmed separately. A Kindle can be switched off, or deleted by its owner or an administrator (**Accounts**). Deleting erases the address and stops anything still waiting to go to it; past deliveries stay in history under the Kindle's name with no retry or resend. A bare chat or email reply answers the latest question only, so confirm the others on the web page.
- **Book pages lead with the copy the library already has.** Family Librarian checks Calibre-Web Automated and Audiobookshelf before any other source, and when the library has the book it contacts no source for that format. The page leads with **Send to Kindle** and a **Read in browser** link when the copy has a readable format. The request form opens only through **Wrong book / different version** or **Request the other format**. An existing request is shown on the work page instead of the form.
- **Book and work pages are less cluttered.** Series, description and source lookup sit in the record card, the blue notices and intro paragraph are gone, editions are behind **N known editions**, and the comment and version choice are behind **Add a comment** and **Advanced options**. The cover stacks above the details on phones.
- **Only public-domain copies are called "free".** Project Gutenberg and LibriVox copies read "Free to download"; a copy from any other source reads "Copies found", in the requester badge, the administrator's acquire button and recommendation reason, and the request wording.
- **Requesters are only asked about choices they can make.** They are no longer notified about librarian checks. Only a librarian can act on a copy from an added source unless it was put to the requester as a question. Questions link to their request.
- **Every checked setting shows a health chip.** Each card on an administrator settings page that has something to check shows one chip (**Healthy**, **Issue**, **Checking**, **Needs setup**, **Off** or **Not checked**), and the check runs when the page loads. This covers SMTP, Matrix, sign-in (OIDC), built-in and metadata sources and external providers. The checks save nothing, and the SMTP check signs in without sending mail. An external provider's check is recorded as the background poll records it.
- **A hold that can never be confirmed is released.** The "I restored this source from a backup" and "History reconciled" buttons, the history-continuity endpoint and the source-level flag behind them are gone; they appeared on every healthy source and could not free requests sent to an earlier instance. A withdrawal that no answer can settle keeps its format held for 48 hours and then releases it, with the reason noted in the request's history. That covers a source that cannot withdraw a lost request, a "no job" answer that cannot be relied on, a job whose download may have started but which the source no longer has, a job the source ended without ever saying whether the add happened, and a source that is switched off. An enabled source that is only unreachable releases nothing. A released download may still have happened, so a duplicate or untracked copy is possible; history notes are marked as notes and no longer replace a request's review reason.
- **Provider matching is fairer to correct copies and stricter about wrong books.** An ebook with no stated format is judged on the delivered file instead of being rejected, so a provider may now leave out `release.format` (an unsupported file type is still refused). Delivered FB2, FBZ, KEPUB, PRC and DOCX files are held for administrator review. Any of a book's authors, alone or together, agrees with the book, before and after download. Clearly unrelated release names are blocked while uncertain ones stay reviewable. An `&` between co-authors or inside a title is no longer read as two works, and HTML entities in provider text are decoded while release fingerprints keep the original spelling. An ebook with no stated format is never proposed as a library upgrade.

### Fixes

- Removing a source that has downloads or alerts on record no longer fails with a server error. It says the source cannot be removed because that history is kept, and to switch it off instead.
- Recording a connection test could switch off an on-by-default source that had never been saved.
- The AI model connection test sent no anti-forgery token.
- The LibriVox caption said ebook instead of audiobook.
- The container image upgrades `libc6` and `libc-bin` (CVE-2026-136270, fixed in 2.39-0ubuntu8.13) alongside `apt`, so the image scan passes.

## [v1.0.0-alpha.7.7] — 2026-12-08

Administrators can review a supervised copy, approve its terms and follow the same
job through delivery or withdrawal. Compatible providers can report account
capacity, release cost and check times.

**Read before upgrading.** Back up PostgreSQL and the state of any companion
provider. This release adds PostgreSQL migrations for provider approval,
withdrawal, account association, browser-link settings and publishing recovery.
Upgrade Family Librarian before or together with its companion provider. See
[the upgrade and rollback notes](docs/06-deployment-and-recovery.md#upgrading-to-alpha-77).

### Changes

- **One card follows a supervised copy.** Review the release and its cost before requesting approval choices. Compatible providers can keep a persistent approval for the exact copy, with a fixed byte ceiling if the approval allows a counted download. The card shows the last check, cost observation, upcoming check, hold reason or delivery link when available. Withdrawal is retried until the provider gives a conclusive answer, and Family Librarian keeps the format held while the outcome is uncertain.
- **Account facts appear where administrators make decisions.** Settings → Sources and the approval card show available account capacity and obligations, with the count's observation time and age when supplied. The last refresh attempt is separate. An account is matched to a job by the provider instance and account ID. A confirmation appears when the provider cannot establish room for another download.
- **Restricted candidate links require a trusted browser network.** Configure the provider's informational destination and allowed client networks in Sources before enabling its links. Family Librarian checks the administrator, network and destination again when a saved link is opened. Direct links to provider jobs and native release actions are deferred.
- **Held audiobook deliveries can link to a verified existing item.** In Publishing activity, use **Check upload status** to recover an interrupted upload or **Link existing audiobook** after finding the correct edition. Family Librarian checks the destination, library, folder, playable audio and book details before completing the delivery.
- **Tasks and the request queue now share one Needs attention view.** It replaces the narrow Needs review count. Each requested format is counted once, however many copies were found, and an ebook and an audiobook are tracked separately. The queue's **Needs attention** filter has reasons (**Approval**, **Review**, **Publishing**, **Source action**) and each row has one direct action, such as **Review candidates**. Routine waiting, an approval already recorded, an uncertain submission being reconciled, copies blocked by source policy and a requester's own question are shown but never counted. A format another source has since fulfilled drops out. Requesters see only generic wording; approval, policy and source facts stay administrator-only.
- **The administrator's request page now leads with what needs a decision.** Approvals, candidate review and copies awaiting approval come first, then **Where each source stands**: one compact row per source, format and search mode (a source that needs your approval is its own row). Each row shows the latest outcome, **Last attempt**, **Last complete answer** (a failed or incomplete attempt never counts as an answer) and, only where a next-check time is stored, **Earliest next check**; nothing is guessed from a refresh. The detailed **Provider history** is collapsed by default, newest first, 25 per page (25/50/100), filterable by source, format and outcome, and identical consecutive results are folded into one line. A line carries only its count and time span; **Show the lookups** reads its records 25 at a time from the database, so a group of any size stays reachable and nothing is truncated. (The host still reads the request's own ledger rows once to find the lines; paging that in the database is later work.) A search that finished with every offered copy tried and none usable is a complete answer in **Last complete answer** while its outcome stays **Failed**. The live-search debugging tool moved into a collapsed **Advanced diagnostics** section. Nothing in the ledger is removed or hidden.
- **Publishing activity** now lists **current work** first and **Publishing history** below it. Current work is everything not yet resolved — a CWA import that is not yet available, an Audiobookshelf delivery that is waiting, failed or held for review, and a Kindle delivery that is waiting, failed, of unknown outcome or reported missing — and it is always shown in full, whatever the history shows. The history lists finished publishing newest first, 25 per page (25, 50 or 100), and can be filtered by destination, status or title. The host counts and pages in the database, so a long history no longer loads everything. Nothing is deleted and retention is unchanged. A Kindle send CWA accepted but nobody has confirmed is finished work and is found in the history, where **Resend to Kindle** still works.

### Fixes

- Audiobookshelf's connection test now reports **Connection and sign-in**, **Library access** and **Upload permission** separately, with the latest publishing outcome beside them. Upload permission is read from the account's own *Can Upload* setting; when Audiobookshelf does not say, it shows **Unverified** rather than passing. Nothing is uploaded or created to find out. Saving, testing and the periodic health check never write to Audiobookshelf.
- A failed Audiobookshelf upload now says what happened and what to do: permission refused (enable *Can Upload*), library or folder not found, rejected by a proxy as too large, server error, timed out, or connection interrupted. A broken connection is no longer described as a missing permission. Details are shortened and have credentials removed.
- An upload whose result is uncertain (a timeout, dropped connection or server error after the file was sent) now goes to **Needs review** instead of being retried blindly. **Recheck** looks for the item in the library and completes the delivery only when its folder matches the author and title; a title match alone is not enough, and several matches stay held. **Retry publishing…** uploads again only after you confirm the possible duplicate. A failed delivery where nothing was sent offers **Retry publishing**, which reuses the already-checked file and never searches for it again. Concurrent retries upload once.
- An uncertain Audiobookshelf upload is matched by its original destination and name during automatic recovery. The server, library, upload folder, title and author are saved before the upload is sent. Recheck and a confirmed retry use the recorded values even if the settings or work title change. A legacy delivery without saved destination details stays held on recheck and can be recovered using **Link existing audiobook** with explicit edition confirmation.
- Only one publisher works on an asset or bundle at a time across every host sharing the database (a PostgreSQL session lock held for the whole publish). An upload that is running elsewhere is left alone, and an "uploading" delivery that nobody holds is held for review. This needs a direct PostgreSQL connection.
- A delivered audiobook in Publishing activity now links to the item in Audiobookshelf, keeping any base path the server is hosted under.
- An uploading delivery left behind by a restart is moved to Needs review by the next Recheck rather than staying stuck.
- CWA ingest diagnostics report write access and cleanup separately. A cleanup error identifies the probe file for review.

- A release name that ends in a language and format tag, such as `[ENG / MP3]` or `[ENG / M4B]`, is no longer flagged as a combined or slash-separated work. Only a trailing bracketed tag with 2–3 nonempty parts, all known formats or languages and at most one language, qualifies; a malformed tag, a slash anywhere else, or a bundle, excerpt or box-set marker still needs review.
- Being asked to confirm a copy (an unverified match, or a release that needs a look) is no longer recorded as a failed acquisition. It no longer adds a red "Failed" row to provider activity or counts toward source attention. A genuine failure is still recorded.
- A copy a source has marked as blocked is now refused by the server before anything is sent to the source, for every route including an administrator's confirmed request, and is never chosen automatically. Nothing is recorded as a failure for it, and the copy stays visible with the source's reason.

- Copies a source has blocked are now collapsed by default under an accurate count ("3 copies blocked by the source's policy") in **Copies that need your approval**. Open the count to see each copy's source, release details and the source's reason. A blocked copy has no request, approval or acquire button. The reason is what the source reported when it found the copy, with the time; it is not a live check, and the source decides again when a request is made.
- Release sizes now use binary units and name them: 79,272,345 bytes reads **75.6 MiB**, not "75.6 MB". A missing size says "Size not provided". Exact byte counts are unchanged in storage and in what sources send. Older review candidates keep the size text they were saved with.
- A saved supervised search keeps each copy's availability and the source's reason; no schema change was needed. A search saved before availability was kept reads as unknown, never as blocked or allowed.
- The default Compose stack starts Family Librarian in Production. The debug and browser-test overrides use Development.

---

## [v1.0.0-alpha.7.6] — 2026-12-02

Administrators can now find and approve copies offered by external providers with special acquisition requirements, with costs, consent and history shown in Family Librarian. Existing providers keep using the same protocol v2 paths.

**Read before upgrading:** back up the database first. This release adds three database migrations (`ProviderJobFormatHold`, `SupervisedSearch` and `ProviderJobEvents`). They only add columns and tables; every source's new switch starts off, so nothing changes until an administrator turns it on.

### Copies that need approval

- A source can keep some copies for use after its normal ones. In **Settings → Sources**, a source that says it offers this has **Supervised searches**: a switch, **Search for copies that need approval** (off by default), and an **Inconclusive source grace period (minutes)** with help text. See the [provider protocol](docs/04-external-provider-http-protocol.md) and [workflows](docs/02-domain-workflows.md#supervised-searches).
- For a real request, the search runs at the next pass once the normal sources have nothing left to try (or none is set up), including after failed downloads and failed checks. While a normal source is unavailable, failing or unfinished, it waits for the grace period, 60 minutes unless changed; 0 does not wait. An unanswered requester question, or a normal copy someone can still choose, holds it. A review record on its own, or a used-up attempt limit, does not. Administrators can search at once from the request page.
- What it finds is shown only to administrators, in **Copies that need your approval** on the request page, in the source's own words. Finding a copy downloads nothing.
- The request page has an **Approval** section. It shows what the source offers (each choice, its cost, warnings, any statement you must accept, a confirmation and a link), lets an administrator approve one choice or ask the source to check again, and keeps the history, including approvals made at the source. Nothing is preselected, a choice with a statement stays disabled until the statement is accepted, and an unstated cost is never shown as free. Only an administrator's own action approves; nothing else in the application can.
- While a copy is approved, nothing else is downloaded for that format. Choosing a copy meanwhile (a requester's answer, a reviewed copy or a saved preference) is refused or left open instead of being lost. An administrator can still start another copy after confirming.
- An approval that runs out, is withdrawn or blocked, or is refused before anything downloads is no longer treated as a failed download. The format is released, no attempt is used, normal acquisition carries on, and the copy stays on offer.
- Administrators are notified when a copy needing approval is found, when an approval ends or no longer applies, and when two copies of one format are being downloaded. Not for each check. The Matrix "verify now" alert and its FALLBACK reply never apply to an approval.

### Fixes

- Catalog and availability searches no longer show "No matches found" when results arrive just as a search finishes.
- A request left for a librarian because sources disagree no longer stops a supervised search, and the search never changes that review.
- After a failed copy, a retry that finds nothing now makes the source's other searches due at the next pass instead of a day later.
- If a provider reports a failed or cancelled job but still cannot confirm whether its download started, Family Librarian keeps checking and holds competing automatic downloads for that format until the outcome is known.

### Upgrading

- Back up the database first. The three new migrations add tables and columns and delete no data. To roll back, restore the earlier image and its database backup.
- No new dependencies or Compose settings. Existing external providers do not need to implement the new optional features.
- For a provider that advertises supervised searches, test its connection, then enable **Supervised searches** in **Settings → Sources** and choose the grace period. The switch starts off for every source. The provider must also permit these searches and approvals in its own settings.
- An approval authorizes only the choice and cost shown. Finding or requesting a copy does not approve it, and an unknown download outcome keeps its format held until the provider settles it.

---

## [v1.0.0-alpha.7.5] — 2026-11-30

Kindle delivery has its own switch and setup, administrators can resend books to Kindle and see earlier attempts, a Project Gutenberg refresh no longer treats an outdated source as current, and external providers can hold a download for approval.

**Read before upgrading:** back up the database first, and check your Kindle settings afterwards. See [Upgrading](#upgrading-to-v100-alpha75).

### Publishing settings and Kindle

- **Settings → Publishing** now has separate sections for **CWA connection**, **Publish ebooks to CWA**, **CWA catalog / OPDS** and **Send to Kindle through CWA**. Each saves only its own fields and passwords. The shared CWA address is the site root, without `/opds`. ([#50](https://github.com/jake1164/family-librarian/issues/50))
- Kindle delivery has its own **Send to Kindle** switch, separate from ebook publishing. Turning it on tests the saved sign-in without sending a book. Turning it off stops new sends and keeps the account, members' Kindle addresses and delivery history. A send already handed to CWA can't be recalled.
- The Kindle section lists what to set up in CWA and Amazon and how to check delivery with a real book. Family Librarian can't verify CWA's outgoing mail, Amazon approval or arrival on the device.
- Ebook publishing, OPDS and Kindle each show their own check result and time. A settings change clears only the checks that depend on it. The background check also tests the Kindle sign-in while ebook publishing is off, and never sends a book.

### Resending to Kindle

- In **Publishing activity → Ebooks → Kindle**, administrators can now use **Resend to Kindle** on a book that CWA accepted but whose recipient hasn't answered. You must confirm after a warning that this may create a duplicate. It uses the recipient's current saved Kindle address and leaves their receipt answer unchanged. A send with an unknown outcome now asks for the same confirmation.
- **Send details and attempt history** shows each attempt's times, format, conversion choice and any recorded problem, with the current saved Kindle address. The address used for a past attempt was not recorded. CWA accepting a send does not confirm that the email was delivered or that the book arrived.

### Downloads that wait for approval

- An external provider can hold a download until it is approved there. **Provider interactions** shows it as **Waiting for approval**, with the provider's message. Approve or reject it in the provider; in Family Librarian you can cancel it.
- A provider search now includes `administratorInitiated: true` when an administrator asked for it: searching one provider for a request, or re-checking the chosen copy while acquiring it. Other searches omit the field, and providers can ignore it. See the [provider protocol](docs/04-external-provider-http-protocol.md).
- Time spent waiting on a person no longer counts toward a job's time limits, either during the wait or afterwards. A job that has never run has 12 hours to start. Once it has run, it has 48 hours, even if it returns to the queue.

### Fixes

- A Project Gutenberg source could stop updating but stay reachable, so a refresh could import old data again, roll the catalogue back or skip later updates. An archive that is no newer than the imported one is no longer downloaded. **Sources** shows **Source not updated**, with the source and the date of its data, and the last successful check does not move. An outdated daily feed now leads to a check of the full archive, and gaps are measured from the archive's date instead of the download time. ([#51](https://github.com/jake1164/family-librarian/issues/51))
- A provider that moved a running or waiting job back to its queue caused an error that stopped the status checks for other jobs in that pass. Family Librarian now accepts the change.
- Cancelling a chat request during a book lookup is now honored even if the lookup has just finished.
- Image builds now get Ubuntu packages from Ubuntu's Azure mirror over HTTPS, retry a limited number of times, and fail if the package lists can't be fully refreshed.

<a id="upgrading-to-v100-alpha75"></a>

### Upgrading

- Back up the database first. Two database migrations run on upgrade. They add columns and delete no data.
- No new dependencies or Compose changes.
- **Kindle delivery stays on** if the CWA address and the Kindle service account username and password were all saved. Otherwise it is off, as it is on new installations. The upgrade does not test the account: in **Settings → Publishing**, open **Set up Kindle delivery** and use **Test service sign-in**.
- **Kindle setup help for family members** is now inside that Kindle setup section.
- If you manage settings through the API, saving the Kindle service account does not turn delivery on. Send `{"enabled": true}` with `PUT /api/v1/admin/publishing/cwa/kindle/enabled`.
- Settings backup includes neither the Kindle service account nor its switch. After restoring from one, enter the account again and turn Kindle delivery on. A PostgreSQL backup includes both; keep the matching encryption keys.

---

## [v1.0.0-alpha.7.4] — 2026-11-29

Family members can now use the optional setup guide to install an audiobook app and connect it to Audiobookshelf.

### Audiobook setup

- **Listen to your audiobooks** recommends AudioBooth for iPhone/iPad and Absorb for Android, with store links, QR codes on computers and a copyable Audiobookshelf server address.
- Sign-in instructions follow the server's enabled password and SSO methods. The step appears when Audiobookshelf is configured and ready, reuses existing setup progress and reminders, and can be skipped or revisited from **Setup guide**.
- **Publishing** settings explain the address members use on their phones and the required mobile SSO redirects. The deployment runbook covers matching existing accounts and checking registration permissions.

### Upgrading

- No database migrations or new dependencies.
- Check the public Audiobookshelf address in **Settings → Publishing**. It must be reachable from members' phones.
- For mobile SSO, add `audiobooth://oauth` and `absorb://oauth` to Audiobookshelf's **Allowed Mobile Redirect URIs** and check the identity provider's HTTPS callbacks. See the [deployment runbook](docs/06-deployment-and-recovery.md) for account matching, registration and device checks. The guide does not change authentication settings or provision accounts.

---

## [v1.0.0-alpha.7.3] — 2026-11-29

Books with accented titles or author names now match releases and library files that leave the accents out.

### Fixes

- A release or library file labeled "Cafe" now matches a request for "Café", and the other way around. This applies to accents on Latin letters in titles and author names. Previously one accent difference was treated as a typo, so the release was not chosen confidently, and two or more could stop it matching at all.
- Accented and unaccented spellings of series names, language words such as "ungekürzt" and abridged-edition markers are recognized too.
- Marks in other writing systems still distinguish letters. Letters such as "ø" and "ß", and Project Gutenberg catalogue search, are unchanged.

### Upgrading

- No database migrations and no new settings.
- External providers: Family Librarian still sends the title as its catalogue spells it. If a source matches text literally, update the provider to also search the unaccented spelling, or releases without accents will not be returned. See the [provider protocol](docs/04-external-provider-http-protocol.md).

---

## [v1.0.0-alpha.7.2] — 2026-11-28

New family members get a setup guide, administrators can limit and pause new book searches and downloads, on/off settings save as soon as you click them, and a stuck Project Gutenberg catalogue refresh is fixed.

**Read before upgrading:** acquisition limits apply as soon as you upgrade. See [Upgrading](#upgrading-to-v100-alpha72).

### Setup

- A **setup guide** covers format preferences, Kindle delivery and messaging. It opens once from the home page, every step can be skipped, and only what is set up is offered. **Setup guide** in the settings menu reopens it.
- Existing members, and anyone when Kindle delivery or messaging is turned on later, get a reminder they can dismiss. Format preferences get no reminder.
- Kindle steps show the sender address to approve, with a copy button, and open your Amazon store. **Ebook delivery** shows the same instructions and questions an address that doesn't look like a Kindle's.
- Messaging steps offer Element with store buttons on phones and, on computers, a QR code and the Mac and Windows download, with any web app listed last. They show your own sign-in instructions and ask only for a username.
- Two new administrator cards hold this help: **Publishing → Kindle setup help for family members** and **Communications → Message the Librarian: help for family members**. Settings backup includes them.

### Acquisition limits and pausing

- **Settings → Acquisition limits** sets how many new requests the household and each account can make per day, week or month, how many can be in progress at once, how many are searched or downloaded at the same time, and the time zone used for those periods. **Accounts** sets a different allowance for one person. Changes apply without a restart.
- Limits count each format separately: an ebook and an audiobook of one book are two. They apply to administrators too. They never limit searching or using books already in the library, and joining a format someone else has already requested is free. Cancelling a request does not give back the quota it used.
- Two switches pause work: one stops accepting new requests, the other stops starting new searches and downloads. Pausing cancels nothing. Downloads already running, file checks, publishing and delivery continue. While new requests are off, automatic better-copy downloads wait too.
- When no source has a book yet, the request shows that it is waiting for a source. It stays open and is still rechecked, but no longer counts toward the in-progress limit. This happens only after every automatic source has answered completely.
- Members with a limit see how much of it they have used, and a member who has reached one sees why. A capacity panel on the limits page and **Tasks** counts work in progress, work waiting for a source and unresolved failures.
- External providers: a search response can now report `incomplete: true` when the provider could not search everything. An empty answer counts as "nothing found" only if it is complete and the provider's health check, run right afterwards, shows search as available. See the [provider protocol](docs/04-external-provider-http-protocol.md).

### Settings switches and buttons

- On/off settings now save as soon as you click them, without a Save button. A switch always shows the saved state. If something cannot be turned on, it stays off and says why.
- Where turning something on needs a check, such as a connection test or a test email, the switch now runs it. Turning email on may send a test email to your own address. Audiobookshelf needs complete settings and a passing test.
- You are asked to confirm before allowing more use of cloud AI, letting AI release held files, saving chat messages with AI decisions or turning off local sign-in. Removing an external provider or a stored password or key asks too.
- **Save** now stores everything typed on its card, passwords and keys included. Testing unsaved values no longer counts as testing the saved settings.
- Switches have consistent colors and labels, so one that is on no longer looks inactive.

### Changed

- **Matrix chat** is now called **Message the Librarian** on members' pages and in messages. Administrator pages still say Matrix, and the `/settings/matrix` address is unchanged.
- Members no longer see the homeserver's own error text when connecting fails.
- Each member can send 5 connection codes in any 15 minutes, so the bot can't be used to flood someone with invitations. The page says when the limit is reached and how long to wait. Codes now come from a cryptographic random generator.
- Someone connecting their account who replies in an encrypted conversation is now told the bot can't read it, even while chat is off.

### Fixes

- A Project Gutenberg catalogue refresh could get stuck. It now runs on the server after you queue it, so leaving the page does not cancel it. **Sources** shows the current step, source host, download size and import counts. A download that receives nothing for two minutes fails with an explanation, and the previous catalogue stays searchable. ([#51](https://github.com/jake1164/family-librarian/issues/51))
- A switch could stay looking on after the change was refused or failed.
- Calibre-Web Automated setup could hide the connection test needed to turn it on.

<a id="upgrading-to-v100-alpha72"></a>

### Upgrading

- Back up the database first. Three database migrations run on upgrade. They add tables and columns and delete no data.
- **These limits start immediately:** for the household, 200 new requests a day, 100 in progress and 5 searches or downloads at once; for each account, 50 new requests a day and 50 in progress. Change them at **Settings → Acquisition limits**.
- Requests already open count toward the in-progress limits until a complete search shows that no source has them. This can take one recheck cycle of your slowest source. Nothing is cancelled, but if you are over a limit, new requests wait for room. Earlier requests use none of the daily quota.
- If books that no source has keep counting, check **Sources** and disable any you don't use. A failing or unready source keeps them counted.
- Settings backup does not include acquisition limits or allowances. A PostgreSQL backup does.
- Existing accounts are marked as already offered the setup guide, so they see the reminder instead. Fill in the two new help cards. Until the Kindle sender address is entered, members are told to ask you for it.
- A Project Gutenberg refresh that was stuck needs no manual database reset. One interrupted by the upgrade is marked failed, and you can start it again.
- If you manage settings through the API: enabling email, Matrix, Calibre-Web Automated or Audiobookshelf, or turning off local sign-in, now runs the required check as part of the same request.


---

## [v1.0.0-alpha.7.1] — 2026-11-26

Chat can be turned on from the web UI, personal settings only offer what is set up, and several setup and reliability problems are fixed.

### Settings

- Administrators turn web chat and Matrix chat on or off separately at **Settings → Chat assistant**. Changes apply to the next message without a restart. Chat is still off on new installations and does not require AI.
- Quiet hours have their own page, **Settings → Quiet hours**, and now hold all of a user's queued email and Matrix notifications until the window ends. Before, they held only administrator verification alerts. Books are still found and delivered, and Matrix link codes and chat replies are not held.
- **Settings → Format preferences** sets whether request forms start with ebook, audiobook or both. The audiobook narration choice moved to this page.
- Until Kindle delivery or Matrix is set up, users are told it isn't available and can't start setting it up, and book pages offer no Kindle sends. A saved Kindle address or Matrix link is kept. **My Kindle deliveries** appears only when Kindle delivery is set up or the user has delivery history.
- On **AI models**, **Test connection** replaces **Refresh model list**. It can test an endpoint and key before you save them, saves nothing, and says which endpoint and key it used.

### Fixes

- Matrix settings: **Save settings** now saves the access token too, replacing the separate **Save token** button. Testing unsaved values no longer counts as testing the saved settings.
- External providers: the background recovery check could pick up a new download before its first submission had finished, causing a save conflict. It now waits and rechecks the job first.
- A warning that a provider was blocked now clears once a newer health check shows that it can search and download again.
- The Project Gutenberg catalogue refresh now falls back to `gutenberg.pglaf.org` when `www.gutenberg.org` is unavailable. If you restrict outbound traffic, allow that host.

### Removed

- Provider catalogs. To add an external provider, deploy it and register its base URL.

### Upgrading

- Three database migrations run on upgrade. One adds the chat settings and one adds each user's default request format; existing users start on ebook.
- **One migration deletes data:** it drops the provider catalog table, including saved catalog URLs and cached listings. Registered providers are not affected. Back up the database first if you want to keep that data.
- If you enabled chat with `Conversation__*` environment variables, they still apply until an administrator saves a choice on the **Chat assistant** page.
- Anyone who already set quiet hours will now have their other email and Matrix notifications held during that window too.
- The audiobook narration page moved from `/settings/audiobook-narration` to `/settings/formats`.

---

## [v1.0.0-alpha.7] — 2026-11-19

Browse authors and series from search and book pages, and ask about reading order or release dates in web and Matrix chat.

### Catalog and metadata

- Browse saved books and provider results before saving them. Author and series pages show known books and positions, flag ambiguity, and keep browsing read-only.
- Catalog resolution uses verified source references or validated shared ISBNs to match records. Distinct editions stay separate, and translations remain separate works.
- Source observations and conflicting series-position claims are retained. Administrators can refresh saved works, and saved records remain available when a provider is disabled.
- Read-only source lookups show which records and positions each provider could supply. Coverage varies by source, and Google Books series lookup remains unverified.

### Web and Matrix chat

- Ask for the latest published book, the next in reading order, an upcoming release, a numbered book, or an author's works. Follow-up questions can reuse the selected author, series, or book.
- Answers distinguish future-dated records, announcements without a date, and records with no stated date. Date precision and source qualifications stay visible.
- Ask for the edition titles of a selected Open Library work. Web chat links to saved catalog records, and Matrix can include a saved book or series link when the application's public origin is configured.

### Upgrading

- One additive database migration stores source observations and series-position claims for catalog metadata.

---

## [v1.0.0-alpha.6] — 2026-11-12

Family Librarian can now talk and think: a conversational assistant on the web and Matrix, optional AI help with searching and checking files, much stronger automatic book finding and validation, and an install that looks after its own disk and library without an administrator.

### Conversation and requests

- Ask for books in plain language on a new web chat page or over Matrix; both use the same conversation engine and the same permissions as the rest of the app. Matrix shows typing while the assistant works.
- Requests ask the requester about product choices (such as which edition) and remember saved preferences.
- Audiobooks are handled as one request per book rather than per file, and mixed ebook/audiobook requests proceed independently.

### AI assistance (optional, off until configured)

- Connect an OpenAI-compatible model with per-role settings, budgets, concurrency limits, and a test panel. Every AI call is recorded; nothing the AI says changes a book without deterministic checks agreeing.
- AI helps with search guidance, choosing between close candidates, and reviewing downloaded files, including bounded EPUB excerpts used only during analysis and never stored.
- AI activity page on Tasks: accepted and rejected replies, provider errors, speed, tokens, a plain status per feature, and what happened after the AI changed something. Saved AI decisions have their own switches, limits and delete button.
- Cost and reliability controls: fewer calls per audiobook, skipped reviews when nothing could justify a hold, a pause for settings the model keeps refusing, and an "Ask for low reasoning" option.
- Tuning tools to compare models on saved decisions.

### Finding and validating books

- Searches try deterministic variants, remember what was tried, and keep waiting requests searching with bounded extra attempts.
- Per-source confidence levels, same-work collapsing, and corroborating the author from context make matching stricter about the wrong book and kinder to the right one.
- Downloaded files are checked against what was asked for: MP3 and Ogg/Opus identity checks, catalog profile comparison, and incomplete-artifact holds.
- Source status panel and clearer Sources page.

### Storage and self-maintenance

- Administrator Storage page: disk space, files by stage, and database size, with no book names. Compose log rotation keeps logs from filling the disk.
- Unwanted files and old database rows are cleaned up automatically on documented schedules, configured from the Storage page; trusted files are never removed. Administrators are warned when disk space is low and new downloads wait below the threshold.
- Parked requests keep looking for a better copy, and delivered books that look incomplete are upgraded safely (new Better copies page, with an automatic-replacement switch on by default). Anything unexpected keeps both copies and notifies administrators.

### Security and operations

- Settings forms warn about unsaved changes; the asset-origin default is hardened; Sources, dashboard and admin pages are tidier.
- Fix: Audiobookshelf variant matching, CWA downloads without a user-agent, duplicate automatic/manual provider jobs importing twice, and storage clean-up failing when a zone folder was missing.

Known limits: real-model accuracy tuning and broad model comparison are still future work; passing response validation does not establish that a model is accurate.

---

## [v1.0.0-alpha.5] — 2026-10-10

External acquisition providers grow up: a documented provider protocol (v2) with durable jobs, multi-file audiobook downloads, human-check handoff to an administrator, and much more honest evidence when a book needs a librarian's decision.

### External acquisition providers

- Provider protocol v2: structured health and capability negotiation, durable jobs, and work/edition/release evidence; provider-specific options now live in each provider's own admin page instead of in Family Librarian
- Providers can report *why* they are degraded or unavailable, and the reason is shown to administrators
- Multi-output downloads: a provider can deliver a multi-part audiobook as a bundle that is transferred with size, checksum, and sequence checks and scanned as a whole before it is archived
- Size policy for external downloads (output count, per-file, aggregate, and inactivity limits), and restart-safe recovery of in-flight provider jobs without duplicate downloads
- Duplicate interactive searches against external providers are coalesced instead of repeated for every result on the page
- Administrators get a debug search to ask a provider directly, outside its recheck schedule

### Versions

- The status footer shows the running Family Librarian version, taken from the release tag
- **Sources** shows each external provider's own version (from its manifest) beside its protocol version, kept current by the periodic health check as well as Test Connection

### Matching and review

- Matching uses the work's identity rather than edition-shaped titles (for example "Moby Dick (Illustrated Classics)"), so legitimate candidates are no longer stranded in review
- Release-name evidence, ranked candidate selection, and an automatic retry loop for providers that return only release names
- Review screens keep every distinct provider record and show its provenance and the reason a librarian is needed; requesters are only asked to confirm when there is a single candidate
- Mixed ebook and audiobook requests are fulfilled independently — a review on one format no longer blocks the other
- Audiobook selection is quality-based rather than gated on download counts

### Human checks

- When a provider needs a person to pass a challenge (such as a CAPTCHA), the administrator is notified and can complete it remotely from the web UI or by replying in Matrix, including a FALLBACK reply
- Admin queue, task list, and request detail show the provider-supplied reason; requesters still see only generic progress

### Audiobooks and scanning

- LibriVox is a built-in audiobook source with resumable downloads
- Audiobook identity validation for `.m4b` and multi-part sets, with automatic scan recovery, rescan, and ClamAV size/time limits that no longer treat "too large" as malware
- Admin pages show truthful acquisition stages, byte counts, and transfer rates; the queue can be paused

**Container images**

```text
ghcr.io/jake1164/family-librarian:v1.0.0-alpha.5
ghcr.io/jake1164/family-librarian:alpha
```

## [v1.0.0-alpha.4] — 2026-09-16

Notifications reach people where they are: Matrix joins SMTP as an outbound channel, with a first two-way exchange.

- Matrix as a second notification provider, with an admin settings card, a connection test, and a personal `/settings/matrix` page where each member links their Matrix ID using a one-time verification code
- "Did your book arrive?" can be answered `yes`/`no` in a Matrix direct message, and is also now emailed over SMTP for the first time
- Real-time updates over SignalR replace manual page refreshes for notifications and request status

## [v1.0.0-alpha.3] — 2026-09-14

Reading and series tracking, and a second metadata source.

- **My Reading**: an automatic list of every available request with a "Mark read" action (native ratings were removed)
- **Following**: follow a series or author, see a per-entry Read/Owned breakdown and whether you are caught up, and get notified when a new entry or work is detected
- Hardcover added as a metadata provider, powered by an administrator's token, with series and edition data and 429-aware backoff
- Search ranking tolerates typos and partial matches instead of falling back to alphabetical order

## [v1.0.0-alpha.2] — 2026-09-13

Accuracy and self-service: automatic acquisition now enforces language instead of silently accepting a mismatched translation, and a book found only in another language (or with more than one plausible edition) is offered to the requester to decide, not routed straight to an admin queue.

### Language accuracy in matching

- Automatic acquisition — the free-source lookup, Calibre-Web Automated, and Audiobookshelf — now defaults to English: a candidate whose declared language isn't English is never silently auto-selected, while a title with no language metadata at all is unaffected, not penalized
- EPUB identity verification enforces the same language check as the destination libraries, so a mismatched translation can't pass just because its title and author matched
- Common language spellings and codes are recognized as equivalent (for example `es`, `spa`, `Spanish`, `es-MX`), so a legitimate match isn't rejected over notation
- "Already owned" lookups against Calibre-Web Automated/Audiobookshelf only report a title as owned on a single confident match — an ambiguous result or a library entry in the wrong language is never treated as satisfying a request

### Self-service resolution for ambiguous matches

- When automatic acquisition finds a book only in another language, or finds more than one plausible edition, the requester is notified and sees it directly on their own request, with the choice to accept a specific edition ("Get it anyway") or ask for another pass ("Keep looking") — no admin involvement required
- Offered editions show their own title and author instead of the generic book title, so multiple candidates are actually distinguishable
- An admin can resolve that same choice from the request detail page, for a request with no active participant left to decide
- Accepting a specific edition carries all the way through: the accepted language is verified against both the destination library and the downloaded file itself before a request is marked delivered, so "get it anyway" can't be satisfied by a different, unrelated language
- "Keep looking" no longer immediately re-offers the exact edition just declined
- Two people acting on the same shared request's review at the same time no longer risk a server error — one succeeds and the other is asked to reload
- Withdrawing from or cancelling a request invalidates any pending language/edition review on it, so a stale decision can't reopen or misroute a request that no longer needs one

**Container images**

```text
ghcr.io/jake1164/family-librarian:v1.0.0-alpha.2
ghcr.io/jake1164/family-librarian:alpha
```

## [v1.0.0-alpha.1] — 2026-09-10

The first alpha release of Family Librarian. Everything below was built from scratch over the last five weeks: local and OIDC/Authentik sign-in, metadata search across Google Books/Open Library/Project Gutenberg, Calibre-Web Automated and Audiobookshelf ingestion, a request/queue pipeline with real-time updates, Kindle delivery with delivery confirmation, malware scanning on every incoming file, SMTP notifications, and Postgres backup/restore — this entry is the baseline the rest of the changelog builds on.

### Authentication and administration

- Local sign-in via ASP.NET Core Identity, with an admin-driven password reset path for locked-out users and auditing of failed login attempts
- Optional generic OIDC support, with Authentik as the first tested and documented identity provider — OIDC supplements local sign-in rather than replacing it
- Authentik-originated accounts activate immediately after sign-in, using the IdP's own access grant as the gate rather than a separate admin-approval step (#14)
- First-run bootstrap creates the initial administrator from `.env`, and only while no administrator exists yet

### Book search and metadata

- Unified metadata search across Google Books and Open Library, with progressively "loosened" matching so partial or messy author/title input still finds the right book
- Language-aware search favors results in the reader's preferred language instead of surfacing mismatched translations
- Edition title, cover, and publisher are swapped as a single unit, so a translated Open Library edition can't show its own title paired with the original edition's cover and publisher
- Added a first-party Project Gutenberg integration for public-domain titles, with incremental daily catalog updates, download-status indicators, and resilience against Gutenberg/Cloudflare outages
- Consolidated the multi-step "pick the right edition" flow into a single display page, with pagination on search results, a "back to top" affordance on long pages, and outbound links to the original source page
- The back button after a search returns to the existing result list instead of re-running a fresh search

### Library sources and ingestion

- Calibre-Web Automated (CWA) integration: OPDS-based ownership lookups, automated ingest of approved files, and post-ingest verification that the book actually appears in the library
- Audiobookshelf integration for audiobook ingest and delivery
- Added a separate **Public URL** setting for CWA/Audiobookshelf so "open in library" links resolve for a family member's home browser instead of pointing at the Docker-internal hostname
- Added SFTP as an ingest transport for CWA, with a sweep that removes any stale `.{guid}.uploading` temp file older than 15 minutes — left behind by a dropped connection or crash mid-upload — before a new upload starts
- Source health reporting separates a single failing book (bad match, transient error) from a genuinely broken source, so one bad title doesn't make the whole source look down
- Uploads are tracked per user, so a manually-acquired file is attributed to the request that needed it

### Request and queue pipeline

- Fulfilled requests move to a History list instead of being deleted, and a dashboard task/status view tracks in-flight acquisition and processing work
- Added a **Needs Attention** queue that surfaces requests stuck in an exceptional state (failed match, scanner hit, etc.) separately from normal in-progress work
- Concurrent requests for the same book are deduplicated, so two users requesting it at the same time trigger a single download and processing run instead of two
- Real-time UI updates switched from polling to SignalR — a shared per-tab connection with reconnect/backoff and a connection-status indicator, so queue and request status now update live
- A book that has already been received no longer shows resend options to the requester

### Kindle delivery

- Built the full "Send to Kindle" pipeline: per-user delivery targets, tracked delivery attempts, and delivery history visible to both requesters and admins
- Added bounded automatic retry with cooldowns for a send that fails or whose outcome is unknown, and delivery-confirmation checks that distinguish "submitted to Amazon" from "confirmed delivered"
- Added the ability to send an already-owned book straight to a Kindle without re-running acquisition and scanning
- Sending an already-owned book to a Kindle requires explicit confirmation when the match was only by title/author rather than a verified identifier like ISBN, so the wrong edition can't be delivered on a low-confidence match
- Delivery actions are scoped to the requesting user's own target

### Notifications

- Added SMTP-based outbound email notifications with per-event routing
- Outbound SMTP TLS connections no longer fail against a household's own mail relay with an internal CA: MailKit's online revocation (CRL/OCSP) check is disabled while full chain, trust, expiry, and hostname validation remain in place
- Outbound notification delivery is tracked and persisted per-message immediately after sending, so a dispatcher restart mid-batch can't cause a notification to be resent to a family member who already received it

### Security

- Every incoming file passes through a virus/malware scan before it reaches a library, including ARM64 (Apple Silicon / Raspberry Pi-class) ClamAV compatibility and container image scanning in CI
- Malware-handling policy: confirmed malware is destroyed immediately with an auditable record; invalid-format rejections sit in an admin review queue until explicitly deleted; quarantined files can be retried or deleted; any scanner reporting malware fails the file closed even if that scanner was optional

### Backup and restore

- Added backup/restore for the Postgres database and related integration data, with a real recovery procedure replacing the earlier stale docs
- Backup/restore scripts validate before acting: disabled integrations are skipped, a non-empty restore target is refused, checksum mismatches are detected, and a failed verification aborts the restore
- `create-backup.sh` runs correctly under bash <4.4, including macOS's stock system bash, with both optional integrations disabled — the documented default configuration

### Dashboard and UI

- Added availability badges (owned/requested/waiting/etc.) that turn green as soon as content is actually available and don't show a stale state mid-search
- Ebook/audiobook chips on search and detail pages now link out to the external book page
- Cleaned up the footer, consolidated scattered refresh messaging, added a task bar, reduced the visual size of the security-scan panel on the dashboard, and cleaned up the request/history trail for readability

### Testing

- Added CI: a zero-warning build, the full test suite including Testcontainers-based Postgres integration tests, NuGet vulnerable-package scanning, the backup/restore script test suite, and container image vulnerability scanning (CRITICAL/HIGH CVEs) on the published image
- Added Playwright browser-based end-to-end tests
- Added a migration/upgrade test suite validating schema upgrades between versions

**Container images**

```text
ghcr.io/jake1164/family-librarian:v1.0.0-alpha.1
ghcr.io/jake1164/family-librarian:alpha
```
