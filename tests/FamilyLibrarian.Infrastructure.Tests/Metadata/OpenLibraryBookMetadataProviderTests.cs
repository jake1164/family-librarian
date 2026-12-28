using System.Net;
using System.Text;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Infrastructure.Metadata;
using Microsoft.Extensions.Options;

namespace FamilyLibrarian.Infrastructure.Tests.Metadata;

[TestClass]
public sealed class OpenLibraryBookMetadataProviderTests
{
    [TestMethod]
    public async Task SearchPreservesCollectionWorkTitleWhenMatchedEditionHasOnlyTheNovelTitle()
    {
        using var handler = new StubHttpMessageHandler((_, _) => JsonResponse(
            """
            {"num_found":1,"docs":[{"key":"/works/OL28185143W","title":"Fahrenheit 451 (Fahrenheit 451 / Playground / Rock Cried Out)","author_name":["Ray Bradbury"],"editions":{"docs":[{"title":"Fahrenheit 451","language":["eng"],"publisher":["Example publisher"],"isbn":["9780006546061"]}]}}]}
            """));
        using var client = CreateHttpClient(handler);
        var candidate = (await CreateProvider(client).SearchAsync(new BookSearchQuery("Fahrenheit 451"), CancellationToken.None)).Candidates.Single();
        Assert.AreEqual("Fahrenheit 451", candidate.Title);
        StringAssert.Contains(candidate.WorkTitle!, "Playground / Rock Cried Out");
        Assert.AreEqual("Collection", BookCandidateVersion.Assess(candidate).Kind);
        Assert.AreEqual("en", candidate.Editions.Single().Language);
        Assert.AreEqual("Example publisher", candidate.Editions.Single().Publisher);
    }

