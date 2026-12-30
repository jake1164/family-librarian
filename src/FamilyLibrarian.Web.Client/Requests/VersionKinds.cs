namespace FamilyLibrarian.Web.Client.Requests;

/// <summary>
/// The two kinds of version request the pages offer. Older requests may also carry other stored kinds; all of those
/// read as a specific version.
/// </summary>
public static class VersionKinds
{
    public const string WrongCopy = "Replacement";
    public const string SpecificVersion = "Edition";

    public static string Label(string? kind) => kind == WrongCopy ? "Wrong-copy report" : "Specific version";
}
