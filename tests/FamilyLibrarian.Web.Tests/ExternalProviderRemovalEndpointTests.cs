using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Contracts.Operations;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// What removing a source does: deleted when nothing refers to it, archived when finished downloads do, and refused while
/// a download still needs it.
/// </summary>
[TestClass]
public sealed class ExternalProviderRemovalEndpointTests
{
    private const string Sources = "/api/v1/admin/external-providers";

    [TestMethod]
    public async Task ASourceNothingWasDownloadedFromIsDeleted()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var source = await SupervisedSetup.ProviderAsync(harness);

        Assert.IsFalse((await RemoveAsync(harness, source.Id)).Archived);

        Assert.AreEqual(0, await harness.ReadAsync(database => database.ExternalProviders.CountAsync()));
        Assert.IsEmpty(await ArchivedAsync(harness));
    }

    [TestMethod]
    public async Task ASourceWithFinishedDownloadsIsArchivedAndComesBackWhenRegisteredAgain()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var source = await SupervisedSetup.ProviderAsync(harness);
        (await harness.Admin.PutAsJsonAsync($"{Sources}/{source.Id}/api-key", new SetExternalProviderApiKeyRequest("a-stored-key")))
            .EnsureSuccessStatusCode();
        var jobId = await AddJobAsync(harness, source, job =>
        {
            job.RecordSubmission("job-1", ProviderAcquisitionJobLifecycleState.Running, null, DateTimeOffset.UtcNow);
            job.RecordFailure("NOT_FOUND", "Gone.", false, null, null, DateTimeOffset.UtcNow);
        });

        Assert.IsTrue((await RemoveAsync(harness, source.Id)).Archived);

        // Gone from everywhere a source can be used or changed.
        Assert.IsEmpty((await harness.Admin.GetFromJsonAsync<ExternalProviderResponse[]>($"{Sources}/"))!);
        var overview = (await harness.Admin.GetFromJsonAsync<AdminSourcesResponse>("/api/v1/admin/tasks/sources"))!;
        Assert.IsFalse(overview.Sources.Any(item => item.ProviderId == source.ProviderId));
        foreach (var refused in new[]
        {
            await harness.Admin.PutAsJsonAsync($"{Sources}/{source.Id}/enabled", new SetExternalProviderEnabledRequest(true)),
            await harness.Admin.PutAsJsonAsync($"{Sources}/{source.Id}/api-key", new SetExternalProviderApiKeyRequest("another-key")),
            await harness.Admin.PostAsync($"{Sources}/{source.Id}/test", null),
            await harness.Admin.DeleteAsync($"{Sources}/{source.Id}")
        })
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        // Kept as history: the name, the download, and nothing secret.
        var archived = (await ArchivedAsync(harness)).Single();
        Assert.AreEqual((source.ProviderId, source.DisplayName), (archived.ProviderId, archived.DisplayName));
        var row = await harness.ReadAsync(database => database.ExternalProviders.AsNoTracking().SingleAsync());
        Assert.IsFalse(row.IsEnabled);
        Assert.IsNull(row.ProtectedApiKey);
        Assert.IsTrue(await harness.ReadAsync(database => database.ProviderAcquisitionJobs
            .AnyAsync(job => job.Id == jobId && job.ExternalProviderId == source.Id)));
        Assert.AreEqual(1, await harness.ReadAsync(database => database.AuditEvents
            .CountAsync(entry => entry.Action == AuditActions.ExternalProviderArchived)));

        // Releasing every download at its source does not ask a source that is gone.
        await using (var scope = harness.Factory.Services.CreateAsyncScope())
        {
            Assert.AreEqual(
                new ProviderJobReleaseResult(0, 0, 0),
                await scope.ServiceProvider.GetRequiredService<ProviderJobReleaseService>().ReleaseAllAsync(CancellationToken.None));
        }

        var again = await harness.Admin.PostAsJsonAsync(
            $"{Sources}/", new CreateExternalProviderRequest(source.ProviderId, "Example Again", "http://example-again.test"));
        Assert.AreEqual(HttpStatusCode.OK, again.StatusCode, await again.Content.ReadAsStringAsync());
        var restored = await SupervisedSetup.ProviderAsync(harness);
        Assert.AreEqual((source.Id, "Example Again", false, false),
            (restored.Id, restored.DisplayName, restored.IsEnabled, restored.HasApiKey), "the same source, starting afresh");
        Assert.IsEmpty(await ArchivedAsync(harness));
    }

    [TestMethod]
    [DataRow("downloading")]
    [DataRow("waiting for its file to be collected")]
    public async Task ASourceWithADownloadInProgressStaysUntilItEnds(string state)
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        await using var harness = await WaitingHarness.CreateAsync(fixture);
        var source = await SupervisedSetup.ProviderAsync(harness);
        var jobId = await AddJobAsync(harness, source, job =>
        {
            if (state != "downloading")
            {
                job.RecordSubmission(
                    "job-1", ProviderAcquisitionJobLifecycleState.Completed, null, DateTimeOffset.UtcNow.AddHours(1));
            }
        }, DateTimeOffset.UtcNow.AddHours(1));
        // Switched off is not enough: what it already started still needs it.
        (await harness.Admin.PutAsJsonAsync($"{Sources}/{source.Id}/enabled", new SetExternalProviderEnabledRequest(false)))
            .EnsureSuccessStatusCode();

        var refused = await harness.Admin.DeleteAsync($"{Sources}/{source.Id}");

        Assert.AreEqual(HttpStatusCode.BadRequest, refused.StatusCode);
        StringAssert.Contains(await refused.Content.ReadAsStringAsync(), "download in progress");
        Assert.IsNull((await harness.ReadAsync(database => database.ExternalProviders.AsNoTracking().SingleAsync())).ArchivedAtUtc);

        await harness.ReadAsync(async database =>
        {
            await database.ProviderAcquisitionJobs.Where(job => job.Id == jobId).ExecuteUpdateAsync(set => set
                .SetProperty(job => job.LifecycleState, ProviderAcquisitionJobLifecycleState.Completed)
                .SetProperty(job => job.NextPollAtUtc, (DateTimeOffset?)null));
            return true;
        });
        Assert.IsTrue((await RemoveAsync(harness, source.Id)).Archived);
    }

    private static async Task<ExternalProviderRemovalResponse> RemoveAsync(WaitingHarness harness, Guid id)
    {
        var response = await harness.Admin.DeleteAsync($"{Sources}/{id}");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ExternalProviderRemovalResponse>())!;
    }

    private static async Task<ArchivedExternalProviderResponse[]> ArchivedAsync(WaitingHarness harness) =>
        (await harness.Admin.GetFromJsonAsync<ArchivedExternalProviderResponse[]>($"{Sources}/archived"))!;

    private static async Task<Guid> AddJobAsync(
        WaitingHarness harness, ExternalProviderResponse source, Action<ProviderAcquisitionJob> arrange, DateTimeOffset? createdAtUtc = null)
    {
        var request = await harness.RequestHobbitAsync();
        return await harness.ReadAsync(async database =>
        {
            var job = new ProviderAcquisitionJob(
                request.Id, request.Formats.Single().FormatId, source.Id, source.ProviderId, null, "removal-test", "copy-1",
                null, null, createdAtUtc ?? DateTimeOffset.UtcNow);
            arrange(job);
            database.ProviderAcquisitionJobs.Add(job);
            await database.SaveChangesAsync();
            return job.Id;
        });
    }
}
