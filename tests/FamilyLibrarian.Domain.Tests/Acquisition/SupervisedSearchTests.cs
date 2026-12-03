using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Providers;

namespace FamilyLibrarian.Domain.Tests.Acquisition;

[TestClass]
public sealed class SupervisedSearchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Delay = TimeSpan.FromMinutes(15);

    [TestMethod]
    public void ANewSearchIsDueAndACompletedOneIsNeverDueAgain()
    {
        var search = NewSearch();
        Assert.IsTrue(search.IsDue(Now));

        search.Complete("[]", 0, Now);

        Assert.IsFalse(search.IsDue(Now.AddYears(1)), "an empty answer is still an answer");
        Assert.AreEqual(Now, search.CompletedAtUtc);
    }

    [TestMethod]
    public void AFailedSearchIsRetriedThreeTimesAndThenWaitsForAnAdministrator()
    {
        var search = NewSearch();
        var at = Now;
        for (var retry = 1; retry <= SupervisedSearch.MaximumRetries; retry++)
        {
            search.Fail("The source did not answer.", Delay, at);
            Assert.IsFalse(search.IsDue(at.Add(Delay).AddSeconds(-1)));
            at = at.Add(Delay);
            Assert.IsTrue(search.IsDue(at), $"retry {retry}");
        }

        search.Fail("The source did not answer.", Delay, at);

        Assert.IsNull(search.NextAttemptAtUtc);
        Assert.IsFalse(search.IsDue(at.AddYears(1)));
        Assert.AreEqual(SupervisedSearch.MaximumRetries + 1, search.FailedAttempts);
    }

    [TestMethod]
    public void ALaterSuccessReplacesAFailureAndALaterFailureKeepsEarlierResults()
    {
        var search = NewSearch();
        search.Fail("No answer.", Delay, Now);

        search.Complete("[{}]", 1, Now.Add(Delay));

        Assert.IsNull(search.LastError);
        Assert.IsNull(search.NextAttemptAtUtc);
        Assert.AreEqual(1, search.CandidateCount);

        search.Fail("A later search failed.", Delay, Now.AddHours(1));

        Assert.AreEqual(1, search.CandidateCount, "a failed repeat does not take away what was found");
        Assert.IsFalse(search.IsDue(Now.AddDays(1)), "and does not restart automatic searching");
        Assert.AreEqual("A later search failed.", search.LastError);
    }

    [TestMethod]
    public void AnErrorIsStoredWithinItsLimit()
    {
        var search = NewSearch();

        search.Fail(new string('x', 2_000), Delay, Now);

        Assert.AreEqual(SupervisedSearch.MaximumErrorLength, search.LastError!.Length);
    }

    [TestMethod]
    public void ANewProviderDoesNotSearchForSupervisedCopiesUntilAnAdministratorAllowsIt()
    {
        var provider = NewProvider();

        Assert.IsFalse(provider.FallbackSearchEnabled);
        Assert.AreEqual(ExternalProvider.DefaultInconclusiveSourceGraceMinutes, provider.InconclusiveSourceGraceMinutes);
        Assert.AreEqual(60, ExternalProvider.DefaultInconclusiveSourceGraceMinutes);

        provider.SetFallbackSearch(true, 90, null, Now);

        Assert.IsTrue(provider.FallbackSearchEnabled);
        Assert.AreEqual(90, provider.InconclusiveSourceGraceMinutes);
    }

    [TestMethod]
    public void AGracePeriodOfZeroIsAllowed()
    {
        var provider = NewProvider();

        provider.SetFallbackSearch(true, 0, null, Now);

        Assert.AreEqual(0, provider.InconclusiveSourceGraceMinutes);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(10_081)]
    public void AGracePeriodOutsideItsBoundsIsRefused(int minutes) =>
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => NewProvider().SetFallbackSearch(true, minutes, null, Now));

    private static ExternalProvider NewProvider() =>
        new("example-source", "Example Source", "http://provider.invalid", Now);

    private static SupervisedSearch NewSearch() =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "example-source", Now.AddHours(-1), Now);
}
