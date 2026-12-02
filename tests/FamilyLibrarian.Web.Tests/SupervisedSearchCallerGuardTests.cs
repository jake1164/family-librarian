namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// Defense in depth for docs/04 §6: only a supervised search, and an administrator's own request for a copy found by
/// one, may ask a source for the copies it keeps for supervised use. Browsing, badges, rechecks, upgrade scans, model
/// suggestions, chat and every other path must not. A new caller of the flag has to fail this test and be reviewed.
/// </summary>
[TestClass]
public sealed class SupervisedSearchCallerGuardTests
{
    private static readonly string[] SupervisedSearchOnly = ["SupervisedSearchService.cs"];
    private static readonly string[] AdministratorRequestPath =
        ["AdminRequestEndpoints.cs", "DirectAcquisitionSecurityService.cs", "DirectAcquisitionService.cs", "MediaAssetsApiClient.cs"];
    private static readonly string[] CheckerOnly = ["ExternalCandidateAvailabilityChecker.cs"];

    [TestMethod]
    public void OnlyTheSupervisedSearchAndAnAdministratorsRequestCanAskForSupervisedCopies()
    {
        var source = Path.Combine(FindRepositoryRoot(), "src");
        var files = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                !path.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToArray();

        string[] Mentioning(string text) => [.. files
            .Where(path => File.ReadAllText(path).Contains(text, StringComparison.Ordinal))
            .Select(path => Path.GetFileName(path))
            .OrderBy(name => name, StringComparer.Ordinal)];

        // The one place that sets the flag on a search made for no administrator's request.
        CollectionAssert.AreEqual(SupervisedSearchOnly, Mentioning("fallback: true"));
        // The one path from an administrator's request to the source: the administrator-only endpoint and the page's client
        // that sends it, then the services the endpoint passes it through.
        CollectionAssert.AreEqual(AdministratorRequestPath, Mentioning("supervisedSearch"));
        // And the flag is only ever put on the wire by the checker, for a source that declares it.
        CollectionAssert.AreEqual(CheckerOnly, Mentioning("Fallback: fallback"));
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FamilyLibrarian.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }
}
