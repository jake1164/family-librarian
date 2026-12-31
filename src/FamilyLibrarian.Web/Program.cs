using System.Security.Claims;
using System.Threading.RateLimiting;
using FamilyLibrarian.Application.Accounts;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Infrastructure;
using FamilyLibrarian.Infrastructure.Identity;
using FamilyLibrarian.Infrastructure.Integrations;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Infrastructure.Security;
using FamilyLibrarian.Web.Acquisition;
using FamilyLibrarian.Web.Catalog;
using FamilyLibrarian.Web.Communications;
using FamilyLibrarian.Web;
using FamilyLibrarian.Web.Endpoints;
using FamilyLibrarian.Web.Gutenberg;
using FamilyLibrarian.Web.Providers;
using FamilyLibrarian.Web.Publishing;
using FamilyLibrarian.Web.Readiness;
using FamilyLibrarian.Web.Realtime;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddProviderInteractionAlertOptions(builder.Configuration, builder.Environment.IsDevelopment());
builder.Services.AddSignalR();
builder.Services.AddSingleton<LiveConnections>();
builder.Services.AddSingleton<LiveUpdatesPublisher>();
builder.Services.AddSingleton<ActiveAcquisitionTracker>();
builder.Services.AddSingleton<SourceSearchTracker>();
builder.Services.AddHostedService<SourceActivityUpdatesHostedService>();
builder.Services.AddSingleton<RemoteViewSessionRegistry>();
builder.Services.ConfigureDbContext<AppDbContext>((services, options) =>
{
    var buffer = new LiveUpdateBuffer();
    var publisher = services.GetRequiredService<LiveUpdatesPublisher>();
    options.AddInterceptors(new LiveUpdatesSaveInterceptor(buffer, publisher),
        new LiveUpdatesTransactionInterceptor(buffer, publisher));
});
builder.Services.AddScoped<SystemReadinessService>();
builder.Services.AddScoped<ProviderBrowserTrust>();
builder.Services.AddSingleton<ServerGateways>();
builder.Services.AddScoped<ProviderBrowserLinks>();
builder.Services.AddSingleton<AvailabilityRunCoordinator>();
builder.Services.AddHostedService<AvailabilityRunHostedService>();
builder.Services.AddSingleton<CatalogSearchRunCoordinator>();
builder.Services.AddSingleton<GutenbergCatalogRefreshCoordinator>();
// The browse context store, discovery journeys, admission limiter and CatalogDiscoveryService are the transport-neutral core and
// are registered with the Infrastructure services, so the web routes and the shared answer service use the same instances.
builder.Services.AddScoped<CatalogBrowseNavigation>();
builder.Services.AddHostedService<CatalogSearchRunHostedService>();
builder.Services.AddSingleton<SecurityEvaluationScheduler>();
builder.Services.AddHostedService<SecurityEvaluationHostedService>();
builder.Services.AddHostedService<FamilyLibrarian.Web.Acquisition.CandidateSemanticShadowHostedService>();
builder.Services.AddHostedService<FamilyLibrarian.Web.Acquisition.ArtifactSemanticShadowHostedService>();
builder.Services.AddSingleton<AutomaticFulfillmentSignal>();
builder.Services.AddSingleton<IAutomaticFulfillmentSignal>(
    services => services.GetRequiredService<AutomaticFulfillmentSignal>());

// Retention, clean-up and upgrade settings are read by services as well as by the background workers, so they are always registered.
// Defaults are the owner-agreed retention periods; any configured value is clamped to fixed ceilings (see StorageRetentionOptions).
builder.Services.AddSingleton((builder.Configuration.GetSection("Storage:Retention").Get<FamilyLibrarian.Application.Storage.StorageRetentionOptions>()
    ?? new FamilyLibrarian.Application.Storage.StorageRetentionOptions()).Clamped());
builder.Services.AddSingleton((builder.Configuration.GetSection("Storage:DatabaseRetention").Get<FamilyLibrarian.Application.Storage.DatabaseRetentionOptions>()
    ?? new FamilyLibrarian.Application.Storage.DatabaseRetentionOptions()).Clamped());
