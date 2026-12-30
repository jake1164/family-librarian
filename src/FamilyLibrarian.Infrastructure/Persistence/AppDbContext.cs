using System.Text.Json;
using FamilyLibrarian.Infrastructure.Identity;
using FamilyLibrarian.Infrastructure.Gutenberg;
using FamilyLibrarian.Domain.Accounts;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Domain.Catalog;
using FamilyLibrarian.Domain.Communications;
using FamilyLibrarian.Domain.Conversation;
using FamilyLibrarian.Domain.DecisionCapture;
using FamilyLibrarian.Domain.ModelGateway;
using FamilyLibrarian.Domain.ModelTesting;
using FamilyLibrarian.Domain.Delivery;
using FamilyLibrarian.Domain.Feedback;
using FamilyLibrarian.Domain.Following;
using FamilyLibrarian.Domain.Notifications;
using FamilyLibrarian.Domain.Policy;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Domain.Publishing;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Domain.Evidence;
using FamilyLibrarian.Domain.Security;
using FamilyLibrarian.Domain.Setup;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace FamilyLibrarian.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options), IDataProtectionKeyContext
{
    // Backs `PersistKeysToDbContext<AppDbContext>` (see DependencyInjection).
    // Without it the key ring lands in ~/.aspnet/DataProtection-Keys, which is
    // inside the container's own filesystem and dies with the container.
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<Author> Authors => Set<Author>();

    public DbSet<Work> Works => Set<Work>();

    public DbSet<Edition> Editions => Set<Edition>();

    public DbSet<Series> Series => Set<Series>();

    public DbSet<SeriesEntry> SeriesEntries => Set<SeriesEntry>();

    public DbSet<ExternalReference> ExternalReferences => Set<ExternalReference>();

    public DbSet<SourceObservation> SourceObservations => Set<SourceObservation>();

    public DbSet<MetadataClaim> MetadataClaims => Set<MetadataClaim>();

    public DbSet<ProviderSetting> ProviderSettings => Set<ProviderSetting>();

    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    public DbSet<Invitation> Invitations => Set<Invitation>();

    public DbSet<BookRequest> BookRequests => Set<BookRequest>();

    public DbSet<RequestFormat> RequestFormats => Set<RequestFormat>();
    public DbSet<RequesterAcquisitionPreference> RequesterAcquisitionPreferences => Set<RequesterAcquisitionPreference>();

    public DbSet<RequestStatusHistory> RequestStatusHistory => Set<RequestStatusHistory>();

    public DbSet<RequestReviewCandidate> RequestReviewCandidates => Set<RequestReviewCandidate>();

    public DbSet<DeclinedRequestCandidate> DeclinedRequestCandidates => Set<DeclinedRequestCandidate>();

    public DbSet<NotificationEvent> NotificationEvents => Set<NotificationEvent>();

    public DbSet<NotificationReceipt> NotificationReceipts => Set<NotificationReceipt>();

    public DbSet<SmtpSettings> SmtpSettings => Set<SmtpSettings>();

    public DbSet<OutboundCommunication> OutboundCommunications => Set<OutboundCommunication>();

    public DbSet<OutboundCommunicationDelivery> OutboundCommunicationDeliveries => Set<OutboundCommunicationDelivery>();

    public DbSet<MatrixSettings> MatrixSettings => Set<MatrixSettings>();

    public DbSet<UserMatrixDestination> UserMatrixDestinations => Set<UserMatrixDestination>();

    public DbSet<ModelTestSettings> ModelTestSettingsRows => Set<ModelTestSettings>();

    public DbSet<ModelGatewaySettings> ModelGatewaySettingsRows => Set<ModelGatewaySettings>();

    public DbSet<ModelUsageRecord> ModelUsageRecords => Set<ModelUsageRecord>();

    public DbSet<SemanticFinding> SemanticFindings => Set<SemanticFinding>();

    public DbSet<ModelUsageRollup> ModelUsageRollups => Set<ModelUsageRollup>();

    public DbSet<DecisionSnapshot> DecisionSnapshots => Set<DecisionSnapshot>();

    public DbSet<DecisionCall> DecisionCalls => Set<DecisionCall>();

    public DbSet<DecisionOutcome> DecisionOutcomes => Set<DecisionOutcome>();

    public DbSet<CandidateLink> CandidateLinks => Set<CandidateLink>();

    public DbSet<StoredConversationSession> ConversationSessions => Set<StoredConversationSession>();

    public DbSet<ProcessedConversationEvent> ProcessedConversationEvents => Set<ProcessedConversationEvent>();

    public DbSet<ConversationRequestKey> ConversationRequestKeys => Set<ConversationRequestKey>();

    public DbSet<ChatSettings> ChatSettings => Set<ChatSettings>();

    public DbSet<UserWorkFeedback> UserWorkFeedback => Set<UserWorkFeedback>();

    public DbSet<Follow> Follows => Set<Follow>();

    public DbSet<AcquisitionJob> AcquisitionJobs => Set<AcquisitionJob>();

    public DbSet<AcquisitionCandidate> AcquisitionCandidates => Set<AcquisitionCandidate>();

    public DbSet<ProviderAcquisitionJob> ProviderAcquisitionJobs => Set<ProviderAcquisitionJob>();

    public DbSet<SupervisedSearch> SupervisedSearches => Set<SupervisedSearch>();

    public DbSet<ProviderJobEventRecord> ProviderJobEvents => Set<ProviderJobEventRecord>();

    public DbSet<ProviderAcquisitionJobOutput> ProviderAcquisitionJobOutputs => Set<ProviderAcquisitionJobOutput>();

    public DbSet<ProviderAttempt> ProviderAttempts => Set<ProviderAttempt>();
    public DbSet<SearchVariantAttempt> SearchVariantAttempts => Set<SearchVariantAttempt>();

    public DbSet<ProviderInteractionClaim> ProviderInteractionClaims => Set<ProviderInteractionClaim>();

    public DbSet<ProviderInteractionAlert> ProviderInteractionAlerts => Set<ProviderInteractionAlert>();

    public DbSet<LibraryUpgrade> LibraryUpgrades => Set<LibraryUpgrade>();

    public DbSet<LibraryUpgradeSettings> LibraryUpgradeSettings => Set<LibraryUpgradeSettings>();

    public DbSet<MaintenanceSettings> MaintenanceSettings => Set<MaintenanceSettings>();

    public DbSet<AcquisitionControlSettings> AcquisitionControlSettings => Set<AcquisitionControlSettings>();

    public DbSet<UserAcquisitionAllowance> UserAcquisitionAllowances => Set<UserAcquisitionAllowance>();

    public DbSet<AcquisitionCharge> AcquisitionCharges => Set<AcquisitionCharge>();

    public DbSet<ProviderInteractionAlertRecipient> ProviderInteractionAlertRecipients => Set<ProviderInteractionAlertRecipient>();

    public DbSet<MediaAsset> MediaAssets => Set<MediaAsset>();

    public DbSet<SecurityEvaluation> SecurityEvaluations => Set<SecurityEvaluation>();

    public DbSet<ArtifactEvidence> ArtifactEvidenceItems => Set<ArtifactEvidence>();

    public DbSet<CwaSettings> CwaSettings => Set<CwaSettings>();

    public DbSet<AudiobookshelfSettings> AudiobookshelfSettings => Set<AudiobookshelfSettings>();

    public DbSet<LibraryImport> LibraryImports => Set<LibraryImport>();

    public DbSet<AudiobookshelfDelivery> Deliveries => Set<AudiobookshelfDelivery>();

    public DbSet<DeliveryTarget> DeliveryTargets => Set<DeliveryTarget>();

    public DbSet<DeliveryAttempt> DeliveryAttempts => Set<DeliveryAttempt>();

    public DbSet<AcquisitionPolicySettings> AcquisitionPolicySettings => Set<AcquisitionPolicySettings>();

    public DbSet<SetupGuidanceSettings> SetupGuidanceSettings => Set<SetupGuidanceSettings>();

    public DbSet<OidcSettings> OidcSettings => Set<OidcSettings>();

    public DbSet<ProviderBrowserNetworkSettings> ProviderBrowserNetworks => Set<ProviderBrowserNetworkSettings>();

    public DbSet<ProviderBrowserLinkSettings> ProviderBrowserLinks => Set<ProviderBrowserLinkSettings>();

    public DbSet<ExternalProvider> ExternalProviders => Set<ExternalProvider>();


    internal DbSet<GutenbergCatalogBookEntity> GutenbergCatalogBooks => Set<GutenbergCatalogBookEntity>();

    internal DbSet<GutenbergCatalogPersonEntity> GutenbergCatalogPeople => Set<GutenbergCatalogPersonEntity>();

    internal DbSet<GutenbergCatalogLanguageEntity> GutenbergCatalogLanguages => Set<GutenbergCatalogLanguageEntity>();

    internal DbSet<GutenbergCatalogFormatEntity> GutenbergCatalogFormats => Set<GutenbergCatalogFormatEntity>();

    internal DbSet<GutenbergCatalogSyncStateEntity> GutenbergCatalogSyncStates => Set<GutenbergCatalogSyncStateEntity>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasDefaultSchema("identity");

        base.OnModelCreating(builder);

        builder.Entity<AppUser>(entity =>
        {
            entity.ToTable("users");
            entity.Property(user => user.DisplayName).HasMaxLength(256);
            // No HasDefaultValue: the column default existed only to backfill
            // rows that predated this column. Keeping it in the model makes EF
            // warn that it cannot tell a deliberate value from the CLR default,
            // and the application always sets Status explicitly anyway.
            entity.Property(user => user.Status)
                .HasColumnName("status")
                .HasConversion<string>()
                .HasMaxLength(32);
            entity.HasIndex(user => user.Status);
            entity.Property(user => user.AudiobookNarrationPreference)
                .HasColumnName("audiobook_narration_preference")
                .HasConversion<string>()
                .HasMaxLength(32);
            entity.Property(user => user.DefaultRequestFormat)
                .HasColumnName("default_request_format")
                .HasConversion<string>()
                .HasMaxLength(32);
            entity.Property(user => user.SetupWizardSeenAtUtc)
                .HasColumnName("setup_wizard_seen_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(user => user.SetupCompletedSteps).HasColumnName("setup_completed_steps");
            entity.Property(user => user.SetupSkippedSteps).HasColumnName("setup_skipped_steps");
            entity.Property(user => user.QuietHoursTimeZoneId).HasColumnName("quiet_hours_time_zone_id").HasMaxLength(64);
            entity.Property(user => user.QuietHoursStartMinute).HasColumnName("quiet_hours_start_minute");
            entity.Property(user => user.QuietHoursEndMinute).HasColumnName("quiet_hours_end_minute");
        });

        ConfigureInvitations(builder);

        builder.Entity<IdentityRole<Guid>>().ToTable("roles");

        builder.Entity<DataProtectionKey>().ToTable("data_protection_keys");

        ConfigureCatalog(builder);
        ConfigureRequests(builder);
        ConfigureNotifications(builder);
        ConfigureCommunications(builder);
        ConfigureFeedback(builder);
        ConfigureFollows(builder);
        ConfigureProviders(builder);
        ConfigureAcquisition(builder);
        ConfigureSecurity(builder);
        ConfigureAudit(builder);
        ConfigurePublishing(builder);
        ConfigureDelivery(builder);
        ConfigurePolicy(builder);
        ConfigureAuthentication(builder);
        ConfigureGutenbergCatalog(builder);
    }

    private static void ConfigureAuthentication(ModelBuilder builder)
    {
        builder.Entity<OidcSettings>(entity =>
        {
            entity.ToTable("oidc_settings", "identity");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.IsEnabled).HasColumnName("is_enabled");
            entity.Property(settings => settings.DisplayName).HasColumnName("display_name").HasMaxLength(128).IsRequired();
            entity.Property(settings => settings.Authority).HasColumnName("authority").HasMaxLength(512);
            entity.Property(settings => settings.ClientId).HasColumnName("client_id").HasMaxLength(256);
            entity.Property(settings => settings.ProtectedClientSecret).HasColumnName("protected_client_secret").HasMaxLength(2_048);
            entity.Property(settings => settings.ClientSecretFormatVersion).HasColumnName("client_secret_format_version");
            entity.Property(settings => settings.ClientSecretHint).HasColumnName("client_secret_hint").HasMaxLength(8);
            entity.Property(settings => settings.ClientSecretSetAtUtc).HasColumnName("client_secret_set_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Scopes).HasColumnName("scopes").HasMaxLength(512).IsRequired();
            entity.Property(settings => settings.MatchClaimName).HasColumnName("match_claim_name").HasMaxLength(128).IsRequired();
            entity.Property(settings => settings.AdminClaimName).HasColumnName("admin_claim_name").HasMaxLength(128);
            entity.Property(settings => settings.AdminClaimValues).HasColumnName("admin_claim_values").HasMaxLength(1_024);
            entity.Property(settings => settings.LocalLoginDisabled).HasColumnName("local_login_disabled");
            entity.Property(settings => settings.LastTestedAtUtc).HasColumnName("last_tested_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.LastTestSucceeded).HasColumnName("last_test_succeeded");
            entity.Property(settings => settings.LastTestMessage).HasColumnName("last_test_message").HasMaxLength(512);
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Version).HasColumnName("xmin").IsRowVersion();
        });
    }

    private static void ConfigureCommunications(ModelBuilder builder)
    {
        builder.Entity<SmtpSettings>(entity =>
        {
            entity.ToTable("smtp_settings", "communications");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.IsEnabled).HasColumnName("is_enabled");
            entity.Property(settings => settings.Host).HasColumnName("host").HasMaxLength(256);
            entity.Property(settings => settings.Port).HasColumnName("port");
            entity.Property(settings => settings.SecurityMode).HasColumnName("security_mode")
                .HasConversion<string>().HasMaxLength(32).HasDefaultValue(SmtpSecurityMode.StartTls);
            entity.Property(settings => settings.Username).HasColumnName("username").HasMaxLength(256);
            entity.Property(settings => settings.ProtectedPassword).HasColumnName("protected_password").HasMaxLength(2_048);
            entity.Property(settings => settings.PasswordFormatVersion).HasColumnName("password_format_version");
            entity.Property(settings => settings.PasswordSetAtUtc).HasColumnName("password_set_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.FromAddress).HasColumnName("from_address").HasMaxLength(320);
            entity.Property(settings => settings.FromName).HasColumnName("from_name").HasMaxLength(256);
            entity.Property(settings => settings.LastTestedAtUtc).HasColumnName("last_tested_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.LastTestSucceeded).HasColumnName("last_test_succeeded");
            entity.Property(settings => settings.LastTestMessage).HasColumnName("last_test_message").HasMaxLength(512);
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Version).HasColumnName("xmin").IsRowVersion();
        });

        builder.Entity<OutboundCommunication>(entity =>
        {
            entity.ToTable("outbound_communications", "communications");
            entity.HasKey(communication => communication.Id);
            // ValueGeneratedNever on every key in this aggregate. The application
            // assigns the GUIDs, and without this EF sees a child that already
            // carries a key, assumes it came from the database, and issues an
            // UPDATE for a row that does not exist yet.
            entity.Property(communication => communication.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(communication => communication.RecipientUserId).HasColumnName("recipient_user_id");
            entity.Property(communication => communication.CommunicationType).HasColumnName("communication_type").HasMaxLength(128).IsRequired();
            entity.Property(communication => communication.Subject).HasColumnName("subject").HasMaxLength(256);
            entity.Property(communication => communication.Body).HasColumnName("body").HasMaxLength(4_000).IsRequired();
            entity.Property(communication => communication.RelatedEntityType).HasColumnName("related_entity_type").HasMaxLength(128);
            entity.Property(communication => communication.RelatedEntityId).HasColumnName("related_entity_id");
            entity.Property(communication => communication.Link).HasColumnName("link").HasMaxLength(2_048);
            entity.Property(communication => communication.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(communication => communication.ProcessedAtUtc).HasColumnName("processed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(communication => communication.MatrixEventId).HasColumnName("matrix_event_id").HasMaxLength(255);

            // The dispatcher's poll loop scans for unprocessed rows in queue order.
            entity.HasIndex(communication => new { communication.ProcessedAtUtc, communication.CreatedAtUtc });

            entity.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(communication => communication.RecipientUserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(communication => communication.Deliveries)
                .WithOne(delivery => delivery.Communication)
                .HasForeignKey(delivery => delivery.OutboundCommunicationId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.Navigation(communication => communication.Deliveries).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        builder.Entity<OutboundCommunicationDelivery>(entity =>
        {
            entity.ToTable("outbound_communication_deliveries", "communications");
            entity.HasKey(delivery => delivery.Id);
            entity.Property(delivery => delivery.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(delivery => delivery.OutboundCommunicationId).HasColumnName("outbound_communication_id");
            entity.Property(delivery => delivery.ProviderId).HasColumnName("provider_id").HasMaxLength(64).IsRequired();
            entity.Property(delivery => delivery.Succeeded).HasColumnName("succeeded");
            entity.Property(delivery => delivery.Error).HasColumnName("error").HasMaxLength(1_024);
            entity.Property(delivery => delivery.AttemptedAtUtc).HasColumnName("attempted_at_utc").HasColumnType("timestamp with time zone");

            entity.HasIndex(delivery => new { delivery.OutboundCommunicationId, delivery.ProviderId });
        });

        builder.Entity<MatrixSettings>(entity =>
        {
            entity.ToTable("matrix_settings", "communications");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.IsEnabled).HasColumnName("is_enabled");
            entity.Property(settings => settings.HomeserverUrl).HasColumnName("homeserver_url").HasMaxLength(512);
            entity.Property(settings => settings.BotUserId).HasColumnName("bot_user_id").HasMaxLength(256);
            entity.Property(settings => settings.ProtectedAccessToken).HasColumnName("protected_access_token").HasMaxLength(2_048);
            entity.Property(settings => settings.AccessTokenFormatVersion).HasColumnName("access_token_format_version");
            entity.Property(settings => settings.AccessTokenSetAtUtc).HasColumnName("access_token_set_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.LastTestedAtUtc).HasColumnName("last_tested_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.LastTestSucceeded).HasColumnName("last_test_succeeded");
            entity.Property(settings => settings.LastTestMessage).HasColumnName("last_test_message").HasMaxLength(512);
            entity.Property(settings => settings.LastSyncToken).HasColumnName("last_sync_token").HasMaxLength(1_024);
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Version).HasColumnName("xmin").IsRowVersion();
        });

        builder.Entity<SetupGuidanceSettings>(entity =>
        {
            entity.ToTable("setup_guidance_settings", "communications");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.KindleSenderAddress).HasColumnName("kindle_sender_address")
                .HasMaxLength(Domain.Setup.SetupGuidanceSettings.MaxEmailLength);
            entity.Property(settings => settings.AmazonStoreDomain).HasColumnName("amazon_store_domain")
                .HasMaxLength(Domain.Setup.SetupGuidanceSettings.MaxStoreDomainLength);
            entity.Property(settings => settings.MessagingServerName).HasColumnName("messaging_server_name")
                .HasMaxLength(Domain.Setup.SetupGuidanceSettings.MaxServerNameLength);
            entity.Property(settings => settings.MessagingSignInInstructions)
                .HasColumnName("messaging_sign_in_instructions")
                .HasMaxLength(Domain.Setup.SetupGuidanceSettings.MaxInstructionsLength);
            entity.Property(settings => settings.MessagingHelpUrl).HasColumnName("messaging_help_url")
                .HasMaxLength(Domain.Setup.SetupGuidanceSettings.MaxUrlLength);
            entity.Property(settings => settings.MessagingWebAppUrl).HasColumnName("messaging_web_app_url")
                .HasMaxLength(Domain.Setup.SetupGuidanceSettings.MaxUrlLength);
            entity.Property(settings => settings.ShowElementHelp).HasColumnName("show_element_help");
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Version).HasColumnName("xmin").IsRowVersion();
        });

        builder.Entity<UserMatrixDestination>(entity =>
        {
            entity.ToTable("user_matrix_destinations", "communications");
            entity.HasKey(destination => destination.Id);
            entity.Property(destination => destination.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(destination => destination.UserId).HasColumnName("user_id");
            entity.Property(destination => destination.MatrixUserId).HasColumnName("matrix_user_id").HasMaxLength(256);
            entity.Property(destination => destination.RoomId).HasColumnName("room_id").HasMaxLength(256);
            entity.Property(destination => destination.VerificationCode).HasColumnName("verification_code").HasMaxLength(16);
            entity.Property(destination => destination.VerificationRequestedAtUtc).HasColumnName("verification_requested_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(destination => destination.VerifiedAtUtc).HasColumnName("verified_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(destination => destination.CreatedAtUtc).HasColumnName("created_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(destination => destination.UpdatedAtUtc).HasColumnName("updated_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(destination => destination.Version).HasColumnName("xmin").IsRowVersion();

            entity.HasIndex(destination => destination.UserId).IsUnique();
            // The inbound router's per-message lookup key -- a room can only ever
            // belong to one destination, since the bot creates one DM room per link.
            entity.HasIndex(destination => destination.RoomId).IsUnique().HasFilter("room_id IS NOT NULL");

            entity.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(destination => destination.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ModelTestSettings>(entity =>
        {
            entity.ToTable("model_test_settings", "integrations");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.IsEnabled).HasColumnName("is_enabled");
            entity.Property(settings => settings.EndpointUrl).HasColumnName("endpoint_url").HasMaxLength(ModelTestSettings.MaxEndpointLength);
            entity.Property(settings => settings.ProtectedApiKey).HasColumnName("protected_api_key");
            entity.Property(settings => settings.ApiKeyFormatVersion).HasColumnName("api_key_format_version");
            entity.Property(settings => settings.ApiKeySetAtUtc).HasColumnName("api_key_set_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.PrimaryModel).HasColumnName("primary_model").HasMaxLength(ModelTestSettings.MaxModelNameLength);
            entity.Property(settings => settings.ComparisonModel).HasColumnName("comparison_model").HasMaxLength(ModelTestSettings.MaxModelNameLength);
            entity.Property(settings => settings.CloudModel).HasColumnName("cloud_model").HasMaxLength(ModelTestSettings.MaxModelNameLength);
            entity.Property(settings => settings.AllowCloud).HasColumnName("allow_cloud");
            entity.Property(settings => settings.TimeoutSeconds).HasColumnName("timeout_seconds");
            entity.Property(settings => settings.MaxOutputTokens).HasColumnName("max_output_tokens");
            entity.Property(settings => settings.Reasoning).HasColumnName("reasoning_mode").HasConversion<string>().HasMaxLength(16);
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Version).HasColumnName("xmin").IsRowVersion();
        });

        builder.Entity<ModelGatewaySettings>(entity =>
        {
            entity.ToTable("model_gateway_settings", "integrations");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.IsEnabled).HasColumnName("is_enabled");
            entity.Property(settings => settings.EndpointUrl).HasColumnName("endpoint_url").HasMaxLength(ModelGatewaySettings.MaxEndpointLength);
            entity.Property(settings => settings.ProtectedApiKey).HasColumnName("protected_api_key");
            entity.Property(settings => settings.ApiKeyFormatVersion).HasColumnName("api_key_format_version");
            entity.Property(settings => settings.ApiKeySetAtUtc).HasColumnName("api_key_set_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.AllowCloud).HasColumnName("allow_cloud");
            entity.Property(settings => settings.AllowCloudExcerpts).HasColumnName("allow_cloud_excerpts").HasDefaultValue(false);
            entity.Property(settings => settings.AllowModelHoldRelease).HasColumnName("allow_model_hold_release").HasDefaultValue(false);
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Version).HasColumnName("xmin").IsRowVersion();
            entity.Ignore(settings => settings.HasApiKey);
            entity.Ignore(settings => settings.Limits);
            var defaults = ModelExecutionLimits.Default;
            entity.Property(settings => settings.TimeoutSeconds).HasColumnName("timeout_seconds").HasDefaultValue(defaults.TimeoutSeconds);
            entity.Property(settings => settings.MaxInputCharacters).HasColumnName("max_input_characters").HasDefaultValue(defaults.MaxInputCharacters);
            // Preserve the migrated database default; new settings explicitly use the current domain default.
            entity.Property(settings => settings.MaxOutputTokens).HasColumnName("max_output_tokens").HasDefaultValue(512);
            entity.Property(settings => settings.MaxConcurrentCalls).HasColumnName("max_concurrent_calls").HasDefaultValue(defaults.MaxConcurrentCalls);
            entity.Property(settings => settings.CloudDailyRequests).HasColumnName("cloud_daily_requests").HasDefaultValue(defaults.CloudDailyRequests);
            entity.Property(settings => settings.CloudDailyTokens).HasColumnName("cloud_daily_tokens").HasDefaultValue(defaults.CloudDailyTokens);
            entity.Property(settings => settings.InteractiveUserDailyRequests).HasColumnName("interactive_user_daily_requests").HasDefaultValue(defaults.Interactive.UserDailyRequests);
            entity.Property(settings => settings.InteractiveUserDailyTokens).HasColumnName("interactive_user_daily_tokens").HasDefaultValue(defaults.Interactive.UserDailyTokens);
            entity.Property(settings => settings.InteractiveInstallationDailyRequests).HasColumnName("interactive_installation_daily_requests").HasDefaultValue(defaults.Interactive.InstallationDailyRequests);
            entity.Property(settings => settings.InteractiveInstallationDailyTokens).HasColumnName("interactive_installation_daily_tokens").HasDefaultValue(defaults.Interactive.InstallationDailyTokens);
            entity.Property(settings => settings.BackgroundUserDailyRequests).HasColumnName("background_user_daily_requests").HasDefaultValue(defaults.Background.UserDailyRequests);
            entity.Property(settings => settings.BackgroundUserDailyTokens).HasColumnName("background_user_daily_tokens").HasDefaultValue(defaults.Background.UserDailyTokens);
            entity.Property(settings => settings.BackgroundInstallationDailyRequests).HasColumnName("background_installation_daily_requests").HasDefaultValue(defaults.Background.InstallationDailyRequests);
            entity.Property(settings => settings.BackgroundInstallationDailyTokens).HasColumnName("background_installation_daily_tokens").HasDefaultValue(defaults.Background.InstallationDailyTokens);
            // Decision capture (A6-TUNER-C1): decisions are saved by default after an upgrade; chat messages are not.
            entity.Ignore(settings => settings.CaptureLimits);
            entity.Property(settings => settings.DecisionCaptureEnabled).HasColumnName("decision_capture_enabled").HasDefaultValue(true);
            entity.Property(settings => settings.ChatCaptureEnabled).HasColumnName("chat_capture_enabled").HasDefaultValue(false);
            entity.Property(settings => settings.CaptureSnapshotsPerRole).HasColumnName("capture_snapshots_per_role").HasDefaultValue(DecisionCaptureLimits.DefaultSnapshotsPerRole);
            entity.Property(settings => settings.CaptureUnlabeledSnapshotDays).HasColumnName("capture_unlabeled_snapshot_days").HasDefaultValue(DecisionCaptureLimits.DefaultUnlabeledSnapshotDays);
            entity.Property(settings => settings.CaptureLabeledSnapshotDays).HasColumnName("capture_labeled_snapshot_days");
            entity.Property(settings => settings.CaptureCallsPerSnapshot).HasColumnName("capture_calls_per_snapshot").HasDefaultValue(DecisionCaptureLimits.DefaultCallsPerSnapshot);
            entity.Property(settings => settings.CaptureFindingsDays).HasColumnName("capture_findings_days").HasDefaultValue(DecisionCaptureLimits.DefaultFindingsDays);
            entity.HasMany(settings => settings.Roles).WithOne().HasForeignKey(role => role.SettingsId).OnDelete(DeleteBehavior.Cascade);
            entity.Navigation(settings => settings.Roles).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        builder.Entity<ModelRoleSetting>(entity =>
        {
            entity.ToTable("model_role_settings", "integrations");
            entity.HasKey(role => new { role.SettingsId, role.Role });
            entity.Property(role => role.SettingsId).HasColumnName("settings_id");
            entity.Property(role => role.Role).HasColumnName("role").HasConversion<string>().HasMaxLength(48);
            entity.Property(role => role.IsEnabled).HasColumnName("is_enabled");
            entity.Property(role => role.Placement).HasColumnName("placement").HasConversion<string>().HasMaxLength(16);
            entity.Property(role => role.LocalModel).HasColumnName("local_model").HasMaxLength(ModelGatewaySettings.MaxModelNameLength);
            entity.Property(role => role.CloudModel).HasColumnName("cloud_model").HasMaxLength(ModelGatewaySettings.MaxModelNameLength);
            entity.Property(role => role.Reasoning).HasColumnName("reasoning_mode").HasConversion<string>().HasMaxLength(16);
            entity.Ignore(role => role.ActiveModel);
        });

        builder.Entity<ModelUsageRecord>(entity =>
        {
            entity.ToTable("model_usage_ledger", "integrations");
            entity.HasKey(record => record.Id);
            entity.Property(record => record.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(record => record.Role).HasColumnName("role").HasConversion<string>().HasMaxLength(48);
            entity.Property(record => record.BudgetClass).HasColumnName("budget_class").HasConversion<string>().HasMaxLength(32);
            entity.Property(record => record.UserId).HasColumnName("user_id");
            entity.Property(record => record.Model).HasColumnName("model").HasMaxLength(ModelGatewaySettings.MaxModelNameLength);
            entity.Property(record => record.IsCloud).HasColumnName("is_cloud");
            entity.Property(record => record.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(32);
            entity.Property(record => record.FailureReason).HasColumnName("failure_reason").HasConversion<string>().HasMaxLength(32);
            entity.Property(record => record.MediaAssetId).HasColumnName("media_asset_id");
            entity.Property(record => record.WorkflowEffects).HasColumnName("workflow_effects");
            entity.Property(record => record.OccurredAtUtc).HasColumnName("occurred_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(record => record.LatencyMilliseconds).HasColumnName("latency_ms");
            entity.Property(record => record.ReportedPromptTokens).HasColumnName("reported_prompt_tokens");
            entity.Property(record => record.ReportedCompletionTokens).HasColumnName("reported_completion_tokens");
            entity.Property(record => record.ReportedTotalTokens).HasColumnName("reported_total_tokens");
            entity.Property(record => record.ChargedTokens).HasColumnName("charged_tokens");
            entity.Property(record => record.UsageEstimated).HasColumnName("usage_estimated");
            entity.HasIndex(record => record.OccurredAtUtc);
            entity.HasIndex(record => new { record.UserId, record.OccurredAtUtc });
        });

        // Weekly counts that outlive the usage ledger's 90-day prune (A6-TUNER-C1-d step 3). Counts only.
        builder.Entity<ModelUsageRollup>(entity =>
        {
            entity.ToTable("model_usage_rollups", "integrations");
            entity.HasKey(rollup => rollup.Id);
            entity.Property(rollup => rollup.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(rollup => rollup.WeekStartUtc).HasColumnName("week_start_utc").HasColumnType("timestamp with time zone");
            entity.Property(rollup => rollup.Role).HasColumnName("role").HasConversion<string>().HasMaxLength(48);
            entity.Property(rollup => rollup.Model).HasColumnName("model").HasMaxLength(ModelGatewaySettings.MaxModelNameLength);
            entity.Property(rollup => rollup.IsCloud).HasColumnName("is_cloud");
            entity.Property(rollup => rollup.OpportunityFlags).HasColumnName("opportunity_flags");
            entity.Property(rollup => rollup.Calls).HasColumnName("calls");
            entity.Property(rollup => rollup.AcceptedReplies).HasColumnName("accepted_replies");
            entity.Property(rollup => rollup.RejectedReplies).HasColumnName("rejected_replies");
            entity.Property(rollup => rollup.ProviderErrors).HasColumnName("provider_errors");
            entity.Property(rollup => rollup.CancelledCalls).HasColumnName("cancelled_calls");
            entity.Property(rollup => rollup.UnclassifiedCalls).HasColumnName("unclassified_calls");
            entity.Property(rollup => rollup.ActionCalls).HasColumnName("action_calls");
            entity.Property(rollup => rollup.NoChangeCalls).HasColumnName("no_change_calls");
            entity.Property(rollup => rollup.AbstainedCalls).HasColumnName("abstained_calls");
            entity.Property(rollup => rollup.AdvisoryCalls).HasColumnName("advisory_calls");
            entity.Property(rollup => rollup.ReportedTokens).HasColumnName("reported_tokens");
            entity.Property(rollup => rollup.CallsWithoutUsage).HasColumnName("calls_without_usage");
            entity.Property(rollup => rollup.LatencyMillisecondsSum).HasColumnName("latency_ms_sum");
            entity.Property(rollup => rollup.LatencyMillisecondsMax).HasColumnName("latency_ms_max");
            entity.Property(rollup => rollup.LatencyCalls).HasColumnName("latency_calls");
            entity.Property(rollup => rollup.LatencyP95Milliseconds).HasColumnName("latency_p95_ms");
            entity.Property(rollup => rollup.DownstreamPositive).HasColumnName("downstream_positive");
            entity.Property(rollup => rollup.DownstreamNegative).HasColumnName("downstream_negative");
            entity.HasIndex(rollup => new { rollup.WeekStartUtc, rollup.Role, rollup.Model, rollup.IsCloud, rollup.OpportunityFlags }).IsUnique();
        });

        builder.Entity<SemanticFinding>(entity =>
        {
            entity.ToTable("semantic_findings", "evidence");
            entity.HasKey(finding => finding.Id);
            entity.Property(finding => finding.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(finding => finding.ModelUsageRecordId).HasColumnName("model_usage_record_id");
            entity.Property(finding => finding.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
            entity.Property(finding => finding.SubjectReference).HasColumnName("subject_reference").HasMaxLength(SemanticFinding.MaxReferenceLength);
            entity.Property(finding => finding.RequestId).HasColumnName("request_id");
            entity.Property(finding => finding.ProviderId).HasColumnName("provider_id").HasMaxLength(64);
            entity.Property(finding => finding.SchemaId).HasColumnName("schema_id").HasMaxLength(64);
            entity.Property(finding => finding.EvidenceDigest).HasColumnName("evidence_digest").HasMaxLength(64);
            entity.Property(finding => finding.DeterministicDecision).HasColumnName("deterministic_decision").HasMaxLength(48);
            entity.Property(finding => finding.Role).HasColumnName("role").HasConversion<string>().HasMaxLength(48);
            entity.Property(finding => finding.Model).HasColumnName("model").HasMaxLength(ModelGatewaySettings.MaxModelNameLength);
            entity.Property(finding => finding.IsCloud).HasColumnName("is_cloud");
            entity.Property(finding => finding.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(32);
            entity.Property(finding => finding.Verdict).HasColumnName("verdict").HasMaxLength(32);
            entity.Property(finding => finding.ClaimsJson).HasColumnName("claims_json").HasMaxLength(SemanticFinding.MaxClaimsJsonLength);
            entity.Property(finding => finding.FailureDetail).HasColumnName("failure_detail").HasMaxLength(SemanticFinding.MaxDetailLength);
            entity.Property(finding => finding.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Ignore(finding => finding.IsUsable);
            entity.Ignore(finding => finding.IsReusable);
            entity.HasIndex(finding => new { finding.Kind, finding.EvidenceDigest, finding.CreatedAtUtc });
            entity.HasIndex(finding => finding.RequestId);
        });

        // Decision capture (A6-TUNER-C1). Allow-listed snapshots, the calls made against them and the facts observed afterwards.
        // Request and user deletion cascades so a future deletion feature cannot leave snapshots behind; assets are kept, so the
        // asset id is a plain column. The usage ledger prunes at 90 days, so call rows carry its id without a foreign key.
        builder.Entity<DecisionSnapshot>(entity =>
        {
            entity.ToTable("decision_snapshots", "tuning");
            entity.HasKey(snapshot => snapshot.Id);
            entity.Property(snapshot => snapshot.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(snapshot => snapshot.Role).HasColumnName("role").HasConversion<string>().HasMaxLength(48);
            entity.Property(snapshot => snapshot.SchemaVersion).HasColumnName("schema_version");
            entity.Property(snapshot => snapshot.SubjectReference).HasColumnName("subject_reference").HasMaxLength(DecisionSnapshot.MaxReferenceLength);
            entity.Property(snapshot => snapshot.SnapshotDigest).HasColumnName("snapshot_digest").HasMaxLength(DecisionSnapshot.MaxDigestLength);
            entity.Property(snapshot => snapshot.SnapshotJson).HasColumnName("snapshot_json").HasMaxLength(DecisionCaptureLimits.MaxSnapshotBytes);
            entity.Property(snapshot => snapshot.RequestId).HasColumnName("request_id");
            entity.Property(snapshot => snapshot.UserId).HasColumnName("user_id");
            entity.Property(snapshot => snapshot.MediaAssetId).HasColumnName("media_asset_id");
            entity.Property(snapshot => snapshot.ExcerptsInvolved).HasColumnName("excerpts_involved");
            entity.Property(snapshot => snapshot.FirstSeenAtUtc).HasColumnName("first_seen_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(snapshot => snapshot.LastSeenAtUtc).HasColumnName("last_seen_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(snapshot => snapshot.TimesSeen).HasColumnName("times_seen");
            entity.Property(snapshot => snapshot.StaleReason).HasColumnName("stale_reason").HasMaxLength(DecisionSnapshot.MaxStaleReasonLength);
            entity.HasIndex(snapshot => new { snapshot.Role, snapshot.SchemaVersion, snapshot.SubjectReference, snapshot.SnapshotDigest }).IsUnique();
            entity.HasIndex(snapshot => new { snapshot.Role, snapshot.LastSeenAtUtc });
            entity.HasIndex(snapshot => snapshot.RequestId);
            entity.HasIndex(snapshot => snapshot.UserId);
            entity.HasOne<BookRequest>().WithMany().HasForeignKey(snapshot => snapshot.RequestId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<AppUser>().WithMany().HasForeignKey(snapshot => snapshot.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<DecisionCall>(entity =>
        {
            entity.ToTable("decision_calls", "tuning");
            entity.HasKey(call => call.Id);
            entity.Property(call => call.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(call => call.SnapshotId).HasColumnName("snapshot_id");
            entity.Property(call => call.ModelUsageRecordId).HasColumnName("model_usage_record_id");
            entity.Property(call => call.SemanticFindingId).HasColumnName("semantic_finding_id");
            entity.Property(call => call.SettingsId).HasColumnName("settings_id");
            entity.Property(call => call.Placement).HasColumnName("placement").HasConversion<string>().HasMaxLength(16);
            entity.Property(call => call.ModelAlias).HasColumnName("model_alias").HasMaxLength(ModelGatewaySettings.MaxModelNameLength);
            entity.Property(call => call.ReportedModel).HasColumnName("reported_model").HasMaxLength(ModelGatewaySettings.MaxModelNameLength);
            entity.Property(call => call.Reasoning).HasColumnName("reasoning_mode").HasConversion<string>().HasMaxLength(16);
            entity.Property(call => call.RenderedMessagesHash).HasColumnName("rendered_messages_hash").HasMaxLength(DecisionCall.MaxHashLength);
            entity.Property(call => call.ParserVersion).HasColumnName("parser_version").HasMaxLength(64);
            entity.Property(call => call.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(32);
            entity.Property(call => call.FailureReason).HasColumnName("failure_reason").HasConversion<string>().HasMaxLength(32);
            entity.Property(call => call.Answer).HasColumnName("answer").HasMaxLength(DecisionCall.MaxAnswerLength);
            entity.Property(call => call.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.HasIndex(call => new { call.SnapshotId, call.CreatedAtUtc });
            entity.HasOne<DecisionSnapshot>().WithMany().HasForeignKey(call => call.SnapshotId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<DecisionOutcome>(entity =>
        {
            entity.ToTable("decision_outcomes", "tuning");
            entity.HasKey(outcome => outcome.Id);
            entity.Property(outcome => outcome.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(outcome => outcome.SnapshotId).HasColumnName("snapshot_id");
            entity.Property(outcome => outcome.CandidateKey).HasColumnName("candidate_key").HasMaxLength(64);
            entity.Property(outcome => outcome.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(48);
            entity.Property(outcome => outcome.Source).HasColumnName("source").HasMaxLength(48);
            entity.Property(outcome => outcome.InfluencedByModelNote).HasColumnName("influenced_by_model_note");
            entity.Property(outcome => outcome.Strength).HasColumnName("strength").HasConversion<string>().HasMaxLength(16);
            entity.Property(outcome => outcome.ObservedAtUtc).HasColumnName("observed_at_utc").HasColumnType("timestamp with time zone");
            entity.HasIndex(outcome => outcome.SnapshotId);
            // Each fact is recorded once per decision and candidate. NULL candidate keys compare equal, so a file fact cannot repeat either.
            entity.HasIndex(outcome => new { outcome.SnapshotId, outcome.Kind, outcome.CandidateKey }).IsUnique().AreNullsDistinct(false);
            entity.HasOne<DecisionSnapshot>().WithMany().HasForeignKey(outcome => outcome.SnapshotId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CandidateLink>(entity =>
        {
            entity.ToTable("candidate_links", "tuning");
            entity.HasKey(link => new { link.SnapshotId, link.CandidateKey });
            entity.Property(link => link.SnapshotId).HasColumnName("snapshot_id");
            entity.Property(link => link.CandidateKey).HasColumnName("candidate_key").HasMaxLength(64);
            entity.Property(link => link.ProviderId).HasColumnName("provider_id").HasMaxLength(64);
            entity.Property(link => link.ProviderResultId).HasColumnName("provider_result_id").HasMaxLength(256);
            entity.HasOne<DecisionSnapshot>().WithMany().HasForeignKey(link => link.SnapshotId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ChatSettings>(entity =>
        {
            entity.ToTable("settings", "conversation");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.WebEnabled).HasColumnName("web_enabled");
            entity.Property(settings => settings.MatrixEnabled).HasColumnName("matrix_enabled");
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc");
        });

        // Conversation (alpha.6 M2-3): minimal structured state, plus the records that make a replayed message harmless.
        builder.Entity<StoredConversationSession>(entity =>
        {
            entity.ToTable("sessions", "conversation");
            entity.HasKey(session => session.Id);
            entity.Property(session => session.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(session => session.UserId).HasColumnName("user_id");
            entity.Property(session => session.Transport).HasColumnName("transport").HasMaxLength(16);
            entity.Property(session => session.ScopeKey).HasColumnName("scope_key").HasMaxLength(200);
            entity.Property(session => session.StateJson).HasColumnName("state_json").HasMaxLength(StoredConversationSession.MaxStateLength);
            entity.Property(session => session.TurnCount).HasColumnName("turn_count");
            entity.Property(session => session.StartedAtUtc).HasColumnName("started_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(session => session.LastActivityAtUtc).HasColumnName("last_activity_at_utc").HasColumnType("timestamp with time zone");
            entity.HasIndex(session => new { session.UserId, session.Transport, session.ScopeKey }).IsUnique();
            entity.HasOne<AppUser>().WithMany().HasForeignKey(session => session.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ProcessedConversationEvent>(entity =>
        {
            entity.ToTable("processed_events", "conversation");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(item => item.UserId).HasColumnName("user_id");
            entity.Property(item => item.Transport).HasColumnName("transport").HasMaxLength(16);
            entity.Property(item => item.ScopeKey).HasColumnName("scope_key").HasMaxLength(200);
            entity.Property(item => item.EventId).HasColumnName("event_id").HasMaxLength(255);
            entity.Property(item => item.ReplyJson).HasColumnName("reply_json").HasMaxLength(ProcessedConversationEvent.MaxReplyLength);
            entity.Property(item => item.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(item => item.DeliveredAtUtc).HasColumnName("delivered_at_utc").HasColumnType("timestamp with time zone");
            // The idempotency guard: a message id is processed once per place.
            entity.HasIndex(item => new { item.Transport, item.ScopeKey, item.EventId }).IsUnique();
            entity.HasIndex(item => item.CreatedAtUtc);
            entity.HasOne<AppUser>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ConversationRequestKey>(entity =>
        {
            entity.ToTable("request_keys", "conversation");
            entity.HasKey(item => item.Key);
            entity.Property(item => item.Key).HasColumnName("key").HasMaxLength(64).ValueGeneratedNever();
            entity.Property(item => item.UserId).HasColumnName("user_id");
            entity.Property(item => item.RequestId).HasColumnName("request_id");
            entity.Property(item => item.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.HasOne<AppUser>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureFeedback(ModelBuilder builder)
    {
        builder.Entity<UserWorkFeedback>(entity =>
        {
            entity.ToTable("user_work_feedback", "feedback");
            entity.HasKey(feedback => feedback.Id);
            entity.Property(feedback => feedback.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(feedback => feedback.UserId).HasColumnName("user_id");
            entity.Property(feedback => feedback.WorkId).HasColumnName("work_id");
            entity.Property(feedback => feedback.CompletedOn).HasColumnName("completed_on");
            ConfigureTimestamps(entity);

            // One feedback row per (user, Work); the read pattern (mine, or
            // mine-for-this-Work) never needs anything looser.
            entity.HasIndex(feedback => new { feedback.UserId, feedback.WorkId }).IsUnique();

            // Restrict, matching book_requests: a person's reading history
            // outlives catalog corrections and account deactivation.
            entity.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(feedback => feedback.UserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Work>()
                .WithMany()
                .HasForeignKey(feedback => feedback.WorkId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureFollows(ModelBuilder builder)
    {
        builder.Entity<Follow>(entity =>
        {
            entity.ToTable("follows", "following");
            entity.HasKey(follow => follow.Id);
            entity.Property(follow => follow.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(follow => follow.UserId).HasColumnName("user_id");
            entity.Property(follow => follow.SubjectType)
                .HasColumnName("subject_type")
                .HasConversion<string>()
                .HasMaxLength(32);
            // A plain, unconstrained id rather than a real foreign key: the
            // target table depends on SubjectType (catalog.series or
            // catalog.authors), which EF Core cannot express as a single
            // relationship — the same polymorphic-reference shape
            // NotificationEvent already uses for its SubjectType/SubjectId.
            entity.Property(follow => follow.SubjectId).HasColumnName("subject_id");
            ConfigureTimestamps(entity);

            // One follow per (user, subject); the read pattern never needs
            // anything looser.
            entity.HasIndex(follow => new { follow.UserId, follow.SubjectType, follow.SubjectId }).IsUnique();

            // The release-monitoring fan-out reads "who follows this subject".
            entity.HasIndex(follow => new { follow.SubjectType, follow.SubjectId });

            entity.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(follow => follow.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureInvitations(ModelBuilder builder)
    {
        builder.Entity<Invitation>(entity =>
        {
            entity.ToTable("invitations", "identity");
            entity.HasKey(invitation => invitation.Id);
            entity.Property(invitation => invitation.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(invitation => invitation.Email)
                .HasColumnName("email").HasMaxLength(Invitation.MaxEmailLength).IsRequired();
            entity.Property(invitation => invitation.NormalizedEmail)
                .HasColumnName("normalized_email").HasMaxLength(Invitation.MaxEmailLength).IsRequired();
            // Unique so one token can never resolve to two invitations, and
            // indexed because redemption looks up by exactly this value.
            entity.Property(invitation => invitation.TokenHash)
                .HasColumnName("token_hash").HasMaxLength(128).IsRequired();
            entity.HasIndex(invitation => invitation.TokenHash).IsUnique();
            entity.Property(invitation => invitation.Role)
                .HasColumnName("role").HasMaxLength(64).IsRequired();
            entity.Property(invitation => invitation.InvitedByUserId).HasColumnName("invited_by_user_id");
            entity.Property(invitation => invitation.CreatedAtUtc)
                .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(invitation => invitation.ExpiresAtUtc)
                .HasColumnName("expires_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(invitation => invitation.RedeemedAtUtc)
                .HasColumnName("redeemed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(invitation => invitation.RedeemedByUserId).HasColumnName("redeemed_by_user_id");
            entity.Property(invitation => invitation.RevokedAtUtc)
                .HasColumnName("revoked_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(invitation => invitation.RevokedByUserId).HasColumnName("revoked_by_user_id");
            // Two simultaneous redemptions of one token both pass the "can be
            // redeemed" check; the row version is what makes the second fail.
            entity.Property(invitation => invitation.Version).HasColumnName("xmin").IsRowVersion();
            entity.HasIndex(invitation => invitation.NormalizedEmail);

            entity.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(invitation => invitation.InvitedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureRequests(ModelBuilder builder)
    {
        builder.Entity<BookRequest>(entity =>
        {
            entity.ToTable("book_requests", "requests");
            entity.HasKey(request => request.Id);
            // ValueGeneratedNever on every key in this aggregate. The application
            // assigns the GUIDs, and without this EF sees a child that already
            // carries a key, assumes it came from the database, and issues an
            // UPDATE for a row that does not exist yet.
            entity.Property(request => request.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(request => request.UserId).HasColumnName("user_id");
            entity.Property(request => request.WorkId).HasColumnName("work_id");
            entity.Property(request => request.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
            entity.Property(request => request.RequesterNote).HasColumnName("requester_note").HasMaxLength(BookRequest.MaxNoteLength);
            entity.Property(request => request.AdminNote).HasColumnName("admin_note").HasMaxLength(BookRequest.MaxAdminNoteLength);
            entity.Property(request => request.RequiresManualFulfillment).HasColumnName("requires_manual_fulfillment");
            entity.Property(request => request.VersionKind).HasColumnName("version_kind").HasMaxLength(32);
            entity.Property(request => request.ReportResolvedAtUtc).HasColumnName("report_resolved_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(request => request.VersionDetails).HasColumnName("version_details").HasMaxLength(BookRequest.MaxNoteLength);
            entity.Property(request => request.ReviewCategory).HasColumnName("review_category").HasConversion<string>().HasMaxLength(32);
            entity.Property(request => request.QuestionKind).HasColumnName("question_kind").HasConversion<string>().HasMaxLength(32);
            entity.Property(request => request.QuestionFormatId).HasColumnName("question_format_id");
            entity.Property(request => request.QuestionAskedAtUtc).HasColumnName("question_asked_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(request => request.QuestionRemindedAtUtc).HasColumnName("question_reminded_at_utc").HasColumnType("timestamp with time zone");
            entity.Ignore(request => request.ActiveRequesterIds);
            entity.Ignore(request => request.SatisfiedRequesterIds);
            entity.Property(request => request.RequestedAtUtc).HasColumnName("requested_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(request => request.StatusChangedAtUtc).HasColumnName("status_changed_at_utc").HasColumnType("timestamp with time zone");
            ConfigureTimestamps(entity);

            // My Requests filters by owner; the admin queue filters by status and
            // orders by recency.
            entity.HasIndex(request => new { request.UserId, request.WorkId, request.Status });
            entity.HasIndex(request => new { request.Status, request.UpdatedAtUtc });
            entity.HasIndex(request => request.WorkId).IsUnique()
                .HasFilter("status IN ('PendingAcquisition', 'NeedsReview') AND NOT requires_manual_fulfillment");

            // Restrict, not Cascade: a completed request and its history outlive
            // catalog corrections and user deactivation.
            entity.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(request => request.UserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Work>()
                .WithMany()
                .HasForeignKey(request => request.WorkId)
                .OnDelete(DeleteBehavior.Restrict);

            // Both collections are exposed read-only and written only through
            // BookRequest's own methods, so EF reads and writes the backing field
            // rather than the property.
            entity.HasMany(request => request.Formats)
                .WithOne(format => format.Request)
                .HasForeignKey(format => format.RequestId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(request => request.StatusHistory)
                .WithOne(history => history.Request)
                .HasForeignKey(history => history.RequestId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.Navigation(request => request.Formats).UsePropertyAccessMode(PropertyAccessMode.Field);
            entity.Navigation(request => request.StatusHistory).UsePropertyAccessMode(PropertyAccessMode.Field);
            entity.HasMany(request => request.Participants).WithOne()
                .HasForeignKey(participant => participant.RequestId).OnDelete(DeleteBehavior.Cascade);
            entity.Navigation(request => request.Participants).UsePropertyAccessMode(PropertyAccessMode.Field);
            entity.HasMany(request => request.ReviewCandidates).WithOne()
                .HasForeignKey(candidate => candidate.RequestId).OnDelete(DeleteBehavior.Cascade);
            entity.Navigation(request => request.ReviewCandidates).UsePropertyAccessMode(PropertyAccessMode.Field);
            entity.HasMany(request => request.DeclinedCandidates).WithOne()
                .HasForeignKey(candidate => candidate.RequestId).OnDelete(DeleteBehavior.Cascade);
            entity.Navigation(request => request.DeclinedCandidates).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        builder.Entity<RequestParticipant>(entity =>
        {
            entity.ToTable("request_participants", "requests");
            entity.HasKey(participant => new { participant.RequestId, participant.UserId });
            entity.Property(participant => participant.RequestId).HasColumnName("request_id");
            entity.Property(participant => participant.UserId).HasColumnName("user_id");
            entity.Property(participant => participant.WantsEbook).HasColumnName("wants_ebook");
            entity.Property(participant => participant.WantsAudiobook).HasColumnName("wants_audiobook");
            entity.Property(participant => participant.Note).HasColumnName("note").HasMaxLength(BookRequest.MaxNoteLength);
            entity.Property(participant => participant.JoinedAtUtc).HasColumnName("joined_at_utc");
            entity.Property(participant => participant.WithdrawnAtUtc).HasColumnName("withdrawn_at_utc");
            entity.HasOne<AppUser>().WithMany().HasForeignKey(participant => participant.UserId)
                .OnDelete(DeleteBehavior.Restrict);
            // Owned: the chosen Kindles are part of the participant and always load with it.
            entity.OwnsMany(participant => participant.DeliveryTargets, targets =>
            {
                targets.ToTable("request_participant_delivery_targets", "requests");
                targets.WithOwner().HasForeignKey(link => new { link.RequestId, link.UserId });
                targets.HasKey(link => new { link.RequestId, link.UserId, link.DeliveryTargetId });
                targets.Property(link => link.RequestId).HasColumnName("request_id");
                targets.Property(link => link.UserId).HasColumnName("user_id");
                targets.Property(link => link.DeliveryTargetId).HasColumnName("delivery_target_id");
                // Restrict: a deleted Kindle is kept as an erased row, so history never points at nothing.
                targets.HasOne<DeliveryTarget>().WithMany()
                    .HasForeignKey(link => link.DeliveryTargetId)
                    .OnDelete(DeleteBehavior.Restrict);
            });
            entity.Navigation(participant => participant.DeliveryTargets).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        builder.Entity<RequesterAcquisitionPreference>(entity =>
        {
            entity.ToTable("requester_acquisition_preferences", "requests");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(p => p.UserId).HasColumnName("user_id");
            entity.Property(p => p.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(32);
            entity.Property(p => p.Value).HasColumnName("value").HasMaxLength(16);
            entity.Property(p => p.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.HasIndex(p => new { p.UserId, p.Kind, p.Value }).IsUnique();
        });

        builder.Entity<RequestFormat>(entity =>
        {
            entity.ToTable("request_formats", "requests");
            entity.HasKey(format => format.Id);
            entity.Property(format => format.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(format => format.RequestId).HasColumnName("request_id");
            entity.Property(format => format.MediaType).HasColumnName("media_type").HasConversion<string>().HasMaxLength(32);
            entity.Property(format => format.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
            entity.Property(format => format.AcceptedLanguage).HasColumnName("accepted_language").HasMaxLength(32);
            entity.Property(format => format.UpgradeScannedAtUtc).HasColumnName("upgrade_scanned_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(format => format.AcceptedVariantKind).HasColumnName("accepted_variant_kind").HasConversion<string>().HasMaxLength(32);
            entity.Property(format => format.AcceptedVariantDetail).HasColumnName("accepted_variant_detail").HasMaxLength(256);
            entity.Property(format => format.AwaitingSourceSinceUtc).HasColumnName("awaiting_source_since_utc").HasColumnType("timestamp with time zone");
            entity.Property(format => format.AcquisitionFailedAtUtc).HasColumnName("acquisition_failed_at_utc").HasColumnType("timestamp with time zone");
            ConfigureTimestamps(entity);

            // One row per media type per request: the database, not the command
            // handler, is what makes "ebook twice" impossible.
            entity.HasIndex(format => new { format.RequestId, format.MediaType }).IsUnique();
        });

        builder.Entity<RequestReviewCandidate>(entity =>
        {
            entity.ToTable("request_review_candidates", "requests");
            entity.HasKey(candidate => candidate.Id);
            entity.Property(candidate => candidate.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(candidate => candidate.RequestId).HasColumnName("request_id");
            entity.Property(candidate => candidate.RequestFormatId).HasColumnName("request_format_id");
            entity.Property(candidate => candidate.ProviderId).HasColumnName("provider_id").HasMaxLength(128);
            entity.Property(candidate => candidate.ProviderResultId).HasColumnName("provider_result_id").HasMaxLength(256);
            entity.Property(candidate => candidate.Title).HasColumnName("title").HasMaxLength(512);
            entity.Property(candidate => candidate.Author).HasColumnName("author").HasMaxLength(512);
            entity.Property(candidate => candidate.Language).HasColumnName("language").HasMaxLength(32);
            entity.Property(candidate => candidate.Details).HasColumnName("details").HasMaxLength(512);
            entity.Property(candidate => candidate.AdminInspectionUri).HasColumnName("admin_inspection_uri").HasMaxLength(2048);
            entity.Property(candidate => candidate.AdminSourceSummary).HasColumnName("admin_source_summary").HasMaxLength(120);
            entity.Property(candidate => candidate.ReleaseName).HasColumnName("release_name").HasMaxLength(1024);
            entity.Property(candidate => candidate.SearchVariant).HasColumnName("search_variant").HasMaxLength(RequestReviewCandidate.MaxSearchVariantLength);
            entity.Property(candidate => candidate.TitleIsRequestFallback)
                .HasColumnName("title_is_request_fallback").HasDefaultValue(false);
            entity.Property(candidate => candidate.DisplayOrder).HasColumnName("display_order");
            entity.Property(candidate => candidate.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");

            entity.HasIndex(candidate => new { candidate.RequestId, candidate.DisplayOrder });

            // Restrict, not Cascade: RequestFormat is cascade-deleted from its
            // parent BookRequest, and that same delete already cascades this
            // row via the RequestId FK above -- a second cascade path here
            // would create a multiple-cascade-paths error in the provider.
            entity.HasOne<RequestFormat>().WithMany()
                .HasForeignKey(candidate => candidate.RequestFormatId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<DeclinedRequestCandidate>(entity =>
        {
            entity.ToTable("request_declined_candidates", "requests");
            entity.HasKey(candidate => candidate.Id);
            entity.Property(candidate => candidate.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(candidate => candidate.RequestId).HasColumnName("request_id");
            entity.Property(candidate => candidate.RequestFormatId).HasColumnName("request_format_id");
            entity.Property(candidate => candidate.ProviderId).HasColumnName("provider_id").HasMaxLength(128);
            entity.Property(candidate => candidate.ProviderResultId).HasColumnName("provider_result_id").HasMaxLength(256);
            entity.Property(candidate => candidate.DeclinedAtUtc).HasColumnName("declined_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(candidate => candidate.Reason).HasColumnName("reason").HasConversion<string>().HasMaxLength(32);
            entity.Property(candidate => candidate.FailureReason).HasColumnName("failure_reason").HasMaxLength(512);
            entity.Property(candidate => candidate.ReleaseFingerprint).HasColumnName("release_fingerprint").HasMaxLength(64);

            entity.HasIndex(candidate => new { candidate.RequestFormatId, candidate.ProviderId, candidate.ProviderResultId });

            // Restrict, not Cascade: same multiple-cascade-paths rationale as
            // RequestReviewCandidate above -- the parent BookRequest's cascade
            // already covers this row via the RequestId FK.
            entity.HasOne<RequestFormat>().WithMany()
                .HasForeignKey(candidate => candidate.RequestFormatId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<RequestStatusHistory>(entity =>
        {
            entity.ToTable("request_status_history", "requests");
            entity.HasKey(history => history.Id);
            entity.Property(history => history.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(history => history.RequestId).HasColumnName("request_id");
            entity.Property(history => history.FromStatus).HasColumnName("from_status").HasConversion<string>().HasMaxLength(32);
            entity.Property(history => history.ToStatus).HasColumnName("to_status").HasConversion<string>().HasMaxLength(32);
            entity.Property(history => history.ActorUserId).HasColumnName("actor_user_id");
            entity.Property(history => history.Reason).HasColumnName("reason").HasMaxLength(BookRequest.MaxReasonLength);
            entity.Property(history => history.OccurredAtUtc).HasColumnName("occurred_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(history => history.IsNote).HasColumnName("is_note");

            entity.HasIndex(history => new { history.RequestId, history.OccurredAtUtc });
        });
    }

    private static void ConfigureNotifications(ModelBuilder builder)
    {
        builder.Entity<NotificationEvent>(entity =>
        {
            entity.ToTable("notification_events", "notifications");
            entity.HasKey(notification => notification.Id);
            entity.Property(notification => notification.Id).HasColumnName("id");
            entity.Property(notification => notification.Audience).HasColumnName("audience").HasConversion<string>().HasMaxLength(32);
            entity.Property(notification => notification.RecipientUserId).HasColumnName("recipient_user_id");
            entity.Property(notification => notification.Category).HasColumnName("category").HasMaxLength(128).IsRequired();
            entity.Property(notification => notification.Severity).HasColumnName("severity").HasConversion<string>().HasMaxLength(16);
            entity.Property(notification => notification.Title).HasColumnName("title").HasMaxLength(NotificationEvent.MaxTitleLength).IsRequired();
            entity.Property(notification => notification.Detail).HasColumnName("detail").HasMaxLength(NotificationEvent.MaxDetailLength);
            entity.Property(notification => notification.SubjectType).HasColumnName("subject_type").HasMaxLength(128);
            entity.Property(notification => notification.SubjectId).HasColumnName("subject_id").HasMaxLength(256);
            entity.Property(notification => notification.RepeatCount).HasColumnName("repeat_count");
            entity.Property(notification => notification.OccurredAtUtc).HasColumnName("occurred_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(notification => notification.LastOccurredAtUtc).HasColumnName("last_occurred_at_utc").HasColumnType("timestamp with time zone");

            entity.HasIndex(notification => new
            {
                notification.Audience,
                notification.RecipientUserId,
                notification.Category,
                notification.SubjectType,
                notification.SubjectId
            });
            entity.HasIndex(notification => notification.LastOccurredAtUtc);
        });

        builder.Entity<NotificationReceipt>(entity =>
        {
            entity.ToTable("notification_receipts", "notifications");
            entity.HasKey(receipt => receipt.Id);
            entity.Property(receipt => receipt.Id).HasColumnName("id");
            entity.Property(receipt => receipt.NotificationEventId).HasColumnName("notification_event_id");
            entity.Property(receipt => receipt.UserId).HasColumnName("user_id");
            entity.Property(receipt => receipt.ReadAtUtc).HasColumnName("read_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(receipt => receipt.DismissedAtUtc).HasColumnName("dismissed_at_utc").HasColumnType("timestamp with time zone");

            entity.HasIndex(receipt => new { receipt.NotificationEventId, receipt.UserId }).IsUnique();
        });
    }

    private static List<ProviderHealthIssue> DeserializeHealthIssues(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? []
            : JsonSerializer.Deserialize<List<ProviderHealthIssue>>(json, (JsonSerializerOptions?)null) ?? [];

    private static void ConfigureProviders(ModelBuilder builder)
    {
        builder.Entity<ProviderSetting>(entity =>
        {
            entity.ToTable("provider_settings", "providers");
            // The provider id is the natural key: routes address known installed
            // provider ids, so a surrogate key would add a lookup without adding
            // any meaning.
            entity.HasKey(setting => setting.ProviderId);
            entity.Property(setting => setting.ProviderId).HasColumnName("provider_id").HasMaxLength(128);
            entity.Property(setting => setting.IsEnabled).HasColumnName("is_enabled");
            entity.Property(setting => setting.ProtectedCredential).HasColumnName("protected_credential").HasMaxLength(8_192);
            entity.Property(setting => setting.CredentialFormatVersion).HasColumnName("credential_format_version");
            entity.Property(setting => setting.CredentialSetAtUtc).HasColumnName("credential_set_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(setting => setting.CredentialHint).HasColumnName("credential_hint").HasMaxLength(8);
            entity.Property(setting => setting.LastTestedAtUtc).HasColumnName("last_tested_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(setting => setting.LastTestSucceeded).HasColumnName("last_test_succeeded");
            entity.Property(setting => setting.LastTestMessage).HasColumnName("last_test_message").HasMaxLength(512);
            entity.Property(setting => setting.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(setting => setting.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(setting => setting.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(setting => setting.Version).HasColumnName("xmin").IsRowVersion();
        });

        builder.Entity<ProviderBrowserNetworkSettings>(entity =>
        {
            entity.ToTable("browser_network_settings", "providers");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.Networks).HasColumnName("networks").HasMaxLength(2_048);
            entity.Property(settings => settings.TrustHomeConnection).HasColumnName("trust_home_connection");
            entity.HasData(new ProviderBrowserNetworkSettings());
        });

        builder.Entity<ProviderBrowserLinkSettings>(entity =>
        {
            entity.ToTable("browser_link_settings", "providers");
            entity.HasKey(settings => settings.RegistrationId);
            entity.Property(settings => settings.RegistrationId).HasColumnName("registration_id").ValueGeneratedNever();
            entity.Property(settings => settings.Restricted).HasColumnName("restricted");
            entity.Property(settings => settings.InspectionBase).HasColumnName("inspection_base").HasMaxLength(512);
            entity.HasOne<ExternalProvider>().WithOne()
                .HasForeignKey<ProviderBrowserLinkSettings>(settings => settings.RegistrationId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExternalProvider>(entity =>
        {
            entity.ToTable("external_providers", "providers");
            entity.HasKey(provider => provider.Id);
            entity.Property(provider => provider.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(provider => provider.ProviderId).HasColumnName("provider_id").HasMaxLength(64).IsRequired();
            entity.Property(provider => provider.DisplayName).HasColumnName("display_name").HasMaxLength(128).IsRequired();
            entity.Property(provider => provider.BaseUrl).HasColumnName("base_url").HasMaxLength(1_024).IsRequired();
            entity.Property(provider => provider.IsEnabled).HasColumnName("is_enabled");
            entity.Property(provider => provider.RecheckSchedule).HasColumnName("recheck_schedule").HasConversion<string>().HasMaxLength(32);
            entity.Property(provider => provider.AutomaticAttemptLimit).HasColumnName("automatic_attempt_limit");
            entity.Property(provider => provider.FallbackSearchEnabled).HasColumnName("fallback_search_enabled");
            entity.Property(provider => provider.FallbackSearchEnabledAtUtc).HasColumnName("fallback_search_enabled_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(provider => provider.InconclusiveSourceGraceMinutes).HasColumnName("inconclusive_source_grace_minutes")
                // The default only fills existing rows. EF would otherwise read 0, a valid choice, as "not set" and
                // let the database store the default instead.
                .HasDefaultValue(ExternalProvider.DefaultInconclusiveSourceGraceMinutes).ValueGeneratedNever();
            entity.Property(provider => provider.ConfidenceLevel).HasColumnName("confidence_level")
                .HasConversion<string>().HasMaxLength(16).HasDefaultValue(ProviderConfidenceLevel.Standard)
                // Enum is 1-based and the entity initialises to Strict, so 0 is never a real value:
                // the column default only backfilled existing rows. Naming the sentinel keeps that
                // and silences EF's "database-generated default has no sentinel" warning.
                .HasSentinel((ProviderConfidenceLevel)0);
            entity.Property(provider => provider.EbookConfidenceLevel).HasColumnName("ebook_confidence_level")
                .HasConversion<string>().HasMaxLength(16);
            entity.Property(provider => provider.AudiobookConfidenceLevel).HasColumnName("audiobook_confidence_level")
                .HasConversion<string>().HasMaxLength(16);
            entity.Property(provider => provider.ConfidenceReviewedAtUtc).HasColumnName("confidence_reviewed_at_utc")
                .HasColumnType("timestamp with time zone");
            entity.Property(provider => provider.ProtectedApiKey).HasColumnName("protected_api_key").HasMaxLength(4_096);
            entity.Property(provider => provider.ApiKeyFormatVersion).HasColumnName("api_key_format_version");
            entity.Property(provider => provider.ApiKeyHint).HasColumnName("api_key_hint").HasMaxLength(8);
            entity.Property(provider => provider.ApiKeySetAtUtc).HasColumnName("api_key_set_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(provider => provider.CachedProtocolVersion).HasColumnName("cached_protocol_version").HasMaxLength(32);
            entity.Property(provider => provider.CachedProviderVersion).HasColumnName("cached_provider_version").HasMaxLength(64);
            entity.Property(provider => provider.CachedCapabilities).HasColumnName("cached_capabilities").HasMaxLength(512);
            entity.Property(provider => provider.CachedInstanceId).HasColumnName("cached_instance_id").HasMaxLength(256);
            entity.Property(provider => provider.InstanceReplacedSincePreviousTest).HasColumnName("instance_replaced_since_previous_test");
            entity.Property(provider => provider.CachedHealthStatus).HasColumnName("cached_health_status").HasMaxLength(32);
            entity.Property(provider => provider.CachedSearchOperationStatus).HasColumnName("cached_search_operation_status").HasMaxLength(32);
            entity.Property(provider => provider.CachedAcquireOperationStatus).HasColumnName("cached_acquire_operation_status").HasMaxLength(32);
            // Provider-authored, already bounded (<= 5 issues) by the health client;
            // stored as one JSON array so the column carries no per-issue schema.
            entity.Property(provider => provider.CachedHealthIssues)
                .HasColumnName("cached_health_issues")
                .HasColumnType("text")
                .HasDefaultValueSql("'[]'")
                .HasConversion(
                    issues => JsonSerializer.Serialize(issues, (JsonSerializerOptions?)null),
                    json => DeserializeHealthIssues(json),
                    new ValueComparer<IReadOnlyList<ProviderHealthIssue>>(
                        (left, right) => left!.SequenceEqual(right!),
                        issues => issues.Aggregate(0, (hash, issue) => HashCode.Combine(hash, issue)),
                        issues => issues.ToList()));
            entity.Property(provider => provider.CachedManagementUrl).HasColumnName("cached_management_url").HasMaxLength(1_024);
            entity.Property(provider => provider.CachedDocumentationUrl).HasColumnName("cached_documentation_url").HasMaxLength(1_024);
            entity.Property(provider => provider.LastTestedAtUtc).HasColumnName("last_tested_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(provider => provider.LastTestSucceeded).HasColumnName("last_test_succeeded");
            entity.Property(provider => provider.LastTestMessage).HasColumnName("last_test_message").HasMaxLength(512);
            entity.Property(provider => provider.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(provider => provider.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(provider => provider.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(provider => provider.Version).HasColumnName("xmin").IsRowVersion();

            entity.Property(provider => provider.ArchivedAtUtc).HasColumnName("archived_at_utc").HasColumnType("timestamp with time zone");
            entity.Ignore(provider => provider.IsArchived);

            entity.HasIndex(provider => provider.ProviderId).IsUnique();
        });
    }

    private static void ConfigureAcquisition(ModelBuilder builder)
    {
        builder.Entity<AcquisitionJob>(entity =>
        {
            entity.ToTable("acquisition_jobs", "acquisition");
            entity.HasKey(job => job.Id);
            entity.Property(job => job.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(job => job.RequestId).HasColumnName("request_id");
            entity.Property(job => job.MediaType).HasColumnName("media_type").HasConversion<string>().HasMaxLength(32);
            entity.Property(job => job.ProviderId).HasColumnName("provider_id").HasMaxLength(128);
            entity.Property(job => job.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
            entity.Property(job => job.StartedAtUtc).HasColumnName("started_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.CompletedAtUtc).HasColumnName("completed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.FailureReason).HasColumnName("failure_reason").HasMaxLength(2_000);
            ConfigureTimestamps(entity);

            // The admin queue for outstanding jobs filters/orders by these.
            entity.HasIndex(job => new { job.RequestId, job.Status });

            // Restrict: acquisition history outlives request-record changes, the
            // same rationale as BookRequest's own foreign keys.
            entity.HasOne<BookRequest>()
                .WithMany()
                .HasForeignKey(job => job.RequestId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(job => job.Candidates)
                .WithOne(candidate => candidate.AcquisitionJob)
                .HasForeignKey(candidate => candidate.AcquisitionJobId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.Navigation(job => job.Candidates).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        builder.Entity<AcquisitionCandidate>(entity =>
        {
            entity.ToTable("acquisition_candidates", "acquisition");
            entity.HasKey(candidate => candidate.Id);
            entity.Property(candidate => candidate.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(candidate => candidate.AcquisitionJobId).HasColumnName("acquisition_job_id");
            entity.Property(candidate => candidate.ProviderId).HasColumnName("provider_id").HasMaxLength(128);
            entity.Property(candidate => candidate.ProviderReference).HasColumnName("provider_reference").HasMaxLength(512);
            entity.Property(candidate => candidate.Title).HasColumnName("title").HasMaxLength(1_024);
            entity.Property(candidate => candidate.Author).HasColumnName("author").HasMaxLength(512);
            entity.Property(candidate => candidate.Format).HasColumnName("format").HasMaxLength(32);
            entity.Property(candidate => candidate.SizeBytes).HasColumnName("size_bytes");
            entity.Property(candidate => candidate.Duration).HasColumnName("duration");
            entity.Property(candidate => candidate.BitrateKbps).HasColumnName("bitrate_kbps");
            entity.Property(candidate => candidate.MetadataJson).HasColumnName("metadata_json").HasColumnType("jsonb");
            entity.Property(candidate => candidate.ConfidenceScore).HasColumnName("confidence_score");
            entity.Property(candidate => candidate.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
            ConfigureTimestamps(entity);
        });

        builder.Entity<SupervisedSearch>(entity =>
        {
            entity.ToTable("supervised_searches", "acquisition");
            entity.HasKey(search => search.Id);
            entity.Property(search => search.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(search => search.RequestId).HasColumnName("request_id");
            entity.Property(search => search.RequestFormatId).HasColumnName("request_format_id");
            entity.Property(search => search.ExternalProviderId).HasColumnName("external_provider_id");
            entity.Property(search => search.ProviderId).HasColumnName("provider_id").HasMaxLength(128).IsRequired();
            entity.Property(search => search.CycleStartedAtUtc).HasColumnName("cycle_started_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(search => search.CompletedAtUtc).HasColumnName("completed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(search => search.SearchedSourceEnabledAtUtc).HasColumnName("searched_source_enabled_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(search => search.FailedAttempts).HasColumnName("failed_attempts");
            entity.Property(search => search.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(search => search.LastError).HasColumnName("last_error").HasMaxLength(SupervisedSearch.MaximumErrorLength);
            entity.Property(search => search.CandidatesJson).HasColumnName("candidates_json").HasColumnType("jsonb").IsRequired();
            entity.Property(search => search.CandidateCount).HasColumnName("candidate_count");
            entity.Property(search => search.ReleasedAtUtc).HasColumnName("released_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(search => search.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(search => search.Version).HasColumnName("xmin").IsRowVersion();

            // One record per source, requested format and request cycle.
            entity.HasIndex(search => new { search.RequestFormatId, search.ExternalProviderId, search.CycleStartedAtUtc })
                .IsUnique();
            entity.HasIndex(search => search.RequestId);

            // Only a record of what was looked for, so it goes with its request, format or source.
            entity.HasOne<BookRequest>().WithMany().HasForeignKey(search => search.RequestId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<RequestFormat>().WithMany().HasForeignKey(search => search.RequestFormatId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ExternalProvider>().WithMany().HasForeignKey(search => search.ExternalProviderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ProviderJobEventRecord>(entity =>
        {
            entity.ToTable("provider_job_events", "acquisition");
            entity.HasKey(record => record.Id);
            entity.Property(record => record.Id).HasColumnName("id").ValueGeneratedNever();
            // Not a foreign key: this history is kept when the job row goes.
            entity.Property(record => record.ProviderAcquisitionJobId).HasColumnName("provider_acquisition_job_id");
            entity.Property(record => record.RequestId).HasColumnName("request_id");
            entity.Property(record => record.RequestFormatId).HasColumnName("request_format_id");
            entity.Property(record => record.ProviderId).HasColumnName("provider_id").HasMaxLength(ProviderJobEventRecord.MaximumEventIdLength).IsRequired();
            entity.Property(record => record.ProviderEventId).HasColumnName("provider_event_id").HasMaxLength(ProviderJobEventRecord.MaximumEventIdLength).IsRequired();
            entity.Property(record => record.OccurredAtUtc).HasColumnName("occurred_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(record => record.Type).HasColumnName("type").HasMaxLength(ProviderJobEventRecord.MaximumShortLength).IsRequired();
            entity.Property(record => record.Origin).HasColumnName("origin").HasMaxLength(ProviderJobEventRecord.MaximumShortLength);
            entity.Property(record => record.ActionId).HasColumnName("action_id").HasMaxLength(ProviderJobEventRecord.MaximumShortLength);
            entity.Property(record => record.AllowsCost).HasColumnName("allows_cost");
            entity.Property(record => record.Acknowledged).HasColumnName("acknowledged");
            entity.Property(record => record.ShownCostState).HasColumnName("shown_cost_state").HasMaxLength(ProviderJobEventRecord.MaximumShortLength);
            entity.Property(record => record.ShownCostSummary).HasColumnName("shown_cost_summary").HasMaxLength(ProviderJobEventRecord.MaximumTextLength);
            entity.Property(record => record.ObservedCostState).HasColumnName("observed_cost_state").HasMaxLength(ProviderJobEventRecord.MaximumShortLength);
            entity.Property(record => record.ObservedCostSummary).HasColumnName("observed_cost_summary").HasMaxLength(ProviderJobEventRecord.MaximumTextLength);
            entity.Property(record => record.ObservedCostAtUtc).HasColumnName("observed_cost_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(record => record.WarningsText).HasColumnName("warnings_text").HasMaxLength(ProviderJobEventRecord.MaximumWarningsLength);
            entity.Property(record => record.Message).HasColumnName("message").HasMaxLength(ProviderJobEventRecord.MaximumTextLength);
            entity.Property(record => record.RecordedAtUtc).HasColumnName("recorded_at_utc").HasColumnType("timestamp with time zone");
            entity.Ignore(record => record.Warnings);

            // The same event is never recorded twice, however often it is reported.
            entity.HasIndex(record => new { record.ProviderAcquisitionJobId, record.ProviderEventId }).IsUnique();
            entity.HasIndex(record => record.RequestId);
            entity.HasOne<BookRequest>().WithMany().HasForeignKey(record => record.RequestId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ProviderAcquisitionJob>(entity =>
        {
            entity.ToTable("provider_acquisition_jobs", "acquisition");
            entity.HasKey(job => job.Id);
            entity.Property(job => job.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(job => job.RequestId).HasColumnName("request_id");
            entity.Property(job => job.RequestFormatId).HasColumnName("request_format_id");
            entity.Property(job => job.ExternalProviderId).HasColumnName("external_provider_id");
            entity.Property(job => job.ProviderId).HasColumnName("provider_id").HasMaxLength(128).IsRequired();
            entity.Property(job => job.ProviderInstanceId).HasColumnName("provider_instance_id").HasMaxLength(256);
            entity.Property(job => job.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(256).IsRequired();
            entity.Property(job => job.AcquireWithdrawalOptIn).HasColumnName("acquire_withdrawal_opt_in").HasDefaultValue(false);
            entity.Property(job => job.PersistentApprovalOptIn).HasColumnName("persistent_approval_opt_in").HasDefaultValue(false);
            entity.Property(job => job.ApprovalHold).HasColumnName("approval_hold").HasConversion<string>().HasMaxLength(16)
                .HasDefaultValue(Domain.Acquisition.ProviderJobApprovalHold.None);
            entity.Property(job => job.ProviderJobId).HasColumnName("provider_job_id").HasMaxLength(512);
            entity.Property(job => job.ProviderAccountId).HasColumnName("provider_account_id").HasMaxLength(128);
            entity.Property(job => job.ChoicesWithheld).HasColumnName("choices_withheld").HasDefaultValue(false);
            entity.Property(job => job.LocalAcquisitionJobId).HasColumnName("local_acquisition_job_id");
            entity.Property(job => job.CandidateReference).HasColumnName("candidate_reference").HasMaxLength(512).IsRequired();
            entity.Property(job => job.CandidateRevision).HasColumnName("candidate_revision").HasMaxLength(512);
            entity.Property(job => job.AcquireToken).HasColumnName("acquire_token").HasColumnType("text");
            entity.Property(job => job.AcquireRequestId).HasColumnName("acquire_request_id");
            entity.Property(job => job.IsAutomaticAcquisition).HasColumnName("is_automatic_acquisition");
            entity.Property(job => job.PeerMedianSizeBytes).HasColumnName("peer_median_size_bytes");
            entity.Property(job => job.PeerCount).HasColumnName("peer_count");
            entity.Property(job => job.CandidateFingerprint).HasColumnName("candidate_fingerprint").HasMaxLength(64);
            entity.Property(job => job.IdentityPreConfirmed)
                .HasColumnName("identity_pre_confirmed").HasDefaultValue(false);
            entity.Property(job => job.PartSetId).HasColumnName("part_set_id");
            entity.Property(job => job.PartNumber).HasColumnName("part_number");
            entity.Property(job => job.PartTotal).HasColumnName("part_total");
            entity.Property(job => job.LifecycleState).HasColumnName("lifecycle_state").HasConversion<string>().HasMaxLength(32);
            entity.Property(job => job.Phase).HasColumnName("phase").HasMaxLength(64);
            entity.Property(job => job.InteractionType).HasColumnName("interaction_type").HasMaxLength(64);
            entity.Property(job => job.InteractionMessage).HasColumnName("interaction_message").HasMaxLength(1_024);
            entity.Property(job => job.InteractionExpiresAtUtc).HasColumnName("interaction_expires_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.InteractionResumeSupported).HasColumnName("interaction_resume_supported");
            entity.Property(job => job.InteractionActionUrl).HasColumnName("interaction_action_url").HasMaxLength(2_048);
            entity.Property(job => job.InteractionViewSessionStartedAtUtc).HasColumnName("interaction_view_session_started_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.ProgressPercent).HasColumnName("progress_percent");
            entity.Property(job => job.ProgressBytesCompleted).HasColumnName("progress_bytes_completed");
            entity.Property(job => job.ProgressBytesTotal).HasColumnName("progress_bytes_total");
            entity.Property(job => job.ProgressMessage).HasColumnName("progress_message").HasMaxLength(512);
            entity.Property(job => job.ErrorCode).HasColumnName("error_code").HasMaxLength(64);
            entity.Property(job => job.ErrorMessage).HasColumnName("error_message").HasMaxLength(1_024);
            entity.Property(job => job.ErrorRetryable).HasColumnName("error_retryable");
            entity.Property(job => job.ErrorRetryAfterSeconds).HasColumnName("error_retry_after_seconds");
            entity.Property(job => job.ErrorDetailsJson).HasColumnName("error_details_json").HasColumnType("jsonb");
            entity.Property(job => job.RetentionExpiresAtUtc).HasColumnName("retention_expires_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.NextPollAtUtc).HasColumnName("next_poll_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.ExtensionsJson).HasColumnName("extensions_json").HasColumnType("jsonb");
            entity.Property(job => job.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.WaitingSinceUtc).HasColumnName("waiting_since_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.LeftWaitingAtUtc).HasColumnName("left_waiting_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.AccumulatedWaiting).HasColumnName("accumulated_waiting").HasColumnType("interval");
            entity.Property(job => job.FirstRanAtUtc).HasColumnName("first_ran_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.FormatHold).HasColumnName("format_hold").HasConversion<string>()
                .HasMaxLength(32).HasDefaultValue(ProviderJobFormatHold.None).HasSentinel(ProviderJobFormatHold.None);
            entity.Property(job => job.FormatHoldExpiresAtUtc).HasColumnName("format_hold_expires_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.WithdrawalState).HasColumnName("withdrawal_state").HasConversion<string>()
                .HasMaxLength(32).HasDefaultValue(ProviderJobWithdrawalState.None)
                .HasSentinel(ProviderJobWithdrawalState.None);
            entity.Property(job => job.WithdrawalReason).HasColumnName("withdrawal_reason").HasConversion<string>().HasMaxLength(32);
            entity.Property(job => job.WithdrawalRequestedAtUtc).HasColumnName("withdrawal_requested_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.WithdrawalSettledAtUtc).HasColumnName("withdrawal_settled_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.WithdrawalAttempts).HasColumnName("withdrawal_attempts").HasDefaultValue(0);
            entity.Property(job => job.WithdrawalLastAttemptAtUtc).HasColumnName("withdrawal_last_attempt_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(job => job.WithdrawalEvidence).HasColumnName("withdrawal_evidence")
                .HasMaxLength(ProviderAcquisitionJob.MaximumWithdrawalEvidenceLength);
            entity.Property(job => job.WithdrawalReceiptRecovered).HasColumnName("withdrawal_receipt_recovered").HasDefaultValue(false);
            entity.Property(job => job.ReviewedReleaseJson).HasColumnName("reviewed_release_json");
            entity.Property(job => job.Version).HasColumnName("xmin").IsRowVersion();

            // The background poller's due-work query; the restart-recovery
            // lookup by idempotency key; the admin "jobs waiting on me" view.
            entity.HasIndex(job => job.NextPollAtUtc);
            entity.HasIndex(job => new { job.ExternalProviderId, job.IdempotencyKey }).IsUnique();
            entity.HasIndex(job => new { job.RequestFormatId, job.LifecycleState });
            entity.HasIndex(job => job.PartSetId);

            entity.HasOne<BookRequest>()
                .WithMany()
                .HasForeignKey(job => job.RequestId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<RequestFormat>()
                .WithMany()
                .HasForeignKey(job => job.RequestFormatId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AcquisitionJob>()
                .WithMany()
                .HasForeignKey(job => job.LocalAcquisitionJobId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ExternalProvider>()
                .WithMany()
                .HasForeignKey(job => job.ExternalProviderId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(job => job.Outputs)
                .WithOne(output => output.ProviderAcquisitionJob)
                .HasForeignKey(output => output.ProviderAcquisitionJobId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.Navigation(job => job.Outputs).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        builder.Entity<ProviderAcquisitionJobOutput>(entity =>
        {
            entity.ToTable("provider_acquisition_job_outputs", "acquisition");
            entity.HasKey(output => output.Id);
            entity.Property(output => output.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(output => output.ProviderAcquisitionJobId).HasColumnName("provider_acquisition_job_id");
            entity.Property(output => output.OutputId).HasColumnName("output_id").HasMaxLength(512).IsRequired();
            entity.Property(output => output.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(32);
            entity.Property(output => output.Role).HasColumnName("role").HasMaxLength(64);
            entity.Property(output => output.Filename).HasColumnName("filename").HasMaxLength(1_024);
            entity.Property(output => output.ContentType).HasColumnName("content_type").HasMaxLength(256);
            entity.Property(output => output.SizeBytes).HasColumnName("size_bytes");
            entity.Property(output => output.Uri).HasColumnName("uri").HasColumnType("text");
            entity.Property(output => output.UriScheme).HasColumnName("uri_scheme").HasMaxLength(32);
            entity.Property(output => output.ChecksumsJson).HasColumnName("checksums_json").HasColumnType("jsonb");
            entity.Property(output => output.RetentionExpiresAtUtc).HasColumnName("retention_expires_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(output => output.Sequence).HasColumnName("sequence");
            entity.Property(output => output.MediaAssetId).HasColumnName("media_asset_id");
            entity.Property(output => output.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.HasIndex(output => new { output.ProviderAcquisitionJobId, output.OutputId }).IsUnique();
            entity.HasIndex(output => output.MediaAssetId).IsUnique().HasFilter("media_asset_id IS NOT NULL");
            entity.HasOne<MediaAsset>().WithMany().HasForeignKey(output => output.MediaAssetId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ProviderAttempt>(entity =>
        {
            entity.ToTable("provider_attempts", "acquisition");
            entity.HasKey(attempt => attempt.Id);
            entity.Property(attempt => attempt.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(attempt => attempt.RequestId).HasColumnName("request_id");
            entity.Property(attempt => attempt.RequestFormatId).HasColumnName("request_format_id");
            entity.Property(attempt => attempt.ProviderId).HasColumnName("provider_id").HasMaxLength(128).IsRequired();
            entity.Property(attempt => attempt.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(32);
            entity.Property(attempt => attempt.Summary).HasColumnName("summary").HasMaxLength(512).IsRequired();
            entity.Property(attempt => attempt.AttemptedAtUtc).HasColumnName("attempted_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(attempt => attempt.NextEligibleCheckAtUtc).HasColumnName("next_eligible_check_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(attempt => attempt.ProviderAcquisitionJobId).HasColumnName("provider_acquisition_job_id");
            entity.Property(attempt => attempt.FoundNoEligibleSource).HasColumnName("found_no_eligible_source");
            entity.Property(attempt => attempt.HeldForRestrictedCopy).HasColumnName("held_for_restricted_copy");
            entity.Property(attempt => attempt.SourceFailed).HasColumnName("source_failed");
            entity.HasIndex(attempt => attempt.ProviderAcquisitionJobId);

            entity.HasIndex(attempt => new { attempt.RequestId, attempt.AttemptedAtUtc });
            entity.HasIndex(attempt => new { attempt.RequestFormatId, attempt.ProviderId, attempt.AttemptedAtUtc });

            entity.HasOne<BookRequest>()
                .WithMany()
                .HasForeignKey(attempt => attempt.RequestId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<RequestFormat>()
                .WithMany()
                .HasForeignKey(attempt => attempt.RequestFormatId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<SearchVariantAttempt>(entity =>
        {
            entity.ToTable("search_variant_attempts", "acquisition");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(row => row.RequestFormatId).HasColumnName("request_format_id");
            entity.Property(row => row.ProviderId).HasColumnName("provider_id").HasMaxLength(128).IsRequired();
            entity.Property(row => row.VariantKind).HasColumnName("variant_kind").HasMaxLength(SearchVariantAttempt.MaxKindLength).IsRequired();
            entity.Property(row => row.VariantKey).HasColumnName("variant_key").HasMaxLength(SearchVariantAttempt.MaxKeyLength).IsRequired();
            entity.Property(row => row.FirstTriedAtUtc).HasColumnName("first_tried_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(row => row.LastTriedAtUtc).HasColumnName("last_tried_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(row => row.LastResultCount).HasColumnName("last_result_count");
            entity.Property(row => row.TimesTried).HasColumnName("times_tried");
            entity.Property(row => row.FoundSelectedAtUtc).HasColumnName("found_selected_at_utc").HasColumnType("timestamp with time zone");

            entity.HasIndex(row => new { row.RequestFormatId, row.ProviderId, row.VariantKind, row.VariantKey }).IsUnique();
            entity.HasIndex(row => row.RequestFormatId);

            // The memory belongs to the format and goes with it, unlike the append-only lookup ledger.
            entity.HasOne<RequestFormat>()
                .WithMany()
                .HasForeignKey(row => row.RequestFormatId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<MediaAsset>(entity =>
        {
            entity.ToTable("media_assets", "acquisition", table => table.HasCheckConstraint(
                "ck_media_assets_origin_defined",
                "origin IN ('Legacy', 'Unknown', 'ManualUpload', 'BuiltInProvider', 'ExternalProvider')"));
            entity.HasKey(asset => asset.Id);
            entity.Property(asset => asset.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(asset => asset.WorkId).HasColumnName("work_id");
            entity.Property(asset => asset.EditionId).HasColumnName("edition_id");
            entity.Property(asset => asset.MediaType).HasColumnName("media_type").HasConversion<string>().HasMaxLength(32);
            entity.Property(asset => asset.Format).HasColumnName("format").HasMaxLength(32);
            entity.Property(asset => asset.OriginalFilename).HasColumnName("original_filename").HasMaxLength(1_024);
            entity.Property(asset => asset.StoredFilename).HasColumnName("stored_filename").HasMaxLength(256);
            entity.Property(asset => asset.SizeBytes).HasColumnName("size_bytes");
            entity.Property(asset => asset.Sha256).HasColumnName("sha256").HasMaxLength(64);
            entity.Property(asset => asset.DetectedMimeType).HasColumnName("detected_mime_type").HasMaxLength(128);
            entity.Property(asset => asset.AssociatedRequestFormatId).HasColumnName("associated_request_format_id");
            entity.Property(asset => asset.SourceAcquisitionCandidateId).HasColumnName("source_acquisition_candidate_id");
            entity.Property(asset => asset.StorageState).HasColumnName("storage_state").HasConversion<string>().HasMaxLength(32);
            entity.Property(asset => asset.IdentityMismatchReason).HasColumnName("identity_mismatch_reason").HasMaxLength(1_024);
            entity.Property(asset => asset.ScanFailureReason).HasColumnName("scan_failure_reason").HasMaxLength(1_024);
            entity.Property(asset => asset.IdentityPreConfirmed)
                .HasColumnName("identity_pre_confirmed").HasDefaultValue(true);
            // No database default: 'Legacy' was written once, explicitly, to rows that predate origin. An insert that does not
            // state an origin must fail rather than quietly become trusted legacy provenance.
            entity.Property(asset => asset.Origin).HasColumnName("origin").HasConversion<string>().HasMaxLength(32);
            entity.Property(asset => asset.OriginUserId).HasColumnName("origin_user_id");
            entity.Property(asset => asset.IdentityHoldCode).HasColumnName("identity_hold_code").HasMaxLength(96);
            entity.Property(asset => asset.RuledOutAtUtc).HasColumnName("ruled_out_at_utc");
            entity.Property(asset => asset.BundleId).HasColumnName("bundle_id");
            entity.Property(asset => asset.BundleSequence).HasColumnName("bundle_sequence");
            entity.Property(asset => asset.BundleTrackCount).HasColumnName("bundle_track_count");
            ConfigureTimestamps(entity);

            // Duplicate-upload detection looks up by (format, checksum); the asset
            // review surfaces will look up an asset by its owning format.
            entity.HasIndex(asset => asset.Sha256);
            entity.HasIndex(asset => asset.AssociatedRequestFormatId);
            // Approval-time bundle-completion checks look up every sibling
            // track sharing one multi-file acquisition's BundleId.
            entity.HasIndex(asset => asset.BundleId);

            entity.HasOne<Work>()
                .WithMany()
                .HasForeignKey(asset => asset.WorkId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<RequestFormat>()
                .WithMany()
                .HasForeignKey(asset => asset.AssociatedRequestFormatId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AcquisitionCandidate>()
                .WithMany()
                .HasForeignKey(asset => asset.SourceAcquisitionCandidateId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ProviderInteractionClaim>(entity =>
        {
            entity.ToTable("provider_interaction_claims", "acquisition");
            entity.HasKey(claim => claim.JobId);
            entity.Property(claim => claim.JobId).HasColumnName("job_id").ValueGeneratedNever();
            entity.Property(claim => claim.ExternalProviderId).HasColumnName("external_provider_id");
            entity.Property(claim => claim.ClaimedByUserId).HasColumnName("claimed_by_user_id");
            entity.Property(claim => claim.Channel).HasColumnName("channel").HasConversion<string>().HasMaxLength(32);
            entity.Property(claim => claim.AlertId).HasColumnName("alert_id");
            entity.Property(claim => claim.ClaimedAtUtc).HasColumnName("claimed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(claim => claim.LastViewerActivityAtUtc).HasColumnName("last_viewer_activity_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(claim => claim.Version).HasColumnName("xmin").IsRowVersion();

            entity.HasOne<ProviderAcquisitionJob>()
                .WithMany()
                .HasForeignKey(claim => claim.JobId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(claim => claim.ClaimedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<AcquisitionControlSettings>(entity =>
        {
            entity.ToTable("control_settings", "acquisition");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.AcceptNewRequests).HasColumnName("accept_new_requests");
            entity.Property(settings => settings.ProcessQueue).HasColumnName("process_queue");
            entity.Property(settings => settings.LimitsCustomized).HasColumnName("limits_customized");
            entity.Property(settings => settings.GlobalQuotaUnlimited).HasColumnName("global_quota_unlimited");
            entity.Property(settings => settings.GlobalQuotaLimit).HasColumnName("global_quota_limit");
            entity.Property(settings => settings.GlobalQuotaPeriod).HasColumnName("global_quota_period").HasConversion<string>().HasMaxLength(16);
            entity.Property(settings => settings.GlobalOutstandingUnlimited).HasColumnName("global_outstanding_unlimited");
            entity.Property(settings => settings.GlobalOutstandingLimit).HasColumnName("global_outstanding_limit");
            entity.Property(settings => settings.MaxConcurrentWorkflows).HasColumnName("max_concurrent_workflows");
            entity.Property(settings => settings.UserQuotaUnlimited).HasColumnName("user_quota_unlimited");
            entity.Property(settings => settings.UserQuotaLimit).HasColumnName("user_quota_limit");
            entity.Property(settings => settings.UserQuotaPeriod).HasColumnName("user_quota_period").HasConversion<string>().HasMaxLength(16);
            entity.Property(settings => settings.UserOutstandingUnlimited).HasColumnName("user_outstanding_unlimited");
            entity.Property(settings => settings.UserOutstandingLimit).HasColumnName("user_outstanding_limit");
            entity.Property(settings => settings.TimeZoneId).HasColumnName("time_zone_id").HasMaxLength(Domain.Acquisition.AcquisitionControlSettings.MaxTimeZoneIdLength);
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Version).HasColumnName("xmin").IsRowVersion();
            entity.Ignore(settings => settings.Limits);
        });

        builder.Entity<UserAcquisitionAllowance>(entity =>
        {
            entity.ToTable("user_allowances", "acquisition");
            entity.HasKey(allowance => allowance.UserId);
            entity.Property(allowance => allowance.UserId).HasColumnName("user_id").ValueGeneratedNever();
            entity.Property(allowance => allowance.QuotaMode).HasColumnName("quota_mode").HasConversion<string>().HasMaxLength(16);
            entity.Property(allowance => allowance.QuotaLimit).HasColumnName("quota_limit");
            entity.Property(allowance => allowance.QuotaPeriod).HasColumnName("quota_period").HasConversion<string>().HasMaxLength(16);
            entity.Property(allowance => allowance.OutstandingMode).HasColumnName("outstanding_mode").HasConversion<string>().HasMaxLength(16);
            entity.Property(allowance => allowance.OutstandingLimit).HasColumnName("outstanding_limit");
            entity.Property(allowance => allowance.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(allowance => allowance.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Ignore(allowance => allowance.Quota);
            entity.Ignore(allowance => allowance.Outstanding);
            entity.Ignore(allowance => allowance.InheritsEverything);
            entity.HasOne<AppUser>().WithMany().HasForeignKey(allowance => allowance.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        // The quota ledger. No foreign keys: consumed quota stays consumed whatever later happens to the request. The key
        // on the format is what makes it impossible to charge one acquisition twice.
        builder.Entity<AcquisitionCharge>(entity =>
        {
            entity.ToTable("charges", "acquisition");
            entity.HasKey(charge => charge.RequestFormatId);
            entity.Property(charge => charge.RequestFormatId).HasColumnName("request_format_id").ValueGeneratedNever();
            entity.Property(charge => charge.RequestId).HasColumnName("request_id");
            entity.Property(charge => charge.UserId).HasColumnName("user_id");
            entity.Property(charge => charge.ChargedAtUtc).HasColumnName("charged_at_utc").HasColumnType("timestamp with time zone");
            entity.HasIndex(charge => charge.ChargedAtUtc);
            entity.HasIndex(charge => new { charge.UserId, charge.ChargedAtUtc });
        });

        builder.Entity<MaintenanceSettings>(entity =>
        {
            entity.ToTable("maintenance_settings", "acquisition");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.RejectedDays).HasColumnName("rejected_days");
            entity.Property(settings => settings.RuledOutDays).HasColumnName("ruled_out_days");
            entity.Property(settings => settings.WaitingEbookDays).HasColumnName("waiting_ebook_days");
            entity.Property(settings => settings.WaitingAudiobookDays).HasColumnName("waiting_audiobook_days");
            entity.Property(settings => settings.StuckDays).HasColumnName("stuck_days");
            entity.Property(settings => settings.HeldCapGb).HasColumnName("held_cap_gb");
            entity.Property(settings => settings.OrphanGraceHours).HasColumnName("orphan_grace_hours");
            entity.Property(settings => settings.PressureDays).HasColumnName("pressure_days");
            entity.Property(settings => settings.EvidenceDays).HasColumnName("evidence_days");
            entity.Property(settings => settings.SemanticFindingDays).HasColumnName("semantic_finding_days");
            entity.Property(settings => settings.AttemptDays).HasColumnName("attempt_days");
            entity.Property(settings => settings.SearchMemoryDays).HasColumnName("search_memory_days");
            entity.Property(settings => settings.NotificationDays).HasColumnName("notification_days");
            entity.Property(settings => settings.AlertDays).HasColumnName("alert_days");
            entity.Property(settings => settings.CommunicationDays).HasColumnName("communication_days");
            entity.Property(settings => settings.AuditDays).HasColumnName("audit_days");
            entity.Property(settings => settings.UpgradeScanIntervalDays).HasColumnName("upgrade_scan_interval_days");
            entity.Property(settings => settings.StorageLastRunRemoved).HasColumnName("storage_last_run_removed");
            entity.Property(settings => settings.StorageLastRunFailures).HasColumnName("storage_last_run_failures");
            entity.Property(settings => settings.DatabaseLastRunRemoved).HasColumnName("database_last_run_removed");
            entity.Property(settings => settings.DatabaseLastRunFailures).HasColumnName("database_last_run_failures");
            entity.Property(settings => settings.UpgradeLastRunProposed).HasColumnName("upgrade_last_run_proposed");
            entity.Property(settings => settings.UpgradeLastRunFailures).HasColumnName("upgrade_last_run_failures");
            entity.Property(settings => settings.StorageLastRunAtUtc).HasColumnName("storage_last_run_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.DatabaseLastRunAtUtc).HasColumnName("database_last_run_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpgradeLastRunAtUtc).HasColumnName("upgrade_last_run_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Customized).HasColumnName("customized");
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.Version).HasColumnName("xmin").IsRowVersion();
        });

        builder.Entity<LibraryUpgradeSettings>(entity =>
        {
            entity.ToTable("library_upgrade_settings", "acquisition");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.AutoReplace).HasColumnName("auto_replace");
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Version).HasColumnName("xmin").IsRowVersion();
        });

        builder.Entity<LibraryUpgrade>(entity =>
        {
            entity.ToTable("library_upgrades", "acquisition");
            entity.HasKey(upgrade => upgrade.Id);
            entity.Property(upgrade => upgrade.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(upgrade => upgrade.RequestId).HasColumnName("request_id");
            entity.Property(upgrade => upgrade.RequestFormatId).HasColumnName("request_format_id");
            entity.Property(upgrade => upgrade.DeliveredAssetId).HasColumnName("delivered_asset_id");
            entity.Property(upgrade => upgrade.ProviderId).HasColumnName("provider_id").HasMaxLength(128).IsRequired();
            entity.Property(upgrade => upgrade.CandidateReference).HasColumnName("candidate_reference").HasMaxLength(512).IsRequired();
            entity.Property(upgrade => upgrade.CandidateFingerprint).HasColumnName("candidate_fingerprint").HasMaxLength(128);
            entity.Property(upgrade => upgrade.Reasons).HasColumnName("reasons").HasMaxLength(LibraryUpgrade.MaxReasonsLength).IsRequired();
            entity.Property(upgrade => upgrade.State).HasColumnName("state").HasConversion<string>().HasMaxLength(24);
            entity.Property(upgrade => upgrade.NewAssetId).HasColumnName("new_asset_id");
            entity.Property(upgrade => upgrade.FailureReason).HasColumnName("failure_reason").HasMaxLength(512);
            entity.Property(upgrade => upgrade.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(upgrade => upgrade.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(upgrade => upgrade.CompletedAtUtc).HasColumnName("completed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(upgrade => upgrade.StartDeferredAtUtc).HasColumnName("start_deferred_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(upgrade => upgrade.Version).HasColumnName("xmin").IsRowVersion();
            entity.Ignore(upgrade => upgrade.IsOpen);

            // At most one open upgrade per format, enforced by the database and not only by the service.
            entity.HasIndex(upgrade => upgrade.RequestFormatId).IsUnique()
                .HasFilter("state IN ('Proposed','Acquiring','Publishing','Verified')");
            entity.HasIndex(upgrade => new { upgrade.RequestFormatId, upgrade.CreatedAtUtc });

            entity.HasOne<RequestFormat>().WithMany().HasForeignKey(upgrade => upgrade.RequestFormatId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ProviderInteractionAlert>(entity =>
        {
            entity.ToTable("provider_interaction_alerts", "acquisition");
            entity.HasKey(alert => alert.Id);
            entity.Property(alert => alert.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(alert => alert.ExternalProviderId).HasColumnName("external_provider_id");
            entity.Property(alert => alert.ProviderId).HasColumnName("provider_id").HasMaxLength(128).IsRequired();
            entity.Property(alert => alert.ProviderDisplayName).HasColumnName("provider_display_name").HasMaxLength(256).IsRequired();
            entity.Property(alert => alert.State).HasColumnName("state").HasConversion<string>().HasMaxLength(32);
            entity.Property(alert => alert.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(alert => alert.ClaimedJobId).HasColumnName("claimed_job_id");
            entity.Property(alert => alert.ClaimedByUserId).HasColumnName("claimed_by_user_id");
            entity.Property(alert => alert.ClaimedByDisplayName).HasColumnName("claimed_by_display_name").HasMaxLength(256);
            entity.Property(alert => alert.ClaimedAtUtc).HasColumnName("claimed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(alert => alert.ClosedAtUtc).HasColumnName("closed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(alert => alert.CloseReason).HasColumnName("close_reason").HasMaxLength(64);
            entity.Property(alert => alert.Version).HasColumnName("xmin").IsRowVersion();

            // HUMAN-ACQ-1 D5: at most one open alert per provider, enforced at
            // the database, not merely in application logic.
            entity.HasIndex(alert => alert.ExternalProviderId)
                .IsUnique()
                .HasFilter("state IN ('Open','Claimed')");

            entity.HasOne<ExternalProvider>()
                .WithMany()
                .HasForeignKey(alert => alert.ExternalProviderId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(alert => alert.Recipients)
                .WithOne(recipient => recipient.Alert)
                .HasForeignKey(recipient => recipient.AlertId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.Navigation(alert => alert.Recipients).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        builder.Entity<ProviderInteractionAlertRecipient>(entity =>
        {
            entity.ToTable("provider_interaction_alert_recipients", "acquisition");
            entity.HasKey(recipient => recipient.Id);
            entity.Property(recipient => recipient.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(recipient => recipient.AlertId).HasColumnName("alert_id");
            entity.Property(recipient => recipient.UserId).HasColumnName("user_id");
            entity.Property(recipient => recipient.DeliveryState).HasColumnName("delivery_state").HasConversion<string>().HasMaxLength(32);
            entity.Property(recipient => recipient.TokenHash).HasColumnName("token_hash")
                .HasMaxLength(ProviderInteractionAlertRecipient.MaxTokenHashLength);
            entity.Property(recipient => recipient.TokenConsumedAtUtc).HasColumnName("token_consumed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(recipient => recipient.TokenRevokedAtUtc).HasColumnName("token_revoked_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(recipient => recipient.RoomId).HasColumnName("room_id")
                .HasMaxLength(ProviderInteractionAlertRecipient.MaxRoomOrEventIdLength);
            entity.Property(recipient => recipient.EventId).HasColumnName("event_id")
                .HasMaxLength(ProviderInteractionAlertRecipient.MaxRoomOrEventIdLength);
            entity.Property(recipient => recipient.SendAttempts).HasColumnName("send_attempts");
            entity.Property(recipient => recipient.LastError).HasColumnName("last_error")
                .HasMaxLength(ProviderInteractionAlertRecipient.MaxLastErrorLength);
            entity.Property(recipient => recipient.SentAtUtc).HasColumnName("sent_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(recipient => recipient.RenderedState).HasColumnName("rendered_state").HasMaxLength(32);
            entity.Property(recipient => recipient.Version).HasColumnName("xmin").IsRowVersion();

            entity.HasIndex(recipient => recipient.TokenHash).IsUnique().HasFilter("token_hash IS NOT NULL");
            entity.HasIndex(recipient => recipient.AlertId);

            entity.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(recipient => recipient.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureSecurity(ModelBuilder builder)
    {
        builder.Entity<ArtifactEvidence>(entity =>
        {
            entity.ToTable("artifact_evidence", "security");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(item => item.MediaAssetId).HasColumnName("media_asset_id");
            entity.Property(item => item.Sha256).HasColumnName("sha256").HasMaxLength(64);
            entity.Property(item => item.EvidenceSchemaVersion).HasColumnName("evidence_schema_version");
            entity.Property(item => item.RecordKind).HasColumnName("record_kind").HasMaxLength(ArtifactEvidence.MaxRecordKindLength);
            entity.Property(item => item.RecordId).HasColumnName("record_id");
            entity.Property(item => item.FindingId).HasColumnName("finding_id").HasMaxLength(ArtifactEvidence.MaxFindingIdLength);
            entity.Property(item => item.Dimension).HasColumnName("dimension").HasConversion<string>().HasMaxLength(32);
            entity.Property(item => item.Code).HasColumnName("code").HasMaxLength(ArtifactEvidence.MaxCodeLength);
            entity.Property(item => item.Polarity).HasColumnName("polarity").HasConversion<string>().HasMaxLength(32);
            entity.Property(item => item.Source).HasColumnName("source").HasMaxLength(ArtifactEvidence.MaxSourceLength);
            entity.Property(item => item.Value).HasColumnName("value").HasMaxLength(ArtifactEvidence.MaxValueLength);
            entity.Property(item => item.ToolVersion).HasColumnName("tool_version").HasMaxLength(ArtifactEvidence.MaxToolVersionLength);
            entity.Property(item => item.RecordedAtUtc).HasColumnName("recorded_at_utc").HasColumnType("timestamp with time zone");

            // A finding is cited by (record, finding); that pair is unique per asset.
            entity.HasIndex(item => new { item.MediaAssetId, item.RecordId, item.FindingId }).IsUnique();
            entity.HasIndex(item => new { item.MediaAssetId, item.RecordedAtUtc });

            entity.HasOne<MediaAsset>()
                .WithMany()
                .HasForeignKey(item => item.MediaAssetId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<SecurityEvaluation>(entity =>
        {
            entity.ToTable("security_evaluations", "security");
            entity.HasKey(evaluation => evaluation.Id);
            entity.Property(evaluation => evaluation.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(evaluation => evaluation.AssetId).HasColumnName("asset_id");
            entity.Property(evaluation => evaluation.PolicyVersion).HasColumnName("policy_version").HasMaxLength(32);
            entity.Property(evaluation => evaluation.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
            entity.Property(evaluation => evaluation.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(evaluation => evaluation.CompletedAtUtc).HasColumnName("completed_at_utc").HasColumnType("timestamp with time zone");

            // The admin asset-review surface looks up the most recent evaluation
            // for one asset.
            entity.HasIndex(evaluation => new { evaluation.AssetId, evaluation.CreatedAtUtc });

            entity.HasOne<MediaAsset>()
                .WithMany()
                .HasForeignKey(evaluation => evaluation.AssetId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(evaluation => evaluation.ScanResults)
                .WithOne()
                .HasForeignKey(result => result.SecurityEvaluationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(evaluation => evaluation.ValidationResults)
                .WithOne()
                .HasForeignKey(result => result.SecurityEvaluationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(evaluation => evaluation.Approvals)
                .WithOne()
                .HasForeignKey(approval => approval.SecurityEvaluationId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.Navigation(evaluation => evaluation.ScanResults).UsePropertyAccessMode(PropertyAccessMode.Field);
            entity.Navigation(evaluation => evaluation.ValidationResults).UsePropertyAccessMode(PropertyAccessMode.Field);
            entity.Navigation(evaluation => evaluation.Approvals).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        builder.Entity<SecurityScanResult>(entity =>
        {
            entity.ToTable("security_scan_results", "security");
            entity.HasKey(result => result.Id);
            entity.Property(result => result.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(result => result.SecurityEvaluationId).HasColumnName("security_evaluation_id");
            entity.Property(result => result.ScannerId).HasColumnName("scanner_id").HasMaxLength(64);
            entity.Property(result => result.IsRequired).HasColumnName("is_required");
            entity.Property(result => result.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
            entity.Property(result => result.ThreatName).HasColumnName("threat_name").HasMaxLength(256);
            entity.Property(result => result.ScannerVersion).HasColumnName("scanner_version").HasMaxLength(64);
            entity.Property(result => result.ScannedAtUtc).HasColumnName("scanned_at_utc").HasColumnType("timestamp with time zone");
        });

        builder.Entity<FormatValidationResult>(entity =>
        {
            entity.ToTable("format_validation_results", "security");
            entity.HasKey(result => result.Id);
            entity.Property(result => result.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(result => result.SecurityEvaluationId).HasColumnName("security_evaluation_id");
            entity.Property(result => result.ValidatorId).HasColumnName("validator_id").HasMaxLength(64);
            entity.Property(result => result.IsValid).HasColumnName("is_valid");
            entity.Property(result => result.Message).HasColumnName("message").HasMaxLength(1_024);
            entity.Property(result => result.ValidatedAtUtc).HasColumnName("validated_at_utc").HasColumnType("timestamp with time zone");
        });

        builder.Entity<Approval>(entity =>
        {
            entity.ToTable("approvals", "security");
            entity.HasKey(approval => approval.Id);
            entity.Property(approval => approval.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(approval => approval.SecurityEvaluationId).HasColumnName("security_evaluation_id");
            entity.Property(approval => approval.Decision).HasColumnName("decision").HasConversion<string>().HasMaxLength(32);
            entity.Property(approval => approval.ActorType).HasColumnName("actor_type").HasConversion<string>().HasMaxLength(32);
            entity.Property(approval => approval.ActorUserId).HasColumnName("actor_user_id");
            entity.Property(approval => approval.PolicyName).HasColumnName("policy_name").HasMaxLength(128);
            entity.Property(approval => approval.Reason).HasColumnName("reason").HasMaxLength(Approval.MaxReasonLength);
            entity.Property(approval => approval.DecidedAtUtc).HasColumnName("decided_at_utc").HasColumnType("timestamp with time zone");
        });
    }

    private static void ConfigureAudit(ModelBuilder builder)
    {
        builder.Entity<AuditEvent>(entity =>
        {
            entity.ToTable("audit_events", "audit");
            entity.HasKey(auditEvent => auditEvent.Id);
            entity.Property(auditEvent => auditEvent.Id).HasColumnName("id");
            entity.Property(auditEvent => auditEvent.Action).HasColumnName("action").HasMaxLength(128).IsRequired();
            entity.Property(auditEvent => auditEvent.SubjectType).HasColumnName("subject_type").HasMaxLength(128).IsRequired();
            entity.Property(auditEvent => auditEvent.SubjectId).HasColumnName("subject_id").HasMaxLength(256);
            entity.Property(auditEvent => auditEvent.ActorUserId).HasColumnName("actor_user_id");
            entity.Property(auditEvent => auditEvent.ActorDisplayName).HasColumnName("actor_display_name").HasMaxLength(256);
            entity.Property(auditEvent => auditEvent.Detail).HasColumnName("detail").HasColumnType("jsonb");
            entity.Property(auditEvent => auditEvent.OccurredAtUtc).HasColumnName("occurred_at_utc").HasColumnType("timestamp with time zone");
            entity.HasIndex(auditEvent => auditEvent.OccurredAtUtc);
            entity.HasIndex(auditEvent => new { auditEvent.SubjectType, auditEvent.SubjectId });
        });
    }

    private static void ConfigurePublishing(ModelBuilder builder)
    {
        builder.Entity<CwaSettings>(entity =>
        {
            entity.ToTable("cwa_settings", "publishing");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.IsEreaderDeliveryEnabled).HasColumnName("is_ereader_delivery_enabled");
            entity.Property(settings => settings.IngestLastTestedAtUtc).HasColumnName("ingest_last_tested_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.IngestLastTestSucceeded).HasColumnName("ingest_last_test_succeeded");
            entity.Property(settings => settings.IngestLastTestMessage).HasColumnName("ingest_last_test_message").HasMaxLength(512);
            entity.Property(settings => settings.IngestConnectionResult).HasColumnName("ingest_connection_result").HasConversion<string>().HasMaxLength(16);
            entity.Property(settings => settings.IngestFolderAccessResult).HasColumnName("ingest_folder_access_result").HasConversion<string>().HasMaxLength(16);
            entity.Property(settings => settings.IngestWriteResult).HasColumnName("ingest_write_result").HasConversion<string>().HasMaxLength(16);
            entity.Property(settings => settings.IngestWriteTestedAtUtc).HasColumnName("ingest_write_tested_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.IngestWriteMessage).HasColumnName("ingest_write_message").HasMaxLength(512);
            entity.Property(settings => settings.OpdsLastTestedAtUtc).HasColumnName("opds_last_tested_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.OpdsLastTestSucceeded).HasColumnName("opds_last_test_succeeded");
            entity.Property(settings => settings.OpdsLastTestMessage).HasColumnName("opds_last_test_message").HasMaxLength(512);
            entity.Property(settings => settings.EreaderLastTestedAtUtc).HasColumnName("ereader_last_tested_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.EreaderLastTestSucceeded).HasColumnName("ereader_last_test_succeeded");
            entity.Property(settings => settings.EreaderLastTestMessage).HasColumnName("ereader_last_test_message").HasMaxLength(512);
            entity.Property(settings => settings.IsEnabled).HasColumnName("is_enabled");
            entity.Property(settings => settings.TransportMode).HasColumnName("transport_mode").HasConversion<string>().HasMaxLength(32);
            entity.Property(settings => settings.LocalIngestPath).HasColumnName("local_ingest_path").HasMaxLength(1_024);
            entity.Property(settings => settings.SftpHost).HasColumnName("sftp_host").HasMaxLength(256);
            entity.Property(settings => settings.SftpPort).HasColumnName("sftp_port");
            entity.Property(settings => settings.SftpUsername).HasColumnName("sftp_username").HasMaxLength(256);
            entity.Property(settings => settings.SftpIngestPath).HasColumnName("sftp_ingest_path").HasMaxLength(1_024);
            entity.Property(settings => settings.SftpAuthenticationMode).HasColumnName("sftp_authentication_mode").HasConversion<string>().HasMaxLength(32).HasDefaultValue(CwaSftpAuthenticationMode.PrivateKey)
                // 1-based enum, constructor sets PrivateKey: 0 never occurs. See ConfidenceLevel above.
                .HasSentinel((CwaSftpAuthenticationMode)0);
            entity.Property(settings => settings.ProtectedSftpPrivateKey).HasColumnName("protected_sftp_private_key").HasMaxLength(8_192);
            entity.Property(settings => settings.SftpPrivateKeyFormatVersion).HasColumnName("sftp_private_key_format_version");
            entity.Property(settings => settings.SftpPrivateKeyHint).HasColumnName("sftp_private_key_hint").HasMaxLength(8);
            entity.Property(settings => settings.SftpPrivateKeySetAtUtc).HasColumnName("sftp_private_key_set_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.ProtectedSftpPassphrase).HasColumnName("protected_sftp_passphrase").HasMaxLength(2_048);
            entity.Property(settings => settings.SftpPassphraseFormatVersion).HasColumnName("sftp_passphrase_format_version");
            entity.Property(settings => settings.SftpPassphraseHint).HasColumnName("sftp_passphrase_hint").HasMaxLength(8);
            entity.Property(settings => settings.SftpPassphraseSetAtUtc).HasColumnName("sftp_passphrase_set_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.ProtectedSftpPassword).HasColumnName("protected_sftp_password").HasMaxLength(2_048);
            entity.Property(settings => settings.SftpPasswordFormatVersion).HasColumnName("sftp_password_format_version");
            entity.Property(settings => settings.SftpPasswordHint).HasColumnName("sftp_password_hint").HasMaxLength(8);
            entity.Property(settings => settings.SftpPasswordSetAtUtc).HasColumnName("sftp_password_set_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.SftpHostKeyFingerprint).HasColumnName("sftp_host_key_fingerprint").HasMaxLength(128);
            entity.Property(settings => settings.SftpHostKeyTrustedAtUtc).HasColumnName("sftp_host_key_trusted_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.OpdsBaseUrl).HasColumnName("opds_base_url").HasMaxLength(512);
            entity.Property(settings => settings.PublicUrl).HasColumnName("public_url").HasMaxLength(512);
            entity.Property(settings => settings.OpdsUsername).HasColumnName("opds_username").HasMaxLength(256);
            entity.Property(settings => settings.ProtectedOpdsPassword).HasColumnName("protected_opds_password").HasMaxLength(2_048);
            entity.Property(settings => settings.OpdsPasswordFormatVersion).HasColumnName("opds_password_format_version");
            entity.Property(settings => settings.OpdsPasswordHint).HasColumnName("opds_password_hint").HasMaxLength(8);
            entity.Property(settings => settings.OpdsPasswordSetAtUtc).HasColumnName("opds_password_set_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.EreaderServiceAccountUsername).HasColumnName("ereader_service_account_username").HasMaxLength(256);
            entity.Property(settings => settings.ProtectedEreaderServiceAccountPassword).HasColumnName("protected_ereader_service_account_password").HasMaxLength(2_048);
            entity.Property(settings => settings.EreaderServiceAccountPasswordFormatVersion).HasColumnName("ereader_service_account_password_format_version");
            entity.Property(settings => settings.EreaderServiceAccountPasswordHint).HasColumnName("ereader_service_account_password_hint").HasMaxLength(8);
            entity.Property(settings => settings.EreaderServiceAccountPasswordSetAtUtc).HasColumnName("ereader_service_account_password_set_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.LastTestedAtUtc).HasColumnName("last_tested_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.LastTestSucceeded).HasColumnName("last_test_succeeded");
            entity.Property(settings => settings.LastTestMessage).HasColumnName("last_test_message").HasMaxLength(512);
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Version).HasColumnName("xmin").IsRowVersion();
        });

        builder.Entity<AudiobookshelfSettings>(entity =>
        {
            entity.ToTable("audiobookshelf_settings", "publishing");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.IsEnabled).HasColumnName("is_enabled");
            entity.Property(settings => settings.BaseUrl).HasColumnName("base_url").HasMaxLength(512);
            entity.Property(settings => settings.PublicUrl).HasColumnName("public_url").HasMaxLength(512);
            entity.Property(settings => settings.LibraryId).HasColumnName("library_id").HasMaxLength(128);
            entity.Property(settings => settings.FolderId).HasColumnName("folder_id").HasMaxLength(128);
            entity.Property(settings => settings.ProtectedApiToken).HasColumnName("protected_api_token").HasMaxLength(2_048);
            entity.Property(settings => settings.ApiTokenFormatVersion).HasColumnName("api_token_format_version");
            entity.Property(settings => settings.ApiTokenHint).HasColumnName("api_token_hint").HasMaxLength(8);
            entity.Property(settings => settings.ApiTokenSetAtUtc).HasColumnName("api_token_set_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.LastTestedAtUtc).HasColumnName("last_tested_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.LastTestSucceeded).HasColumnName("last_test_succeeded");
            entity.Property(settings => settings.LastTestMessage).HasColumnName("last_test_message").HasMaxLength(512);
            entity.Property(settings => settings.LastConnectionResult).HasColumnName("last_connection_result").HasConversion<string>().HasMaxLength(16);
            entity.Property(settings => settings.LastLibraryAccessResult).HasColumnName("last_library_access_result").HasConversion<string>().HasMaxLength(16);
            entity.Property(settings => settings.LastUploadPermissionResult).HasColumnName("last_upload_permission_result").HasConversion<string>().HasMaxLength(16);
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Version).HasColumnName("xmin").IsRowVersion();
        });

        builder.Entity<LibraryImport>(entity =>
        {
            entity.ToTable("library_imports", "publishing");
            entity.HasKey(import => import.Id);
            entity.Property(import => import.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(import => import.AssetId).HasColumnName("asset_id");
            entity.Property(import => import.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
            entity.Property(import => import.ExternalBookId).HasColumnName("external_book_id").HasMaxLength(256);
            entity.Property(import => import.TargetFilename).HasColumnName("target_filename").HasMaxLength(512);
            entity.Property(import => import.FailureReason).HasColumnName("failure_reason").HasMaxLength(2_000);
            entity.Property(import => import.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(import => import.CompletedAtUtc).HasColumnName("completed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(import => import.Version).HasColumnName("xmin").IsRowVersion();

            entity.HasIndex(import => import.AssetId);

            entity.HasOne<MediaAsset>()
                .WithMany()
                .HasForeignKey(import => import.AssetId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<AudiobookshelfDelivery>(entity =>
        {
            // Table name intentionally left as "deliveries" (unchanged) --
            // this rename is a CLR type rename only, not a schema change.
            entity.ToTable("deliveries", "publishing");
            entity.HasKey(delivery => delivery.Id);
            entity.Property(delivery => delivery.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(delivery => delivery.AssetId).HasColumnName("asset_id");
            entity.Property(delivery => delivery.BundleId).HasColumnName("bundle_id");
            entity.Property(delivery => delivery.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
            entity.Property(delivery => delivery.ExternalItemId).HasColumnName("external_item_id").HasMaxLength(256);
            entity.Property(delivery => delivery.FailureReason).HasColumnName("failure_reason").HasMaxLength(2_000);
            entity.Property(delivery => delivery.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(delivery => delivery.CompletedAtUtc).HasColumnName("completed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(delivery => delivery.UploadDestination).HasColumnName("upload_destination").HasMaxLength(512);
            entity.Property(delivery => delivery.UploadLibraryId).HasColumnName("upload_library_id").HasMaxLength(128);
            entity.Property(delivery => delivery.UploadFolderId).HasColumnName("upload_folder_id").HasMaxLength(128);
            entity.Property(delivery => delivery.UploadTitle).HasColumnName("upload_title").HasMaxLength(1_024);
            entity.Property(delivery => delivery.UploadAuthor).HasColumnName("upload_author").HasMaxLength(1_024);
            entity.Property(delivery => delivery.Version).HasColumnName("xmin").IsRowVersion();

            entity.HasIndex(delivery => delivery.AssetId);
            entity.HasIndex(delivery => delivery.BundleId);

            entity.HasOne<MediaAsset>()
                .WithMany()
                .HasForeignKey(delivery => delivery.AssetId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureDelivery(ModelBuilder builder)
    {
        builder.Entity<DeliveryTarget>(entity =>
        {
            entity.ToTable("delivery_targets", "delivery");
            entity.HasKey(target => target.Id);
            entity.Property(target => target.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(target => target.UserId).HasColumnName("user_id");
            entity.Property(target => target.Provider).HasColumnName("provider").HasConversion<string>().HasMaxLength(32);
            entity.Property(target => target.Name).HasColumnName("name").HasMaxLength(DeliveryTarget.MaxNameLength);
            entity.Property(target => target.Address).HasColumnName("address").HasMaxLength(DeliveryTarget.MaxAddressLength);
            entity.Property(target => target.IsEnabled).HasColumnName("is_enabled");
            entity.Property(target => target.SendByDefault).HasColumnName("send_by_default").HasDefaultValue(true);
            entity.Property(target => target.DeletedAtUtc).HasColumnName("deleted_at_utc").HasColumnType("timestamp with time zone");
            ConfigureTimestamps(entity);

            // A user's own settings page lists their targets.
            entity.HasIndex(target => target.UserId);

            entity.HasOne<AppUser>().WithMany().HasForeignKey(target => target.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<DeliveryAttempt>(entity =>
        {
            entity.ToTable("delivery_attempts", "delivery");
            entity.HasKey(attempt => attempt.Id);
            entity.Property(attempt => attempt.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(attempt => attempt.DeliveryId).HasColumnName("delivery_id");
            entity.Property(attempt => attempt.RequestId).HasColumnName("request_id");
            entity.Property(attempt => attempt.UserId).HasColumnName("user_id");
            entity.Property(attempt => attempt.DeliveryTargetId).HasColumnName("delivery_target_id");
            entity.Property(attempt => attempt.Provider).HasColumnName("provider").HasMaxLength(64);
            entity.Property(attempt => attempt.ExternalBookId).HasColumnName("external_book_id").HasMaxLength(256);
            entity.Property(attempt => attempt.BookFormat).HasColumnName("book_format").HasMaxLength(32);
            entity.Property(attempt => attempt.Convert).HasColumnName("convert");
            entity.Property(attempt => attempt.AttemptNumber).HasColumnName("attempt_number");
            entity.Property(attempt => attempt.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
            entity.Property(attempt => attempt.StartedAtUtc).HasColumnName("started_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(attempt => attempt.CompletedAtUtc).HasColumnName("completed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(attempt => attempt.FailureReason).HasColumnName("failure_reason").HasMaxLength(2_000);
            entity.Property(attempt => attempt.IsRetryable).HasColumnName("is_retryable");
            entity.Property(attempt => attempt.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(attempt => attempt.BookTitle).HasColumnName("book_title").HasMaxLength(512);
            entity.Property(attempt => attempt.ConfirmationStatus).HasColumnName("confirmation_status").HasConversion<string>().HasMaxLength(32);
            entity.Property(attempt => attempt.ConfirmedAtUtc).HasColumnName("confirmed_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(attempt => attempt.Version).HasColumnName("xmin").IsRowVersion();

            // Idempotency check before releasing (ReleaseForRequestFormatAsync)
            // and per-request delivery history lookups.
            entity.HasIndex(attempt => new { attempt.RequestId, attempt.UserId });
            entity.HasIndex(attempt => new { attempt.DeliveryId, attempt.AttemptNumber })
                .IsUnique().HasDatabaseName("ux_delivery_chain_attempt");
            entity.HasIndex(attempt => new { attempt.RequestId, attempt.UserId, attempt.DeliveryTargetId }, "InitialRequestDelivery")
                .IsUnique().HasDatabaseName("ux_delivery_request_user_target")
                .HasFilter("request_id IS NOT NULL AND attempt_number = 1");

            // The retry sweep's own query.
            entity.HasIndex(attempt => new { attempt.Status, attempt.IsRetryable, attempt.CompletedAtUtc });

            // Restrict: delivery history outlives request-record changes, the
            // same rationale as AcquisitionJob's own foreign keys. Nullable and
            // optional -- the existing-book fast path has no BookRequest at all.
            entity.HasOne<BookRequest>()
                .WithMany()
                .HasForeignKey(attempt => attempt.RequestId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne<AppUser>().WithMany().HasForeignKey(attempt => attempt.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne<DeliveryTarget>().WithMany().HasForeignKey(attempt => attempt.DeliveryTargetId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigurePolicy(ModelBuilder builder)
    {
        builder.Entity<AcquisitionPolicySettings>(entity =>
        {
            entity.ToTable("acquisition_policy_settings", "policy");
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(settings => settings.DefaultProfileId).HasColumnName("default_profile_id").HasMaxLength(64).IsRequired();
            entity.Property(settings => settings.AskWhenRestrictedCopyExists).HasColumnName("ask_when_restricted_copy_exists").HasDefaultValue(true);
            entity.Property(settings => settings.UpdatedByUserId).HasColumnName("updated_by_user_id");
            entity.Property(settings => settings.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
            entity.Property(settings => settings.Version).HasColumnName("xmin").IsRowVersion();
        });
    }

    private static void ConfigureCatalog(ModelBuilder builder)
    {
        builder.Entity<Author>(entity =>
        {
            entity.ToTable("authors", "catalog");
            entity.HasKey(author => author.Id);
            entity.Property(author => author.Id).HasColumnName("id");
            entity.Property(author => author.CanonicalName).HasColumnName("canonical_name").HasMaxLength(512).IsRequired();
            entity.Property(author => author.NormalizedName).HasColumnName("normalized_name").HasMaxLength(512).IsRequired();
            entity.Property(author => author.SortName).HasColumnName("sort_name").HasMaxLength(512);
            entity.Property(author => author.Biography).HasColumnName("biography").HasMaxLength(16_000);
            ConfigureTimestamps(entity);
            entity.HasIndex(author => author.NormalizedName);
        });

        builder.Entity<Work>(entity =>
        {
            entity.ToTable("works", "catalog");
            entity.HasKey(work => work.Id);
            entity.Property(work => work.Id).HasColumnName("id");
            entity.Property(work => work.CanonicalTitle).HasColumnName("canonical_title").HasMaxLength(1_000).IsRequired();
            entity.Property(work => work.NormalizedTitle).HasColumnName("normalized_title").HasMaxLength(1_000).IsRequired();
            entity.Property(work => work.Description).HasColumnName("description").HasMaxLength(16_000);
            entity.Property(work => work.CoverUrl).HasColumnName("cover_url").HasMaxLength(2_048);
            entity.Property(work => work.FirstPublicationDate).HasColumnName("first_publication_date");
            entity.Property(work => work.CatalogPageCount).HasColumnName("catalog_page_count");
            entity.Property(work => work.CatalogAudioDurationSeconds).HasColumnName("catalog_audio_duration_seconds");
            entity.Property(work => work.CatalogLengthSource).HasColumnName("catalog_length_source").HasMaxLength(64);
            entity.Property(work => work.PublicationStatus).HasColumnName("publication_status").HasConversion<string>().HasMaxLength(32);
            entity.Property(work => work.IsRetired).HasColumnName("is_retired");
            entity.Property(work => work.ReplacedById).HasColumnName("replaced_by_id");
            entity.Property(work => work.VersionClass).HasColumnName("version_class").HasMaxLength(32);
            entity.Property(work => work.FirstPublicationPrecision).HasColumnName("first_publication_precision").HasConversion<string>().HasMaxLength(16);
            entity.Property(work => work.FirstPublicationBasis).HasColumnName("first_publication_basis").HasConversion<string>().HasMaxLength(32);
            ConfigureTimestamps(entity);
            entity.HasIndex(work => work.NormalizedTitle);
            entity.HasIndex(work => work.ReplacedById);
            entity.HasOne<Work>()
                .WithMany()
                .HasForeignKey(work => work.ReplacedById)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<WorkAuthor>(entity =>
        {
            entity.ToTable("work_authors", "catalog");
            entity.HasKey(workAuthor => new { workAuthor.WorkId, workAuthor.AuthorId });
            entity.Property(workAuthor => workAuthor.WorkId).HasColumnName("work_id");
            entity.Property(workAuthor => workAuthor.AuthorId).HasColumnName("author_id");
            entity.Property(workAuthor => workAuthor.Ordinal).HasColumnName("ordinal");
            entity.Property(workAuthor => workAuthor.Role).HasColumnName("role").HasMaxLength(128);
            entity.Property(workAuthor => workAuthor.BindingBasis).HasColumnName("binding_basis").HasConversion<string>().HasMaxLength(32);
            entity.HasIndex(workAuthor => new { workAuthor.WorkId, workAuthor.Ordinal }).IsUnique();
            entity.HasOne(workAuthor => workAuthor.Work)
                .WithMany(work => work.Authors)
                .HasForeignKey(workAuthor => workAuthor.WorkId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(workAuthor => workAuthor.Author)
                .WithMany(author => author.WorkAuthors)
                .HasForeignKey(workAuthor => workAuthor.AuthorId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Edition>(entity =>
        {
            entity.ToTable("editions", "catalog");
            entity.HasKey(edition => edition.Id);
            entity.Property(edition => edition.Id).HasColumnName("id");
            entity.Property(edition => edition.WorkId).HasColumnName("work_id");
            entity.Property(edition => edition.Title).HasColumnName("title").HasMaxLength(1_000).IsRequired();
            entity.Property(edition => edition.Publisher).HasColumnName("publisher").HasMaxLength(512);
            entity.Property(edition => edition.Language).HasColumnName("language").HasMaxLength(32);
            entity.Property(edition => edition.PublicationDate).HasColumnName("publication_date");
            entity.Property(edition => edition.Isbn13).HasColumnName("isbn13").HasMaxLength(13);
            entity.Property(edition => edition.Format).HasColumnName("format").HasConversion<string>().HasMaxLength(32);
            entity.Property(edition => edition.IdentityBasis).HasColumnName("identity_basis").HasConversion<string>().HasMaxLength(32);
            entity.Property(edition => edition.SourceProviderId).HasColumnName("source_provider_id").HasMaxLength(128);
            entity.Property(edition => edition.PublicationPrecision).HasColumnName("publication_precision").HasConversion<string>().HasMaxLength(16);
            ConfigureTimestamps(entity);
            entity.HasIndex(edition => edition.Isbn13).IsUnique().HasFilter("isbn13 IS NOT NULL");
            entity.HasOne(edition => edition.Work)
                .WithMany(work => work.Editions)
                .HasForeignKey(edition => edition.WorkId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Series>(entity =>
        {
            entity.ToTable("series", "catalog");
            entity.HasKey(series => series.Id);
            entity.Property(series => series.Id).HasColumnName("id");
            entity.Property(series => series.Name).HasColumnName("name").HasMaxLength(1_000).IsRequired();
            entity.Property(series => series.NormalizedName).HasColumnName("normalized_name").HasMaxLength(1_000).IsRequired();
            entity.Property(series => series.Description).HasColumnName("description").HasMaxLength(16_000);
            entity.Property(series => series.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32);
            ConfigureTimestamps(entity);
            entity.HasIndex(series => series.NormalizedName);
        });

        builder.Entity<SeriesEntry>(entity =>
        {
            entity.ToTable("series_entries", "catalog");
            entity.HasKey(seriesEntry => seriesEntry.Id);
            entity.Property(seriesEntry => seriesEntry.Id).HasColumnName("id");
            entity.Property(seriesEntry => seriesEntry.SeriesId).HasColumnName("series_id");
            entity.Property(seriesEntry => seriesEntry.WorkId).HasColumnName("work_id");
            entity.Property(seriesEntry => seriesEntry.PositionLabel).HasColumnName("position_label").HasMaxLength(128);
            entity.Property(seriesEntry => seriesEntry.PositionSort).HasColumnName("position_sort").HasPrecision(10, 3);
            entity.Property(seriesEntry => seriesEntry.IsPrimary).HasColumnName("is_primary");
            entity.Property(seriesEntry => seriesEntry.BindingBasis).HasColumnName("binding_basis").HasConversion<string>().HasMaxLength(32);
            entity.Property(seriesEntry => seriesEntry.PositionState).HasColumnName("position_state").HasConversion<string>().HasMaxLength(32);
            ConfigureTimestamps(entity);
            entity.HasIndex(seriesEntry => new { seriesEntry.SeriesId, seriesEntry.WorkId }).IsUnique();
            entity.HasIndex(seriesEntry => new
            {
                seriesEntry.SeriesId,
                seriesEntry.PositionSort,
                seriesEntry.PositionLabel
            });
            entity.HasOne(seriesEntry => seriesEntry.Series)
                .WithMany(series => series.Entries)
                .HasForeignKey(seriesEntry => seriesEntry.SeriesId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(seriesEntry => seriesEntry.Work)
                .WithMany(work => work.SeriesEntries)
                .HasForeignKey(seriesEntry => seriesEntry.WorkId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExternalReference>(entity =>
        {
            entity.ToTable("external_references", "catalog");
            entity.HasKey(reference => reference.Id);
            entity.Property(reference => reference.Id).HasColumnName("id");
            entity.Property(reference => reference.ProviderId).HasColumnName("provider_id").HasMaxLength(128).IsRequired();
            entity.Property(reference => reference.EntityType).HasColumnName("entity_type").HasConversion<string>().HasMaxLength(32);
            entity.Property(reference => reference.EntityId).HasColumnName("entity_id");
            entity.Property(reference => reference.ExternalId).HasColumnName("external_id").HasMaxLength(512).IsRequired();
            entity.Property(reference => reference.SourceUrl).HasColumnName("source_url").HasMaxLength(2_048);
            entity.Property(reference => reference.ObservedAtUtc).HasColumnName("observed_at_utc");
            ConfigureTimestamps(entity);
            entity.HasIndex(reference => new
            {
                reference.ProviderId,
                reference.EntityType,
                reference.ExternalId
            }).IsUnique();
            entity.HasIndex(reference => new { reference.EntityType, reference.EntityId });
        });

        // Provider and external ids are historical text, never foreign keys, so removing a provider's configuration cannot touch
        // them; the Work foreign key is Restrict because no code path deletes a Work, and retirement keeps its evidence.
        builder.Entity<SourceObservation>(entity =>
        {
            entity.ToTable("source_observations", "catalog");
            entity.HasKey(observation => observation.Id);
            entity.Property(observation => observation.Id).HasColumnName("id");
            entity.Property(observation => observation.WorkId).HasColumnName("work_id");
            entity.Property(observation => observation.ProviderId).HasColumnName("provider_id").HasMaxLength(128).IsRequired();
            entity.Property(observation => observation.ExternalId).HasColumnName("external_id").HasMaxLength(512).IsRequired();
            entity.Property(observation => observation.ObservedAtUtc).HasColumnName("observed_at").HasColumnType("timestamp with time zone");
            entity.Property(observation => observation.LastSeenAtUtc).HasColumnName("last_seen_at").HasColumnType("timestamp with time zone");
            entity.Property(observation => observation.SchemaVersion).HasColumnName("schema_version");
            entity.Property(observation => observation.ContentHash).HasColumnName("content_hash").HasMaxLength(64).IsRequired();
            entity.Property(observation => observation.Snapshot).HasColumnName("snapshot").HasColumnType("jsonb").IsRequired();
            entity.Property(observation => observation.Version).HasColumnName("xmin").IsRowVersion();
            entity.HasIndex(observation => new { observation.WorkId, observation.ProviderId, observation.ExternalId, observation.ContentHash })
                .IsUnique();
            entity.HasIndex(observation => new { observation.WorkId, observation.ProviderId, observation.ExternalId, observation.ObservedAtUtc });
            entity.HasOne<Work>()
                .WithMany()
                .HasForeignKey(observation => observation.WorkId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<MetadataClaim>(entity =>
        {
            entity.ToTable("metadata_claims", "catalog");
            entity.HasKey(claim => claim.Id);
            entity.Property(claim => claim.Id).HasColumnName("id");
            entity.Property(claim => claim.WorkId).HasColumnName("work_id");
            entity.Property(claim => claim.Field).HasColumnName("field").HasConversion<string>().HasMaxLength(32);
            entity.Property(claim => claim.ScopeKey).HasColumnName("scope_key").HasMaxLength(MetadataClaim.MaximumScopeLength).IsRequired();
            entity.Property(claim => claim.ProviderId).HasColumnName("provider_id").HasMaxLength(128).IsRequired();
            entity.Property(claim => claim.SourceEntityId).HasColumnName("source_entity_id").HasMaxLength(512).IsRequired();
            entity.Property(claim => claim.ValueJson).HasColumnName("value_json").HasColumnType("jsonb").IsRequired();
            entity.Property(claim => claim.ValueHash).HasColumnName("value_hash").HasMaxLength(64).IsRequired();
            entity.Property(claim => claim.FirstSeenAtUtc).HasColumnName("first_seen_at").HasColumnType("timestamp with time zone");
            entity.Property(claim => claim.LastSeenAtUtc).HasColumnName("last_seen_at").HasColumnType("timestamp with time zone");
            entity.Property(claim => claim.IsCurrent).HasColumnName("is_current");
            entity.Property(claim => claim.IsSelected).HasColumnName("is_selected");
            entity.Property(claim => claim.Version).HasColumnName("xmin").IsRowVersion();
            entity.HasIndex(claim => new
            {
                claim.WorkId,
                claim.Field,
                claim.ScopeKey,
                claim.ProviderId,
                claim.SourceEntityId,
                claim.ValueHash
            }).IsUnique();
            entity.HasIndex(claim => new { claim.WorkId, claim.Field, claim.ScopeKey })
                .IsUnique()
                .HasFilter("is_selected")
                .HasDatabaseName("ix_metadata_claims_one_selected");
            entity.HasOne<Work>()
                .WithMany()
                .HasForeignKey(claim => claim.WorkId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureGutenbergCatalog(ModelBuilder builder)
    {
        builder.Entity<GutenbergCatalogBookEntity>(entity =>
        {
            entity.ToTable("catalog_books", "gutenberg");
            entity.HasKey(book => book.Id);
            entity.Property(book => book.Id).HasColumnName("id");
            entity.Property(book => book.GenerationId).HasColumnName("generation_id");
            entity.Property(book => book.GutenbergId).HasColumnName("gutenberg_id");
            entity.Property(book => book.SourceFingerprint).HasColumnName("source_fingerprint").HasMaxLength(64).IsRequired();
            entity.Property(book => book.Title).HasColumnName("title").HasMaxLength(2_000).IsRequired();
            entity.Property(book => book.NormalizedTitle).HasColumnName("normalized_title").HasMaxLength(2_000).IsRequired();
            entity.Property(book => book.MediaType).HasColumnName("media_type").HasMaxLength(64).IsRequired();
            entity.Property(book => book.IssuedDate).HasColumnName("issued_date");
            entity.Property(book => book.RightsStatus).HasColumnName("rights_status").HasMaxLength(32).IsRequired();
            entity.Property(book => book.RightsText).HasColumnName("rights_text").HasMaxLength(2_000);
            entity.Property(book => book.DownloadCount).HasColumnName("download_count");
            entity.Property(book => book.Summary).HasColumnName("summary").HasMaxLength(32_000);
            entity.HasIndex(book => new { book.GenerationId, book.GutenbergId }).IsUnique();
            entity.HasIndex(book => new { book.GenerationId, book.NormalizedTitle });
            entity.HasMany(book => book.People).WithOne(person => person.Book).HasForeignKey(person => person.BookId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(book => book.Languages).WithOne(language => language.Book).HasForeignKey(language => language.BookId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(book => book.Formats).WithOne(format => format.Book).HasForeignKey(format => format.BookId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<GutenbergCatalogPersonEntity>(entity =>
        {
            entity.ToTable("catalog_people", "gutenberg");
            entity.HasKey(person => person.Id);
            entity.Property(person => person.Id).HasColumnName("id");
            entity.Property(person => person.BookId).HasColumnName("book_id");
            entity.Property(person => person.Name).HasColumnName("name").HasMaxLength(1_024).IsRequired();
            entity.Property(person => person.NormalizedName).HasColumnName("normalized_name").HasMaxLength(1_024).IsRequired();
            entity.Property(person => person.BirthYear).HasColumnName("birth_year");
            entity.Property(person => person.DeathYear).HasColumnName("death_year");
            entity.Property(person => person.Role).HasColumnName("role").HasMaxLength(32).IsRequired();
            entity.Property(person => person.SortOrder).HasColumnName("sort_order");
            entity.HasIndex(person => new { person.BookId, person.SortOrder });
            entity.HasIndex(person => person.NormalizedName);
        });

        builder.Entity<GutenbergCatalogLanguageEntity>(entity =>
        {
            entity.ToTable("catalog_languages", "gutenberg");
            entity.HasKey(language => language.Id);
            entity.Property(language => language.Id).HasColumnName("id");
            entity.Property(language => language.BookId).HasColumnName("book_id");
            entity.Property(language => language.LanguageCode).HasColumnName("language_code").HasMaxLength(32).IsRequired();
            entity.HasIndex(language => new { language.BookId, language.LanguageCode }).IsUnique();
        });

        builder.Entity<GutenbergCatalogFormatEntity>(entity =>
        {
            entity.ToTable("catalog_formats", "gutenberg");
            entity.HasKey(format => format.Id);
            entity.Property(format => format.Id).HasColumnName("id");
            entity.Property(format => format.BookId).HasColumnName("book_id");
            entity.Property(format => format.SourcePath).HasColumnName("source_path").HasMaxLength(2_048).IsRequired();
            entity.Property(format => format.MimeType).HasColumnName("mime_type").HasMaxLength(256).IsRequired();
            entity.Property(format => format.FormatKind).HasColumnName("format_kind").HasMaxLength(32).IsRequired();
            entity.Property(format => format.FileSizeBytes).HasColumnName("file_size_bytes");
            entity.Property(format => format.ModifiedAtUtc).HasColumnName("modified_at_utc").HasColumnType("timestamp with time zone");
            entity.HasIndex(format => new { format.BookId, format.FormatKind });
        });

        builder.Entity<GutenbergCatalogSyncStateEntity>(entity =>
        {
            entity.ToTable("catalog_sync_states", "gutenberg");
            entity.HasKey(state => state.Id);
            entity.Property(state => state.Id).HasColumnName("id").HasMaxLength(32);
            entity.Property(state => state.ActiveGenerationId).HasColumnName("active_generation_id");
            entity.Property(state => state.LastAttemptUtc).HasColumnName("last_attempt_utc").HasColumnType("timestamp with time zone");
            entity.Property(state => state.LastSuccessfulSyncUtc).HasColumnName("last_successful_sync_utc").HasColumnType("timestamp with time zone");
            entity.Property(state => state.LastSuccessfulIncrementalSyncUtc).HasColumnName("last_successful_incremental_sync_utc").HasColumnType("timestamp with time zone");
            entity.Property(state => state.LastSourceModifiedUtc).HasColumnName("last_source_modified_utc").HasColumnType("timestamp with time zone");
            entity.Property(state => state.LastArchiveSizeBytes).HasColumnName("last_archive_size_bytes");
            entity.Property(state => state.DownloadedBytes).HasColumnName("downloaded_bytes");
            entity.Property(state => state.SourceHost).HasColumnName("source_host").HasMaxLength(253);
            entity.Property(state => state.ProgressMessage).HasColumnName("progress_message").HasMaxLength(500);
            entity.Property(state => state.BookCount).HasColumnName("book_count");
            entity.Property(state => state.FormatCount).HasColumnName("format_count");
            entity.Property(state => state.InProgressBookCount).HasColumnName("in_progress_book_count");
            entity.Property(state => state.InProgressFormatCount).HasColumnName("in_progress_format_count");
            entity.Property(state => state.LastProgressUtc).HasColumnName("last_progress_utc").HasColumnType("timestamp with time zone");
            entity.Property(state => state.ParseErrorCount).HasColumnName("parse_error_count");
            entity.Property(state => state.LastDuration).HasColumnName("last_duration");
            entity.Property(state => state.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
            entity.Property(state => state.FailureMessage).HasColumnName("failure_message").HasMaxLength(2_000);
        });
    }

    private static void ConfigureTimestamps<TEntity>(
        Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<TEntity> entity)
        where TEntity : class
    {
        entity.Property("CreatedAtUtc").HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        entity.Property("UpdatedAtUtc").HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
        entity.Property("Version").HasColumnName("xmin").IsRowVersion();
    }
}
