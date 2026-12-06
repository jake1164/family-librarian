using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Contracts.Publishing;
using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Web.Endpoints;

/// <summary>
/// CWA (Calibre-Web Automated) is the ebook publishing destination. It is not a
/// metadata provider, so it gets its own settings routes rather than stretching
/// the provider-registry shape.
/// </summary>
internal static class CwaSettingsEndpoints
{
    public static void MapCwaSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        var cwaSettings = app.MapGroup("/api/v1/admin/publishing/cwa")
            .RequireAuthorization("Admin")
            .AddEndpointFilter<AntiforgeryEndpointFilter>();

        cwaSettings.MapGet("/", GetCwaSettingsAsync);
        cwaSettings.MapPut("/", SetCwaSettingsAsync);
        cwaSettings.MapPut("/enabled", SetCwaEnabledAsync);
        cwaSettings.MapPut("/sftp-key", SetCwaSftpPrivateKeyAsync);
        cwaSettings.MapDelete("/sftp-key", ClearCwaSftpPrivateKeyAsync);
        cwaSettings.MapPut("/sftp-passphrase", SetCwaSftpPassphraseAsync);
        cwaSettings.MapDelete("/sftp-passphrase", ClearCwaSftpPassphraseAsync);
        cwaSettings.MapPut("/sftp-password", SetCwaSftpPasswordAsync);
        cwaSettings.MapDelete("/sftp-password", ClearCwaSftpPasswordAsync);
        cwaSettings.MapPut("/sftp-host-key", TrustCwaSftpHostKeyAsync);
        cwaSettings.MapPut("/opds-password", SetCwaOpdsPasswordAsync);
        cwaSettings.MapDelete("/opds-password", ClearCwaOpdsPasswordAsync);
        cwaSettings.MapPut("/ereader-service-account-password", SetCwaEreaderServiceAccountPasswordAsync);
        cwaSettings.MapDelete("/ereader-service-account-password", ClearCwaEreaderServiceAccountPasswordAsync);
        cwaSettings.MapPost("/test", TestAllCwaConnectionsAsync);
        cwaSettings.MapPost("/test-ingest", TestCwaIngestConnectionAsync);
        // The only route that writes to the ingest folder. Saving, enabling, the periodic health check and opening the
        // page use the read-only checks above; this runs only when an administrator asks for it.
        cwaSettings.MapPost("/test-ingest-write", TestCwaIngestWriteAsync);
        cwaSettings.MapPost("/test-opds", TestCwaOpdsConnectionAsync);
        cwaSettings.MapPut("/connection", SetConnectionAsync);
        cwaSettings.MapPut("/ingest", SetIngestAsync);
        cwaSettings.MapPut("/opds", SetOpdsAsync);
        cwaSettings.MapPut("/kindle", SetKindleAsync);
        cwaSettings.MapPut("/kindle/enabled", SetKindleEnabledAsync);
        cwaSettings.MapPost("/check-ingest", CheckIngestAsync);
        cwaSettings.MapPost("/check-opds", CheckOpdsAsync);
        cwaSettings.MapPost("/check-kindle", CheckKindleAsync);
    }

    private static async Task<IResult> SetConnectionAsync(SetCwaConnectionRequest request,
        CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.SetConnectionSettingsAsync(request.BaseUrl, request.PublicUrl, cancellationToken));

    private static async Task<IResult> SetIngestAsync(SetCwaIngestRequest request,
        CwaSettingsService service, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<CwaTransportMode>(request.TransportMode, true, out var mode) || !Enum.IsDefined(mode) ||
            !Enum.TryParse<CwaSftpAuthenticationMode>(request.SftpAuthenticationMode, true, out var authentication) || !Enum.IsDefined(authentication))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["cwa"] = ["The transport or SFTP authentication mode is not valid."] });
        }
        return ToCwaResult(await service.SetIngestSettingsAsync(new(mode, request.LocalIngestPath, request.SftpHost,
            request.SftpPort, request.SftpUsername, request.SftpIngestPath, authentication, request.SftpPrivateKey,
            request.SftpPassphrase, request.SftpPassword, request.TrustedSftpHostKeyFingerprint), cancellationToken));
    }

    private static async Task<IResult> SetOpdsAsync(SetCwaOpdsRequest request,
        CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.SetOpdsSettingsAsync(request.Username, request.Password, cancellationToken));

    private static async Task<IResult> SetKindleAsync(SetCwaEreaderRequest request,
        CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.SetEreaderSettingsAsync(request.Username, request.Password, cancellationToken));

    private static async Task<IResult> SetKindleEnabledAsync(SetPublishingEnabledRequest request,
        CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.SetEreaderEnabledAsync(request.Enabled, cancellationToken));

    private static Task<IResult> CheckIngestAsync(CwaSettingsService service, CancellationToken cancellationToken) =>
        CheckCapabilityAsync(CwaCapability.Ingest, service, cancellationToken);

    private static Task<IResult> CheckOpdsAsync(CwaSettingsService service, CancellationToken cancellationToken) =>
        CheckCapabilityAsync(CwaCapability.Opds, service, cancellationToken);

    private static Task<IResult> CheckKindleAsync(CwaSettingsService service, CancellationToken cancellationToken) =>
        CheckCapabilityAsync(CwaCapability.Ereader, service, cancellationToken);

    private static async Task<IResult> CheckCapabilityAsync(CwaCapability capability,
        CwaSettingsService service, CancellationToken cancellationToken)
    {
        var result = await service.TestCapabilityAsync(capability, cancellationToken);
        return Results.Ok(new PublishingConnectionTestResponse(
            result.Outcome.Succeeded,
            result.Outcome.Message,
            Checks: ToChecks(CwaReadinessSummary.Build(result.Status, result.Outcome.Readiness))));
    }

    private static async Task<IResult> GetCwaSettingsAsync(
        CwaSettingsService service, CancellationToken cancellationToken) =>
        Results.Ok(ToCwaResponse(await service.GetStatusAsync(cancellationToken)));

    private static async Task<IResult> SetCwaSettingsAsync(
        SetCwaSettingsRequest request, CwaSettingsService service, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<CwaTransportMode>(request.TransportMode, ignoreCase: true, out var mode) ||
            !Enum.IsDefined(mode) ||
            !Enum.TryParse<CwaSftpAuthenticationMode>(
                request.SftpAuthenticationMode, ignoreCase: true, out var authenticationMode) ||
            !Enum.IsDefined(authenticationMode))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["cwa"] = ["The transport or SFTP authentication mode is not valid."]
            });
        }

        return ToCwaResult(await service.SetSettingsAsync(
            mode, request.LocalIngestPath, request.SftpHost, request.SftpPort, request.SftpUsername,
            request.SftpIngestPath, authenticationMode, request.OpdsBaseUrl, request.PublicUrl,
            request.OpdsUsername, request.EreaderServiceAccountUsername, cancellationToken));
    }

    private static async Task<IResult> SetCwaEnabledAsync(
        SetPublishingEnabledRequest request, CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.SetEnabledAsync(request.Enabled, cancellationToken));

    private static async Task<IResult> SetCwaSftpPrivateKeyAsync(
        SetPublishingSecretRequest request, CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.SetSftpPrivateKeyAsync(request.Value, cancellationToken));

    private static async Task<IResult> ClearCwaSftpPrivateKeyAsync(
        CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.ClearSftpPrivateKeyAsync(cancellationToken));

    private static async Task<IResult> SetCwaSftpPassphraseAsync(
        SetPublishingSecretRequest request, CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.SetSftpPassphraseAsync(request.Value, cancellationToken));

    private static async Task<IResult> ClearCwaSftpPassphraseAsync(
        CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.ClearSftpPassphraseAsync(cancellationToken));

    private static async Task<IResult> SetCwaSftpPasswordAsync(
        SetPublishingSecretRequest request, CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.SetSftpPasswordAsync(request.Value, cancellationToken));

    private static async Task<IResult> ClearCwaSftpPasswordAsync(
        CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.ClearSftpPasswordAsync(cancellationToken));

    private static async Task<IResult> TrustCwaSftpHostKeyAsync(
        TrustSftpHostKeyRequest request, CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.TrustSftpHostKeyAsync(request.Fingerprint, cancellationToken));

    private static async Task<IResult> SetCwaOpdsPasswordAsync(
        SetPublishingSecretRequest request, CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.SetOpdsPasswordAsync(request.Value, cancellationToken));

    private static async Task<IResult> ClearCwaOpdsPasswordAsync(
        CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.ClearOpdsPasswordAsync(cancellationToken));

    private static async Task<IResult> SetCwaEreaderServiceAccountPasswordAsync(
        SetPublishingSecretRequest request, CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.SetEreaderServiceAccountPasswordAsync(request.Value, cancellationToken));

    private static async Task<IResult> ClearCwaEreaderServiceAccountPasswordAsync(
        CwaSettingsService service, CancellationToken cancellationToken) =>
        ToCwaResult(await service.ClearEreaderServiceAccountPasswordAsync(cancellationToken));

    private static Task<IResult> TestAllCwaConnectionsAsync(
        CwaSettingsService service, CancellationToken cancellationToken) =>
        TestCwaConnectionAsync(CwaConnectionTestTarget.All, service, cancellationToken);

    private static async Task<IResult> TestCwaIngestConnectionAsync(
        TestCwaIngestRequest request,
        CwaSettingsService service,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<CwaTransportMode>(request.TransportMode, ignoreCase: true, out var mode) ||
            !Enum.IsDefined(mode) ||
            !Enum.TryParse<CwaSftpAuthenticationMode>(
                request.SftpAuthenticationMode, ignoreCase: true, out var authenticationMode) ||
            !Enum.IsDefined(authenticationMode))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["cwa"] = ["The transport or SFTP authentication mode is not valid."]
            });
        }

        var result = await service.TestIngestConnectionAsync(
            new CwaIngestTestConfiguration(
                mode,
                request.LocalIngestPath,
                request.SftpHost,
                request.SftpPort,
                request.SftpUsername,
                request.SftpIngestPath,
                authenticationMode,
                request.SftpPrivateKey,
                request.SftpPassphrase,
                request.SftpPassword,
                request.TrustedSftpHostKeyFingerprint),
            cancellationToken);

        return Results.Ok(new PublishingConnectionTestResponse(
            result.Succeeded,
            result.Message,
            result.RequiresSftpHostKeyTrust,
            result.SftpHostKeyFingerprint,
            ToChecks(CwaReadinessSummary.BuildForIngestTest(mode, result.Readiness))));
    }

    private static async Task<IResult> TestCwaIngestWriteAsync(
        CwaSettingsService service, CancellationToken cancellationToken)
    {
        var result = await service.TestIngestWriteAsync(cancellationToken);
        return Results.Ok(new PublishingConnectionTestResponse(
            result.Outcome.Succeeded,
            result.Outcome.Message,
            result.Outcome.RequiresSftpHostKeyTrust,
            result.Outcome.SftpHostKeyFingerprint,
            ToChecks(CwaReadinessSummary.Build(result.Status, result.Outcome.Readiness))));
    }

    private static async Task<IResult> TestCwaOpdsConnectionAsync(
        TestCwaOpdsRequest request,
        CwaSettingsService service,
        CancellationToken cancellationToken)
    {
        var result = await service.TestOpdsConnectionAsync(
            new CwaOpdsTestConfiguration(request.OpdsBaseUrl, request.OpdsUsername, request.OpdsPassword),
            cancellationToken);
        return Results.Ok(new PublishingConnectionTestResponse(result.Succeeded, result.Message));
    }

    private static async Task<IResult> TestCwaConnectionAsync(
        CwaConnectionTestTarget target,
        CwaSettingsService service,
        CancellationToken cancellationToken)
    {
        var result = await service.TestConnectionAsync(target, cancellationToken);
        return Results.Ok(new PublishingConnectionTestResponse(
            result.Outcome.Succeeded,
            result.Outcome.Message,
            result.Outcome.RequiresSftpHostKeyTrust,
            result.Outcome.SftpHostKeyFingerprint,
            ToChecks(CwaReadinessSummary.Build(result.Status, result.Outcome.Readiness))));
    }

    private static IResult ToCwaResult(CwaCommandResult result) => result.Outcome switch
    {
        PublishingCommandOutcome.Invalid => Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["cwa"] = [result.Error ?? "That change is not allowed."]
        }),
        _ => Results.Ok(ToCwaResponse(result.Status!))
    };

    private static CwaSettingsResponse ToCwaResponse(CwaStatus status) => new(
        status.IsEnabled,
        status.TransportMode.ToString(),
        status.LocalIngestPath,
        status.SftpHost,
        status.SftpPort,
        status.SftpUsername,
        status.SftpIngestPath,
        status.SftpAuthenticationMode.ToString(),
        status.HasSftpPrivateKey,
        status.SftpPrivateKeyHint,
        status.SftpPrivateKeySetAtUtc,
        status.HasSftpPassphrase,
        status.SftpPassphraseHint,
        status.SftpPassphraseSetAtUtc,
        status.HasSftpPassword,
        status.SftpPasswordHint,
        status.SftpPasswordSetAtUtc,
        status.SftpHostKeyFingerprint,
        status.SftpHostKeyTrustedAtUtc,
        status.OpdsBaseUrl,
        status.PublicUrl,
        status.OpdsUsername,
        status.HasOpdsPassword,
        status.OpdsPasswordHint,
        status.OpdsPasswordSetAtUtc,
        status.EreaderServiceAccountUsername,
        status.HasEreaderServiceAccountPassword,
        status.EreaderServiceAccountPasswordHint,
        status.EreaderServiceAccountPasswordSetAtUtc,
        status.LastTestedAtUtc,
        status.LastTestSucceeded,
        status.LastTestMessage,
        status.IsIngestConfigured,
        status.IsEreaderDeliveryConfigured,
        status.IsEreaderDeliveryEnabled,
        ToHealthResponse(status.IngestHealth),
        ToHealthResponse(status.OpdsHealth),
        ToHealthResponse(status.EreaderHealth),
        ToChecks(CwaReadinessSummary.Build(status)));

    private static PublishingReadinessCheckResponse[] ToChecks(IReadOnlyList<PublishingReadinessCheck> checks) =>
        [.. checks.Select(check => new PublishingReadinessCheckResponse(check.Capability, check.Result, check.Detail))];

    private static PublishingCapabilityHealthResponse? ToHealthResponse(CwaCapabilityHealth? health) => health is null
        ? null : new(health.TestedAtUtc, health.Succeeded, health.Message);
}
