using System.Net;
using Bunit;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Catalog;
using FamilyLibrarian.Web.Client.Pages;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

[TestClass]
public sealed class SearchLanguageTests
{
    private static readonly string[] EnglishAndUnstated = ["english", "unstated"];
    private static readonly string[] AllThree = ["english", "unstated", "dutch"];

    private static CatalogBookCandidateResponse Result(string id, string? language) =>
        new("openlibrary", "Open Library", id, id, ["Veronica Roth"], null, null, null, [], [], null, null, [], null,
            MatchKind: "Exact", Language: language);

    [TestMethod]
    public async Task OtherLanguagesAreHiddenUntilAskedForAndUnknownStaysVisible()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddAuthorization().SetAuthorized("member");
        var http = new HttpClient(new OfflineServer()) { BaseAddress = new Uri("http://localhost/") };
        var antiforgery = new AntiforgeryTokenProvider(http);
        context.Services.AddSingleton(new CatalogApiClient(http, antiforgery));
        context.Services.AddSingleton(new CatalogAvailabilityApiClient(http, antiforgery));
        context.Services.AddSingleton(new CoverPhotoApiClient(http, antiforgery));
        var state = new CatalogSearchState
        {
            SearchText = "insurgent",
            HasSearched = true,
            Results = [Result("english", "en"), Result("unstated", null), Result("dutch", "nl")]
        };
        context.Services.AddSingleton(state);

        var page = context.Render<Search>();

        CollectionAssert.AreEqual(EnglishAndUnstated, Titles(page));
        StringAssert.Contains(page.Find(".search-hidden-languages").TextContent, "1 result in other languages hidden");

        page.Find(".search-other-languages input").Change(true);

        CollectionAssert.AreEqual(AllThree, Titles(page));
        Assert.IsEmpty(page.FindAll(".search-hidden-languages"));
        Assert.IsTrue(state.IncludeOtherLanguages);
    }

    private static string[] Titles(IRenderedComponent<Search> page) =>
        page.FindAll(".search-result-title").Select(title => title.TextContent.Trim()).ToArray();

    private sealed class OfflineServer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
