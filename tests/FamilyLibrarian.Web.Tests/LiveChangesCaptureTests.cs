using FamilyLibrarian.Contracts.Realtime;
using FamilyLibrarian.Domain.Communications;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Realtime;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Web.Tests;

[TestClass]
public sealed class LiveChangesCaptureTests
{
    [TestMethod]
    public void MatrixDestinationChangesCreateAnOwnerScopedCommunicationsInvalidation()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused")
            .Options;
        using var database = new AppDbContext(options);
        var ownerId = Guid.NewGuid();
        var destination = new UserMatrixDestination(ownerId, DateTimeOffset.UtcNow);
        destination.RequestVerification("@reader:example.test", "!room:example.test", "123456", DateTimeOffset.UtcNow);
        database.UserMatrixDestinations.Add(destination);

        var added = LiveChanges.Capture(database);
        Assert.AreEqual(LiveUpdateTopics.Communications, added.UserTopics[ownerId]);
        Assert.AreEqual(LiveUpdateTopics.None, added.AdminTopics);
        Assert.AreEqual(LiveUpdateTopics.None, added.SharedTopics);

        database.ChangeTracker.AcceptAllChanges();
        destination.Verify(DateTimeOffset.UtcNow);
        var verified = LiveChanges.Capture(database);
        Assert.AreEqual(LiveUpdateTopics.Communications, verified.UserTopics[ownerId]);
        Assert.AreEqual(LiveUpdateTopics.None, verified.AdminTopics);
        Assert.AreEqual(LiveUpdateTopics.None, verified.SharedTopics);
    }

    [TestMethod]
    public void ProviderJobUpdatesInvalidateTheRelatedRequest()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused")
            .Options;
        using var database = new AppDbContext(options);
        var now = DateTimeOffset.UtcNow;
        var job = new ProviderAcquisitionJob(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "test-provider", null, "idempotency", "candidate",
            null, null, now);
        job.RecordSubmission("provider-job", ProviderAcquisitionJobLifecycleState.Running, now, now);
        database.ProviderAcquisitionJobs.Add(job);

        var changes = LiveChanges.Capture(database);

        Assert.IsTrue(changes.RequestIds.Contains(job.RequestId));
        // The request is refreshed, and so is the Sources panel, which shows whether a source is currently being used.
        Assert.AreEqual(LiveUpdateTopics.Requests | LiveUpdateTopics.Sources, changes.AdminTopics);
    }

    [TestMethod]
    public void RestrictedSearchResultsRefreshOnlyTheAdministratorRequestView()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused")
            .Options;
        using var database = new AppDbContext(options);
        var now = DateTimeOffset.UtcNow;
        var search = new SupervisedSearch(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "example-source", now, now);
        database.SupervisedSearches.Add(search);
        database.ChangeTracker.AcceptAllChanges();
        search.Complete("[]", 0, now);

        var changes = LiveChanges.Capture(database);

        Assert.AreEqual(LiveUpdateTopics.Requests, changes.AdminTopics);
        Assert.AreEqual(LiveUpdateTopics.None, changes.SharedTopics);
        Assert.IsEmpty(changes.UserTopics);
        Assert.IsEmpty(changes.RequestIds);
    }
}
