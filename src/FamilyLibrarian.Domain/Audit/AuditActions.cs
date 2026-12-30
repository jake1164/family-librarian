namespace FamilyLibrarian.Domain.Audit;

public static class AuditActions
{
    public const string ModelTestSettingsChanged = "model_test.settings_changed";
    public const string ModelTestSecretSet = "model_test.secret_set";
    public const string ModelTestSecretCleared = "model_test.secret_cleared";
    public const string ModelTestRun = "model_test.run";
    public const string ModelGatewaySettingsChanged = "model_gateway.settings_changed";
    public const string ModelGatewaySecretSet = "model_gateway.secret_set";
    public const string ModelGatewaySecretCleared = "model_gateway.secret_cleared";
    public const string DecisionCaptureSettingsChanged = "decision_capture.settings_changed";
    public const string DecisionCapturePurged = "decision_capture.purged";
    public const string ModelConnectionReconciled = "model_gateway.connection_reconciled";
    public const string ModelConnectionResolved = "model_gateway.connection_resolved";
    public const string ChatSettingsChanged = "chat.settings_changed";
    public const string ProviderEnabled = "provider.enabled";
    public const string ProviderDisabled = "provider.disabled";
    public const string ProviderCredentialSet = "provider.credential_set";
    public const string ProviderCredentialCleared = "provider.credential_cleared";
    public const string ProviderTested = "provider.tested";
    public const string GutenbergCatalogPurged = "gutenberg_catalog.purged";

    public const string InvitationCreated = "invitation.created";
    public const string InvitationRevoked = "invitation.revoked";
    public const string InvitationRedeemed = "invitation.redeemed";

    public const string AccountStatusChanged = "account.status_changed";
    public const string AccountAdminGranted = "account.admin_granted";
    public const string AccountAdminRevoked = "account.admin_revoked";
    public const string AccountPasswordReset = "account.password_reset";
    public const string AccountAudiobookNarrationPreferenceChanged = "account.audiobook_narration_preference_changed";
    public const string AccountDefaultRequestFormatChanged = "account.default_request_format_changed";
    public const string AccountQuietHoursChanged = "account.quiet_hours_changed";

    public const string BookRequestStatusChanged = "book_request.status_changed";
    public const string BookRequestNoteChanged = "book_request.note_changed";

    public const string ManualImportStaged = "manual_import.staged";
    public const string ManualImportRejectedNoScanner = "manual_import.rejected_no_scanner";
    public const string DirectAcquisitionStaged = "direct_acquisition.staged";

    public const string AssetEvaluated = "asset.evaluated";
    public const string AssetEvaluationFailed = "asset.evaluation_failed";
    public const string AssetRescanRequested = "asset.rescan_requested";
    public const string AssetPartSetDiscarded = "asset.part_set_discarded";
    public const string AssetIdentityVerified = "asset.identity_verified";
    public const string AssetIdentityUnmatched = "asset.identity_unmatched";
    public const string AssetIdentityOverridden = "asset.identity_overridden";
    public const string AssetIdentityReleasedByModel = "asset.identity_released_by_model";
    public const string AssetApproved = "asset.approved";
    public const string AssetRejected = "asset.rejected";
    public const string AssetDestroyed = "asset.destroyed";
    public const string StorageMaintenanceRun = "storage.maintenance_run";
    public const string LibraryUpgradeProposed = "library_upgrade.proposed";
    public const string LibraryUpgradeDismissed = "library_upgrade.dismissed";
    public const string LibraryUpgradeStarted = "library_upgrade.started";
    public const string MaintenanceSettingsChanged = "storage.settings_changed";
    public const string MaintenanceSettingsReset = "storage.settings_reset";
    public const string LibraryUpgradeSettingsChanged = "library_upgrade.settings_changed";
    public const string LibraryUpgradeCompleted = "library_upgrade.completed";
    public const string LibraryUpgradeFailed = "library_upgrade.failed";
    public const string WrongCopyReplaced = "wrong_copy.replaced";
    public const string DatabaseRetentionRun = "storage.database_retention_run";
    public const string AssetMalwareDestroyed = "asset.malware_destroyed";
    public const string AssetMalwareDestructionFailed = "asset.malware_destruction_failed";
    public const string AssetPublished = "asset.published";
    public const string AssetPublishFailed = "asset.publish_failed";
    public const string AssetPublishSkippedDuplicate = "asset.publish_skipped_duplicate";
    public const string ProviderJobCancelledFormatFulfilled = "provider_job.cancelled_format_fulfilled";
    public const string ProviderJobsReleasedByAdmin = "provider_jobs.released_by_admin";
    public const string ProviderJobWithdrawalRecorded = "provider_job.withdrawal_recorded";
    public const string ProviderJobWithdrawalSettled = "provider_job.withdrawal_settled";
    public const string AssetMatchAmbiguous = "asset.match_ambiguous";
    public const string AssetArchiveCleanupFailed = "asset.archive_cleanup_failed";