builder.Services.AddSingleton((builder.Configuration.GetSection("Upgrades").Get<FamilyLibrarian.Application.Upgrades.LibraryUpgradeOptions>()
    ?? new FamilyLibrarian.Application.Upgrades.LibraryUpgradeOptions()).Clamped());

if (!builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddHostedService<CwaVerificationHostedService>();
    builder.Services.AddHostedService<DeliveryRetryHostedService>();
    builder.Services.AddHostedService<AudiobookshelfVerificationHostedService>();
    builder.Services.AddHostedService<PublishingDestinationHealthHostedService>();
    builder.Services.AddHostedService<ExternalProviderHealthHostedService>();
    builder.Services.AddHostedService<LibriVoxDownloadWorkspaceCleanupHostedService>();
    builder.Services.AddHostedService<OrphanedWorkRetirementHostedService>();
    builder.Services.AddHostedService<AutomaticRequestFulfillmentHostedService>();
    builder.Services.AddHostedService<RestrictedSearchHostedService>();
    builder.Services.AddHostedService<StorageMaintenanceHostedService>();
    builder.Services.AddHostedService<DatabaseRetentionHostedService>();
    builder.Services.AddHostedService<LibraryUpgradeHostedService>();
    builder.Services.AddHostedService<LibraryUpgradeFinalizeHostedService>();
    builder.Services.AddHostedService<AcquisitionJobPollingHostedService>();
    builder.Services.AddHostedService<GutenbergCatalogHostedService>();
    builder.Services.AddHostedService<OutboundCommunicationDispatcherHostedService>();
    builder.Services.AddHostedService<MatrixInboundSyncHostedService>();
    builder.Services.AddHostedService<ProviderInteractionAlertHostedService>();
}
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("postgresql")
    .AddCheck<SecurityScannerHealthCheck>("malware-scanner");

// The forwarded-headers middleware only trusts a caller-supplied X-Forwarded-For
// from an address in KnownProxies/KnownNetworks; both default to loopback only.
// A self-hosted deployment's reverse proxy is rarely loopback, so it must be
// named explicitly — there is deliberately no insecure "trust everything"
// fallback here (that used to be ASPNETCORE_FORWARDEDHEADERS_ENABLED=true in
// the image, which clears both lists and lets any caller spoof its own address
// into RemoteIpAddress). Unconfigured, only the built-in loopback default
// applies — a reverse proxy on another host or container needs this set.
var forwardedHeadersOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};

foreach (var cidr in builder.Configuration.GetSection("ReverseProxy:TrustedNetworks").Get<string[]>() ?? [])
{
    try
    {
        // Fully qualified: Microsoft.AspNetCore.HttpOverrides also declares an
        // IPNetwork (the now-obsolete type KnownNetworks used), so the bare
        // name is ambiguous with that using directive in scope.
        forwardedHeadersOptions.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
    }
    catch (Exception exception) when (exception is FormatException or ArgumentOutOfRangeException)
    {
        throw new InvalidOperationException(
            $"ReverseProxy:TrustedNetworks entry '{cidr}' is not a valid CIDR network.", exception);
    }
}