    [TestMethod]
    public async Task SearchAsyncNormalizesWorkAndEditionEvidence()
    {
        Uri? requestedUri = null;
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            requestedUri = request.RequestUri;
            return JsonResponse(
                """
                {
                  "docs": [
                    {
                      "key": "/works/OL123W",
                      "title": " Project Hail Mary ",
                      "author_name": ["Andy Weir", "Andy Weir"],
                      "first_publish_date": ["2021-05-04"],
                      "cover_i": 12345,
                      "publisher": ["Ballantine Books", "Ballantine Books"],
                      "subject": ["Science fiction", "Space flight", "Science fiction"],
                      "number_of_pages_median": 476,
                      "language": ["eng"],
                      "editions": {
                        "docs": [
                          {
                            "title": "Project Hail Mary",
                            "isbn": ["0-593-13520-2"],
                            "publish_date": ["May 4, 2021"],
                            "format": ["Ebook"]
                          }
                        ]
                      }
                    },
                    {
                      "key": "/books/OL999M",
                      "title": "Not a work"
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
        Assert.AreEqual("openlibrary", candidate.ProviderId);
        Assert.AreEqual("Open Library", candidate.ProviderName);
        Assert.AreEqual("OL123W", candidate.ExternalId);
        Assert.AreEqual("Project Hail Mary", candidate.Title);
        Assert.HasCount(1, candidate.Authors);
        Assert.AreEqual("Andy Weir", candidate.Authors[0]);
        Assert.AreEqual(new DateOnly(2021, 5, 4), candidate.PublicationDate);
        Assert.AreEqual(
            "https://covers.openlibrary.org/b/id/12345-L.jpg?default=false",
            candidate.CoverUrl);
        Assert.HasCount(1, candidate.Editions);
        Assert.AreEqual("9780593135204", candidate.Editions[0].Isbn13);
        Assert.AreEqual("Ebook", candidate.Editions[0].Format);
        Assert.AreEqual(new DateOnly(2021, 5, 4), candidate.Editions[0].PublicationDate);
        Assert.AreEqual("Ballantine Books", candidate.Publisher);
        Assert.AreEqual(476, candidate.PageCount);
        Assert.HasCount(2, candidate.Subjects);
        Assert.AreEqual("Science fiction", candidate.Subjects[0]);
        Assert.AreEqual("Space flight", candidate.Subjects[1]);
        Assert.AreEqual("en", candidate.Language);
        Assert.IsNotNull(requestedUri);
        StringAssert.Contains(requestedUri.Query, "q=Project%20Hail%20Mary");
        StringAssert.Contains(requestedUri.Query, "limit=10");
    }

    [TestMethod]
    public async Task SearchAsyncPrefersEditionLevelCoverPublisherAndLanguageOverWorkAggregate()
    {
        using var handler = new StubHttpMessageHandler((_, _) =>
            JsonResponse(
                """
                {
                  "docs": [
                    {
                      "key": "/works/OL448924W",
                      "title": "Clear and Present Danger",
                      "author_name": ["Tom Clancy"],
                      "cover_i": 999,
                      "publisher": ["France loisir"],
                      "language": ["fre", "eng"],
                      "editions": {
                        "docs": [
                          {
                            "title": "Clear and Present Danger",
                            "cover_i": 15249157,
                            "publisher": ["G. P. Putnam's Sons"],
                            "language": ["eng"]
                          }
                        ]
                      }
                    }
                  ]
                }
                """));
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var results = await provider.SearchAsync(
            new BookSearchQuery("Tom Clancy"),
            CancellationToken.None);

        Assert.HasCount(1, results.Candidates);
        var candidate = results.Candidates[0];
        Assert.AreEqual(
            "https://covers.openlibrary.org/b/id/15249157-L.jpg?default=false",
            candidate.CoverUrl);
        Assert.AreEqual("G. P. Putnam's Sons", candidate.Publisher);
        Assert.AreEqual("en", candidate.Language);
    }

    [TestMethod]
    public async Task SearchAsyncUsesEditionTitleWhenEditionMatchesPreferredLanguage()
    {
        // Open Library sometimes catalogs a translation as its own separate
        // Work, so the work's own title can be in a different language than
        // the one included edition. When that edition is in the preferred
        // language, its own title should replace the work's title too - not
        // just its cover and publisher - so the result isn't a German work
        // title paired with an English cover/publisher.
        using var handler = new StubHttpMessageHandler((_, _) =>
            JsonResponse(
                """
                {
                  "docs": [
                    {
                      "key": "/works/OL159397W",
                      "title": "Der Kardinal im Kreml",
                      "author_name": ["Tom Clancy"],
                      "cover_i": 1009206,
                      "publisher": ["Goldmann"],
                      "language": ["chi", "ger", "eng"],
                      "editions": {
                        "docs": [
                          {
                            "title": "The Cardinal of the Kremlin",
                            "cover_i": 10767990,
                            "publisher": ["HarperCollins Publishers"],
                            "language": ["eng"]
                          }
                        ]
                      }
                    }
                  ]
                }
                """));
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var results = await provider.SearchAsync(
            new BookSearchQuery("Tom Clancy"),
            CancellationToken.None);

        Assert.HasCount(1, results.Candidates);
        var candidate = results.Candidates[0];
        Assert.AreEqual("The Cardinal of the Kremlin", candidate.Title);
        Assert.AreEqual("HarperCollins Publishers", candidate.Publisher);
        Assert.AreEqual("en", candidate.Language);
        Assert.AreEqual(
            "https://covers.openlibrary.org/b/id/10767990-L.jpg?default=false",
            candidate.CoverUrl);
    }

    [TestMethod]
    public async Task SearchAsyncKeepsWorkFieldsTogetherWhenTheIncludedEditionIsNotPreferredLanguage()
    {
        // The included edition can just as easily be a non-preferred-language
        // one. Mixing its cover/publisher with the (differently-languaged)
        // work title would trade one mismatch for another, so everything
        // should fall back to the work-level fields together as a set.
        using var handler = new StubHttpMessageHandler((_, _) =>
            JsonResponse(
                """
                {
                  "docs": [
                    {
                      "key": "/works/OL448924W",
                      "title": "Clear and Present Danger",
                      "author_name": ["Tom Clancy"],
                      "cover_i": 538280,
                      "publisher": ["Putnam Adult"],
                      "language": ["fre", "eng"],
                      "editions": {
                        "docs": [
                          {
                            "title": "Danger immediat",
                            "cover_i": 15112051,
                            "publisher": ["France loisir"],
                            "language": ["fre"]
                          }
                        ]
                      }
                    }
                  ]
                }
                """));
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var results = await provider.SearchAsync(
            new BookSearchQuery("Tom Clancy"),
            CancellationToken.None);

        Assert.HasCount(1, results.Candidates);
        var candidate = results.Candidates[0];
        Assert.AreEqual("Clear and Present Danger", candidate.Title);
        Assert.AreEqual("Putnam Adult", candidate.Publisher);
        Assert.AreEqual(
            "https://covers.openlibrary.org/b/id/538280-L.jpg?default=false",
            candidate.CoverUrl);
    }

    [TestMethod]
    public async Task SearchAsyncKeepsTheEditionsOwnTitleWhenItsLanguageIsSimplyUnknown()
    {
        // Reproduces a real result observed live: searching "Little Women"
        // surfaced a candidate whose work-level aggregate title was the
        // Spanish "Mujercitas" (Open Library work OL29983W mixes every
        // translation/reprint under one work id), while the one included
        // edition -- with no language tag of its own -- was genuinely
        // titled "Little Women - Complete Authorized Edition". An unknown
        // edition language must not be treated the same as a confirmed
        // foreign one.
        using var handler = new StubHttpMessageHandler((_, _) =>
            JsonResponse(
                """
                {
                  "docs": [
                    {
                      "key": "/works/OL29983W",
                      "title": "Mujercitas",
                      "author_name": ["Louisa May Alcott"],
                      "publisher": ["Ed. Brujas"],
                      "language": ["fre", "spa"],
                      "editions": {
                        "docs": [
                          {
                            "title": "Little Women - Complete Authorized Edition",
                            "publisher": ["Newmarket Press"]
                          }
                        ]
                      }
                    }
                  ]
                }
                """));
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var results = await provider.SearchAsync(
            new BookSearchQuery("Little Women"),
            CancellationToken.None);

        Assert.HasCount(1, results.Candidates);
        Assert.AreEqual("Little Women - Complete Authorized Edition", results.Candidates[0].Title);
    }

    [TestMethod]
    public async Task AnUntaggedEditionUnderAnotherNameDoesNotRetitleOrRelabelAWorkPublishedInEnglish()
    {
        using var handler = new StubHttpMessageHandler((_, _) =>
            JsonResponse(
                """
                {"docs":[{"key":"/works/OL15719630W","title":"Divergent","author_name":["Veronica Roth"],
                  "publisher":["POCKET JEUNESSE"],"language":["dut","fre","eng"],
                  "editions":{"docs":[{"key":"/books/OL43667328M","title":"Insurgent"}]}}]}
                """));
        using var httpClient = CreateHttpClient(handler);

        var results = await CreateProvider(httpClient).SearchAsync(new BookSearchQuery("Insurgent"), CancellationToken.None);

        var candidate = results.Candidates.Single();
        Assert.AreEqual("Divergent", candidate.Title);
        Assert.AreEqual("en", candidate.Language);
        Assert.IsNull(candidate.Publisher);
    }

    [TestMethod]
    public async Task SearchAsyncUsesValidatedIsbnQueryAndKeepsAYearOnlyDateAtYearPrecision()
    {
        Uri? requestedUri = null;
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            requestedUri = request.RequestUri;
            return JsonResponse(
                """
                {
                  "docs": [
                    {
                      "key": "/works/OL456W",
                      "title": "The Hobbit",
                      "author_name": ["J. R. R. Tolkien"],
                      "first_publish_date": ["1937"],
                      "isbn": ["9780547928227"]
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
        // first_publish_date is the work-level original date; a year alone stays a year, never an exact day.
        Assert.AreEqual(new DateOnly(1937, 1, 1), results.Candidates[0].PublicationDate);
        Assert.AreEqual(FamilyLibrarian.Domain.Catalog.DatePrecision.Year, results.Candidates[0].PublicationDatePrecision);
        Assert.AreEqual(FamilyLibrarian.Domain.Catalog.DateBasis.Original, results.Candidates[0].PublicationDateBasis);
        Assert.HasCount(1, results.Candidates[0].Editions);
        Assert.AreEqual("9780547928227", results.Candidates[0].Editions[0].Isbn13);
        Assert.IsNotNull(requestedUri);
        StringAssert.Contains(requestedUri.Query, "q=isbn%3A9780547928227");
    }

    [TestMethod]
    [DataRow("\"first_publish_year\": 1965", 1965, FamilyLibrarian.Domain.Catalog.DatePrecision.Year)]
    [DataRow("\"first_publish_date\": [\"1965-08-01\"], \"first_publish_year\": 1965", 1965, null)]
    public async Task AWorkWithOnlyAYearStatesAYearAndAnExactDateWhenSentWinsOverIt(string dates, int year, FamilyLibrarian.Domain.Catalog.DatePrecision? precision)
    {
        using var handler = new StubHttpMessageHandler((_, _) => JsonResponse(
            "{\"docs\":[{\"key\":\"/works/OL1W\",\"title\":\"Dune\",\"author_name\":[\"Frank Herbert\"]," + dates + "}]}"));
        using var httpClient = CreateHttpClient(handler);

        var candidate = (await CreateProvider(httpClient).SearchAsync(new BookSearchQuery("Dune"), CancellationToken.None)).Candidates.Single();

        Assert.AreEqual(year, candidate.PublicationDate!.Value.Year);
        Assert.AreEqual(precision, candidate.PublicationDatePrecision);
        Assert.AreEqual(FamilyLibrarian.Domain.Catalog.DateBasis.Original, candidate.PublicationDateBasis);
        Assert.AreEqual(precision is null ? new DateOnly(1965, 8, 1) : new DateOnly(1965, 1, 1), candidate.PublicationDate);
        if (precision == FamilyLibrarian.Domain.Catalog.DatePrecision.Year)
        {
            Assert.AreEqual(new DateOnly(1965, 1, 1), candidate.PublicationDate, "A year is carried as its first day with Year precision, never an exact day.");
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(10000)]
    [DataRow(-5)]
    public async Task AnImplausibleYearGivesNoDateAndTheYearIsRequestedFromOpenLibrary(int year)
    {
        Uri? requested = null;
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            requested = request.RequestUri;
            return JsonResponse("{\"docs\":[{\"key\":\"/works/OL1W\",\"title\":\"Dune\",\"first_publish_year\":" + year + "}]}");
        });
        using var httpClient = CreateHttpClient(handler);

        var candidate = (await CreateProvider(httpClient).SearchAsync(new BookSearchQuery("Dune"), CancellationToken.None)).Candidates.Single();

        Assert.IsNull(candidate.PublicationDate);
        Assert.IsNull(candidate.PublicationDatePrecision);
        Assert.IsNull(candidate.PublicationDateBasis);
        StringAssert.Contains(requested!.Query, "first_publish_year", "The fields parameter asks for the year.");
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
                  "num_found": 21,
                  "docs": [
                    { "key": "/works/OL123W", "title": "The Sum of All Fears" }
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
        StringAssert.Contains(requestedUri.Query, "page=2");
    }

    [TestMethod]
    public async Task SearchAsyncTakesTheCoverFromTheMatchedEditionRatherThanTheWork()
    {
        // Live "threshing day": the matched edition is the English "Threshing
        // Day (Wing and Claw Collection)" and carries its own cover, but the
        // work-level cover_i is a Portuguese edition's. The card showed the
        // matched edition's title over the other edition's cover.
        using var handler = new StubHttpMessageHandler((_, _) => JsonResponse(
            """
            {
              "num_found": 1,
              "docs": [
                {
                  "key": "/works/OL45870364W",
                  "title": "Threshing Day",
                  "author_name": ["Rebecca Yarros"],
                  "cover_i": 15260919,
                  "editions": {
                    "docs": [
                      {
                        "key": "/books/OL62417601M",
                        "title": "Threshing Day (Wing and Claw Collection)",
                        "cover_i": 15260611,
                        "isbn": ["9781682818084"]
                      }
                    ]
                  }
                }
              ]
            }
            """));
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var results = await provider.SearchAsync(
            new BookSearchQuery("threshing day"),
            CancellationToken.None);

        Assert.HasCount(1, results.Candidates);
        var candidate = results.Candidates[0];
        Assert.AreEqual("Threshing Day", candidate.Title);
        Assert.AreEqual(
            "https://covers.openlibrary.org/b/id/15260611-L.jpg?default=false",
            candidate.CoverUrl);
    }

    [TestMethod]
    public async Task GetDetailsAsyncMapsObjectDescriptionAndRejectsInvalidWorkId()
    {
        var requestCount = 0;
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            requestCount++;
            if (request.RequestUri!.AbsolutePath.EndsWith("editions.json", StringComparison.Ordinal))
            {
                return JsonResponse("""{ "entries": [] }""");
            }

            StringAssert.Contains(request.RequestUri!.Query, "q=key%3A%2Fworks%2FOL789W");
            return JsonResponse(
                """
                {
                  "docs": [
                    {
                      "key": "/works/OL789W",
                      "title": "A Wrinkle in Time",
                      "author_name": ["Madeleine L'Engle"],
                      "description": { "value": "  A description from the provider.  " }
                    }
                  ]
                }
                """);
        });
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var invalid = await provider.GetDetailsAsync("../bad", CancellationToken.None);
        var valid = await provider.GetDetailsAsync("OL789W", CancellationToken.None);

        Assert.IsNull(invalid);
        Assert.IsNotNull(valid);
        Assert.AreEqual("A description from the provider.", valid.Description);
        Assert.AreEqual(2, requestCount);
    }

    [TestMethod]
    public async Task GetDetailsAsyncPrefersAPreferredLanguageEditionWhenOneExists()
    {
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("editions.json", StringComparison.Ordinal))
            {
                return JsonResponse(
                    """
                    {
                      "entries": [
                        {
                          "key": "/books/OL1FRE",
                          "languages": [{ "key": "/languages/fre" }],
                          "publishers": ["France loisir"],
                          "number_of_pages": 651,
                          "covers": [111]
                        },
                        {
                          "key": "/books/OL2ENG",
                          "title": "Clear and Present Danger",
                          "languages": [{ "key": "/languages/eng" }],
                          "publishers": ["G. P. Putnam's Sons"],
                          "number_of_pages": 338,
                          "covers": [222]
                        }
                      ]
                    }
                    """);
            }

            return JsonResponse(
                """
                {
                  "docs": [
                    {
                      "key": "/works/OL448924W",
                      "title": "Clear and Present Danger",
                      "author_name": ["Tom Clancy"],
                      "cover_i": 999,
                      "publisher": ["France loisir"],
                      "language": ["fre", "eng"]
                    }
                  ]
                }
                """);
        });
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var candidate = await provider.GetDetailsAsync("OL448924W", CancellationToken.None);

