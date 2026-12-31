using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Accounts;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Catalog.Answers;
using FamilyLibrarian.Application.Catalog.Discovery;
using FamilyLibrarian.Application.Catalog.Observation;
using FamilyLibrarian.Application.Communications;
using FamilyLibrarian.Application.Conversation;
using FamilyLibrarian.Application.Delivery;
using FamilyLibrarian.Application.Feedback;
using FamilyLibrarian.Application.Following;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.ModelGateway;
using FamilyLibrarian.Application.ModelTesting;
using FamilyLibrarian.Application.Notifications;
using FamilyLibrarian.Application.Policy;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.SemanticAssessment;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Application.Security;
using FamilyLibrarian.Application.Setup;
using FamilyLibrarian.Domain;
using FamilyLibrarian.Infrastructure.Acquisition;
using FamilyLibrarian.Infrastructure.Catalog;
using FamilyLibrarian.Infrastructure.Communications;
using FamilyLibrarian.Infrastructure.Conversation;
using FamilyLibrarian.Infrastructure.Delivery;
using FamilyLibrarian.Infrastructure.Gutenberg;
using FamilyLibrarian.Infrastructure.LibriVox;
using FamilyLibrarian.Infrastructure.Identity;
using FamilyLibrarian.Infrastructure.Integrations;
using FamilyLibrarian.Infrastructure.Metadata;
using FamilyLibrarian.Infrastructure.ModelGateway;
using FamilyLibrarian.Infrastructure.ModelTesting;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Infrastructure.SemanticAssessment;
using FamilyLibrarian.Infrastructure.Policy;
using FamilyLibrarian.Infrastructure.Providers;
using FamilyLibrarian.Infrastructure.Publishing;
using FamilyLibrarian.Infrastructure.Security;
using FamilyLibrarian.Infrastructure.SettingsBackups;
using FamilyLibrarian.Infrastructure.Setup;
using FamilyLibrarian.Infrastructure.Time;
using System.Net.Http.Headers;
using System.Net.Mail;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FamilyLibrarian.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("FamilyLibrarian")
            ?? throw new InvalidOperationException(
                "Connection string 'FamilyLibrarian' is required.");

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "identity")));

        services.AddFamilyLibrarianDataProtection(configuration);

        services
            .AddIdentityCore<AppUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 8;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddSignInManager()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();

        var authenticationBuilder = services.AddAuthentication(IdentityConstants.ApplicationScheme);
        authenticationBuilder.AddIdentityCookies();
        // Registered unconditionally, same posture as every other bundled
        // integration: an unconfigured deployment must never error just because
        // this scheme exists. OidcOptionsConfigurator supplies real values (or a
        // harmless placeholder) at resolution time instead of here — see its own
        // remarks for why that has to happen lazily.
        authenticationBuilder.AddOpenIdConnect(OidcOptionsConfigurator.SchemeName, _ => { });

        // HUMAN-ACQ-1 D12: a second, non-default cookie scheme for a magic-link
        // claim's short-lived, single-job grant. Adding a named scheme here does
        // not change AddAuthentication's default above, so ordinary admin cookie
        // auth is untouched; this scheme is only ever selected explicitly, via
        // the "InteractionGrant" policy's AuthenticationSchemes below.
        authenticationBuilder.AddCookie(InteractionGrantDefaults.AuthenticationScheme, options =>
        {
            options.Cookie.Name = InteractionGrantDefaults.CookieName;
            options.Cookie.Path = "/api/v1/interaction-links";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
            options.SlidingExpiration = false;
            // This is an API, not a page: a failed check must return a status
            // code, never redirect to a login page that does not exist for it.
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });

        services.ConfigureOptions<OidcOptionsConfigurator>();
        services.AddSingleton<IOidcRuntimeSettingsCache, OidcRuntimeSettingsCache>();
        services.AddSingleton<IOidcOptionsInvalidator, OidcOptionsInvalidator>();
        services.AddScoped<IOidcSettingsStore, OidcSettingsStore>();
        services.AddScoped<IOidcDiscoveryTester, OidcDiscoveryTester>();
        services.AddScoped<OidcSettingsService>();
        services.AddScoped<IExternalLoginStore, IdentityExternalLoginStore>();
        services.AddScoped<ExternalSignInService>();

        // The browser app is a Blazor WebAssembly SPA: there is no server-rendered
        // login page to redirect to, and MapFallbackToFile would answer any such
        // redirect with index.html, so the client would parse HTML as JSON. Always
        // answer auth failures with status codes instead.
        services.ConfigureApplicationCookie(options =>
        {
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };

            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };

            // Identity's own defaults (SameSite=Lax, SecurePolicy=SameAsRequest)
            // are not wrong, but AntiforgeryTokenEndpoint sets these explicitly
            // for the same reason: a stated requirement (docs/01 §13.1) should
            // not depend on a library default nobody here chose. SameAsRequest
            // matches the antiforgery cookie's own reasoning — Secure once behind
            // HTTPS, absent on plain-HTTP local development.
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });

        // The External-scheme cookie carries the OIDC handler's sign-in from
        // /signin-oidc to /api/auth/oidc/complete. With response_mode=form_post
        // (the OpenIdConnect handler's default), that Set-Cookie is issued as
        // part of the response to a cross-site POST from the identity
        // provider's own domain -- the same reason the handler's own
        // correlation/nonce cookies are SameSite=None. Left at Identity's
        // default (Lax), the browser silently drops this cookie in that
        // cross-site-initiated redirect chain: the token exchange and userinfo
        // call both succeed (confirmed in the IdP's own logs), but
        // SignInManager.GetExternalLoginInfoAsync() then finds no ticket.
        services.ConfigureExternalCookie(options =>
        {
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.None;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        });

        // Revalidate the security stamp on every authenticated request, so
        // disabling an account, revoking its Admin role, or resetting its
        // password takes effect immediately rather than whenever the cookie
        // happens to be re-checked.
        //
        // Identity's default is 30 minutes, which would leave a disabled family
        // member signed in for up to half an hour after an administrator removed
        // their access. The cost is one indexed lookup per request; at household
        // scale that is not a trade worth making, and "disabled" meaning
        // "disabled eventually" is not what an administrator clicking Disable
        // expects. Revisit only if this ever serves enough users for the read
        // volume to matter.
        services.Configure<SecurityStampValidatorOptions>(options =>
            options.ValidationInterval = TimeSpan.Zero);

        services.AddAuthorizationBuilder()
            .AddPolicy(
                "Admin",
                policy => policy.RequireRole(RoleNames.Admin))
            .AddPolicy(
                InteractionGrantDefaults.PolicyName,
                policy =>
                {
                    // Scoped to this one scheme: an ordinary Identity admin cookie
                    // must not satisfy this policy, and this grant must never
                    // satisfy "Admin" -- see InteractionGrantDefaults' remarks.
                    policy.AuthenticationSchemes.Add(InteractionGrantDefaults.AuthenticationScheme);
                    policy.RequireAuthenticatedUser();
                    policy.RequireClaim(InteractionGrantDefaults.JobIdClaimType);
                });

        services.AddScoped<IClock, SystemClock>();
        services.AddScoped<CatalogRepository>();
        services.AddScoped<ICatalogRepository>(provider => provider.GetRequiredService<CatalogRepository>());
        services.AddScoped<ICatalogMutationRepository>(provider => provider.GetRequiredService<CatalogRepository>());
        // Singleton: it holds no state and creates a fresh scope (context, connection, transaction) for every attempt.
        services.AddSingleton<ICatalogWriteScope, PostgresCatalogWriteScope>();
        services.AddSingleton<ICatalogResolutionDiagnostics, CatalogResolutionLog>();
        services.AddScoped<OrphanedWorkRetirement>();
        services.AddScoped<CatalogWorkResolver>();
        services.AddScoped<WorkTitleService>();
        services.AddScoped<CatalogObservationService>();
        services.AddScoped<ICatalogEvidenceReader, CatalogEvidenceReader>();
        services.AddScoped<CatalogEvidenceInspector>();
        services.AddScoped<ICatalogSearchService, CatalogSearchService>();
        services.AddScoped<ICatalogBrowseRepository, CatalogBrowseRepository>();
        services.AddScoped<CatalogBrowseService>();
        // The transport-neutral discovery core: host-memory contexts, journeys and the per-user admission rule are singletons (so the
        // web routes and the answer service draw on one allowance, never one each); the services are scoped because they read the
        // active-provider settings and the scoped clock. No singleton here holds a scoped service.
        services.AddSingleton<CatalogBrowseContextStore>();
        services.AddSingleton<CatalogDiscoveryJourneys>();
        services.AddSingleton<CatalogExpansionLimiter>();
        services.AddScoped<CatalogDiscoveryService>();
        // The shared catalog-answer foundation (read-only). Registered, not yet activated in chat.
        services.AddSingleton<CatalogAnswerContextStore>();
        services.AddSingleton(CatalogAnswerOptions.Default);
        services.AddScoped<ISavedCatalogEvidenceRepository, SavedCatalogEvidenceRepository>();
        services.AddScoped<ICatalogAnswerService, CatalogAnswerService>();
        services.AddScoped<IWorkFulfillmentOptionsService, WorkFulfillmentOptionsService>();

        services.AddScoped<RequestRepository>();
        services.AddScoped<IRequestRepository>(provider => provider.GetRequiredService<RequestRepository>());
        services.AddScoped<IBookRequestFulfillmentStore>(provider => provider.GetRequiredService<RequestRepository>());
        services.AddScoped<IFormatReadinessService, FormatReadinessService>();
        services.AddScoped<BookRequestService>();

        services.AddScoped<NotificationRepository>();
        services.AddScoped<INotificationRepository>(provider => provider.GetRequiredService<NotificationRepository>());
        services.AddScoped<NotificationService>();
        services.AddScoped<AdministratorAlerts>();

        // SMTP remains dormant until it is configured and an administrator
        // explicitly tests it; registration itself never opens a connection.
        services.AddScoped<ISmtpSettingsStore, SmtpSettingsStore>();
        services.AddScoped<ISmtpTestSender, MailKitSmtpTestSender>();
        services.AddScoped<SmtpSettingsService>();

        // The provider-neutral outbound communications foundation: features
        // enqueue through OutboundCommunicationService, and the dispatcher
        // (run by a hosted service) attempts every registered
        // IOutboundCommunicationProvider that reports itself enabled. SMTP is
        // the only provider today; adding another (e.g. Matrix) means another
        // IOutboundCommunicationProvider registration, not a redesign here.
        services.AddScoped<OutboundCommunicationRepository>();
        services.AddScoped<IOutboundCommunicationStore>(provider => provider.GetRequiredService<OutboundCommunicationRepository>());
        services.AddScoped<IAcquisitionQuestionCommunicationLookup>(provider => provider.GetRequiredService<OutboundCommunicationRepository>());
        services.AddScoped<AcquisitionQuestionMatrixAnswerService>();
        services.AddScoped<IAcquisitionQuestionMatrixAnswers, ScopedAcquisitionQuestionMatrixAnswers>();
        services.AddScoped<OutboundCommunicationService>();
        services.AddScoped<OutboundCommunicationDispatcher>();
        services.AddScoped<IUserEmailLookup, UserEmailLookup>();
        services.AddScoped<IUserQuietHoursLookup, UserQuietHoursLookup>();
        services.AddScoped<IOutboundCommunicationProvider, SmtpOutboundCommunicationProvider>();

        // Matrix (COMM-1): a second IOutboundCommunicationProvider, plus the
        // extra plumbing SMTP doesn't need -- a raw Client-Server API client,
        // per-user identity linking, and inbound message routing. Same
        // "dormant until configured and tested" posture as SMTP above.
        services.AddScoped<IMatrixSettingsStore, MatrixSettingsStore>();
        services.AddScoped<IMatrixClient, HttpMatrixClient>();
        services.AddScoped<MatrixSettingsService>();
        services.AddScoped<UserMatrixDestinationRepository>();
        services.AddScoped<IUserMatrixDestinationStore>(provider => provider.GetRequiredService<UserMatrixDestinationRepository>());
        services.AddScoped<IUserMatrixDestinationLookup>(provider => provider.GetRequiredService<UserMatrixDestinationRepository>());
        services.AddScoped<ISetupGuidanceStore, SetupGuidanceStore>();
        services.AddScoped<SetupGuidanceService>();
        // One per host: the counts have to outlive the request that adds to them.
        services.AddSingleton<MatrixCodeSendLimiter>();
        services.AddScoped<MatrixIdentityLinkService>();
        services.AddScoped<MatrixInboundRouter>();

        // Model connectivity and capability test (alpha.6 M3-5): disabled by default, admin-only, manual.
        services.AddHttpClient(OpenAiCompatibleModelClient.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddScoped<IModelClient, OpenAiCompatibleModelClient>();
        services.AddScoped<IModelCatalogClient, OpenAiCompatibleModelClient>();
        services.AddScoped<IModelTestSettingsStore, ModelTestSettingsStore>();
        services.AddSingleton<ModelTestGate>();
        services.AddScoped<ModelTestSettingsService>();
        services.AddScoped<ModelCapabilityTestService>();

        // Production model gateway (alpha.6 M4-0): every role is off until an administrator turns it on.
        services.AddScoped<IModelGatewaySettingsStore, ModelGatewaySettingsStore>();
        services.AddScoped<ModelGatewaySettingsService>();
        services.AddScoped<IModelRoleResolver, ModelRoleResolver>();
        services.AddScoped<ModelConnectionService>();
        services.AddScoped<ModelCatalogService>();
        services.AddScoped<IModelTestTargetSource>(provider => provider.GetRequiredService<ModelConnectionService>());
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, TimeProvider.System);
        services.AddSingleton<IModelUsageLedger, ModelUsageLedger>();
        services.AddScoped<IModelWorkflowObserver, ModelWorkflowObserver>();
        services.AddSingleton<ModelExecutionGate>();
        services.AddSingleton<ModelCircuitBreaker>();
        services.AddSingleton<IRejectedModelReplySink, LoggingRejectedModelReplySink>();
        services.AddScoped<IModelExecutionPolicy, ModelExecutionPolicy>();

        // Shadow semantic analysis (alpha.6 M4-3): advisory findings stored beside, never inside, deterministic results.
        services.AddScoped<ISemanticFindingStore, SemanticFindingStore>();
        services.AddScoped<FamilyLibrarian.Application.DecisionCapture.IDecisionCaptureStore, FamilyLibrarian.Infrastructure.DecisionCapture.DecisionCaptureStore>();
        services.AddScoped<FamilyLibrarian.Application.DecisionCapture.DecisionCaptureService>();
        services.AddScoped<FamilyLibrarian.Application.Storage.IStorageInsightStore, FamilyLibrarian.Infrastructure.Storage.StorageInsightStore>();
        services.AddScoped<FamilyLibrarian.Application.Storage.StorageInsightService>();
        services.AddScoped<FamilyLibrarian.Application.Storage.IStorageMaintenanceStore, FamilyLibrarian.Infrastructure.Storage.StorageMaintenanceStore>();
        services.AddScoped<FamilyLibrarian.Application.Storage.StorageMaintenanceService>();
        services.AddScoped<FamilyLibrarian.Application.Storage.IMaintenanceSettingsStore, FamilyLibrarian.Infrastructure.Storage.MaintenanceSettingsStore>();
        services.AddScoped<FamilyLibrarian.Application.Storage.MaintenanceSettingsService>();
        services.AddScoped<FamilyLibrarian.Application.Storage.MaintenanceCycle>();
        services.AddScoped<FamilyLibrarian.Application.Storage.IDatabaseRetentionStore, FamilyLibrarian.Infrastructure.Storage.DatabaseRetentionStore>();
        services.AddScoped<FamilyLibrarian.Application.Storage.DatabaseRetentionService>();
        services.AddScoped<FamilyLibrarian.Application.Upgrades.ILibraryUpgradeStore, FamilyLibrarian.Infrastructure.Upgrades.LibraryUpgradeStore>();
        services.AddScoped<FamilyLibrarian.Application.Upgrades.LibraryUpgradeScanService>();
        services.AddScoped<FamilyLibrarian.Application.Upgrades.LibraryUpgradeAdminService>();
        services.AddScoped<FamilyLibrarian.Application.Upgrades.LibraryUpgradeLeftoverCleaner>();
        services.AddScoped<FamilyLibrarian.Application.Upgrades.LibraryUpgradeService>();
        services.AddScoped<FamilyLibrarian.Application.Upgrades.WrongCopyReplacementService>();
        services.AddScoped<FamilyLibrarian.Application.Upgrades.IUpgradeCopyPublisher, FamilyLibrarian.Application.Upgrades.LibraryUpgradeCopyPublisher>();
        services.AddSingleton<FamilyLibrarian.Application.DecisionCapture.IDecisionCaptureWriter, FamilyLibrarian.Infrastructure.DecisionCapture.DecisionCaptureWriter>();
        services.AddSingleton<FamilyLibrarian.Application.DecisionCapture.IDecisionCaptureLog, FamilyLibrarian.Infrastructure.DecisionCapture.LoggingDecisionCaptureLog>();
        services.AddScoped<FamilyLibrarian.Application.DecisionCapture.IDecisionCaptureSink, FamilyLibrarian.Application.DecisionCapture.DecisionCaptureRecorder>();
        services.AddSingleton<FamilyLibrarian.Application.DecisionCapture.IDecisionOutcomeWriter, FamilyLibrarian.Infrastructure.DecisionCapture.DecisionOutcomeWriter>();
        services.AddSingleton<FamilyLibrarian.Application.DecisionCapture.IDecisionCaptureMaintenance, FamilyLibrarian.Infrastructure.DecisionCapture.DecisionCaptureMaintenance>();
        services.AddScoped<FamilyLibrarian.Application.DecisionCapture.IDecisionOutcomeRecorder, FamilyLibrarian.Application.DecisionCapture.DecisionOutcomeRecorder>();
        services.AddScoped<CandidateSemanticAnalyzer>();
        services.AddScoped<SearchGuidanceService>();
        services.AddScoped<CandidateTriageService>();
        services.AddSingleton<CandidateSemanticShadowBuffer>();
        services.AddSingleton<ICandidateSemanticShadow>(provider => provider.GetRequiredService<CandidateSemanticShadowBuffer>());
        services.AddScoped<ArtifactSemanticAnalyzer>();
        services.AddScoped<ArtifactDecisionService>();
        services.AddScoped<IArtifactExcerptExtractor, EpubExcerptExtractor>();
        services.AddSingleton<ArtifactSemanticShadowBuffer>();
        services.AddSingleton<IArtifactSemanticShadow>(provider => provider.GetRequiredService<ArtifactSemanticShadowBuffer>());

        // Conversation (alpha.6 M2): everything is off until an administrator turns it on from the Chat assistant settings page.
        // The Conversation configuration section supplies the limits, and the defaults that apply until a choice has been saved.
        services.AddSingleton(provider =>
            provider.GetRequiredService<IConfiguration>().GetSection("Conversation").Get<ConversationOptions>() ?? new ConversationOptions());
        services.AddScoped<IChatSettingsStore, ChatSettingsStore>();
        services.AddScoped<IConversationAvailability, ConversationAvailabilityReader>();
        services.AddScoped<FamilyLibrarian.Application.ChatAdministration.ChatSettingsService>();
        services.AddSingleton<IConversationLimiter, ConversationLimiter>();
        services.AddSingleton<IConversationDiagnostics, ConversationDiagnostics>();
        services.AddScoped<IConversationSessionStore, EfConversationSessionStore>();
        services.AddScoped<IConversationEventLog, EfConversationEventLog>();
        services.AddScoped<IConversationTransaction, EfUnitOfWork>();
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();
        services.AddScoped<SeriesPositionService>();
        services.AddScoped<IConversationTools, ConversationBookTools>();
        services.AddScoped<IConversationService, ConversationService>();
        services.AddScoped<IBookIntentInterpreter, ModelBookIntentInterpreter>();
        services.AddScoped<IBookQuestionReader, ModelBookQuestionReader>();
        services.AddScoped<CoverIdentificationService>();
        services.AddScoped<CoverPhotoAvailability>();
        services.AddScoped<IConversationTurnExecutor, ConversationTurnExecutor>();
        services.AddScoped<MatrixInboundSyncCoordinator>();
        services.AddScoped<IOutboundCommunicationProvider, MatrixOutboundCommunicationProvider>();

        services.AddScoped<IUserWorkFeedbackRepository, UserWorkFeedbackRepository>();
        services.AddScoped<UserWorkFeedbackService>();

        services.AddScoped<IFollowRepository, FollowRepository>();
        services.AddScoped<FollowService>();
        services.AddScoped<DeliveryTargetService>();
        services.AddScoped<DeliveryAttemptService>();

        services.AddOptions<StorageOptions>()
            .Bind(configuration.GetSection(StorageOptions.SectionName))
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.RootPath),
                $"{StorageOptions.SectionName}:RootPath is required.")
            .ValidateOnStart();
        services.AddSingleton<LibriVoxDownloadWorkspace>();
        services.AddScoped<IAssetStagingStore, FileSystemAssetStagingStore>();
        services.AddScoped<IAcquisitionRepository, AcquisitionRepository>();
        services.AddScoped<IProviderAcquisitionJobStore, ProviderAcquisitionJobStore>();
        services.AddScoped<ISupervisedSearchStore, SupervisedSearchStore>();
        services.AddScoped<IProviderJobEventStore, ProviderJobEventStore>();
        services.AddScoped<ProviderJobEventRecorder>();
        services.AddScoped<ProviderApprovalService>();
        // Singleton: the short-lived account answers are shared by every request, and nothing is stored.
        services.AddSingleton<ProviderAccountCache>();
        services.AddScoped<ProviderAccountService>();
        services.AddScoped<FamilyLibrarian.Application.Admission.IAcquisitionLimitStore, AcquisitionLimitStore>();
        services.AddSingleton<FamilyLibrarian.Application.Admission.AcquisitionWorkflowSlots>();
        services.AddScoped<FamilyLibrarian.Application.Admission.AcquisitionWorkflowGate>();
        services.AddScoped<FamilyLibrarian.Application.Admission.AcquisitionAdmissionService>();
        services.AddScoped<FamilyLibrarian.Application.Admission.SourceAvailabilityService>();
        services.AddScoped<FamilyLibrarian.Application.Admission.AcquisitionLimitSettingsService>();
        services.AddScoped<IProviderAttemptRepository, ProviderAttemptRepository>();
        services.AddScoped<IProviderInteractionClaimStore, ProviderInteractionClaimStore>();
        services.AddScoped<IProviderInteractionAlertStore, ProviderInteractionAlertStore>();

        // Mirrors InvitationPolicy above: a plain settings object, since the
        // Application layer that consumes it takes no dependency on the options
        // packages.
        var manualImportPolicy = new ManualImportPolicy();
        configuration.GetSection(ManualImportPolicy.SectionName).Bind(manualImportPolicy);
        if (!manualImportPolicy.IsValid)
        {
            throw new InvalidOperationException(
                $"{ManualImportPolicy.SectionName} configuration is invalid: MaxUploadSizeBytes and " +
                "MaxAudiobookBundleTracks must be positive, and at least one extension must be allowed " +
                "for each media type.");
        }

        services.AddSingleton(manualImportPolicy);
        var externalProviderOutputPolicy = new ExternalProviderOutputPolicy();
        configuration.GetSection(ExternalProviderOutputPolicy.SectionName).Bind(externalProviderOutputPolicy);
        if (!externalProviderOutputPolicy.IsValid)
        {
            throw new InvalidOperationException(
                $"{ExternalProviderOutputPolicy.SectionName} configuration is invalid: output count, " +
                "file size, job size, filename length and read inactivity timeout must be positive, " +
                "MaxJobBytes must be at least MaxFileBytes, and MinFreeDiskBytes must not be negative.");
        }

        services.AddSingleton(externalProviderOutputPolicy);
        services.AddScoped<AcquisitionStagingService>();
        services.AddScoped<ManualImportService>();
        services.AddScoped<DirectAcquisitionService>();
        services.AddScoped<IAudiobookPartSetMemberAcquirer>(
            provider => provider.GetRequiredService<DirectAcquisitionService>());
        services.AddScoped<AudiobookPartSetAcquisitionService>();
        services.AddScoped<IPartSetReviewRouter>(
            provider => provider.GetRequiredService<AutomaticRequestFulfillmentService>());
        services.AddScoped<AudiobookPartSetFailureService>();
        services.AddScoped<DirectAcquisitionSecurityService>();
        services.AddScoped<AutomaticRequestFulfillmentService>();
        services.AddScoped<ExternalProviderRecheckService>();
        services.AddScoped<SupervisedSearchService>();
        services.AddScoped<RestrictedCopyGate>();
        services.AddScoped<ProviderActivityService>();
        services.AddScoped<AcquisitionQuestionService>();
        services.AddScoped<IAcquisitionPreferenceStore, AcquisitionPreferenceRepository>();
        services.AddScoped<AcquisitionPreferenceService>();
        services.AddScoped<ISavedAcquisitionQuestionAcceptor, ScopedSavedAcquisitionQuestionAcceptor>();
        services.AddScoped<ExternalProviderHealthPollService>();
        services.AddScoped<AcquisitionJobPollingService>();
        services.AddScoped<ProviderInteractionClaimService>();
        services.AddScoped<ProviderJobWithdrawalService>();
        services.AddScoped<FulfilledFormatDownloadCancellation>();
        services.AddScoped<ProviderJobReleaseService>();
        services.AddScoped<ProviderInteractionService>();
        services.AddScoped<ProviderInteractionLinkService>();
        services.AddScoped<ProviderInteractionAlertService>();

        services.AddOptions<ClamAvScannerOptions>()
            .Bind(configuration.GetSection(ClamAvScannerOptions.SectionName))
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.Host),
                $"{ClamAvScannerOptions.SectionName}:Host is required.")
            .Validate(
                options => options.Port is > 0 and <= 65_535,
                $"{ClamAvScannerOptions.SectionName}:Port must be a valid port number.")
            .Validate(
                options => options.TimeoutSeconds is >= 1 and <= 300,
                $"{ClamAvScannerOptions.SectionName}:TimeoutSeconds must be between 1 and 300.")
            .ValidateOnStart();
        services.AddSingleton<IMalwareScanner, ClamAvMalwareScanner>();

        // F1: the second half of the security gate, alongside malware
        // scanning above. SecurityPipelineStartupCheck (invoked from
        // Program.cs) refuses to serve if this collection is ever empty.
        services.AddSingleton<IAssetValidator, FileTypeValidator>();
        services.AddSingleton<IAssetValidator, EpubValidator>();
        services.AddSingleton<IAssetValidator, MobiEncryptionValidator>();
        services.AddSingleton<IAssetValidator, AudioValidator>();
        services.AddScoped<IAssetIdentityVerifier, EpubAssetIdentityVerifier>();
        services.AddScoped<IAssetIdentityVerifier, MobiAssetIdentityVerifier>();
        services.AddScoped<IAssetIdentityVerifier, M4bAssetIdentityVerifier>();
        services.AddScoped<IAssetIdentityVerifier, Mp3AssetIdentityVerifier>();
        services.AddScoped<IAssetIdentityVerifier, OggAssetIdentityVerifier>();
        services.AddSingleton<IAssetTechnicalInspector, M4bTechnicalInspector>();
        services.AddSingleton<IAssetTechnicalInspector, Mp3TechnicalInspector>();
        services.AddSingleton<IAssetProfileInspector, M4bProfileInspector>();
        services.AddSingleton<IAssetProfileInspector, Mp3ProfileInspector>();
        services.AddScoped<IAudioBundleProfile, AudioBundleProfile>();

        services.AddScoped<IAcquisitionBoundaryGuard, AcquisitionBoundaryGuard>();
        services.AddScoped<ISecurityEvaluationRepository, SecurityEvaluationRepository>();
        services.AddScoped<IArtifactEvidenceStore, ArtifactEvidenceStore>();
        services.AddScoped<IArtifactEvidenceRecorder, ArtifactEvidenceRecorder>();
        services.AddScoped<SecurityEvaluationService>();
        services.AddScoped<ISecurityEvaluationRunner>(provider => provider.GetRequiredService<SecurityEvaluationService>());
        services.AddScoped<ApprovalService>();
        services.AddScoped<IPolicyAssetApprovalService>(provider => provider.GetRequiredService<ApprovalService>());
        services.AddScoped<AssetDiscardService>();
        services.AddScoped<IArtifactPeerProfileSource, ArtifactPeerProfileSource>();
        services.AddScoped<IExpectedArtifactProfileSource, ExpectedArtifactProfileSource>();
        services.AddScoped<AssetIdentityVerificationService>();
        services.AddScoped<IAssetIdentityVerificationService>(provider =>
            provider.GetRequiredService<AssetIdentityVerificationService>());
        services.AddScoped<AutomatedSecurityPipeline>();
        services.AddScoped<MediaAssetQueueService>();

        // Bound and validated at startup, so a bad LifetimeDays fails the deploy
        // rather than silently issuing invitations that never expire or expire
        // instantly. Registered as the plain policy type because the application
        // layer takes no dependency on the options packages.
        var invitationPolicy = new InvitationPolicy();
        configuration.GetSection(InvitationPolicy.SectionName).Bind(invitationPolicy);
        if (!invitationPolicy.IsValid)
        {
            throw new InvalidOperationException(
                $"{InvitationPolicy.SectionName}:LifetimeDays must be between " +
                $"{InvitationPolicy.MinimumLifetimeDays} and {InvitationPolicy.MaximumLifetimeDays}, " +
                "and RedemptionAttemptsPerMinute must be between 1 and 10000.");
        }

        services.AddSingleton(invitationPolicy);

        services.AddScoped<IInvitationRepository, InvitationRepository>();
        services.AddScoped<IUserAccountStore, IdentityUserAccountStore>();
        services.AddSingleton<InvitationTokenGenerator>();
        services.AddSingleton<IInvitationTokenGenerator>(provider => provider.GetRequiredService<InvitationTokenGenerator>());
        services.AddSingleton<ISecureTokenGenerator>(provider => provider.GetRequiredService<InvitationTokenGenerator>());
        services.AddScoped<InvitationService>();
        services.AddScoped<AccountAdminService>();
        services.AddScoped<AudiobookNarrationPreferenceService>();
        services.AddScoped<IDefaultRequestFormatStore, IdentityDefaultRequestFormatStore>();
        services.AddScoped<DefaultRequestFormatService>();
        services.AddScoped<IUserSetupStateStore, IdentityUserSetupStateStore>();
        services.AddScoped<UserSetupService>();
        services.AddSingleton<IAudiobookshelfAuthenticationProbe, AudiobookshelfAuthenticationProbe>();
        services.AddScoped<QuietHoursPreferenceService>();

        services.AddHttpContextAccessor();
        services.AddScoped<HttpContextCurrentUser>();
        services.AddScoped<HttpContextCurrentAdministrator>();
        // One principal holder per scope: an authenticated non-HTTP operation (M2-1) sets it; HTTP scopes never do.
        services.AddScoped<OperationPrincipalHolder>();
        services.AddScoped<IOperationPrincipalAccessor>(provider => provider.GetRequiredService<OperationPrincipalHolder>());
        services.AddScoped<ICurrentUser, OperationAwareCurrentUser>();
        services.AddScoped<ICurrentAdministrator, OperationAwareCurrentAdministrator>();
        services.AddScoped<MatrixPrincipalAuthenticator>();

        // Built-in provider settings wiring. The registry is the allowlist of installed
        // providers; enablement and credentials are runtime state, so every
        // provider below is registered unconditionally and filtered per request
        // by ActiveMetadataProviderResolver.
        services.AddSingleton<IProviderRegistry, ProviderRegistry>();
        services.AddSingleton<ICredentialProtector, DataProtectionCredentialProtector>();
        services.AddScoped<IProviderSettingsStore, ProviderSettingsStore>();
        services.AddScoped<IAuditWriter, AuditWriter>();
        services.AddScoped<MetadataCredentialSource>();
        services.AddSingleton<IMetadataCredentialAccessor, ScopedMetadataCredentialAccessor>();
        services.AddScoped<IActiveMetadataProviderResolver, ActiveMetadataProviderResolver>();
        services.AddScoped<ProviderAdminService>();
        services.AddScoped<MetadataProviderConnectionTester>();
        services.AddScoped<BuiltInSourceConnectionTester>();

        services.AddSingleton<IBookMetadataProvider, DemoBookMetadataProvider>();

        services.AddOptions<OpenLibraryMetadataOptions>()
            .Bind(configuration.GetSection(OpenLibraryMetadataOptions.SectionName))
            .Validate(options => options.MaxResults is >= 1 and <= 40,
                "Open Library MaxResults must be between 1 and 40.")
            .Validate(options => options.TimeoutSeconds is >= 1 and <= 60,
                "Open Library TimeoutSeconds must be between 1 and 60.")
            .Validate(options => options.RequestsPerSecond is >= 1 and <= 3,
                "Open Library RequestsPerSecond must be between 1 and 3.")
            .Validate(options => string.IsNullOrWhiteSpace(options.ContactEmail) ||
                MailAddress.TryCreate(options.ContactEmail, out _),
                "Open Library ContactEmail must be a valid email address when configured.")
            .Validate(options => options.RequestsPerSecond == 1 ||
                !string.IsNullOrWhiteSpace(options.ContactEmail),
                "Open Library requires ContactEmail when RequestsPerSecond is greater than 1.")
            .ValidateOnStart();

        services.AddSingleton<OpenLibraryRequestGate>();
        services.AddTransient<OpenLibraryRateLimitHandler>();
        services.AddHttpClient<OpenLibraryBookMetadataProvider>((serviceProvider, client) =>
            {
                var options = serviceProvider
                    .GetRequiredService<IOptions<OpenLibraryMetadataOptions>>()
                    .Value;

                client.BaseAddress = new Uri("https://openlibrary.org/");
                client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
                client.DefaultRequestHeaders.Accept.Add(
                    new MediaTypeWithQualityHeaderValue("application/json"));
                client.DefaultRequestHeaders.UserAgent.Add(
                    new ProductInfoHeaderValue("FamilyLibrarian", "0.1"));

                if (!string.IsNullOrWhiteSpace(options.ContactEmail))
                {
                    client.DefaultRequestHeaders.UserAgent.Add(
                        new ProductInfoHeaderValue($"({options.ContactEmail})"));
                }
            })
            .AddHttpMessageHandler<OpenLibraryRateLimitHandler>();
        services.AddTransient<IBookMetadataProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<OpenLibraryBookMetadataProvider>());

        services.AddOptions<GoogleBooksMetadataOptions>()
            .Bind(configuration.GetSection(GoogleBooksMetadataOptions.SectionName))
            .Validate(options => options.MaxResults is >= 1 and <= 40,
                "Google Books MaxResults must be between 1 and 40.")
            .Validate(options => options.TimeoutSeconds is >= 1 and <= 60,
                "Google Books TimeoutSeconds must be between 1 and 60.")
            // No longer "required when enabled": the key may instead be stored
            // encrypted in the database through the Metadata Providers page, and
            // enablement itself is now runtime state rather than configuration.
            // ActiveMetadataProviderResolver refuses to query a credentialed
            // provider that has no key from either source.
            .ValidateOnStart();

        services.AddTransient<GoogleBooksApiKeyHandler>();
        services.AddTransient<GoogleBooksTransientRetryHandler>();
        // AddLogger<T> resolves T from DI, so it must be registered.
        services.AddSingleton<QueryRedactingHttpClientLogger>();
        services.AddHttpClient<GoogleBooksBookMetadataProvider>((serviceProvider, client) =>
            {
                var options = serviceProvider
                    .GetRequiredService<IOptions<GoogleBooksMetadataOptions>>()
                    .Value;

                client.BaseAddress = new Uri("https://www.googleapis.com/books/v1/");
                client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
                client.DefaultRequestHeaders.Accept.Add(
                    new MediaTypeWithQualityHeaderValue("application/json"));
                client.DefaultRequestHeaders.UserAgent.Add(
                    new ProductInfoHeaderValue("FamilyLibrarian", "0.1"));
            })
            .AddHttpMessageHandler<GoogleBooksApiKeyHandler>()
            // After the key handler, so a retried copy carries the key. See GoogleBooksTransientRetryHandler.
            .AddHttpMessageHandler<GoogleBooksTransientRetryHandler>()
            // By this point the request URI carries ?key=<api key>. The stock
            // loggers already redact query values, but this client is the one
            // holding a secret, so the guarantee is made explicit rather than
            // inherited; see QueryRedactingHttpClientLogger.
            .RemoveAllLoggers()
            .AddLogger<QueryRedactingHttpClientLogger>();
        services.AddTransient<IBookMetadataProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<GoogleBooksBookMetadataProvider>());

        services.AddOptions<HardcoverMetadataOptions>()
            .Bind(configuration.GetSection(HardcoverMetadataOptions.SectionName))
            .Validate(options => options.MaxResults is >= 1 and <= 40,
                "Hardcover MaxResults must be between 1 and 40.")
            .Validate(options => options.TimeoutSeconds is >= 1 and <= 60,
                "Hardcover TimeoutSeconds must be between 1 and 60.")
            .Validate(options => options.MaxRetryAttempts is >= 0 and <= 5,
                "Hardcover MaxRetryAttempts must be between 0 and 5.")
            .Validate(options => options.MaxRetryDelaySeconds is >= 1 and <= 120,
                "Hardcover MaxRetryDelaySeconds must be between 1 and 120.")
            .ValidateOnStart();

        services.AddTransient<HardcoverAuthorizationHandler>();
        // One instance for the process: Hardcover's RateLimit header describes the shared credential, so every request made
        // with it (search, detail, language lookup, discovery) must feed the same state.
        services.AddSingleton<HardcoverRateState>();
        services.AddTransient<HardcoverRateLimitHandler>();

        // Hardcover has no app-level key: the request-scoped admin's own
        // token (or no key at all) is resolved per request the same way
        // GoogleBooksApiKeyHandler resolves its key, so no configuration
        // override path is wired here — see MetadataCredentialSource.
        services.AddHttpClient<HardcoverBookMetadataProvider>((serviceProvider, client) =>
            {
                var options = serviceProvider
                    .GetRequiredService<IOptions<HardcoverMetadataOptions>>()
                    .Value;

                client.BaseAddress = new Uri("https://api.hardcover.app/v1/graphql");
                client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
                client.DefaultRequestHeaders.Accept.Add(
                    new MediaTypeWithQualityHeaderValue("application/json"));
                client.DefaultRequestHeaders.UserAgent.Add(
                    new ProductInfoHeaderValue("FamilyLibrarian", "0.1"));
            })
            .AddHttpMessageHandler<HardcoverAuthorizationHandler>()
            .AddHttpMessageHandler<HardcoverRateLimitHandler>();
        services.AddTransient<IBookMetadataProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<HardcoverBookMetadataProvider>());

        // A named (not typed) client: HardcoverLanguageLookupCache must be a
        // true singleton to cache anything, and AddHttpClient<TClient>()
        // always registers TClient as transient, which would silently
        // re-fetch the lookup table on every call. See its own remarks.
        services.AddHttpClient(HardcoverLanguageLookupCache.HttpClientName, (serviceProvider, client) =>
            {
                var options = serviceProvider
                    .GetRequiredService<IOptions<HardcoverMetadataOptions>>()
                    .Value;

                client.BaseAddress = new Uri("https://api.hardcover.app/v1/graphql");
                client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
                client.DefaultRequestHeaders.Accept.Add(
                    new MediaTypeWithQualityHeaderValue("application/json"));
                client.DefaultRequestHeaders.UserAgent.Add(
                    new ProductInfoHeaderValue("FamilyLibrarian", "0.1"));
            })
            .AddHttpMessageHandler<HardcoverAuthorizationHandler>()
            .AddHttpMessageHandler<HardcoverRateLimitHandler>();
        services.AddSingleton<HardcoverLanguageLookupCache>();

        services.AddOptions<GutenbergCatalogOptions>()
            .Bind(configuration.GetSection(GutenbergCatalogOptions.SectionName))
            .Validate(options => Uri.TryCreate(options.ArchiveUrl, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps,
                $"{GutenbergCatalogOptions.SectionName}:ArchiveUrl must be an HTTPS URL.")
            .Validate(options => Uri.TryCreate(options.RecentUpdatesFeedUrl, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps,
                $"{GutenbergCatalogOptions.SectionName}:RecentUpdatesFeedUrl must be an HTTPS URL.")
            .Validate(options => Uri.TryCreate(options.EbookRdfBaseUrl, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps,
                $"{GutenbergCatalogOptions.SectionName}:EbookRdfBaseUrl must be an HTTPS URL.")
            .Validate(options => options.ArchiveUrls.All(IsHttpsUrl),
                $"{GutenbergCatalogOptions.SectionName}:FallbackArchiveUrls must all be HTTPS URLs.")
            .Validate(options => options.RecentUpdatesFeedUrls.All(IsHttpsUrl),
                $"{GutenbergCatalogOptions.SectionName}:FallbackRecentUpdatesFeedUrls must all be HTTPS URLs.")
            .Validate(options => options.EbookRdfBaseUrls.All(IsHttpsUrl),
                $"{GutenbergCatalogOptions.SectionName}:FallbackEbookRdfBaseUrls must all be HTTPS URLs.")
            .Validate(options => options.SourceResponseTimeout >= TimeSpan.FromSeconds(5) &&
                options.SourceResponseTimeout <= TimeSpan.FromMinutes(10),
                $"{GutenbergCatalogOptions.SectionName}:SourceResponseTimeout must be between five seconds and ten minutes.")
            .Validate(options => options.SyncHourEastern is >= 0 and <= 23,
                $"{GutenbergCatalogOptions.SectionName}:SyncHourEastern must be between 0 and 23.")
            .Validate(options => options.BatchSize is >= 100 and <= 5_000,
                $"{GutenbergCatalogOptions.SectionName}:BatchSize must be between 100 and 5000.")
            .Validate(options => options.ImportMaxAttempts is >= 1 and <= 5,
                $"{GutenbergCatalogOptions.SectionName}:ImportMaxAttempts must be between 1 and 5.")
            .Validate(options => options.ImportRetryDelay >= TimeSpan.Zero && options.ImportRetryDelay <= TimeSpan.FromMinutes(5),
                $"{GutenbergCatalogOptions.SectionName}:ImportRetryDelay must be between zero and five minutes.")
            .Validate(options => options.MaximumIncrementalGapHours is >= 25 and <= 168,
                $"{GutenbergCatalogOptions.SectionName}:MaximumIncrementalGapHours must be between 25 and 168.")
            .ValidateOnStart();
        var mirrorOptions = new GutenbergMirrorOptions();
        configuration.GetSection(GutenbergMirrorOptions.SectionName).Bind(mirrorOptions);
        if (mirrorOptions.BaseUris.Count < 2 || mirrorOptions.BaseUris.Any(uri =>
                !Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || parsed.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"{GutenbergMirrorOptions.SectionName}:BaseUris must contain at least two HTTPS mirror URLs.");
        }
        services.AddSingleton(mirrorOptions);
        services.AddScoped<IGutenbergCatalog, GutenbergCatalogRepository>();
        services.AddScoped<IGutenbergCatalogSynchronizer>(services => services.GetRequiredService<GutenbergCatalogSynchronizer>());
        services.AddScoped<IGutenbergCatalogMaintenance, GutenbergCatalogMaintenance>();
        services.AddSingleton<IGutenbergFileResolver, GutenbergFileResolver>();
        services.AddSingleton(TimeProvider.System);
        services.AddHttpClient<GutenbergCatalogSynchronizer>(client =>
        {
            client.Timeout = TimeSpan.FromMinutes(15);
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FamilyLibrarian", "0.1"));
        });
        services.AddHttpClient<GutenbergProvider>(client =>
        {
            client.Timeout = TimeSpan.FromMinutes(5);
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FamilyLibrarian", "0.1"));
        });
        services.AddTransient<IDirectAcquisitionProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<GutenbergProvider>());
        services.AddTransient<IAutomaticDirectAcquisitionProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<GutenbergProvider>());

        services.AddSingleton<LibriVoxRequestThrottle>();
        services.AddHttpClient<LibriVoxApiClient>(client =>
        {
            client.BaseAddress = new Uri("https://librivox.org/");
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FamilyLibrarian", "0.1"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        });
        services.AddHttpClient<LibriVoxProvider>(client =>
        {
            client.Timeout = TimeSpan.FromMinutes(30);
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FamilyLibrarian", "0.1"));
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        });
        services.AddTransient<IDirectAcquisitionProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<LibriVoxProvider>());
        services.AddTransient<IAutomaticDirectAcquisitionProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<LibriVoxProvider>());

        // Publishing destinations (M12): CWA (ebook library, ingest folder) and
        // Audiobookshelf (audiobook delivery, upload API). Neither is a metadata
        // provider, so neither goes through ProviderRegistry/ProviderSetting —
        // each has its own purpose-built, multi-field settings entity.
        services.AddScoped<ICwaSettingsStore, CwaSettingsStore>();
        services.AddScoped<IAudiobookshelfSettingsStore, AudiobookshelfSettingsStore>();
        services.AddScoped<ILibraryImportRepository, LibraryImportRepository>();
        services.AddScoped<IAudiobookshelfDeliveryRepository, AudiobookshelfDeliveryRepository>();
        services.AddScoped<IDeliveryTargetRepository, DeliveryTargetRepository>();
        services.AddScoped<IDeliveryAttemptRepository, DeliveryAttemptRepository>();
        services.AddScoped<IWorkLookup, WorkLookup>();

        // Shared identity-matching core: CWA, Audiobookshelf, Gutenberg
        // discovery, and EPUB package validation use one deterministic policy
        // to decide "is this candidate the requested book." Swapping
        // IAmbiguityResolver for a real implementation later upgrades both
        // destinations at once.
        services.AddSingleton<IBookMatcher, DeterministicBookMatcher>();
        services.AddSingleton<IAmbiguityResolver, NoOpAmbiguityResolver>();
        services.AddSingleton<IBookMatchService, BookMatchService>();

        services.AddScoped<ICwaIngestTransportFactory, CwaIngestTransportFactory>();
        services.AddScoped<ICwaCatalogClient, CwaCatalogClient>();
        services.AddScoped<ICwaConnectionTester, CwaConnectionTester>();
        services.AddHttpClient(CwaEreaderSessionClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddScoped<ICwaEreaderSessionClient, CwaEreaderSessionClient>();
        services.AddScoped<IEbookDeliveryProvider, CwaEreaderDeliveryProvider>();
        services.AddScoped<IAudiobookshelfApiClient, AudiobookshelfApiClient>();
        services.AddScoped<IAudiobookshelfConnectionTester, AudiobookshelfConnectionTester>();
        services.AddScoped<IAudiobookshelfLibraryDiscoveryClient, AudiobookshelfLibraryDiscoveryClient>();

        services.AddScoped<CwaSettingsService>();
        services.AddScoped<AudiobookshelfSettingsService>();
        services.AddScoped<CwaPublishingService>();
        // One publisher per asset or bundle across every host sharing the database: a free lease proves an "uploading" delivery abandoned.
        services.AddSingleton<IPublishLeaseProvider>(_ => new PostgresPublishLeaseProvider(connectionString));
        services.AddScoped<AudiobookshelfPublishingService>();
        services.AddScoped<MediaAssetPublishingCoordinator>();
        services.AddScoped<PublishingQueueService>();
        services.AddScoped<IPublishingHistoryIndex, PublishingHistoryIndex>();
        services.AddScoped<PublishingHistoryService>();

        // Owned-library detection (M11): reuses the same CWA/Audiobookshelf
        // read primitives the publishing services use to verify a handoff, now
        // for "does the household already have this" instead.
        services.AddScoped<IOwnedLibraryProvider, CwaOwnedLibraryProvider>();
        services.AddScoped<IOwnedLibraryProvider, AudiobookshelfOwnedLibraryProvider>();

        // Search-result availability badges: the same owned-library/direct
        // -acquisition providers above, plus external providers, checked
        // directly from a raw catalog candidate's title/author/ISBNs instead
        // of a persisted Work.
        // Re-verifies an external provider's own claimed title/author against
        // the request's identity via the same IBookMatchService/IBookMatcher
        // singletons above -- stateless itself, so a singleton too.
        services.AddSingleton<ExternalProviderMatchVerifier>();
        // Singleton so concurrent availability runs (one per search result)
        // share one provider call per identical book/media-type search.
        services.AddSingleton<ExternalSearchCoalescer>();
        services.AddScoped<ExternalCandidateAvailabilityChecker>();
        services.AddScoped<ICandidateAvailabilityService, CandidateAvailabilityService>();

        // Acquisition policy engine (M11): ranks whatever FulfillmentOptions the
        // providers above already returned. Both the profile list and the
        // ranking logic are stateless/hardcoded, so they're singletons.
        services.AddSingleton<IPolicyProfileRegistry, PolicyProfileRegistry>();
        services.AddSingleton<IPolicyRanker, PolicyRanker>();
        services.AddScoped<IAcquisitionPolicySettingsStore, AcquisitionPolicySettingsStore>();
        services.AddScoped<AcquisitionPolicyService>();

        // External-provider protocol (M13): a registered provider is a
        // multi-row, admin-added registration (unlike ProviderRegistry's
        // hardcoded allowlist), so it has its own store/service rather than
        // widening ProviderSetting.
        services.AddScoped<IExternalProviderStore, ExternalProviderStore>();
        services.AddScoped<IExternalProviderClient, ExternalProviderClient>();
        services.AddScoped<IProviderRemoteViewClient, ProviderRemoteViewClient>();
        services.AddScoped<ProviderRemoteViewBrokerService>();
        services.AddScoped<ExternalProviderAdminService>();


        services.AddScoped<SettingsBackupService>();

        return services;
    }

    private static bool IsHttpsUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}
