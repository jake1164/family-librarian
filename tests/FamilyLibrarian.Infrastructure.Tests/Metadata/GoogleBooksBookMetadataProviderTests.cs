using System.Net;
using System.Text;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Infrastructure.Integrations;
using FamilyLibrarian.Infrastructure.Metadata;
using Microsoft.Extensions.Options;

namespace FamilyLibrarian.Infrastructure.Tests.Metadata;

[TestClass]
public sealed class GoogleBooksBookMetadataProviderTests
{
    [TestMethod]
    public async Task ATieInVolumeIsShownByItsBookTitleAndItsEditionKeepsThePrintedName()
    {
        using var handler = new StubHttpMessageHandler((_, _) => JsonResponse(
            """
            {"items":[{"id":"tie-in-1","volumeInfo":{"title":"Insurgent Movie Tie-in Edition","authors":["Veronica Roth"]}}]}
            """));
        using var httpClient = CreateHttpClient(handler);

        var results = await CreateProvider(httpClient).SearchAsync(new BookSearchQuery("Insurgent"), CancellationToken.None);

        var candidate = results.Candidates.Single();
        Assert.AreEqual("Insurgent", candidate.Title);
        Assert.AreEqual("Insurgent Movie Tie-in Edition", candidate.Editions.Single().Title);
    }