        Assert.IsNotNull(candidate);
        Assert.AreEqual("en", candidate.Language);
        Assert.AreEqual("G. P. Putnam's Sons", candidate.Publisher);
        Assert.AreEqual(338, candidate.PageCount);
        Assert.AreEqual(
            "https://covers.openlibrary.org/b/id/222-L.jpg?default=false",
            candidate.CoverUrl);
        Assert.AreEqual("https://openlibrary.org/books/OL2ENG", candidate.SourceUrl);
        Assert.AreEqual("Clear and Present Danger", candidate.Title);
    }

    [TestMethod]
    public async Task GetDetailsAsyncReplacesAForeignWorkTitleWithThePreferredEditionsOwnTitle()
    {
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("editions.json", StringComparison.Ordinal))
            {
                return JsonResponse(
                    """
                    {
                      "entries": [
                        {
                          "key": "/books/OL14417712M",
                          "title": "The Cardinal of the Kremlin",
                          "languages": [{ "key": "/languages/eng" }],
                          "publishers": ["HarperCollins Publishers"],
                          "covers": [10767990]
                        }
                      ]
                    }
                    """);
            }

            return JsonResponse(
                """
                {
                  "docs": [
                    {
                      "key": "/works/OL159397W",
                      "title": "Der Kardinal im Kreml",
                      "author_name": ["Tom Clancy"],
                      "cover_i": 1009206,
                      "publisher": ["Goldmann"],
                      "language": ["chi", "ger", "eng"]
                    }
                  ]
                }
                """);
        });
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var candidate = await provider.GetDetailsAsync("OL159397W", CancellationToken.None);

        Assert.IsNotNull(candidate);
        Assert.AreEqual("The Cardinal of the Kremlin", candidate.Title);
        Assert.AreEqual("HarperCollins Publishers", candidate.Publisher);
        Assert.AreEqual("https://openlibrary.org/books/OL14417712M", candidate.SourceUrl);
    }

    [TestMethod]
    public async Task GetDetailsAsyncKeepsAnAlreadyPreferredLanguageEditionInsteadOfTheFirstEditionsListEntry()
    {
        // Live OL24477958W: the search's own edition is the English Jove
        // "Killing Floor", but editions.json (modification order) leads its
        // English entries with a graded reader, "Penguin Readers Level 4".
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("editions.json", StringComparison.Ordinal))
            {
                return JsonResponse(
                    """
                    {
                      "entries": [
                        {
                          "key": "/books/OL38814068M",
                          "title": "Penguin Readers Level 4",
                          "languages": [{ "key": "/languages/eng" }],
                          "publishers": ["Penguin"]
                        }
                      ]
                    }
                    """);
            }

            return JsonResponse(
                """
                {
                  "docs": [
                    {
                      "key": "/works/OL24477958W",
                      "title": "Killing Floor",
                      "author_name": ["Lee Child"],
                      "editions": {
                        "docs": [
                          {
                            "key": "/books/OL7657915M",
                            "title": "Killing Floor",
                            "language": ["eng"],
                            "publisher": ["Jove Books"]
                          }
                        ]
                      }
                    }
                  ]
                }
                """);
        });
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var candidate = await provider.GetDetailsAsync("OL24477958W", CancellationToken.None);

        Assert.IsNotNull(candidate);
        Assert.AreEqual("Killing Floor", candidate.Title);
        Assert.AreEqual("Jove Books", candidate.Publisher);
    }

    [TestMethod]
    public async Task GetDetailsAsyncKeepsTheWorkTitleWhenTheEditionOnlyAddsPackagingToIt()
    {
        // Live OL16325201W: a text search returns the edition "Insurgent", but
        // the key: lookup returns an arbitrary English one, here the movie
        // tie-in. A request was saved and searched for under that name.
        using var handler = new StubHttpMessageHandler((request, _) =>
            request.RequestUri!.AbsolutePath.EndsWith("editions.json", StringComparison.Ordinal)
                ? JsonResponse("""{ "entries": [] }""")
                : JsonResponse(
                    """
                    {
                      "docs": [
                        {
                          "key": "/works/OL16325201W",
                          "title": "Insurgent",
                          "author_name": ["Veronica Roth"],
                          "editions": {
                            "docs": [
                              {
                                "key": "/books/OL1M",
                                "title": "Insurgent Movie Tie-in Edition (Divergent Series)",
                                "language": ["eng"]
                              }
                            ]
                          }
                        }
                      ]
                    }
                    """));
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var candidate = await provider.GetDetailsAsync("OL16325201W", CancellationToken.None);

        Assert.IsNotNull(candidate);
        Assert.AreEqual("Insurgent", candidate.Title);
        // The packaged title stays on the edition, so it can still be recognised.
        Assert.AreEqual("Insurgent Movie Tie-in Edition (Divergent Series)", candidate.Editions.Single().Title);
    }

    [TestMethod]
    public async Task GetDetailsAsyncListsEveryEditionAndTakesTheCoverFromTheMatchingOne()
    {
        // Live OL45870364W: search.json reports editions.numFound 2 but only
        // ever returns one nested edition document, here the Portuguese "Dia
        // da Ceifa" whose cover then became the work's cover. Neither edition
        // carries a language tag, so only the title can tell them apart.
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("editions.json", StringComparison.Ordinal))
            {
                return JsonResponse(
                    """
                    {
                      "entries": [
                        {
                          "key": "/books/OL62616037M",
                          "title": "Dia da Ceifa",
                          "publishers": ["Entangled: Red Tower Books"],
                          "publish_date": "2026",
                          "number_of_pages": 304,
                          "covers": [15260919],
                          "isbn_13": ["9788542243659"]
                        },
                        {
                          "key": "/books/OL62417601M",
                          "title": "Threshing Day (Wing and Claw Collection)",
                          "publishers": ["Entangled Publishing LLC"],
                          "publish_date": "2026",
                          "physical_format": "Hardcover",
                          "number_of_pages": 204,
                          "covers": [15260611, -1],
                          "isbn_13": ["9781682818084"]
                        }
                      ]
                    }
                    """);
            }

            return JsonResponse(
                """
                {
                  "docs": [
                    {
                      "key": "/works/OL45870364W",
                      "title": "Threshing Day",
                      "author_name": ["Rebecca Yarros"],
                      "cover_i": 15260919,
                      "number_of_pages_median": 254,
                      "editions": {
                        "docs": [
                          {
                            "key": "/books/OL62616037M",
                            "title": "Dia da Ceifa",
                            "publisher": ["Entangled: Red Tower Books"],
                            "isbn": ["9788542243659"]
                          }
                        ]
                      }
                    }
                  ]
                }
                """);
        });
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var candidate = await provider.GetDetailsAsync("OL45870364W", CancellationToken.None);

        Assert.IsNotNull(candidate);
        Assert.AreEqual(2, candidate.Editions.Count);
        Assert.AreEqual("Dia da Ceifa", candidate.Editions[0].Title);
        Assert.AreEqual("Threshing Day (Wing and Claw Collection)", candidate.Editions[1].Title);
        Assert.AreEqual("Hardcover", candidate.Editions.Single(
            edition => edition.Isbn13 == "9781682818084").Format);
        Assert.AreEqual(
            "https://covers.openlibrary.org/b/id/15260611-L.jpg?default=false",
            candidate.CoverUrl);
        Assert.AreEqual("Entangled Publishing LLC", candidate.Publisher);
        Assert.AreEqual(204, candidate.PageCount);

        // The matching edition is untagged, so it lends its record but not a
        // language claim, its own edition title, or the canonical link.
        Assert.AreEqual("Threshing Day", candidate.Title);
        Assert.IsNull(candidate.Language);
        Assert.AreEqual("https://openlibrary.org/works/OL45870364W", candidate.SourceUrl);
    }

    [TestMethod]
    public async Task GetDetailsAsyncIgnoresAnArbitraryUntaggedEditionTitle()
    {
        // Live OL45870364W: a key: lookup returns an arbitrary edition
        // ("Dia da Ceifa", no language tag) because nothing matched a query.
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("editions.json", StringComparison.Ordinal))
            {
                return JsonResponse("""{ "entries": [] }""");
            }

            return JsonResponse(
                """
                {
                  "docs": [
                    {
                      "key": "/works/OL45870364W",
                      "title": "Threshing Day",
                      "author_name": ["Rebecca Yarros"],
                      "editions": { "docs": [ { "key": "/books/OL62616037M", "title": "Dia da Ceifa" } ] }
                    }
                  ]
                }
                """);
        });
        using var httpClient = CreateHttpClient(handler);
        var provider = CreateProvider(httpClient);

        var candidate = await provider.GetDetailsAsync("OL45870364W", CancellationToken.None);

        Assert.IsNotNull(candidate);
        Assert.AreEqual("Threshing Day", candidate.Title);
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

    private static OpenLibraryBookMetadataProvider CreateProvider(HttpClient httpClient) =>
        new(
            httpClient,
            Options.Create(new OpenLibraryMetadataOptions
            {
                Enabled = true,
                MaxResults = 10,
                TimeoutSeconds = 15,
                RequestsPerSecond = 1
            }));

    private static HttpClient CreateHttpClient(HttpMessageHandler handler) => new(handler)
    {
        BaseAddress = new Uri("https://openlibrary.org/")
    };

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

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
