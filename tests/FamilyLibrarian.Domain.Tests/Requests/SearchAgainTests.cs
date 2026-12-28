using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Domain.Tests.Requests;

[TestClass]
public sealed class SearchAgainTests
{
    private static readonly DateTimeOffset Asked = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void AWaitingRequestStartsANewRoundOfSearching()
    {
        var request = new BookRequest(Guid.NewGuid(), Guid.NewGuid(), [RequestMediaType.Ebook], null, Asked);

        request.SearchAgain(Asked.AddDays(1));

        Assert.AreEqual(Asked.AddDays(1), request.StatusChangedAtUtc);
        Assert.AreEqual(RequestStatus.PendingAcquisition, request.Status);
    }
}
