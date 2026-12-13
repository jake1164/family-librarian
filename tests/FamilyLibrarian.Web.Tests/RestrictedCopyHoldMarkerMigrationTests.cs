using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// Upgrading an installation that already holds a request: the lookup that was deferred for a restricted copy is marked
/// (so that turning the mode off, or the hold ending, makes it due again), nothing else is, and a source that was already
/// searched is not given a "switched on at" time it never had.
/// </summary>
[TestClass]
[TestCategory("Migration")]
public sealed class RestrictedCopyHoldMarkerMigrationTests
{
    private const string MigrationSuffix = "_RestrictedCopyHoldMarker";

    [TestMethod]
    public async Task UpgradeMarksTheLookupsDeferredByTheHoldAndNothingElseAndKeepsLegacySourcesUndated()
    {
        await using var scenario = await TimingScenario.CreateAsync(askWhenRestricted: true);
        var harness = scenario.Rig.Harness;
        scenario.NormalCopies("copy-a");
        await scenario.RequestAsync();
        await SupervisedSetup.PassAsync(harness);
        await harness.RecheckAsync();
        Assert.IsEmpty(harness.Client.SubmittedCandidates, "The request is held.");
        await harness.ReadAsync(async database =>
        {
            var format = await database.RequestFormats.AsNoTracking().SingleAsync(item => item.RequestId == scenario.Request.Id);
            database.ProviderAttempts.Add(new ProviderAttempt(
                scenario.Request.Id, format.Id, "another-source", ProviderAttemptOutcome.CandidatesFound,
                "Found 1 candidate(s); choose a reviewed candidate before acquisition.",
                DateTimeOffset.UtcNow.AddMinutes(-3), DateTimeOffset.UtcNow.AddDays(1)));
            return await database.SaveChangesAsync();
        });
        Assert.AreEqual(1, await HeldAsync(harness), "The hold marks its own lookup as it records it.");

        // Back to the schema before this change, with the same rows in it; then forward again, as an upgrade does.
        await harness.ReadAsync(async database =>
        {
            var migrations = database.Database.GetMigrations().ToList();
            var index = migrations.FindIndex(name => name.EndsWith(MigrationSuffix, StringComparison.Ordinal));
            Assert.IsGreaterThan(0, index, "The migration is part of the model.");
            await database.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
            Assert.AreEqual(0L, await ColumnCountAsync(database, "provider_attempts", "held_for_restricted_copy"));
            Assert.AreEqual(0L, await ColumnCountAsync(database, "external_providers", "fallback_search_enabled_at_utc"));
            await database.Database.MigrateAsync();
            Assert.IsFalse(database.Database.HasPendingModelChanges());
            return 0;
        });

        Assert.AreEqual(1, await HeldAsync(harness), "Only the lookup the hold deferred is marked.");
        Assert.AreEqual(2, await harness.ReadAsync(database => database.ProviderAttempts.CountAsync()), "No row was lost.");
        Assert.AreEqual(0, await harness.ReadAsync(database => database.ExternalProviders.CountAsync(
            provider => provider.FallbackSearchEnabledAtUtc != null)), "An existing source has no switched-on time to invent.");

        // The marker is what lets turning the mode off resume it.
        await SupervisedSetup.SetAskWhenRestrictedAsync(harness, false);
        await harness.RecheckAsync();
        CollectionAssert.AreEqual(new List<string> { "copy-a" }, harness.Client.SubmittedCandidates.ToList());
    }

    private static Task<int> HeldAsync(WaitingHarness harness) =>
        harness.ReadAsync(database => database.ProviderAttempts.CountAsync(attempt => attempt.HeldForRestrictedCopy));

    private static async Task<long> ColumnCountAsync(AppDbContext database, string table, string column) =>
        await database.Database.SqlQuery<long>(
            $"SELECT count(*) AS \"Value\" FROM information_schema.columns WHERE table_name = {table} AND column_name = {column}")
            .SingleAsync();
}
