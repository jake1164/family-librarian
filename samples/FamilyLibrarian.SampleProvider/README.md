# Family Librarian Sample Provider

A minimal, working reference implementation of Family Librarian's external-provider
protocol (M13). It runs out-of-process — a separate container Family Librarian talks
to over plain HTTP — and never receives the application database, other providers'
credentials, or the destination library. It exists to prove the protocol is real and
implementable, and to give a third party a working starting point in any language.

Two canned public-domain candidates ("Pride and Prejudice", "Frankenstein"), an
optional shared-secret bearer check, and a genuinely asynchronous `/acquire` (a
3-second simulated delay before the job reports `Completed`) so a client has to do
real polling, not just call a synchronous stub. The delay is three "stages" of
`SampleProvider:JobStageMilliseconds` (default `1000`); the repository's conformance
tests shorten it so they observe the same state sequence without waiting for it.

## The protocol

| Method & path                    | Purpose                                                  |
|-----------------------------------|-----------------------------------------------------------|
| `GET /manifest`                   | Identity, protocol version, and declared capabilities |
| `GET /health`                     | v2 health plus per-operation availability                   |
| `POST /search`                    | v2 work/edition evidence → structured candidate evidence    |
| `POST /acquire`                   | Exact candidate reference/revision/token → durable v2 job   |
| `GET /acquire/{jobId}`            | v2 state, phase, progress, interaction, or structured error |
| `GET /acquire/{jobId}/outputs`    | Describes retained outputs after completion                  |
| `GET /acquire/{jobId}/outputs/{outputId}` | Streams one file output                              |
| `POST /acquire/{jobId}/cancel`    | Best-effort cancellation                                    |
| `DELETE /acquire/{jobId}`         | Best-effort cleanup                                         |

An optional `Authorization: Bearer <token>` header carries the scoped API key
Family Librarian was given for this registration — checked here only if
`SAMPLE_PROVIDER_API_KEY` is set.

The artifact this provider returns is a genuinely valid (if trivial) EPUB — a real
`PK\x03\x04`-signed ZIP whose first entry is an uncompressed `mimetype` file
containing `application/epub+zip` — so it survives Family Librarian's own
content-type/extension validation on the way into quarantine, the same as any real
provider's file must.

## Running it

```bash
dotnet run --project samples/FamilyLibrarian.SampleProvider
```

or, from the repository root (the build needs `Directory.Build.props` from there):

```bash
docker build -f samples/FamilyLibrarian.SampleProvider/Dockerfile -t family-librarian-sample-provider .
docker run -p 8081:8080 family-librarian-sample-provider
```

Then register it in Family Librarian at **Admin → External providers** with base
URL `http://localhost:8081` (or the container's address on your Compose network),
Test Connection, enable it, and search for "Pride and Prejudice" or "Frankenstein".

## Simulated supervised acquisition

Set `SAMPLE_PROVIDER_SUPERVISED_FIXTURES=1` (or `SampleProvider:SupervisedFixtures`)
to add one invented book, "The Salt Orchard", that behaves as protocol section 8c
describes: it is offered only to fallback and administrator searches, downloads
nothing until approved, and then waits until it stops counting against a pretend
allowance, unless the cost is accepted instead. The manifest then also declares
`fallback-search` and `approval-control`. It is off by default.

The copy carries the author the request names, when it names one, so a catalogue that gives "The Salt Orchard" another
author still sees it as the book asked for.

| Setting (milliseconds) | Default | Meaning |
|---|---|---|
| `SampleProvider:ApprovalWindowMilliseconds` | `3600000` | How long an approval lasts |
| `SampleProvider:CheckSpacingMilliseconds` | `120000` | Minimum time before "check now" is accepted |

`SampleProvider:JobStageMilliseconds` also sets how often a waiting approval is
checked by itself. These routes stand in for what happens at a real source and are
not part of the protocol: `POST /test/supervised/cost/{none|incurred|unknown}`,
`POST /test/supervised/invalidate` (withdraws pending approvals) and
`POST /test/supervised/reset`.
