using System.Net;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static FamilyLibrarian.Web.Tests.AcquisitionLimitTestSupport;

namespace FamilyLibrarian.Web.Tests;

/// <summary>Request admission through the real API against PostgreSQL: accounting, refusals and atomicity.</summary>
[TestClass]
public sealed class AcquisitionAdmissionEndpointTests
{
    [TestMethod]
    public async Task ARefusedRequestExplainsItselfAndWritesNothingAtAll()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        using var member = await SignInAsync(fixture, admin: false);
        await SetLimitsAsync(admin, Limits(userQuota: 1));
        var works = await WorksAsync(fixture, admin, 2);
        await RequestAsync(member, works[0]);
        var before = await RowCountsAsync(fixture.Services);

        var refused = await RefusedAsync(await PostRequestAsync(member, works[1]));

        Assert.AreEqual("UserQuota", refused.Code);
        Assert.AreEqual(DateTimeOffset.UtcNow.Date.AddDays(1), refused.ResetsAtUtc!.Value.UtcDateTime);
        Assert.AreEqual(before, await RowCountsAsync(fixture.Services));
    }

    [TestMethod]
    public async Task EbookAndAudiobookAreTwoAcquisitionsAcceptedOrRefusedTogether()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        await SetLimitsAsync(admin, Limits(userQuota: 3));
        var works = await WorksAsync(fixture, admin, 3);
        await RequestAsync(admin, works[0], "Ebook", "Audiobook");
        var before = await RowCountsAsync(fixture.Services);

        await RefusedAsync(await PostRequestAsync(admin, works[1], "Ebook", "Audiobook"));
        Assert.AreEqual(before, await RowCountsAsync(fixture.Services));

        await RequestAsync(admin, works[1], "Audiobook");
        Assert.AreEqual(3, (await MyAllowanceAsync(admin)).QuotaUsed);
    }

    [TestMethod]
    public async Task HouseholdLimitsApplyToAdministratorsAndNameNobody()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        using var member = await SignInAsync(fixture, admin: false);
        await SetLimitsAsync(admin, Limits(globalQuota: 1));
        var works = await WorksAsync(fixture, admin, 3);
        await RequestAsync(member, works[0]);

        var byQuota = await RefusedAsync(await PostRequestAsync(admin, works[1]));
        Assert.AreEqual("GlobalQuota", byQuota.Code);
        Assert.IsNotNull(byQuota.ResetsAtUtc);

        await SetLimitsAsync(admin, Limits(globalOutstanding: 1));
        var byCapacity = await RefusedAsync(await PostRequestAsync(admin, works[1]));
        Assert.AreEqual("GlobalOutstanding", byCapacity.Code);
        Assert.IsFalse(byCapacity.Message.Contains("Reader", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(byCapacity.Message.Any(char.IsDigit), byCapacity.Message);
    }

    [TestMethod]
    public async Task JoiningRepeatingAndAskingAgainNeverUseQuotaTwice()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        using var member = await SignInAsync(fixture, admin: false);
        await SetLimitsAsync(admin, Limits(userQuota: 1, userOutstanding: 1, globalQuota: 1, globalOutstanding: 1));
        var works = await WorksAsync(fixture, admin, 1);
        var first = await RequestAsync(admin, works[0]);

        // Every household place is taken, yet sharing the same acquisition is still allowed, and repeating it adds nothing.
        await RequestAsync(member, works[0]);
        await RequestAsync(member, works[0]);
        await RequestAsync(admin, works[0]);

        Assert.AreEqual(0, (await MyAllowanceAsync(member)).QuotaUsed);
        Assert.AreEqual(0, (await MyAllowanceAsync(member)).OutstandingUsed);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.AreEqual(1, await database.BookRequests.CountAsync());
            Assert.AreEqual(1, await database.AcquisitionCharges.CountAsync());
            Assert.AreEqual(2, await database.Set<RequestParticipant>().CountAsync());
        }

        // The member leaving too closes the request; asking again is a retry that needs a place but no quota.
        await WithdrawAsync(member, first.Id);
        var closed = await WithdrawAsync(admin, first.Id);
        Assert.AreEqual("Cancelled", closed.Status);
        var reopened = await admin.PostAsJsonAsync($"/api/v1/requests/{first.Id}/transitions",
            new ChangeBookRequestStatusRequest("PendingAcquisition", null));

        Assert.AreEqual(HttpStatusCode.OK, reopened.StatusCode, await reopened.Content.ReadAsStringAsync());
        Assert.AreEqual(1, (await MyAllowanceAsync(admin)).QuotaUsed);
        Assert.AreEqual(1, (await MyAllowanceAsync(admin)).OutstandingUsed);
    }

    [TestMethod]
    public async Task AddingAFormatNobodyAskedForIsNewWork()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        using var member = await SignInAsync(fixture, admin: false);
        await SetLimitsAsync(admin, Limits(userQuota: 1));
        var works = await WorksAsync(fixture, admin, 1);
        await RequestAsync(admin, works[0], "Ebook");

        await RequestAsync(member, works[0], "Ebook", "Audiobook");

        Assert.AreEqual(1, (await MyAllowanceAsync(member)).QuotaUsed, "Only the audiobook is new.");
        Assert.AreEqual(1, (await MyAllowanceAsync(member)).OutstandingUsed);
    }

    [TestMethod]
    public async Task CancellingFreesAPlaceButNotQuotaAndAnAdministratorCannotReopenPastTheLimit()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        using var member = await SignInAsync(fixture, admin: false);
        await SetLimitsAsync(admin, Limits(globalOutstanding: 1, userQuota: 3));
        var works = await WorksAsync(fixture, admin, 3);
        var first = await RequestAsync(member, works[0]);

        var closed = await AdminTransitionAsync(admin, first.Id, "NotAvailable");
        Assert.AreEqual(HttpStatusCode.OK, closed.StatusCode, "Resolving a request releases its place.");
        var second = await RequestAsync(member, works[1]);

        var refused = await AdminTransitionAsync(admin, first.Id, "PendingAcquisition");
        Assert.AreEqual(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("as many requests as it allows", await refused.Content.ReadAsStringAsync());

        await WithdrawAsync(member, second.Id);
        await RequestAsync(member, works[2]);
        Assert.AreEqual(3, (await MyAllowanceAsync(member)).QuotaUsed, "Cancelling never gives quota back.");
        Assert.AreEqual("UserQuota", (await RefusedAsync(await PostRequestAsync(member, works[1]))).Code);
    }

    [TestMethod]
    public async Task LoweringALimitBelowUsageKeepsEveryRequestAndOnlyHoldsBackNewOnes()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        var works = await WorksAsync(fixture, admin, 4);
        foreach (var work in works[..3]) await RequestAsync(admin, work);

        await SetLimitsAsync(admin, Limits(globalQuota: 1, globalOutstanding: 1, userQuota: 1, userOutstanding: 1));

        var capacity = await CapacityAsync(admin);
        Assert.AreEqual(3, capacity.GlobalQuotaUsed);
        Assert.AreEqual(0, capacity.GlobalQuotaRemaining);
        Assert.AreEqual(3, capacity.GlobalOutstandingUsed);
        Assert.IsTrue(capacity.RequestRestrictions.Count >= 2);
        await RefusedAsync(await PostRequestAsync(admin, works[3]));
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.AreEqual(3, await database.BookRequests.CountAsync(
                request => request.Status == RequestStatus.PendingAcquisition));
        }

        await SetLimitsAsync(admin, Limits());
        await RequestAsync(admin, works[3]);
    }

    [TestMethod]
    public async Task PausingNewRequestsRefusesNewWorkButStillAllowsJoining()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        using var member = await SignInAsync(fixture, admin: false);
        var works = await WorksAsync(fixture, admin, 2);
        await RequestAsync(admin, works[0]);
        await SetControlAsync(admin, "accept-new-requests", false);
        var before = await RowCountsAsync(fixture.Services);

        Assert.AreEqual("NewRequestsPaused", (await RefusedAsync(await PostRequestAsync(member, works[1]))).Code);
        Assert.AreEqual("NewRequestsPaused", (await RefusedAsync(await PostRequestAsync(admin, works[1]))).Code);
        Assert.AreEqual(before, await RowCountsAsync(fixture.Services));
        await RequestAsync(member, works[0]);
        Assert.AreEqual("NewRequestsPaused", (await MyAllowanceAsync(member)).Restriction!.Code);
    }

    [TestMethod]
    [DataRow("outstanding", DisplayName = "One outstanding place left")]
    [DataRow("quota", DisplayName = "One request left in the quota")]
    public async Task SimultaneousSubmissionsForTheLastPlaceAdmitExactlyOne(string boundary)
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        using var member = await SignInAsync(fixture, admin: false);
        var works = await WorksAsync(fixture, admin, 9);
        await RequestAsync(admin, works[8]);
        await SetLimitsAsync(admin, boundary == "outstanding" ? Limits(globalOutstanding: 2) : Limits(globalQuota: 2));

        // Different books, so the per-book lock does not serialize them: only admission can.
        var responses = await Task.WhenAll(works[..8].Select((work, index) =>
            Task.Run(() => PostRequestAsync(index % 2 == 0 ? admin : member, work))));

        Assert.AreEqual(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.AreEqual(7, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        await using var scope = fixture.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.AreEqual(2, await database.BookRequests.CountAsync());
        Assert.AreEqual(2, await database.AcquisitionCharges.CountAsync());
    }

    [TestMethod]
    public async Task AdmissionDoesNotWaitOnACatalogWrite()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        var works = await WorksAsync(fixture, admin, 1);
        await using var catalog = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await catalog.OpenAsync();
        await using var write = await catalog.BeginTransactionAsync();
        // The catalog write lock, exactly as a book lookup or metadata refresh holds it.
        await using (var take = new Npgsql.NpgsqlCommand("SELECT pg_advisory_xact_lock(831705, 0)", catalog, write))
        {
            await take.ExecuteNonQueryAsync();
        }

        var submission = PostRequestAsync(admin, works[0]);
        using var timeout = new CancellationTokenSource();
        var finished = await Task.WhenAny(submission, Task.Delay(TimeSpan.FromSeconds(20), timeout.Token)) == submission;
        await timeout.CancelAsync();
        await write.RollbackAsync();

        Assert.IsTrue(finished, "A request must not queue behind an unrelated catalog write.");
        Assert.AreEqual(HttpStatusCode.Created, (await submission).StatusCode);
    }

    [TestMethod]
    public async Task ABookAlreadyInTheLibraryUsesNoQuota()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var factory = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IWorkFulfillmentOptionsService>();
            services.AddSingleton<IWorkFulfillmentOptionsService, OwnsEverything>();
        });
        using var admin = factory.CreateClient();
        (await admin.PostAsJsonAsync("/api/auth/login", new FamilyLibrarian.Contracts.Authentication.LoginRequest
        {
            Email = FamilyLibrarianAppFactory.AdminEmail,
            Password = FamilyLibrarianAppFactory.AdminPassword
        })).EnsureSuccessStatusCode();
        admin.DefaultRequestHeaders.Add(
            AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(admin));
        await SetLimitsAsync(admin, Limits(userQuota: 0));
        var works = await WorksAsync(fixture, admin, 1);

        var response = await PostRequestAsync(admin, works[0]);

        var conflict = await response.Content.ReadFromJsonAsync<CreateBookRequestConflictResponse>();
        Assert.AreEqual("Owned", conflict!.Kind, "An owned book is offered as before, whatever the limits say.");
        Assert.AreEqual(0, (await MyAllowanceAsync(admin)).QuotaUsed);
    }

    private static async Task<BookRequestResponse> WithdrawAsync(HttpClient client, Guid requestId)
    {
        var response = await client.PostAsJsonAsync($"/api/v1/requests/{requestId}/transitions",
            new ChangeBookRequestStatusRequest("Cancelled", null));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<BookRequestResponse>())!;
    }

    private static async Task<HttpResponseMessage> AdminTransitionAsync(HttpClient admin, Guid requestId, string status)
    {
        var current = await admin.GetFromJsonAsync<AdminBookRequestResponse>($"/api/v1/admin/requests/{requestId}");
        return await admin.PostAsJsonAsync($"/api/v1/admin/requests/{requestId}/transitions",
            new ChangeBookRequestStatusRequest(status, "test", current!.Request.Version));
    }

    private sealed class OwnsEverything : IWorkFulfillmentOptionsService
    {
        public Task<IReadOnlyList<FulfillmentOption>> GetOptionsAsync(
            Guid workId, RequestMediaType mediaType, CancellationToken cancellationToken) =>
            GetOwnedOptionsAsync(workId, mediaType, cancellationToken);

        public Task<IReadOnlyList<FulfillmentOption>> GetOwnedOptionsAsync(
            Guid workId, RequestMediaType mediaType, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FulfillmentOption>>(
            [
                new FulfillmentOption(
                    "cwa", "1", workId, null, mediaType, OptionKind.Owned, AcquisitionMethod.DirectDownload,
                    null, null, null, null, null, null, null, null, null, null)
            ]);
    }
}
