using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyLibrarian.Web.Tests;

/// <summary>Shared steps for the acquisition limit tests.</summary>
internal static class AcquisitionLimitTestSupport
{
    public const string AdminPath = "/api/v1/admin/acquisition";

    public static AcquisitionQuotaDto Quota(int? limit, string period = "Daily") => new(limit is null, limit ?? 0, period);

    public static AcquisitionCapacityLimitDto Capacity(int? limit) => new(limit is null, limit ?? 0);

    /// <summary>Everything unlimited except what a test sets.</summary>
    public static AcquisitionLimitValuesDto Limits(
        int? globalQuota = null, int? globalOutstanding = null, int concurrency = 50,
        int? userQuota = null, int? userOutstanding = null) => new(
        Quota(globalQuota), Capacity(globalOutstanding), concurrency, Quota(userQuota), Capacity(userOutstanding));

    public static async Task SetLimitsAsync(HttpClient admin, AcquisitionLimitValuesDto values, string timeZoneId = "UTC")
    {
        var response = await admin.PutAsJsonAsync($"{AdminPath}/limits", new UpdateAcquisitionLimitsRequest(values, timeZoneId));
        Assert.AreEqual(System.Net.HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    public static async Task SetControlAsync(HttpClient admin, string control, bool enabled) =>
        (await admin.PutAsJsonAsync($"{AdminPath}/controls/{control}", new SetAcquisitionControlRequest(enabled)))
            .EnsureSuccessStatusCode();

    public static async Task<AcquisitionCapacityResponse> CapacityAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<AcquisitionCapacityResponse>($"{AdminPath}/capacity"))!;

    public static async Task<MyAcquisitionAllowanceResponse> MyAllowanceAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<MyAcquisitionAllowanceResponse>("/api/v1/me/acquisition-allowance"))!;

    /// <summary>A signed-in client that can change state.</summary>
    public static async Task<HttpClient> SignInAsync(WebTestFixture fixture, bool admin)
    {
        var client = admin ? await fixture.CreateAdminClientAsync() : await fixture.CreateUserClientAsync();
        client.DefaultRequestHeaders.Add(AntiforgeryTokenEndpoint.HeaderName, await WebTestFixture.GetAntiforgeryTokenAsync(client));
        return client;
    }

    /// <summary>Distinct books, so nothing is serialized or merged by the per-book rules.</summary>
    public static async Task<Guid[]> WorksAsync(WebTestFixture fixture, HttpClient client, int count)
    {
        var resolve = await client.PostAsync("/api/v1/catalog/candidates/demo/the-hobbit/resolve", content: null);
        var template = await resolve.Content.ReadFromJsonAsync<CatalogWorkResponse>();
        Assert.IsNotNull(template);
        var works = new Guid[count];
        for (var index = 0; index < count; index++)
        {
            works[index] = await fixture.CopyWorkForTestAsync(template.Id);
        }

        return works;
    }

    public static Task<HttpResponseMessage> PostRequestAsync(HttpClient client, Guid workId, params string[] formats) =>
        client.PostAsJsonAsync("/api/v1/requests/",
            new CreateBookRequestRequest(workId, formats.Length == 0 ? ["Ebook"] : formats, null, false, false));

    public static async Task<BookRequestResponse> RequestAsync(HttpClient client, Guid workId, params string[] formats)
    {
        var response = await PostRequestAsync(client, workId, formats);
        Assert.AreEqual(System.Net.HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<BookRequestResponse>())!;
    }

    public static async Task<AcquisitionRestrictionDto> RefusedAsync(HttpResponseMessage response)
    {
        Assert.AreEqual(System.Net.HttpStatusCode.Conflict, response.StatusCode, await response.Content.ReadAsStringAsync());
        var conflict = await response.Content.ReadFromJsonAsync<CreateBookRequestConflictResponse>();
        Assert.AreEqual("Restricted", conflict!.Kind);
        Assert.IsNotNull(conflict.Restriction);
        Assert.IsFalse(string.IsNullOrWhiteSpace(conflict.Restriction.Message));
        return conflict.Restriction;
    }

    /// <summary>How many rows exist in every table a request or its acquisition could create.</summary>
    public static async Task<string> RowCountsAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return string.Join('/',
            await database.BookRequests.CountAsync(), await database.RequestFormats.CountAsync(),
            await database.Set<FamilyLibrarian.Domain.Requests.RequestParticipant>().CountAsync(),
            await database.RequestStatusHistory.CountAsync(), await database.AcquisitionCharges.CountAsync(),
            await database.ProviderAcquisitionJobs.CountAsync(), await database.ProviderAttempts.CountAsync(),
            await database.NotificationEvents.CountAsync());
    }
}
