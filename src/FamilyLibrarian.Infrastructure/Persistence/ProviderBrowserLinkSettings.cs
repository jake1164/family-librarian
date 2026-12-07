namespace FamilyLibrarian.Infrastructure.Persistence;

public sealed class ProviderBrowserNetworkSettings
{
    public const int SingletonId = 1;
    public int Id { get; init; } = SingletonId;
    public string Networks { get; set; } = string.Empty;
}

public sealed class ProviderBrowserLinkSettings
{
    public Guid RegistrationId { get; init; }
    public bool Restricted { get; set; }
    public string? InspectionBase { get; set; }
}