// Invitation redemption is necessarily anonymous, which makes it the one write
// endpoint an unauthenticated caller can reach. The token is 256 bits, so this
// is not what stops a guess succeeding — it stops a client burning host
// resources trying, and it bounds the damage if a token ever leaks into a log.
var redemptionAttemptsPerMinute = builder.Configuration
    .GetSection(InvitationPolicy.SectionName)
    .GetValue("RedemptionAttemptsPerMinute", InvitationPolicy.DefaultRedemptionAttemptsPerMinute);

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(InvitationEndpoints.RateLimitPolicy, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            // Partitioned by caller so one busy address cannot lock everyone
            // else out of redeeming their invitation. Note that a household
            // behind one NAT address shares a bucket, which is why the ceiling
            // is configurable rather than fixed.
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = redemptionAttemptsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // A second, unpartitioned ceiling well above any single caller's own
    // limit. The per-caller policy above is only as strong as its partition
    // key; this one holds regardless of what RemoteIpAddress turns out to be,
    // so it does not depend on the ReverseProxy configuration above being
    // correct for every deployment topology.
    options.AddFixedWindowLimiter(InvitationEndpoints.GlobalRateLimitPolicy, limiterOptions =>
    {
        limiterOptions.PermitLimit = Math.Max(redemptionAttemptsPerMinute * 20, 100);
        limiterOptions.Window = TimeSpan.FromMinutes(1);
        limiterOptions.QueueLimit = 0;
    });

    // HUMAN-ACQ-1's magic-link claim: the same reasoning as invitation
    // redemption above -- the token is 256 bits, so this bounds resource use
    // and log/DB churn from a guessing attempt, not the guess's own odds.
    options.AddPolicy(InteractionLinkEndpoints.RateLimitPolicy, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = redemptionAttemptsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    // Web chat (alpha.6 M3-3): a per-member ceiling in front of the engine's own limiter, so a script cannot make the
    // host do per-message work faster than a person can type. Partitioned by the signed-in member, never by anything
    // the client sends.
    options.AddPolicy(ConversationEndpoints.RateLimitPolicy, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    // Each cover photo is a model call and a catalog search, so a member gets far fewer of them than chat messages.
    options.AddPolicy(CoverPhotoEndpoints.RateLimitPolicy, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = CoverPhotoEndpoints.PhotosPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    options.AddFixedWindowLimiter(InteractionLinkEndpoints.GlobalRateLimitPolicy, limiterOptions =>
    {
        limiterOptions.PermitLimit = Math.Max(redemptionAttemptsPerMinute * 20, 100);
        limiterOptions.Window = TimeSpan.FromMinutes(1);
        limiterOptions.QueueLimit = 0;
    });
});

// The WebAssembly client cannot read an HttpOnly cookie, so the request token
// travels in a header it sets explicitly. The cookie half stays HttpOnly.
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = AntiforgeryTokenEndpoint.HeaderName;
    options.Cookie.Name = AntiforgeryTokenEndpoint.CookieName;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    // Secure on HTTPS, absent on plain-HTTP local development, so the same
    // configuration works behind a TLS-terminating proxy and on localhost.
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});

// Backs app.UseExceptionHandler() below — writes an RFC 7807 ProblemDetails
// body for any response that reaches the client with an error status and no
// body content yet, unhandled exceptions included.
builder.Services.AddProblemDetails();

builder.Services.AddHsts(options => options.MaxAge = TimeSpan.FromHours(1));

// Brokered remote-view sessions (HUMAN-ACQ-1 Phase 3) are the only WebSocket
// upgrades this host accepts. They are long-lived by nature (one per active
// human-verification session), so bound how many can pile up rather than
// leaving Kestrel's own default (unlimited) in place.
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxConcurrentUpgradedConnections = 50);

var app = builder.Build();

if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await app.Services.MigrateDatabaseAsync();
    return;
}

// Refuses to serve at all rather than silently accept every uploaded or
// acquired file as validly formatted — see F1 in the architecture review.
// Not required for --migrate above: a schema-only run never touches the
// security pipeline.
app.Services.EnsureAssetValidatorsAreConfigured();

// F4: a soft warning, not a startup guard — see WarnIfKeyRingIsUnprotected's
// own remarks for why an unconfigured certificate does not fail closed here.
app.Services.WarnIfKeyRingIsUnprotected();

// HUMAN-ACQ-1: a fresh install has no Interaction:PublicOrigin yet, so this is a
// warning, not a startup guard — see AddProviderInteractionAlertOptions above for
// the checks that DO fail closed when the setting is present but wrong.
app.Services.WarnIfInteractionAlertsAreDisabled();

if (app.Configuration.GetValue<bool>("Authentication:EnableLocal"))
{
    await app.Services.InitializeIdentityAsync(app.Configuration);
}

// Loads whatever OIDC settings are already saved (or the disabled default on
// a fresh install) into the in-memory cache the "oidc" scheme reads from —
// see OidcOptionsConfigurator's remarks for why this can't be read from
// configuration at Build() time the way the connection string is.
await app.Services.InitializeOidcRuntimeCacheAsync();

// First: everything below — HTTPS redirection, the auth cookie's Secure flag,
// the rate limiter's per-caller partition key — depends on seeing the
// original client address and scheme, not the reverse proxy's.
app.CaptureProviderBrowserAddress(forwardedHeadersOptions);
app.UseForwardedHeaders(forwardedHeadersOptions);