    public const string AudiobookshelfDeliveryLinked = "audiobookshelf_delivery.linked";
    public const string PublishingDestinationEnabled = "publishing_destination.enabled";
    public const string PublishingDestinationDisabled = "publishing_destination.disabled";
    public const string PublishingDestinationSettingsChanged = "publishing_destination.settings_changed";
    public const string PublishingDestinationSecretSet = "publishing_destination.secret_set";
    public const string PublishingDestinationSecretCleared = "publishing_destination.secret_cleared";
    public const string PublishingDestinationTested = "publishing_destination.tested";

    public const string CommunicationProviderEnabled = "communication_provider.enabled";
    public const string CommunicationProviderDisabled = "communication_provider.disabled";
    public const string CommunicationProviderSettingsChanged = "communication_provider.settings_changed";
    public const string CommunicationProviderSecretSet = "communication_provider.secret_set";
    public const string CommunicationProviderSecretCleared = "communication_provider.secret_cleared";
    public const string CommunicationProviderTested = "communication_provider.tested";

    /// <summary>COMM-1 §C: a household member's own Matrix identity link, distinct from admin provider config above.</summary>
    public const string MatrixIdentityLinkRequested = "matrix_identity_link.requested";
    public const string MatrixIdentityLinkVerified = "matrix_identity_link.verified";
    public const string MatrixIdentityLinkRemoved = "matrix_identity_link.removed";

    public const string AcquisitionPolicyRestrictedCopyChoiceChanged = "acquisition_policy.restricted_copy_choice_changed";
    public const string AcquisitionPolicyDefaultChanged = "acquisition_policy.default_changed";

    public const string OidcEnabled = "oidc.enabled";
    public const string OidcDisabled = "oidc.disabled";
    public const string OidcSettingsChanged = "oidc.settings_changed";
    public const string OidcSecretSet = "oidc.secret_set";
    public const string OidcSecretCleared = "oidc.secret_cleared";
    public const string OidcTested = "oidc.tested";
    public const string OidcLocalLoginChanged = "oidc.local_login_changed";

    public const string ExternalLoginLinked = "account.external_login_linked";
    public const string ExternalAccountCreated = "account.external_account_created";

