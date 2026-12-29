using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Contracts.Providers;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Web.Endpoints;

internal static class ProviderBrowserLinkEndpoints
{
    private const string SettingsPath = "/api/v1/admin/external-providers/browser-links";
    private const string OpeningPath = "/api/v1/admin/requests/{requestId:guid}/source-record";

    internal static void MapProviderBrowserLinkEndpoints(this IEndpointRouteBuilder app)
    {
        var settings = app.MapGroup(SettingsPath).RequireAuthorization("Admin")
            .AddEndpointFilter<AntiforgeryEndpointFilter>();
        settings.MapGet("", GetSettingsAsync);
        settings.MapPut("/networks", SaveNetworksAsync);
        settings.MapPut("/home-connection", SaveHomeConnectionAsync);
        settings.MapPut("/{registrationId:guid}", SaveRuleAsync);
        app.MapGet(OpeningPath, OpenAsync).RequireAuthorization("Admin");
    }

    internal static string ReviewPath(Guid requestId, Guid candidateId) =>
        $"api/v1/admin/requests/{requestId:D}/source-record?candidateId={candidateId:D}";

    internal static string SupervisedPath(Guid requestId, Guid formatId, Guid registrationId, string reference) =>
        $"api/v1/admin/requests/{requestId:D}/source-record?formatId={formatId:D}&registrationId={registrationId:D}&reference={Uri.EscapeDataString(reference)}";

    private static async Task<IResult> GetSettingsAsync(
        AppDbContext database, ProviderBrowserTrust trust, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var saved = await database.ProviderBrowserNetworks.AsNoTracking().SingleAsync(ct);
        var rules = await database.ProviderBrowserLinks.OrderBy(row => row.RegistrationId)
            .Select(row => new ProviderBrowserLinkRule(row.RegistrationId, row.Restricted, row.InspectionBase)).ToArrayAsync(ct);
        var browser = await trust.EvaluateAsync(context, ct);
        var homes = await trust.HomeConnectionsAsync(ct);
        return Results.Ok(new ProviderBrowserLinkRulesResponse(
            saved.Networks, rules, saved.TrustHomeConnection,
            new(browser.Trusted, browser.Address?.ToString(), browser.Reason.ToString()),
            [.. homes.Select(home => new ProviderHomeAddressResponse(home.Source, home.Address.ToString()))]));
    }

    private static async Task<IResult> SaveHomeConnectionAsync(
        ProviderHomeConnectionRequest request, AppDbContext database, IAuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var row = await database.ProviderBrowserNetworks.SingleAsync(ct);
        row.TrustHomeConnection = request.Trusted;
        await audit.WriteAsync(AuditActions.ProviderBrowserHomeConnectionChanged, AuditSubjectTypes.ExternalProvider,
            "browser-home-connection", new { request.Trusted }, ct);
        await database.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SaveNetworksAsync(
        ProviderBrowserNetworksRequest request, AppDbContext database, IAuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!ProviderBrowserNetwork.TryParseNetworks(request.Networks, out var networks))
            return Invalid("Enter up to 32 IPv4 or IPv6 CIDRs, one per line. Use the network address for each prefix.");
        var row = await database.ProviderBrowserNetworks.SingleAsync(ct);
        row.Networks = string.Join('\n', networks.Select(network => network.ToString()));
        await audit.WriteAsync(AuditActions.ProviderBrowserNetworksChanged, AuditSubjectTypes.ExternalProvider,
            "browser-networks", new { Count = networks.Length }, ct);
        await database.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SaveRuleAsync(
        Guid registrationId, ProviderBrowserLinkRule request, AppDbContext database, IAuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (request.RegistrationId != registrationId ||
            !ProviderBrowserLinks.TryNormalizeInspectionBase(request.InspectionBase, out var approved))
        {
            return Invalid("Use an exact HTTP or HTTPS origin and informational path prefix ending in /.");
        }

        if (!await database.ExternalProviders.AnyAsync(provider => provider.Id == registrationId && provider.ArchivedAtUtc == null, ct))
            return Results.NotFound();

        var row = await database.ProviderBrowserLinks.FindAsync([registrationId], ct);
        if (row is null)
        {
            row = new ProviderBrowserLinkSettings { RegistrationId = registrationId };
            database.ProviderBrowserLinks.Add(row);
        }

        row.Restricted = request.Restricted;
        row.InspectionBase = approved;
        await audit.WriteAsync(AuditActions.ProviderBrowserLinkRuleChanged, AuditSubjectTypes.ExternalProvider,
            registrationId.ToString(), new { request.Restricted, HasInspectionBase = approved is not null }, ct);
        await database.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> OpenAsync(
        Guid requestId, Guid? candidateId, Guid? formatId, Guid? registrationId, string? reference,
        BookRequestService requests, SupervisedSearchService supervised, ProviderBrowserLinks links,
        HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        await links.LoadAsync(ct);
        Uri? destination = null;
        if (candidateId is { } reviewId && formatId is null && registrationId is null && reference is null)
        {
            var request = await requests.GetForAdminAsync(requestId, ct);
            var candidate = request?.ReviewCandidates?.SingleOrDefault(row => row.CandidateId == reviewId);
            if (candidate is not null)
                destination = links.Resolve(candidate.ProviderId, null, candidate.ProviderResultId, candidate.InspectionUri, candidate.CreatedAtUtc);
        }
        else if (candidateId is null && formatId is { } format && registrationId is { } registration &&
                 reference is { Length: > 0 and <= 256 })
        {
            var overview = await supervised.GetOverviewAsync(requestId, ct);
            var source = overview?.Formats.SingleOrDefault(row => row.RequestFormatId == format)?.Sources
                .SingleOrDefault(row => row.RegistrationId == registration);
            var candidates = source?.Candidates.Where(row => row.ProviderResultId == reference).Take(2).ToArray();
            if (candidates is { Length: 1 })
                destination = links.Resolve(source!.ProviderId, registration, reference, candidates[0].InspectionUri);
        }

        if (destination is null)
            return Results.Problem(detail: ProviderBrowserLinks.Unavailable, statusCode: StatusCodes.Status404NotFound);

        context.Response.Headers.Location = destination.AbsoluteUri;
        return Results.StatusCode(StatusCodes.Status302Found);
    }

    private static IResult Invalid(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["browserLinks"] = [message] });
}
