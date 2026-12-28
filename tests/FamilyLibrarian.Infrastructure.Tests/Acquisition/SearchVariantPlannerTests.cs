using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Infrastructure.Tests.Acquisition;

[TestClass]
public sealed class SearchVariantPlannerTests
{
    private static void AssertValues(IEnumerable<string> actual, params string[] expected) =>
        CollectionAssert.AreEqual(expected, actual.ToArray());

    private static BookIdentity IronFlame(params string[] isbns) => new(
        "Iron Flame", "Rebecca Yarros", isbns,
        Authors: [new BookAuthor("Rebecca Yarros", "author")],
        Series: [new BookSeries("The Empyrean", "2")],
        Language: "en", PublicationYear: 2023, Publisher: "Example Press",
        AlternateTitles: ["Iron Flame (Collector's Edition)", "Flamme de fer", "Iron Flame Film Tie In"]);

    [TestMethod]
    public void VariantsAreOrderedPreciseFirstAndChangeOneDimension()
    {
        var plan = SearchVariantPlanner.Plan(IronFlame("9780000000011", "9780000000028"), RequestMediaType.Ebook);

        CollectionAssert.AreEqual(
            new[]
            {
                (SearchVariantKind.Base, ""),
                (SearchVariantKind.AlternateTitle, "IRON FLAME FILM TIE IN"),
                (SearchVariantKind.SeriesPosition, "THE EMPYREAN#2"),
                (SearchVariantKind.AuthorVariant, "YARROS, REBECCA"),
                (SearchVariantKind.AuthorVariant, "R. YARROS"),
            },
            plan.Select(variant => (variant.Kind, variant.Key)).ToArray());
    }

    [TestMethod]
    public void TheBaseVariantCarriesTheRequestAndEveryEditionIsbn()
    {
        var baseVariant = SearchVariantPlanner.Plan(IronFlame("9780000000011", "9780000000028"), RequestMediaType.Ebook)[0];

        Assert.AreEqual("Iron Flame", baseVariant.Work.Title);
        Assert.AreEqual("Rebecca Yarros", baseVariant.Work.Authors.Single().Name);
        Assert.AreEqual("The Empyrean", baseVariant.Work.Series.Single().Name);
        AssertValues(baseVariant.Edition.Identifiers.Select(identifier => identifier.Value), "9780000000011", "9780000000028");
        Assert.AreEqual("en", baseVariant.Edition.Language);
    }

    [TestMethod]
    public void EachVariantChangesExactlyOneDimension()
    {
        var plan = SearchVariantPlanner.Plan(IronFlame("9780000000011", "9780000000028"), RequestMediaType.Ebook);
        var baseVariant = plan[0];

        var alternate = plan.Single(variant => variant.Kind == SearchVariantKind.AlternateTitle);
        Assert.AreEqual("Iron Flame Film Tie In", alternate.Work.Title);
        Assert.AreEqual(baseVariant.Work.Authors[0], alternate.Work.Authors[0]);
        Assert.AreEqual(baseVariant.Edition, alternate.Edition);

        var series = plan.Single(variant => variant.Kind == SearchVariantKind.SeriesPosition);
        Assert.AreEqual("The Empyrean 2", series.Work.Title);
        Assert.AreEqual(baseVariant.Edition, series.Edition);

        Assert.IsTrue(plan.Where(variant => variant.Kind == SearchVariantKind.AuthorVariant)
            .All(variant => variant.Work.Title == baseVariant.Work.Title && variant.Work.Authors.Count == 1));
    }

    [TestMethod]
    public void ACollectorsEditionTitleThatReducesToTheBaseTitleIsNotAVariant()
    {
        var plan = SearchVariantPlanner.Plan(IronFlame("9780000000011"), RequestMediaType.Ebook);

        Assert.IsFalse(plan.Any(variant => variant.Key.Contains("COLLECTOR", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void NoAuthorOnlyVariantIsEverPlanned()
    {
        // Protocol v2 requires work.title, so every variant keeps a title.
        var plan = SearchVariantPlanner.Plan(IronFlame("9780000000011", "9780000000028"), RequestMediaType.Ebook);

        Assert.IsTrue(plan.All(variant => variant.Work.Title.Length > 0));
    }

    [TestMethod]
    public void ManyIsbnsAreSentOnceInOneSearchAndPlanNoSearchOfTheirOwn()
    {
        var plan = SearchVariantPlanner.Plan(
            IronFlame("9780000000011", "9780000000046", "9780000000028", "9780000000046"), RequestMediaType.Audiobook);

        Assert.IsFalse(plan.Any(variant => variant.Kind == SearchVariantKind.Isbn));
        AssertValues(plan[0].Edition.Identifiers.Select(identifier => identifier.Value),
            "9780000000011", "9780000000046", "9780000000028");
    }

    [TestMethod]
    public void ATitleWithoutTheBooksNameIsSearchedOnlyWhenItIsInTheSameLanguage()
    {
        var identity = new BookIdentity("Iron Flame", "Rebecca Yarros", [],
            AlternateTitles: ["Flamme de fer", "The Second Empyrean Story"],
            SameLanguageTitles: ["The Second Empyrean Story"]);

        var plan = SearchVariantPlanner.Plan(identity, RequestMediaType.Ebook);

        AssertValues(plan.Where(variant => variant.Kind == SearchVariantKind.AlternateTitle).Select(variant => variant.Work.Title),
            "The Second Empyrean Story");
    }

    [TestMethod]
    public void PlanningIsDeterministic()
    {
        var first = SearchVariantPlanner.Plan(IronFlame("9780000000011", "9780000000028"), RequestMediaType.Ebook);
        var second = SearchVariantPlanner.Plan(IronFlame("9780000000011", "9780000000028"), RequestMediaType.Ebook);

        CollectionAssert.AreEqual(
            first.Select(variant => (variant.Kind, variant.Key)).ToArray(),
            second.Select(variant => (variant.Kind, variant.Key)).ToArray());
    }

    [TestMethod]
    public void AnIdentityWithNothingToVaryPlansOnlyTheBaseSearch()
    {
        var plan = SearchVariantPlanner.Plan(new BookIdentity("Moby Dick", "Melville", []), RequestMediaType.Ebook);

        Assert.HasCount(1, plan);
        Assert.AreEqual(SearchVariantKind.Base, plan[0].Kind);
    }

    [TestMethod]
    public void AQualifiedCatalogAuthorYieldsTheSameFormsAsThePlainName()
    {
        var plan = SearchVariantPlanner.Plan(
            new BookIdentity("The Terminal List", "Carr, Jack (Joint pseudonym)", []), RequestMediaType.Ebook);

        AssertValues(plan.Where(variant => variant.Kind == SearchVariantKind.AuthorVariant).Select(variant => variant.Key).ToArray(), "CARR, JACK", "J. CARR");
    }

    [TestMethod]
    public void AVeryLongKeyIsBounded()
    {
        var identity = new BookIdentity("Title", "A B", [], AlternateTitles: ["Title " + new string('x', 1000)]);

        var key = SearchVariantPlanner.Plan(identity, RequestMediaType.Ebook)
            .Single(variant => variant.Kind == SearchVariantKind.AlternateTitle).Key;

        Assert.AreEqual(SearchVariantPlanner.MaxKeyLength, key.Length);
    }
}