// The parameterless overload writes a ProblemDetails response through
// AddProblemDetails() directly; it does not re-execute the pipeline at a
// route. The previous app.UseExceptionHandler("/error") did exactly that
// against a path nothing ever mapped, so every unhandled exception fell
// through to MapFallbackToFile("index.html") and the client tried to parse
// the SPA's HTML shell as JSON — see F8 in the architecture review.
app.UseExceptionHandler();

app.UseHttpsRedirection();

if (!app.Environment.IsDevelopment())
{
    // A short MaxAge deliberately: HSTS is a one-way commitment per
    // Microsoft's own guidance — once a browser receives it, that browser
    // refuses plain HTTP to this host until the MaxAge expires, even for a
    // LAN deployment that later needs to drop TLS. Raise it only once this
    // deployment is confirmed to always be HTTPS-reachable.
    app.UseHsts();
}

app.UseSecurityHeaders();
app.UseBlazorFrameworkFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.UseRateLimiter();

// Brokered remote-view sessions (HUMAN-ACQ-1 Phase 3) upgrade to a raw
// WebSocket. Fail closed on Origin the same way ReverseProxy:TrustedNetworks
// above fails closed on address: an empty/unset list means every upgrade is
// rejected, never "any origin" (Kestrel's own default) -- a self-hosted
// deployment must set this to its own real, browser-facing origin(s).
var webSocketOptions = new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(30)
};
foreach (var origin in app.Configuration.GetSection("RemoteView:AllowedOrigins").Get<string[]>() ?? [])
{
    webSocketOptions.AllowedOrigins.Add(origin);
}

app.UseWebSockets(webSocketOptions);

app.MapGet("/health/live", () => Results.Ok(new { status = "live" }))
    .AllowAnonymous();
app.MapHealthChecks("/health/ready");

// One call per feature area. Each Map* method owns its own route group, its
// authorization and anti-forgery requirements, and its handlers — so the
// authorization posture of an area is readable in one place instead of being
// split between a route table here and handlers hundreds of lines away.
app.MapAuthenticationEndpoints();
app.MapCurrentUserEndpoints();
app.MapCatalogEndpoints();
app.MapCatalogBrowseEndpoints();
app.MapCatalogDiscoveryEndpoints();
app.MapCatalogAdminEndpoints();
app.MapRequestEndpoints();
app.MapAdminRequestEndpoints();
app.MapSupervisedSearchEndpoints();
app.MapProviderApprovalEndpoints();
app.MapProviderAccountEndpoints();
app.MapAdminTasksEndpoints();
app.MapGutenbergCatalogEndpoints();
app.MapNotificationEndpoints();
app.MapSmtpSettingsEndpoints();
app.MapMatrixSettingsEndpoints();
app.MapMatrixIdentityLinkEndpoints();
app.MapConversationEndpoints();
app.MapCoverPhotoEndpoints();
app.MapChatSettingsEndpoints();
app.MapModelTestEndpoints();
app.MapModelGatewayEndpoints();
app.MapStorageEndpoints();
app.MapUpgradeEndpoints();
app.MapFeedbackEndpoints();
app.MapFollowingEndpoints();
app.MapDeliveryTargetEndpoints();
app.MapAudiobookNarrationPreferenceEndpoints();
app.MapDefaultRequestFormatEndpoints();
app.MapQuietHoursEndpoints();
app.MapSetupEndpoints();
app.MapSecurityQueueEndpoints();
app.MapLiveUpdatesEndpoints();
app.MapInvitationEndpoints();
app.MapAccountEndpoints();
app.MapAcquisitionLimitEndpoints();
app.MapAcquisitionPreferenceEndpoints();
app.MapMetadataIntegrationEndpoints();
app.MapCwaSettingsEndpoints();
app.MapAudiobookshelfSettingsEndpoints();
app.MapPublishingQueueEndpoints();
app.MapPolicyEndpoints();
app.MapSystemReadinessEndpoints();
app.MapOidcSettingsEndpoints();
app.MapExternalProviderEndpoints();
app.MapProviderBrowserLinkEndpoints();
app.MapSettingsBackupEndpoints();
app.MapInteractionLinkEndpoints();

app.MapFallbackToFile("index.html");

await app.RunAsync();