    public const string ExternalProviderCreated = "external_provider.created";
    public const string ExternalProviderUpdated = "external_provider.updated";
    public const string ExternalProviderEnabled = "external_provider.enabled";
    public const string ExternalProviderDisabled = "external_provider.disabled";
    public const string ExternalProviderApiKeySet = "external_provider.api_key_set";
    public const string ExternalProviderApiKeyCleared = "external_provider.api_key_cleared";
    public const string ExternalProviderTested = "external_provider.tested";
    public const string ExternalProviderRemoved = "external_provider.removed";
    public const string ExternalProviderArchived = "external_provider.archived";
    public const string ExternalProviderRestored = "external_provider.restored";
    public const string ProviderBrowserNetworksChanged = "provider.browser_networks_changed";
    public const string ProviderBrowserHomeConnectionChanged = "provider.browser_home_connection_changed";
    public const string ProviderBrowserLinkRuleChanged = "provider.browser_link_rule_changed";
    public const string ExternalProviderRecheckScheduleChanged = "external_provider.recheck_schedule_changed";
    public const string ExternalProviderAutomaticAttemptLimitChanged = "external_provider.automatic_attempt_limit_changed";
    public const string ExternalProviderFallbackSearchChanged = "external_provider.fallback_search_changed";
    /// <summary>An administrator asked for a supervised search of a request format.</summary>
    public const string SupervisedSearchRequested = "supervised_search.requested";
    public const string SupervisedHoldReleased = "supervised_search.hold_released";
    public const string ExternalProviderConfidenceLevelsChanged = "external_provider.confidence_levels_changed";
    public const string ExternalProviderAcquisitionStaged = "external_provider_acquisition.staged";
    /// <summary>An approval was learned of while another download of the same format was already under way.</summary>
    public const string ProviderApprovalCompetingDownload = "provider_approval.competing_download";
    /// <summary>An administrator chose to approve a copy, with what they were shown.</summary>
    public const string ProviderApprovalRequested = "provider_approval.requested";
    public const string ProviderApprovalApplied = "provider_approval.applied";
    public const string ProviderApprovalRefused = "provider_approval.refused";
    /// <summary>The provider did not answer an approval, which may have been applied.</summary>
    public const string ProviderApprovalOutcomeUnknown = "provider_approval.outcome_unknown";
    public const string ProviderCheckRequested = "provider_approval.check_requested";
    /// <summary>The source ended a job before anything downloaded. Not a failed acquisition.</summary>
    public const string ProviderApprovalEnded = "provider_approval.ended";
    public const string ProviderApprovalPaused = "provider_approval.paused";
    /// <summary>An approval that had been given no longer applies, and the job is waiting for a new one.</summary>
    public const string ProviderApprovalInvalidated = "provider_approval.invalidated";
    /// <summary>An entry of a provider's own record of a job's approvals, including ones made in its own interface.</summary>
    public const string ProviderJobEventRecorded = "provider_approval.event_recorded";
    /// <summary>An administrator started another download of a format that an approval held.</summary>
    public const string ProviderApprovalHoldOverridden = "provider_approval.hold_overridden";
    public const string ProviderInteractionStarted = "provider_interaction.started";
    public const string ProviderInteractionFallbackSelected = "provider_interaction.fallback_selected";
    public const string ProviderInteractionCancelled = "provider_interaction.cancelled";
    public const string ProviderInteractionExpired = "provider_interaction.expired";
    public const string ProviderInteractionCompleted = "provider_interaction.completed";
    public const string ProviderInteractionFailed = "provider_interaction.failed";
    public const string ProviderInteractionViewConnected = "provider_interaction.view_connected";
    public const string ProviderInteractionViewEnded = "provider_interaction.view_ended";
    public const string ProviderInteractionClaimed = "provider_interaction.claimed";
    public const string ProviderInteractionTakenOver = "provider_interaction.taken_over";

    public const string AcquisitionLimitsChanged = "acquisition_limits.changed";
    public const string AcquisitionControlsChanged = "acquisition_controls.changed";
    public const string AccountAcquisitionAllowanceChanged = "account.acquisition_allowance_changed";

    public const string SettingsBackupImported = "settings_backup.imported";
    public const string SetupGuidanceChanged = "setup_guidance.changed";

    public const string DeliveryAttemptSubmitted = "delivery_attempt.submitted";
    public const string DeliveryAttemptFailed = "delivery_attempt.failed";
    public const string DeliveryAttemptConfirmed = "delivery_attempt.confirmed";
    public const string DeliveryAttemptReportedMissing = "delivery_attempt.reported_missing";

    public const string DeliveryTargetAdminAddressChanged = "delivery_target.admin_address_changed";
    public const string DeliveryTargetAdminEnabledChanged = "delivery_target.admin_enabled_changed";
    public const string DeliveryTargetAdminDeleted = "delivery_target.admin_deleted";
    public const string DeliveryTargetDeleted = "delivery_target.deleted";
}

public static class AuditSubjectTypes
{
    public const string ModelTest = "model_test";
    public const string ModelGateway = "model_gateway";
    public const string ChatSettings = "chat_settings";
    public const string Storage = "storage";
    public const string Provider = "provider";
    public const string Invitation = "invitation";
    public const string Account = "account";
    public const string BookRequest = "book_request";
    public const string MediaAsset = "media_asset";
    public const string AudiobookshelfDelivery = "audiobookshelf_delivery";
    public const string PublishingDestination = "publishing_destination";
    public const string CommunicationProvider = "communication_provider";
    public const string MatrixIdentityLink = "matrix_identity_link";
    public const string AcquisitionPolicy = "acquisition_policy";
    public const string AcquisitionControls = "acquisition_controls";
    public const string Oidc = "oidc";
    public const string ExternalProvider = "external_provider";
    public const string SettingsBackup = "settings_backup";
    public const string SetupGuidance = "setup_guidance";
    public const string DeliveryAttempt = "delivery_attempt";
    public const string DeliveryTarget = "delivery_target";
    public const string ProviderInteraction = "provider_interaction";
}
