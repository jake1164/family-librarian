using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Delivery;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Authentication;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.Delivery;
using FamilyLibrarian.Contracts.Publishing;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Delivery;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// Covers the end-to-end publishing pipeline through the real HTTP endpoints:
/// approving a manually imported asset triggers a publish attempt, the result
/// appears in the admin queue, and Recheck can move it forward.
/// </summary>
[TestClass]
public sealed class PublishingQueueEndpointTests
{
    [TestMethod]
    public async Task AdminUnconfirmedResendRequiresExplicitConsentAndPreservesHistoryAndPrivacy()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IEbookDeliveryProvider>();
            services.AddSingleton<IEbookDeliveryProvider>(new DeterministicEbookDeliveryProvider());
        });
        using var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsAdminAsync(admin);
        using var owner = await fixture.CreateUserClientAsync();
        owner.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(owner));
        Guid id;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await database.Users.SingleAsync(row => row.Email == WebTestFixture.UserEmail);
            var now = DateTimeOffset.UtcNow;
            var target = new DeliveryTarget(user.Id, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "current@kindle.com", now);
            var attempt = new DeliveryAttempt(null, user.Id, target.Id, "cwa", "42", "epub", false, 3, now, "Support book");
            attempt.TransitionTo(DeliveryAttemptStatus.Submitting, now);
            attempt.TransitionTo(DeliveryAttemptStatus.Submitted, now);
            database.DeliveryTargets.Add(target);
            database.DeliveryAttempts.Add(attempt);
            await database.SaveChangesAsync();
            id = attempt.Id;
        }
        var retryPath = $"/api/v1/admin/publishing/delivery-attempts/{id}/retry";
        Assert.AreEqual(HttpStatusCode.Forbidden, (await owner.PostAsync(retryPath + "?confirmPossibleDuplicate=true", null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PostAsync(retryPath + "?confirmPossibleDuplicate=true", null)).StatusCode);
        admin.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(admin));
        Assert.IsFalse((await admin.PostAsync(retryPath, null)).IsSuccessStatusCode);

        // A send CWA accepted with its arrival unconfirmed is finished work: the history, not the current work, holds it.
        Assert.IsFalse((await GetQueueAsync(admin)).DeliveryAttempts.Any(a => a.Id == id));
        var sent = (await GetHistoryAsync(admin)).Items.Single(item => item.DeliveryAttempt?.Id == id).DeliveryAttempt!;
        Assert.IsTrue(sent.CanRetry);
        Assert.AreEqual("current@kindle.com", sent.CurrentTargetAddress);
        Assert.AreEqual(true, sent.CurrentTargetEnabled);
        Assert.AreEqual("cwa", sent.Provider);
        Assert.AreEqual("epub", sent.BookFormat);
        Assert.IsFalse(sent.Convert);
        Assert.IsNotNull(sent.StartedAtUtc);
        Assert.IsNotNull(sent.CompletedAtUtc);

        (await admin.PostAsync(retryPath + "?confirmPossibleDuplicate=true", null)).EnsureSuccessStatusCode();
        (await admin.PostAsync(retryPath + "?confirmPossibleDuplicate=true", null)).EnsureSuccessStatusCode();
        var history = (await GetHistoryAsync(admin)).Items.Single(item => item.DeliveryAttempt!.DeliveryId == sent.DeliveryId).Attempts.ToArray();
        Assert.HasCount(2, history, "A repeated stale command reuses the successor.");
        Assert.AreEqual("Unconfirmed", history.Single(a => a.Id == id).ConfirmationStatus);
        Assert.IsNull(history.Single(a => a.Id == id).ConfirmedAtUtc);
        Assert.IsFalse(history.Single(a => a.Id == id).CanRetry);
        var latest = history.Single(a => a.IsLatest);
        Assert.AreEqual(4, latest.AttemptNumber);
        Assert.AreEqual("Submitted", latest.Status);

        (await owner.PostAsync($"/api/v1/me/delivery/kindle/attempts/{latest.Id}/confirm-received", null)).EnsureSuccessStatusCode();
        Assert.IsFalse((await admin.PostAsync($"/api/v1/admin/publishing/delivery-attempts/{latest.Id}/retry?confirmPossibleDuplicate=true", null)).IsSuccessStatusCode);
        var personal = await owner.GetStringAsync($"/api/v1/me/delivery/kindle/attempts/{id}");
        Assert.IsFalse(personal.Contains("currentTargetAddress", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task PersonalHistoryIsPrivateAndAdminsCanSupportReportedMissingStandaloneBooks()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IEbookDeliveryProvider>();
            services.AddSingleton<IEbookDeliveryProvider>(new DeterministicEbookDeliveryProvider());
        });
        using var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsAdminAsync(admin);
        admin.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(admin));
        using var owner = await fixture.CreateUserClientAsync();
        owner.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(owner));
        Guid id;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await database.Users.SingleAsync(row => row.Email == WebTestFixture.UserEmail);
            var target = new DeliveryTarget(user.Id, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "reader@kindle.com", DateTimeOffset.UtcNow);
            var attempt = new DeliveryAttempt(null, user.Id, target.Id, "cwa", "personal-42", "epub", true, 1,
                DateTimeOffset.UtcNow, "A standalone library book");
            attempt.TransitionTo(DeliveryAttemptStatus.Submitting, DateTimeOffset.UtcNow);
            attempt.TransitionTo(DeliveryAttemptStatus.Submitted, DateTimeOffset.UtcNow);
            database.DeliveryTargets.Add(target);
            database.DeliveryAttempts.Add(attempt);
            await database.SaveChangesAsync();
            id = attempt.Id;
        }
        using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/me/delivery/kindle/attempts")).StatusCode);
        owner.DefaultRequestHeaders.Remove(AntiforgeryTokenEndpoint.HeaderName);
        Assert.AreEqual(HttpStatusCode.BadRequest,
            (await owner.PostAsync($"/api/v1/me/delivery/kindle/attempts/{id}/report-missing", null)).StatusCode);
        owner.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(owner));
        var mine = await owner.GetFromJsonAsync<PersonalDeliveryAttemptResponse[]>("/api/v1/me/delivery/kindle/attempts");
        Assert.IsNotNull(mine);
        Assert.AreEqual("A standalone library book", mine.Single(item => item.Id == id).BookTitle);
        Assert.IsNull(mine.Single(item => item.Id == id).RequestId);
        Assert.AreEqual(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/me/delivery/kindle/attempts/{id}")).StatusCode);
        var adminsOwnHistory = await admin.GetFromJsonAsync<PersonalDeliveryAttemptResponse[]>("/api/v1/me/delivery/kindle/attempts");
        Assert.IsFalse(adminsOwnHistory!.Any(item => item.Id == id));
        Assert.AreEqual(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/publishing/queue")).StatusCode);

        (await owner.PostAsync($"/api/v1/me/delivery/kindle/attempts/{id}/report-missing", null)).EnsureSuccessStatusCode();
        var queue = await admin.GetFromJsonAsync<PublishingQueueResponse>("/api/v1/admin/publishing/queue");
        var missing = queue!.DeliveryAttempts.Single(item => item.Id == id);
        Assert.AreEqual("A standalone library book", missing.WorkTitle);
        Assert.AreEqual("Submitted", missing.Status);
        Assert.AreEqual("ReportedMissing", missing.ConfirmationStatus);
        Assert.IsNotNull(missing.ConfirmedAtUtc);
        Assert.IsTrue(missing.CanRetry);
        Assert.IsTrue(missing.IsLatest);

        (await admin.PostAsync($"/api/v1/admin/publishing/delivery-attempts/{id}/retry", null)).EnsureSuccessStatusCode();
        Assert.IsFalse((await GetQueueAsync(admin)).DeliveryAttempts.Any(item => item.DeliveryId == missing.DeliveryId),
            "The resend was sent and is awaiting the recipient, so the delivery is no longer current work.");
        var history = (await GetHistoryAsync(admin)).Items.Single(item => item.DeliveryAttempt!.DeliveryId == missing.DeliveryId).Attempts.ToArray();
        Assert.HasCount(2, history);
        Assert.IsFalse(history.Single(item => item.Id == id).IsLatest);
        Assert.IsFalse(history.Single(item => item.Id == id).CanRetry);
        var latest = history.Single(item => item.IsLatest);
        Assert.AreEqual("Unconfirmed", latest.ConfirmationStatus);
        var detail = await owner.GetFromJsonAsync<PersonalDeliveryAttemptResponse>($"/api/v1/me/delivery/kindle/attempts/{id}");
        Assert.AreEqual(latest.Id, detail!.LatestAttemptId);
        (await owner.PostAsync($"/api/v1/me/delivery/kindle/attempts/{latest.Id}/confirm-received", null)).EnsureSuccessStatusCode();
        var confirmed = (await GetHistoryAsync(admin)).Items.Single(item => item.DeliveryAttempt!.Id == latest.Id).DeliveryAttempt!;
        Assert.AreEqual("Confirmed", confirmed.ConfirmationStatus);
        Assert.IsFalse(confirmed.CanRetry);
    }

    [TestMethod]
    public async Task SupportHistoryShowsCooldownAndExhaustionOnlyForTheLatestAttempt()
    {
        await using var isolated = await WebTestFixture.CreateAsync();
        var fixture = WebTestFixture.Require(isolated);
        using var admin = await fixture.CreateAdminClientAsync();
        Guid deliveryId;
        Guid waitingId;
        var now = DateTimeOffset.UtcNow;
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await database.Users.SingleAsync(row => row.Email == FamilyLibrarianAppFactory.AdminEmail);
            var target = new DeliveryTarget(user.Id, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "reader@kindle.com", now);
            database.DeliveryTargets.Add(target);
            deliveryId = Guid.NewGuid();
            for (var number = 1; number <= 3; number++)
            {
                var attempt = new DeliveryAttempt(null, user.Id, target.Id, "cwa", "exhausted", "epub", false, number, now,
                    deliveryId: deliveryId);
                attempt.TransitionTo(DeliveryAttemptStatus.Submitting, now);
                attempt.TransitionTo(DeliveryAttemptStatus.Failed, now, "offline", retryable: true);
                database.DeliveryAttempts.Add(attempt);
            }
            var waiting = new DeliveryAttempt(null, user.Id, target.Id, "cwa", "cooldown", "epub", false, 1, now);
            waiting.TransitionTo(DeliveryAttemptStatus.Submitting, now);
            waiting.TransitionTo(DeliveryAttemptStatus.Failed, now, "offline", retryable: true);
            database.DeliveryAttempts.Add(waiting);
            waitingId = waiting.Id;
            await database.SaveChangesAsync();
        }
        var queue = await admin.GetFromJsonAsync<PublishingQueueResponse>("/api/v1/admin/publishing/queue");
        var rows = queue!.DeliveryAttempts.Where(item => item.DeliveryId == deliveryId).ToArray();
        Assert.HasCount(3, rows);
        Assert.IsTrue(rows.Single(item => item.IsLatest).AutomaticRetriesExhausted);
        Assert.IsTrue(rows.Where(item => !item.IsLatest).All(item => !item.CanRetry && item.NextAutomaticRetryAtUtc is null));
        Assert.IsNull(rows.Single(item => item.IsLatest).NextAutomaticRetryAtUtc);
        var next = queue.DeliveryAttempts.Single(item => item.Id == waitingId).NextAutomaticRetryAtUtc;
        Assert.IsNotNull(next);
        Assert.IsTrue(Math.Abs((next.Value - now.AddMinutes(2)).TotalMilliseconds) < 1);
    }

    [TestMethod]
    public async Task ALostAudiobookUploadIsHeldReconciledAndLinkedThroughTheConfiguredBasePath()
    {
        var fixture = WebTestFixture.Require(_fixture);
        var abs = new ScriptedAudiobookshelfApiClient
        {
            UploadResult = new AudiobookshelfUploadResult(false, null, "Upload failed with status 500.", 500, "no files provided, or upload directory already exists")
        };
        await using var factory = ScriptedFactory(fixture, abs);
        using var client = await SignedInAdminAsync(factory);
        await ConfigureAudiobookshelfAsync(client, "https://media.example.test/audiobookshelf/");
        var (requestId, formatId) = await CreateAudiobookRequestAsync(client);

        await ManualImportAudiobookAndApproveAsync(client, requestId, formatId);

        var held = (await GetQueueAsync(client)).Deliveries.Single(entry => entry.RequestId == requestId);
        Assert.AreEqual("NeedsReview", held.Status);
        StringAssert.Contains(held.FailureReason, "not known whether the upload arrived");
        Assert.IsNull(held.ExternalItemUrl, "Nothing is linked until the item is known to be there.");

        // Recheck while Audiobookshelf has not listed the upload yet: nothing is found and nothing is sent again.
        Assert.AreEqual(HttpStatusCode.NoContent, (await client.PostAsync(RecheckPath(held.Id, false), null)).StatusCode);
        Assert.AreEqual("NeedsReview", (await FindDeliveryAsync(client, held.Id)).Status);
        Assert.AreEqual(1, abs.UploadCount);

        // The scan finished: the item in the exact upload folder is ours, and the link keeps the base path.
        abs.UploadedItem = BookMatchResult.Match(new CandidateBook("li_ours", "The Hobbit", "J. R. R. Tolkien"));
        Assert.AreEqual(HttpStatusCode.NoContent, (await client.PostAsync(RecheckPath(held.Id, false), null)).StatusCode);

        var delivered = await FindDeliveryAsync(client, held.Id);
        Assert.AreEqual("Delivered", delivered.Status);
        Assert.AreEqual("li_ours", delivered.ExternalItemId);
        Assert.AreEqual("https://media.example.test/audiobookshelf/item/li_ours", delivered.ExternalItemUrl);
        Assert.AreEqual(1, abs.UploadCount, "The lost response was never turned into a second upload.");
    }

    [TestMethod]
    public async Task AnUncertainUploadIsLookedForWhereItWentAndNeverRetargetedByLaterSettings()
    {
        var fixture = WebTestFixture.Require(_fixture);
        var abs = new ScriptedAudiobookshelfApiClient
        {
            UploadResult = new AudiobookshelfUploadResult(false, null, "Upload failed with status 500.", 500, "no files provided, or upload directory already exists")
        };
        await using var factory = ScriptedFactory(fixture, abs);
        using var client = await SignedInAdminAsync(factory);
        await ConfigureAudiobookshelfAsync(client, null);
        var (requestId, formatId) = await CreateAudiobookRequestAsync(client);
        await ManualImportAudiobookAndApproveAsync(client, requestId, formatId);
        var held = (await GetQueueAsync(client)).Deliveries.Single(entry => entry.RequestId == requestId);
        Assert.AreEqual("NeedsReview", held.Status);

        // The destination and name the upload was sent as are stored with the delivery, before the upload went out.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Deliveries.SingleAsync(entry => entry.Id == held.Id);
            Assert.AreEqual("https://abs.example.test", stored.UploadDestination);
            Assert.AreEqual("lib-1", stored.UploadLibraryId);
            Assert.AreEqual("folder-1", stored.UploadFolderId);
            Assert.IsFalse(string.IsNullOrWhiteSpace(stored.UploadTitle));
        }

        // The administrator later points Audiobookshelf at another library. A confirmed retry must not follow it there.
        abs.Target = new AudiobookshelfUploadTarget("https://abs.example.test", "another-library", "folder-1");
        abs.UploadResult = new AudiobookshelfUploadResult(true, "li_elsewhere", null);
        Assert.AreEqual(HttpStatusCode.NoContent, (await client.PostAsync(RecheckPath(held.Id, true), null)).StatusCode);

        var stillHeld = await FindDeliveryAsync(client, held.Id);
        Assert.AreEqual("NeedsReview", stillHeld.Status);
        StringAssert.Contains(stillHeld.FailureReason, "was changed after this upload was sent");
        Assert.AreEqual(1, abs.UploadCount, "Nothing was uploaded to the new library.");
        Assert.AreEqual("lib-1", abs.LookupIdentities.Last().Target.LibraryId, "The original library is the one searched.");

        // With the original destination back and the item listed, the lost upload is recognised, not repeated.
        abs.Target = new AudiobookshelfUploadTarget("https://abs.example.test", "lib-1", "folder-1");
        abs.UploadedItem = BookMatchResult.Match(new CandidateBook("li_original", "x", "y"));
        Assert.AreEqual(HttpStatusCode.NoContent, (await client.PostAsync(RecheckPath(held.Id, false), null)).StatusCode);
        Assert.AreEqual("Delivered", (await FindDeliveryAsync(client, held.Id)).Status);
        Assert.AreEqual(1, abs.UploadCount);
    }

    [TestMethod]
    public async Task ARefusedAudiobookUploadExplainsThePermissionAndRetryPublishingDelivers()
    {
        var fixture = WebTestFixture.Require(_fixture);
        var abs = new ScriptedAudiobookshelfApiClient
        {
            UploadResult = new AudiobookshelfUploadResult(false, null, "Upload failed with status 403.", 403, "A user with upload permissions is required")
        };
        await using var factory = ScriptedFactory(fixture, abs);
        using var client = await SignedInAdminAsync(factory);
        await ConfigureAudiobookshelfAsync(client, null);
        var (requestId, formatId) = await CreateAudiobookRequestAsync(client);

        await ManualImportAudiobookAndApproveAsync(client, requestId, formatId);

        var failed = (await GetQueueAsync(client)).Deliveries.Single(entry => entry.RequestId == requestId);
        Assert.AreEqual("Failed", failed.Status);
        StringAssert.Contains(failed.FailureReason, "Can Upload");
        StringAssert.Contains(failed.FailureReason, "Retry publishing");

        abs.UploadResult = new AudiobookshelfUploadResult(true, "li_fixed", null);
        Assert.AreEqual(HttpStatusCode.NoContent, (await client.PostAsync(RecheckPath(failed.Id, false), null)).StatusCode);

        var delivered = await FindDeliveryAsync(client, failed.Id);
        Assert.AreEqual("Delivered", delivered.Status);
        Assert.AreEqual("https://abs.example.test/item/li_fixed", delivered.ExternalItemUrl);
        Assert.AreEqual(2, abs.UploadCount);
    }

    [TestMethod]
    public async Task TwoAdministratorsConfirmingAtOnceUploadAHeldAudiobookOnlyOnce()
    {
        var fixture = WebTestFixture.Require(_fixture);
        var abs = new ScriptedAudiobookshelfApiClient
        {
            UploadResult = new AudiobookshelfUploadResult(false, null, "Upload failed with status 502.", 502, "bad gateway")
        };
        await using var factory = ScriptedFactory(fixture, abs);
        using var client = await SignedInAdminAsync(factory);
        await ConfigureAudiobookshelfAsync(client, null);
        var (requestId, formatId) = await CreateAudiobookRequestAsync(client);
        await ManualImportAudiobookAndApproveAsync(client, requestId, formatId);
        var held = (await GetQueueAsync(client)).Deliveries.Single(entry => entry.RequestId == requestId);
        Assert.AreEqual("NeedsReview", held.Status);
        abs.UploadResult = new AudiobookshelfUploadResult(true, "li_once", null);
        abs.UploadDelay = TimeSpan.FromMilliseconds(250);

        var responses = await Task.WhenAll(
            client.PostAsync(RecheckPath(held.Id, true), null),
            client.PostAsync(RecheckPath(held.Id, true), null));

        Assert.IsTrue(responses.All(response => response.StatusCode == HttpStatusCode.NoContent));
        Assert.AreEqual(2, abs.UploadCount, "One failed attempt plus exactly one confirmed retry.");
        Assert.AreEqual("Delivered", (await FindDeliveryAsync(client, held.Id)).Status);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnAdminCanLinkAVerifiedExistingAudiobookWithoutUploadingAgain(bool legacy)
    {
        var fixture = WebTestFixture.Require(_fixture);
        var abs = new ScriptedAudiobookshelfApiClient
        {
            UploadResult = new AudiobookshelfUploadResult(false, null, "Upload answer lost.", 502)
        };
        await using var factory = ScriptedFactory(fixture, abs);
        using var admin = await SignedInAdminAsync(factory);
        await ConfigureAudiobookshelfAsync(admin, null);
        var (requestId, formatId) = await CreateAudiobookRequestAsync(admin);
        await ManualImportAudiobookAndApproveAsync(admin, requestId, formatId);
        var held = (await GetQueueAsync(admin)).Deliveries.Single(entry => entry.RequestId == requestId);
        Assert.AreEqual("NeedsReview", held.Status);
        var attempted = abs.UploadIdentities.Single();

        if (legacy)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var entry = database.Entry(await database.Set<AudiobookshelfDelivery>().SingleAsync(row => row.Id == held.Id));
            entry.Property(delivery => delivery.UploadDestination).CurrentValue = null;
            entry.Property(delivery => delivery.UploadLibraryId).CurrentValue = null;
            entry.Property(delivery => delivery.UploadFolderId).CurrentValue = null;
            entry.Property(delivery => delivery.UploadTitle).CurrentValue = null;
            entry.Property(delivery => delivery.UploadAuthor).CurrentValue = null;
            await database.SaveChangesAsync();
        }

        var route = $"/api/v1/admin/publishing/deliveries/{held.Id:D}/link-existing";
        var selection = new LinkAudiobookshelfItemRequest("li_existing", true);
        using var member = await fixture.CreateUserClientAsync();
        using var forbidden = await member.PostAsJsonAsync(route, selection);
        Assert.AreEqual(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var forged = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsAdminAsync(forged);
        using var noToken = await forged.PostAsJsonAsync(route, selection);
        Assert.AreEqual(HttpStatusCode.BadRequest, noToken.StatusCode);
        using var noConfirmation = await admin.PostAsJsonAsync(route, selection with { Confirmed = false });
        Assert.AreEqual(HttpStatusCode.BadRequest, noConfirmation.StatusCode);
        Assert.IsEmpty(abs.RecoveryTargets);

        if (!legacy)
        {
            abs.Target = attempted.Target with { Destination = "https://other.example.test" };
            using var changedTarget = await admin.PostAsJsonAsync(route, selection);
            Assert.AreEqual(HttpStatusCode.Conflict, changedTarget.StatusCode);
            Assert.IsEmpty(abs.RecoveryTargets);
            abs.Target = attempted.Target with { FolderId = "other-current-folder" };
        }

        abs.RecoveryItem = new("li_existing", "A different book", attempted.Author);
        using var wrongBook = await admin.PostAsJsonAsync(route, selection);
        Assert.AreEqual(HttpStatusCode.Conflict, wrongBook.StatusCode);
        Assert.AreEqual("NeedsReview", (await FindDeliveryAsync(admin, held.Id)).Status);

        abs.RecoveryItem = new("li_existing", attempted.Title, attempted.Author);
        using var linked = await admin.PostAsJsonAsync(route, selection);
        using var replayed = await admin.PostAsJsonAsync(route, selection);
        Assert.AreEqual(HttpStatusCode.NoContent, linked.StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, replayed.StatusCode);
        Assert.AreEqual(1, abs.UploadCount);
        Assert.IsTrue(abs.RecoveryTargets.All(target => target == attempted.Target));
        Assert.HasCount(2, abs.RecoveryTargets, "The replay does not contact Audiobookshelf.");
        var delivered = await FindDeliveryAsync(admin, held.Id);
        Assert.AreEqual("Delivered", delivered.Status);
        Assert.AreEqual("li_existing", delivered.ExternalItemId);
    }

    [TestMethod]
    public async Task ARecheckOfAnUnknownDeliveryIsNotFound()
    {
        var fixture = WebTestFixture.Require(_fixture);
        using var client = await fixture.CreateAdminClientAsync();
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(client));

        Assert.AreEqual(HttpStatusCode.NotFound, (await client.PostAsync(RecheckPath(Guid.NewGuid(), true), null)).StatusCode);
    }

    [TestMethod]
    public async Task TheDestinationReportsEachReadinessCheckSeparatelyAndNeverAGreenCheckForAnUnverifiedUpload()
    {
        var fixture = WebTestFixture.Require(_fixture);
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IAudiobookshelfConnectionTester>();
            services.AddSingleton<IAudiobookshelfConnectionTester>(new ReadOnlyEvidenceTester());
        });
        using var client = await SignedInAdminAsync(factory);
        await ConfigureAudiobookshelfAsync(client, null);

        var test = await (await client.PostAsync("/api/v1/admin/publishing/audiobookshelf/test", null))
            .Content.ReadFromJsonAsync<PublishingConnectionTestResponse>();
        var saved = await client.GetFromJsonAsync<AudiobookshelfSettingsResponse>("/api/v1/admin/publishing/audiobookshelf/");

        foreach (var checks in new[] { test!.Checks, saved!.Readiness })
        {
            Assert.IsNotNull(checks);
            // The first three come from the read-only test; the fourth is how real deliveries went (the fixture's database is shared,
            // so only its presence and independence from the test are asserted).
            Assert.AreEqual(
                "Connection and sign-in=Passed;Library access=Passed;Upload permission=Unverified",
                string.Join(";", checks.Take(3).Select(check => $"{check.Capability}={check.Result}")));
            Assert.AreEqual("Publishing", checks[3].Capability);
            Assert.HasCount(4, checks);
        }
    }

    private static string RecheckPath(Guid deliveryId, bool confirm) =>
        $"/api/v1/admin/publishing/deliveries/{deliveryId}/recheck?confirmPossibleDuplicate={confirm.ToString().ToLowerInvariant()}";

    private static Task<PublishingQueueResponse> GetQueueAsync(HttpClient client) =>
        client.GetFromJsonAsync<PublishingQueueResponse>("/api/v1/admin/publishing/queue")!;

    private static Task<PublishingHistoryResponse> GetHistoryAsync(HttpClient client, string query = "") =>
        client.GetFromJsonAsync<PublishingHistoryResponse>($"/api/v1/admin/publishing/history?pageSize=100{query}")!;

    /// <summary>A delivery is current work until it is delivered and history afterwards; these tests care about the delivery, not where it is listed.</summary>
    private static async Task<AudiobookshelfDeliveryResponse> FindDeliveryAsync(HttpClient client, Guid id) =>
        (await GetQueueAsync(client)).Deliveries.FirstOrDefault(entry => entry.Id == id)
        ?? (await GetHistoryAsync(client)).Items.Select(item => item.Delivery).Single(entry => entry?.Id == id)!;

    private static FamilyLibrarianAppFactory ScriptedFactory(WebTestFixture fixture, ScriptedAudiobookshelfApiClient abs) =>
        new(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IAudiobookshelfApiClient>();
            services.AddSingleton<IAudiobookshelfApiClient>(abs);
        });

    private static async Task<HttpClient> SignedInAdminAsync(FamilyLibrarianAppFactory factory)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsAdminAsync(client);
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(client));
        return client;
    }

    private static async Task ConfigureAudiobookshelfAsync(HttpClient client, string? publicUrl)
    {
        (await client.PutAsJsonAsync(
            "/api/v1/admin/publishing/audiobookshelf/",
            new SetAudiobookshelfSettingsRequest("https://abs.example.test", publicUrl, "lib-1", "folder-1"))).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(
            "/api/v1/admin/publishing/audiobookshelf/api-token", new SetPublishingSecretRequest("a-test-token"))).EnsureSuccessStatusCode();
        (await client.PostAsync("/api/v1/admin/publishing/audiobookshelf/test", null)).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(
            "/api/v1/admin/publishing/audiobookshelf/enabled", new SetPublishingEnabledRequest(true))).EnsureSuccessStatusCode();
    }

    /// <summary>Reports a passing read of the server and library, and an upload permission it could not read.</summary>
    private sealed class ReadOnlyEvidenceTester : IAudiobookshelfConnectionTester
    {
        public Task<ConnectionTestOutcome> TestAsync(
            FamilyLibrarian.Domain.Publishing.AudiobookshelfSettings settings, CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionTestOutcome(
                true,
                "Connected and found the configured library. Upload permission: unverified.",
                Readiness: new PublishingReadiness(
                    FamilyLibrarian.Domain.Publishing.PublishingCheckResult.Passed,
                    FamilyLibrarian.Domain.Publishing.PublishingCheckResult.Passed,
                    FamilyLibrarian.Domain.Publishing.PublishingCheckResult.Unverified)));
    }

    private static WebTestFixture? _fixture;

    [ClassInitialize]
    public static async Task InitializeAsync(TestContext testContext)
    {
        ArgumentNullException.ThrowIfNull(testContext);
        _fixture = await WebTestFixture.CreateAsync();
    }

    [ClassCleanup]
    public static async Task CleanupAsync()
    {
        if (_fixture is not null)
        {
            await _fixture.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task AnApprovedEbookAppearsInTheQueueAwaitingVerificationByDefault()
    {
        // The shared fixture's default fakes (AlwaysSucceedsCwaIngestTransport,
        // AlwaysEmptyCwaCatalogClient) mean the handoff always succeeds but the
        // immediate catalog check never finds it — exactly the "asynchronous
        // ingest, nothing confirmed yet" case Recheck exists for.
        var fixture = WebTestFixture.Require(_fixture);
        using var client = await fixture.CreateAdminClientAsync();
        var token = await WebTestFixture.GetAntiforgeryTokenAsync(client);
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, token);

        await ConfigureCwaAsync(client);
        var (requestId, formatId) = await CreateEbookRequestAsync(client);
        var assetId = await ManualImportAndApproveAsync(client, requestId, formatId);

        var queue = await client.GetFromJsonAsync<PublishingQueueResponse>("/api/v1/admin/publishing/queue");
        Assert.IsNotNull(queue);
        var import = queue.LibraryImports.SingleOrDefault(entry => entry.RequestId == requestId);
        Assert.IsNotNull(import, "The approved ebook should have a library-import queue entry.");
        Assert.AreEqual("AwaitingVerification", import.Status);
        Assert.IsNull(import.ExternalBookId);

        // Recheck with the still-empty catalog fake leaves it exactly where it was.
        var recheck = await client.PostAsync($"/api/v1/admin/publishing/library-imports/{import.Id}/recheck", content: null);
        Assert.AreEqual(HttpStatusCode.NoContent, recheck.StatusCode);

        var queueAfter = await client.GetFromJsonAsync<PublishingQueueResponse>("/api/v1/admin/publishing/queue");
        var importAfter = queueAfter!.LibraryImports.Single(entry => entry.Id == import.Id);
        Assert.AreEqual("AwaitingVerification", importAfter.Status);
    }

    [TestMethod]
    public async Task RecheckMarksTheImportAvailableOnceTheCatalogFindsIt()
    {
        var fixture = WebTestFixture.Require(_fixture);
        await using var factory = new FamilyLibrarianAppFactory(
            fixture.ConnectionString,
            services =>
            {
                services.RemoveAll<ICwaCatalogClient>();
                services.AddSingleton<ICwaCatalogClient>(new DeterministicCatalogClient(bookIdOnFirstCall: null));
            });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsAdminAsync(client);
        var token = await WebTestFixture.GetAntiforgeryTokenAsync(client);
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, token);

        await ConfigureCwaAsync(client);
        var (requestId, formatId) = await CreateEbookRequestAsync(client);
        await ManualImportAndApproveAsync(client, requestId, formatId);

        var queue = await client.GetFromJsonAsync<PublishingQueueResponse>("/api/v1/admin/publishing/queue");
        var import = queue!.LibraryImports.Single(entry => entry.RequestId == requestId);
        Assert.AreEqual("AwaitingVerification", import.Status);

        // Flip the fake to now report the book found, then recheck.
        var catalogClient = (DeterministicCatalogClient)factory.Services.GetRequiredService<ICwaCatalogClient>();
        catalogClient.NextBookId = "123";

        var recheck = await client.PostAsync($"/api/v1/admin/publishing/library-imports/{import.Id}/recheck", content: null);
        Assert.AreEqual(HttpStatusCode.NoContent, recheck.StatusCode);

        // A finished publish stays visible (with its book id) in the history rather than disappearing, since there is no
        // other admin surface where a successful publish shows up; it leaves the current work, which is only what is unresolved.
        var queueAfter = await GetQueueAsync(client);
        Assert.IsFalse(queueAfter.LibraryImports.Any(entry => entry.Id == import.Id));
        var importAfter = (await GetHistoryAsync(client)).Items.SingleOrDefault(item => item.LibraryImport?.Id == import.Id)?.LibraryImport;
        Assert.IsNotNull(importAfter);
        Assert.AreEqual("Available", importAfter.Status);
        Assert.AreEqual("123", importAfter.ExternalBookId);
    }

    [TestMethod]
    public async Task AnApprovedAudiobookIsDeliveredImmediatelyByDefault()
    {
        // AlwaysEmptyAudiobookshelfApiClient reports no existing item, then a
        // successful upload with a generated id — the ordinary "clean" path.
        var fixture = WebTestFixture.Require(_fixture);
        using var client = await fixture.CreateAdminClientAsync();
        var token = await WebTestFixture.GetAntiforgeryTokenAsync(client);
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, token);

        await ConfigureAudiobookshelfAsync(client);
        var (requestId, formatId) = await CreateAudiobookRequestAsync(client);
        await ManualImportAudiobookAndApproveAsync(client, requestId, formatId);

        var history = await GetHistoryAsync(client);
        var delivery = history.Items.Select(item => item.Delivery).SingleOrDefault(entry => entry?.RequestId == requestId);
        Assert.IsNotNull(delivery, "The approved audiobook should have a delivery entry, finished work being in the history.");
        Assert.IsFalse((await GetQueueAsync(client)).Deliveries.Any(entry => entry.RequestId == requestId));
        Assert.AreEqual("Delivered", delivery.Status);
        Assert.IsNotNull(delivery.ExternalItemId);
    }

    [TestMethod]
    public async Task ARequesterSeesADeliveryPerChosenKindleAndDeletingOneKeepsItsHistory()
    {
        var fixture = WebTestFixture.Require(_fixture);
        await using var factory = new FamilyLibrarianAppFactory(
            fixture.ConnectionString,
            services =>
            {
                services.RemoveAll<ICwaCatalogClient>();
                services.AddSingleton<ICwaCatalogClient>(new DeterministicCatalogClient(bookIdOnFirstCall: null));
                services.RemoveAll<IEbookDeliveryProvider>();
                services.AddSingleton<IEbookDeliveryProvider>(new DeterministicEbookDeliveryProvider());
            });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsAdminAsync(client);
        var token = await WebTestFixture.GetAntiforgeryTokenAsync(client);
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, token);

        await ConfigureCwaAsync(client);

        var target = await SetKindleTargetAsync(client, "reader@kindle.example");
        var tablet = await SetKindleTargetAsync(client, "tablet@kindle.example");

        var resolve = await client.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        resolve.EnsureSuccessStatusCode();
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);
        var workId = await WebTestFixture.Require(_fixture).CopyWorkForTestAsync(work.Id);

        // The catalog client must still report "not found" here, or request
        // creation would answer with an OwnedWarning conflict instead of
        // creating a PendingAcquisition request -- it only starts reporting a
        // match once manual-import needs to verify the just-published file.
        var created = await client.PostAsJsonAsync(
            "/api/v1/requests/",
            new CreateBookRequestRequest(workId, ["Ebook"], null, false, false, DeliveryTargetIds: [target.Id, tablet.Id]));
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var request = await created.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(request);
        CollectionAssert.AreEquivalent(new[] { target.Id, tablet.Id }, request.DeliveryTargetIds!.ToArray());
        var formatId = request.Formats.Single().FormatId;

        var catalogClient = (DeterministicCatalogClient)factory.Services.GetRequiredService<ICwaCatalogClient>();
        catalogClient.NextBookId = "42";

        await ManualImportAndApproveAsync(client, request.Id, formatId);

        var mine = await client.GetFromJsonAsync<BookRequestListResponse>("/api/v1/me/requests");
        Assert.IsNotNull(mine);
        var updated = mine.Active.Concat(mine.History).Single(item => item.Id == request.Id);
        Assert.IsNotNull(updated.KindleDeliveries, "The request should show a Kindle delivery status.");
        Assert.HasCount(2, updated.KindleDeliveries!);
        Assert.IsTrue(updated.KindleDeliveries!.All(delivery => delivery.Status == "Submitted" && !delivery.KindleDeleted));

        var removed = await client.DeleteAsync($"/api/v1/me/delivery/kindle/{tablet.Id}?expectedVersion={tablet.Version}");
        Assert.AreEqual(HttpStatusCode.NoContent, removed.StatusCode);

        var after = await client.GetFromJsonAsync<BookRequestListResponse>("/api/v1/me/requests");
        var history = after!.Active.Concat(after.History).Single(item => item.Id == request.Id);
        Assert.AreEqual(target.Id, history.DeliveryTargetIds!.Single());
        Assert.HasCount(2, history.KindleDeliveries!);
        Assert.AreEqual(tablet.Name, history.KindleDeliveries!.Single(delivery => delivery.KindleDeleted).KindleName);
    }

    /// <summary>
    /// Beta plan §26 "Two Users / Both Delivery": sharing one request must not
    /// duplicate acquisition/ingest, and each opted-in participant must get
    /// their own delivery to their own target -- never the other's.
    /// </summary>
    [TestMethod]
    public async Task TwoParticipantsWhoBothOptInEachGetOneIndependentKindleDeliveryFromOneAcquisition()
    {
        var fixture = WebTestFixture.Require(_fixture);
        await using var factory = new FamilyLibrarianAppFactory(
            fixture.ConnectionString,
            services =>
            {
                services.RemoveAll<ICwaCatalogClient>();
                services.AddSingleton<ICwaCatalogClient>(new DeterministicCatalogClient(bookIdOnFirstCall: null));
                services.RemoveAll<IEbookDeliveryProvider>();
                services.AddSingleton<IEbookDeliveryProvider>(new DeterministicEbookDeliveryProvider());
            });
        // The admin account and the fixture's fixed regular user are the only
        // two distinct real identities the harness provides -- sufficient here
        // since what matters is that they are different UserIds, not roles.
        using var userA = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsAdminAsync(userA);
        userA.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(userA));
        // Signed in through the same host as user A, so both see the same delivery provider.
        using var userB = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var signedInB = await userB.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Email = WebTestFixture.UserEmail, Password = WebTestFixture.UserPassword });
        Assert.AreEqual(HttpStatusCode.NoContent, signedInB.StatusCode);
        userB.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(userB));

        await ConfigureCwaAsync(userA);
        var targetA = await SetKindleTargetAsync(userA, "reader-a@kindle.example");
        var targetB = await SetKindleTargetAsync(userB, "reader-b@kindle.example");

        var resolve = await userA.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        resolve.EnsureSuccessStatusCode();
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);
        var workId = await fixture.CopyWorkForTestAsync(work.Id);

        var createdA = await userA.PostAsJsonAsync("/api/v1/requests/",
            new CreateBookRequestRequest(workId, ["Ebook"], null, false, false, DeliveryTargetIds: [targetA.Id]));
        Assert.AreEqual(HttpStatusCode.Created, createdA.StatusCode);
        var requestA = await createdA.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(requestA);

        var createdB = await userB.PostAsJsonAsync("/api/v1/requests/",
            new CreateBookRequestRequest(workId, ["Ebook"], null, false, false, DeliveryTargetIds: [targetB.Id]));
        Assert.AreEqual(HttpStatusCode.Created, createdB.StatusCode);
        var requestB = await createdB.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(requestB);

        // Both requests must resolve to the same shared aggregate, or the rest
        // of this test would trivially pass by acquiring the book twice.
        Assert.AreEqual(requestA.Id, requestB.Id);

        var catalogClient = (DeterministicCatalogClient)factory.Services.GetRequiredService<ICwaCatalogClient>();
        catalogClient.NextBookId = "shared-42";
        var formatId = requestA.Formats.Single().FormatId;
        await ManualImportAndApproveAsync(userA, requestA.Id, formatId);

        var finished = await GetHistoryAsync(userA);
        Assert.HasCount(1, finished.Items.Where(item => item.LibraryImport?.RequestId == requestA.Id),
            "Sharing one request must acquire and ingest the book exactly once.");

        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var attempts = await database.DeliveryAttempts.Where(attempt => attempt.RequestId == requestA.Id).ToArrayAsync();
        Assert.HasCount(2, attempts, "Each opted-in participant should get exactly one delivery attempt.");

        var userAId = (await database.Users.SingleAsync(user => user.Email == FamilyLibrarianAppFactory.AdminEmail)).Id;
        var userBId = (await database.Users.SingleAsync(user => user.Email == WebTestFixture.UserEmail)).Id;
        var attemptA = attempts.Single(attempt => attempt.UserId == userAId);
        var attemptB = attempts.Single(attempt => attempt.UserId == userBId);
        Assert.AreEqual(DeliveryAttemptStatus.Submitted, attemptA.Status);
        Assert.AreEqual(DeliveryAttemptStatus.Submitted, attemptB.Status);
        Assert.AreEqual(targetA.Id, attemptA.DeliveryTargetId);
        Assert.AreEqual(targetB.Id, attemptB.DeliveryTargetId);
    }

    /// <summary>
    /// Beta plan §26 "Two Users / One Delivery": the participant who never
    /// opted in must receive zero Kindle sends, not a copy of the other
    /// participant's.
    /// </summary>
    [TestMethod]
    public async Task OnlyTheParticipantWhoOptedInReceivesAKindleDeliveryFromASharedRequest()
    {
        var fixture = WebTestFixture.Require(_fixture);
        await using var factory = new FamilyLibrarianAppFactory(
            fixture.ConnectionString,
            services =>
            {
                services.RemoveAll<ICwaCatalogClient>();
                services.AddSingleton<ICwaCatalogClient>(new DeterministicCatalogClient(bookIdOnFirstCall: null));
                services.RemoveAll<IEbookDeliveryProvider>();
                services.AddSingleton<IEbookDeliveryProvider>(new DeterministicEbookDeliveryProvider());
            });
        using var userA = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsAdminAsync(userA);
        userA.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(userA));
        using var userB = await fixture.CreateUserClientAsync();
        userB.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(userB));

        await ConfigureCwaAsync(userA);
        var targetA = await SetKindleTargetAsync(userA, "reader-a@kindle.example");

        var resolve = await userA.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        resolve.EnsureSuccessStatusCode();
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);
        var workId = await fixture.CopyWorkForTestAsync(work.Id);

        var createdA = await userA.PostAsJsonAsync("/api/v1/requests/",
            new CreateBookRequestRequest(workId, ["Ebook"], null, false, false, DeliveryTargetIds: [targetA.Id]));
        Assert.AreEqual(HttpStatusCode.Created, createdA.StatusCode);
        var requestA = await createdA.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(requestA);

        // User B joins the same request wanting the ebook, but never
        // configures or supplies a Kindle target.
        var createdB = await userB.PostAsJsonAsync("/api/v1/requests/",
            new CreateBookRequestRequest(workId, ["Ebook"], null, false, false));
        Assert.AreEqual(HttpStatusCode.Created, createdB.StatusCode);
        var requestB = await createdB.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(requestB);
        Assert.AreEqual(requestA.Id, requestB.Id);

        var catalogClient = (DeterministicCatalogClient)factory.Services.GetRequiredService<ICwaCatalogClient>();
        catalogClient.NextBookId = "shared-43";
        var formatId = requestA.Formats.Single().FormatId;
        await ManualImportAndApproveAsync(userA, requestA.Id, formatId);

        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var attempts = await database.DeliveryAttempts.Where(attempt => attempt.RequestId == requestA.Id).ToArrayAsync();
        Assert.HasCount(1, attempts, "The participant who never opted in must not receive a Kindle send.");

        var userAId = (await database.Users.SingleAsync(user => user.Email == FamilyLibrarianAppFactory.AdminEmail)).Id;
        Assert.AreEqual(userAId, attempts.Single().UserId);
        Assert.AreEqual(targetA.Id, attempts.Single().DeliveryTargetId);
    }

    /// <summary>
    /// The shared class-level fixture persists data across tests in this class, so a fixed identity (e.g. the admin
    /// account, reused as "User A") may already have this Kindle from an earlier test: reuse it, enabled.
    /// </summary>
    private static async Task<DeliveryTargetResponse> SetKindleTargetAsync(HttpClient client, string address)
    {
        var saved = await client.GetFromJsonAsync<DeliveryTargetResponse[]>("/api/v1/me/delivery/kindle");
        var target = saved!.SingleOrDefault(kindle => kindle.Address == address);
        if (target is null)
        {
            var added = await client.PostAsJsonAsync(
                "/api/v1/me/delivery/kindle", new AddKindleRequest(null, address, true));
            Assert.AreEqual(HttpStatusCode.OK, added.StatusCode);
            target = await added.Content.ReadFromJsonAsync<DeliveryTargetResponse>();
        }

        Assert.IsNotNull(target);
        if (!target.IsEnabled)
        {
            var enabled = await client.PutAsJsonAsync(
                $"/api/v1/me/delivery/kindle/{target.Id}/enabled", new SetKindleEnabledRequest(true, target.Version));
            Assert.AreEqual(HttpStatusCode.OK, enabled.StatusCode);
            target = await enabled.Content.ReadFromJsonAsync<DeliveryTargetResponse>();
            Assert.IsNotNull(target);
        }

        return target;
    }

    [TestMethod]
    public async Task TheAdminQueueShowsKindleDeliveryAttemptsAndSupportsRetry()
    {
        var fixture = WebTestFixture.Require(_fixture);
        await using var factory = new FamilyLibrarianAppFactory(
            fixture.ConnectionString,
            services =>
            {
                services.RemoveAll<IEbookDeliveryProvider>();
                services.AddSingleton<IEbookDeliveryProvider>(new DeterministicEbookDeliveryProvider());
            });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsAdminAsync(client);
        var token = await WebTestFixture.GetAntiforgeryTokenAsync(client);
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, token);

        Guid failedAttemptId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await database.Users.SingleAsync(candidate => candidate.Email == FamilyLibrarianAppFactory.AdminEmail);
            var deliveryTarget = new DeliveryTarget(
                user.Id, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "reader@kindle.example", DateTimeOffset.UtcNow);
            database.DeliveryTargets.Add(deliveryTarget);

            // The existing-book fast path -- no BookRequest at all -- exercises
            // the admin queue's LEFT JOIN to BookRequest/Work.
            var attempt = new DeliveryAttempt(
                requestId: null, user.Id, deliveryTarget.Id, "cwa", "book-42", "epub",
                convert: true, attemptNumber: 1, DateTimeOffset.UtcNow);
            attempt.TransitionTo(DeliveryAttemptStatus.Submitting, DateTimeOffset.UtcNow);
            attempt.TransitionTo(DeliveryAttemptStatus.Failed, DateTimeOffset.UtcNow, "timeout", retryable: true);
            database.DeliveryAttempts.Add(attempt);

            await database.SaveChangesAsync();
            failedAttemptId = attempt.Id;
        }

        var queue = await client.GetFromJsonAsync<PublishingQueueResponse>("/api/v1/admin/publishing/queue");
        Assert.IsNotNull(queue);
        var entry = queue.DeliveryAttempts.SingleOrDefault(item => item.Id == failedAttemptId);
        Assert.IsNotNull(entry, "The seeded Kindle attempt should appear in the admin queue.");
        Assert.IsNull(entry.RequestId);
        Assert.IsNull(entry.WorkId);
        Assert.IsNull(entry.WorkTitle);
        Assert.AreEqual("Failed", entry.Status);
        Assert.AreEqual("book-42", entry.ExternalBookId);

        var retry = await client.PostAsync($"/api/v1/admin/publishing/delivery-attempts/{failedAttemptId}/retry", content: null);
        Assert.AreEqual(HttpStatusCode.NoContent, retry.StatusCode);

        var finishedAfter = await GetHistoryAsync(client);
        var retried = finishedAfter.Items.Select(item => item.DeliveryAttempt).SingleOrDefault(
            item => item?.AttemptNumber == 2 && item.ExternalBookId == "book-42");
        Assert.IsNotNull(retried, "A retry should create a new attempt row, and a sent one is finished work in the history.");
        Assert.AreEqual("Submitted", retried.Status);
        Assert.IsFalse((await GetQueueAsync(client)).DeliveryAttempts.Any(item => item.ExternalBookId == "book-42"),
            "Once sent, the delivery is no longer current work.");
    }

    [TestMethod]
    public async Task UnknownSendRequiresAcknowledgementAndConcurrentExplicitResendsCreateOneSuccessor()
    {
        var fixture = WebTestFixture.Require(_fixture);
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IEbookDeliveryProvider>();
            services.AddSingleton<IEbookDeliveryProvider>(new DeterministicEbookDeliveryProvider());
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsAdminAsync(client);
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(client));
        Guid id;
        Guid deliveryId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await database.Users.SingleAsync(row => row.Email == FamilyLibrarianAppFactory.AdminEmail);
            var target = new DeliveryTarget(user.Id, DeliveryTargetProvider.CwaKindleEmail, "Kindle", "reader@kindle.com", DateTimeOffset.UtcNow);
            var attempt = new DeliveryAttempt(null, user.Id, target.Id, "cwa", "42", "epub", false, 1, DateTimeOffset.UtcNow);
            attempt.TransitionTo(DeliveryAttemptStatus.Submitting, DateTimeOffset.UtcNow);
            attempt.TransitionTo(DeliveryAttemptStatus.SubmissionUnknown, DateTimeOffset.UtcNow);
            database.DeliveryTargets.Add(target);
            database.DeliveryAttempts.Add(attempt);
            await database.SaveChangesAsync();
            id = attempt.Id;
            deliveryId = attempt.DeliveryId;
        }
        var noAcknowledgement = await client.PostAsync($"/api/v1/me/delivery/kindle/attempts/{id}/retry", null);
        Assert.AreEqual(HttpStatusCode.Conflict, noAcknowledgement.StatusCode);
        var adminNoAcknowledgement = await client.PostAsync($"/api/v1/admin/publishing/delivery-attempts/{id}/retry", null);
        Assert.AreEqual(HttpStatusCode.NotFound, adminNoAcknowledgement.StatusCode);
        using var otherUser = await fixture.CreateUserClientAsync();
        otherUser.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(otherUser));
        var denied = await otherUser.PostAsync($"/api/v1/me/delivery/kindle/attempts/{id}/retry?confirmPossibleDuplicate=true", null);
        Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);

        var retries = await Task.WhenAll(
            client.PostAsync($"/api/v1/me/delivery/kindle/attempts/{id}/retry?confirmPossibleDuplicate=true", null),
            client.PostAsync($"/api/v1/admin/publishing/delivery-attempts/{id}/retry?confirmPossibleDuplicate=true", null));
        Assert.IsTrue(retries.All(response => response.IsSuccessStatusCode));
        foreach (var response in retries) response.Dispose();
        await using var verify = factory.Services.CreateAsyncScope();
        var attempts = await verify.ServiceProvider.GetRequiredService<AppDbContext>().DeliveryAttempts
            .Where(row => row.DeliveryId == deliveryId).ToArrayAsync();
        Assert.HasCount(2, attempts);
        Assert.AreEqual(DeliveryAttemptStatus.Submitted, attempts.Single(row => row.AttemptNumber == 2).Status);
    }

    private static async Task ConfigureCwaAsync(HttpClient client)
    {
        var response = await client.PutAsJsonAsync(
            "/api/v1/admin/publishing/cwa/",
            new SetCwaSettingsRequest(
                "Local", "/data/cwa-ingest-test", null, null, null, null, "PrivateKey",
                "https://cwa.example.test", null, null, null));
        response.EnsureSuccessStatusCode();

        // Enabling requires a passing connection test for the saved configuration
        // (docs/01 §12.1.1) -- FamilyLibrarianAppFactory registers a default-safe
        // ICwaConnectionTester double, so this succeeds without a reachable CWA.
        var test = await client.PostAsJsonAsync("/api/v1/admin/publishing/cwa/test", new { });
        test.EnsureSuccessStatusCode();

        var enabled = await client.PutAsJsonAsync(
            "/api/v1/admin/publishing/cwa/enabled", new SetPublishingEnabledRequest(true));
        enabled.EnsureSuccessStatusCode();
    }

    private static async Task ConfigureAudiobookshelfAsync(HttpClient client)
    {
        var response = await client.PutAsJsonAsync(
            "/api/v1/admin/publishing/audiobookshelf/",
            new SetAudiobookshelfSettingsRequest("https://abs.example.test", null, "lib-1", "folder-1"));
        response.EnsureSuccessStatusCode();

        var token = await client.PutAsJsonAsync(
            "/api/v1/admin/publishing/audiobookshelf/api-token",
            new FamilyLibrarian.Contracts.Publishing.SetPublishingSecretRequest("a-test-token"));
        token.EnsureSuccessStatusCode();

        var enabled = await client.PutAsJsonAsync(
            "/api/v1/admin/publishing/audiobookshelf/enabled", new SetPublishingEnabledRequest(true));
        enabled.EnsureSuccessStatusCode();
    }

    private static async Task SignInAsAdminAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest
            {
                Email = FamilyLibrarianAppFactory.AdminEmail,
                Password = FamilyLibrarianAppFactory.AdminPassword
            });
        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode);
    }

    // The uploaded file's title/author match the-hobbit's catalog metadata
    // (ebook) or has no identity verifier at all (audiobook — see
    // EpubAssetIdentityVerifier.Supports), so a clean scan is approved by
    // policy and published during the upload itself; no separate admin
    // approval call is needed.
    private static async Task<Guid> ManualImportAndApproveAsync(HttpClient client, Guid requestId, Guid formatId)
    {
        var upload = await client.PostAsync(
            $"/api/v1/admin/requests/{requestId}/formats/{formatId}/manual-import",
            BuildUpload(BuildMinimalEpubBytes(), "book.epub"));
        Assert.AreEqual(HttpStatusCode.OK, upload.StatusCode);
        var imported = await upload.Content.ReadFromJsonAsync<ManualImportResultResponse>();
        Assert.IsNotNull(imported);

        return imported.MediaAssetId;
    }

    private static async Task<Guid> ManualImportAudiobookAndApproveAsync(HttpClient client, Guid requestId, Guid formatId)
    {
        var upload = await client.PostAsync(
            $"/api/v1/admin/requests/{requestId}/formats/{formatId}/manual-import",
            BuildUpload(BuildMinimalMp3Bytes(), "book.mp3"));
        Assert.AreEqual(HttpStatusCode.OK, upload.StatusCode);
        var imported = await upload.Content.ReadFromJsonAsync<ManualImportResultResponse>();
        Assert.IsNotNull(imported);

        return imported.MediaAssetId;
    }

    private static MultipartFormDataContent BuildUpload(byte[] bytes, string fileName)
    {
        var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        form.Add(fileContent, "file", fileName);
        return form;
    }

    private static async Task<(Guid RequestId, Guid FormatId)> CreateEbookRequestAsync(HttpClient client) =>
        await CreateRequestAsync(client, "Ebook");

    private static async Task<(Guid RequestId, Guid FormatId)> CreateAudiobookRequestAsync(HttpClient client) =>
        await CreateRequestAsync(client, "Audiobook");

    private static async Task<(Guid RequestId, Guid FormatId)> CreateRequestAsync(HttpClient client, string mediaType)
    {
        var resolve = await client.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        resolve.EnsureSuccessStatusCode();
        var work = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(work);

        var created = await client.PostAsJsonAsync(
            "/api/v1/requests/",
            new CreateBookRequestRequest(await WebTestFixture.Require(_fixture).CopyWorkForTestAsync(work.Id), [mediaType], null, false, false));
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var request = await created.Content.ReadFromJsonAsync<BookRequestResponse>();
        Assert.IsNotNull(request);

        var format = request.Formats.Single(format => format.MediaType == mediaType);
        return (request.Id, format.FormatId);
    }

    private static byte[] BuildMinimalEpubBytes() => EpubTestFixture.BuildMinimalEpubBytes();

    private static byte[] BuildMinimalMp3Bytes()
    {
        // Beyond SignatureFileTypeDetector's magic-byte sniff, AudioValidator
        // now requires two chained, structurally valid MPEG frames -- a bare
        // ID3 header with no real frame behind it (the previous fixture) no
        // longer passes. MPEG1 Audio Layer III, bitrate index 9 (128 kbps),
        // sample-rate index 0 (44100 Hz), no padding.
        var id3Header = new byte[] { 0x49, 0x44, 0x33, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
        return [.. id3Header, .. BuildMp3Frame(), .. BuildMp3Frame()];
    }

    private static byte[] BuildMp3Frame()
    {
        const int bitrateKbps = 128;
        const int sampleRateHz = 44100;
        var frame = new byte[144 * bitrateKbps * 1000 / sampleRateHz];
        frame[0] = 0xFF;
        frame[1] = 0xFB; // sync(3)=111, version(2)=11 (MPEG1), layer(2)=01 (Layer III), protection=1
        frame[2] = 9 << 4; // bitrate index 9, sample-rate index 0, no padding
        return frame;
    }

    private sealed class DeterministicCatalogClient(string? bookIdOnFirstCall) : ICwaCatalogClient
    {
        public string? NextBookId { get; set; } = bookIdOnFirstCall;

        public Task<BookMatchResult> FindBookIdAsync(
            string title, string? author, IReadOnlyCollection<string> isbn13Candidates, CancellationToken cancellationToken,
            string? acceptedLanguage = null) =>
            Task.FromResult(NextBookId is null
                ? BookMatchResult.NoMatchResult
                : BookMatchResult.Match(new CandidateBook(NextBookId, title, author)));
    }

    /// <summary>Stands in for the real CWA e-reader session -- no live CWA is reachable from this test.</summary>
    private sealed class DeterministicEbookDeliveryProvider : IEbookDeliveryProvider
    {
        public string Id => "cwa";

        public Task<bool> CanDeliverAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<EbookDeliveryOutcome> DeliverAsync(
            string providerBookId, string bookFormat, bool convert, string recipientEmail,
            CancellationToken cancellationToken) =>
            Task.FromResult(EbookDeliveryOutcome.Delivered("Sent."));

        public Task<ConnectionTestOutcome> TestAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionTestOutcome(true, "ok"));
    }
}
