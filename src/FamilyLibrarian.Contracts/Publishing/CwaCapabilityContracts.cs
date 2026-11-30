namespace FamilyLibrarian.Contracts.Publishing;

public sealed record PublishingCapabilityHealthResponse(DateTimeOffset? TestedAtUtc, bool? Succeeded, string? Message);

public sealed record SetCwaConnectionRequest(string? BaseUrl, string? PublicUrl);

public sealed record SetCwaIngestRequest(
    string TransportMode, string? LocalIngestPath, string? SftpHost, int? SftpPort,
    string? SftpUsername, string? SftpIngestPath, string SftpAuthenticationMode,
    string? SftpPrivateKey, string? SftpPassphrase, string? SftpPassword,
    string? TrustedSftpHostKeyFingerprint);

public sealed record SetCwaOpdsRequest(string? Username, string? Password);

public sealed record SetCwaEreaderRequest(string? Username, string? Password);
