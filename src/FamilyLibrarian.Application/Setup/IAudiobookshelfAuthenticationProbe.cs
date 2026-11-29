namespace FamilyLibrarian.Application.Setup;

/// <summary>Reads only public login capabilities; never signs in or provisions an account.</summary>
public interface IAudiobookshelfAuthenticationProbe
{
    Task<AudiobookshelfAuthentication?> GetAsync(string baseUrl, CancellationToken cancellationToken);
}

public sealed record AudiobookshelfAuthentication(bool LocalEnabled, bool OpenIdEnabled, string OpenIdButtonText);

/// <summary>Member-safe connection help. Availability is not proof of an Audiobookshelf account.</summary>
public sealed record AudiobookGuidance(string ServerUrl, bool LocalEnabled, bool OpenIdEnabled, string OpenIdButtonText);