    [TestMethod]
    public async Task SearchAsyncNormalizesVolumeEvidenceAndAddsTheKeyInTheHandler()
    {
        Uri? requestedUri = null;
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            requestedUri = request.RequestUri;
            return JsonResponse(
                """
                {
                  "items": [
                    {
                      "id": "google-volume-123",
                      "volumeInfo": {
                        "title": " Project Hail Mary ",
                        "subtitle": " A Novel ",
                        "authors": ["Andy Weir", "Andy Weir"],
                        "description": "  A description from the provider.  ",
                        "publishedDate": "2021-05-04",
                        "publisher": " Ballantine Books ",
                        "pageCount": 496,
                        "language": "en",
                        "categories": ["Fiction / Science Fiction / General", "Fiction / Science Fiction / General"],
                        "industryIdentifiers": [
                          { "type": "ISBN_10", "identifier": "0-593-13520-2" },
                          { "type": "ISBN_13", "identifier": "9780593135204" }
                        ],
                        "imageLinks": {
                          "thumbnail": "http://books.google.com/cover.jpg"
                        }
                      }
                    }
                  ]
                }
                """);
        });
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var results = await provider.SearchAsync(
            new BookSearchQuery("Project Hail Mary"),
            CancellationToken.None);

        Assert.HasCount(1, results.Candidates);
        Assert.IsFalse(results.HasMore);
        var candidate = results.Candidates[0];
        Assert.AreEqual("googlebooks", candidate.ProviderId);
        Assert.AreEqual("Google Books", candidate.ProviderName);
        Assert.AreEqual("google-volume-123", candidate.ExternalId);
        Assert.AreEqual("Project Hail Mary: A Novel", candidate.Title);
        Assert.HasCount(1, candidate.Authors);
        Assert.AreEqual("Andy Weir", candidate.Authors[0]);
        Assert.AreEqual("A description from the provider.", candidate.Description);
        Assert.AreEqual("https://books.google.com/cover.jpg", candidate.CoverUrl);
        Assert.AreEqual(new DateOnly(2021, 5, 4), candidate.PublicationDate);
        Assert.HasCount(1, candidate.Editions);
        Assert.AreEqual("9780593135204", candidate.Editions[0].Isbn13);
        Assert.AreEqual("Unknown format", candidate.Editions[0].Format);
        Assert.AreEqual("Ballantine Books", candidate.Publisher);
        Assert.AreEqual(496, candidate.PageCount);
        Assert.HasCount(1, candidate.Subjects);
        Assert.AreEqual("Fiction / Science Fiction / General", candidate.Subjects[0]);
        Assert.AreEqual("en", candidate.Language);
        Assert.IsNotNull(requestedUri);
        StringAssert.Contains(requestedUri.Query, "q=Project%20Hail%20Mary");
        StringAssert.Contains(requestedUri.Query, "key=test-api-key");
    }

    [TestMethod]
    public async Task SearchAsyncUsesNormalizedIsbnAndKeepsAYearOnlyDateAtYearPrecision()
    {
        Uri? requestedUri = null;
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            requestedUri = request.RequestUri;
            return JsonResponse(
                """
                {
                  "items": [
                    {
                      "id": "hObbit-1",
                      "volumeInfo": {
                        "title": "The Hobbit",
                        "publishedDate": "1937",
                        "industryIdentifiers": [
                          { "type": "ISBN_13", "identifier": "9780547928227" }
                        ]
                      }
                    }
                  ]
                }
                """);
        });
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var results = await provider.SearchAsync(
            new BookSearchQuery("978-0-547-92822-7"),
            CancellationToken.None);

        Assert.HasCount(1, results.Candidates);
        // A year alone is carried as the first day of that year together with its precision, labelled as an edition-derived fallback;
        // it is never an exact day and never the original publication date.
        Assert.AreEqual(new DateOnly(1937, 1, 1), results.Candidates[0].PublicationDate);
        Assert.AreEqual(FamilyLibrarian.Domain.Catalog.DatePrecision.Year, results.Candidates[0].PublicationDatePrecision);
        Assert.AreEqual(FamilyLibrarian.Domain.Catalog.DateBasis.EditionDerived, results.Candidates[0].PublicationDateBasis);
        Assert.AreEqual(FamilyLibrarian.Domain.Catalog.DatePrecision.Year, results.Candidates[0].Editions[0].PublicationDatePrecision);
        Assert.AreEqual("9780547928227", results.Candidates[0].Editions[0].Isbn13);
        Assert.IsNotNull(requestedUri);
        StringAssert.Contains(requestedUri.Query, "q=isbn%3A9780547928227");
    }

    [TestMethod]
    public async Task SearchAsyncRequestsTheSelectedPageAndReportsMoreResults()
    {
        Uri? requestedUri = null;
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            requestedUri = request.RequestUri;
            return JsonResponse(
                """
                {
                  "totalItems": 21,
                  "items": [
                    {
                      "id": "clancy-11",
                      "volumeInfo": { "title": "Red Storm Rising" }
                    }
                  ]
                }
                """);
        });
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var results = await provider.SearchAsync(
            new BookSearchQuery("Tom Clancy", Page: 2),
            CancellationToken.None);

        Assert.HasCount(1, results.Candidates);
        Assert.IsTrue(results.HasMore);
        Assert.IsNotNull(requestedUri);
        StringAssert.Contains(requestedUri.Query, "startIndex=10");
    }

    [TestMethod]
    public async Task GetDetailsAsyncRejectsInvalidVolumeIdWithoutSendingARequest()
    {
        var requestCount = 0;
        using var handler = new StubHttpMessageHandler((_, _) =>
        {
            requestCount++;
            return JsonResponse("{}");
        });
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var result = await provider.GetDetailsAsync("../bad", CancellationToken.None);

        Assert.IsNull(result);
        Assert.AreEqual(0, requestCount);
    }

    [TestMethod]
    public async Task SearchAsyncPropagatesProviderHttpFailure()
    {
        using var handler = new StubHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            provider.SearchAsync(new BookSearchQuery("Dune"), CancellationToken.None));
    }

    private static GoogleBooksBookMetadataProvider CreateProvider(HttpClient httpClient) =>
        new(
            httpClient,
            Options.Create(new GoogleBooksMetadataOptions
            {
                Enabled = true,
                ApiKey = "test-api-key",
                MaxResults = 10,
                TimeoutSeconds = 15
            }));

    private static HttpClient CreateHttpClient(HttpMessageHandler innerHandler)
    {
        var handler = new GoogleBooksApiKeyHandler(new StubCredentialAccessor("test-api-key"))
        {
            InnerHandler = innerHandler
        };

        return new HttpClient(handler)
        {
            BaseAddress = new Uri("https://www.googleapis.com/books/v1/")
        };
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubCredentialAccessor(string? apiKey) : IMetadataCredentialAccessor
    {
        public Task<string?> GetCredentialAsync(
            string providerId,
            CancellationToken cancellationToken) =>
            Task.FromResult(apiKey);
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request, cancellationToken));
    }
}
