namespace FamilyLibrarian.Contracts.Health;

/// <summary>The answer to a settings page's health check of what is saved. Never carries a credential.</summary>
public sealed record HealthCheckResponse(bool Succeeded, string Message);
