using FamilyLibrarian.Web.Client;
using FamilyLibrarian.Web.Client.Accounts;
using FamilyLibrarian.Web.Client.Acquisition;
using FamilyLibrarian.Web.Client.Authentication;
using FamilyLibrarian.Web.Client.Catalog;
using FamilyLibrarian.Web.Client.Communications;
using FamilyLibrarian.Web.Client.Delivery;
using FamilyLibrarian.Web.Client.Feedback;
using FamilyLibrarian.Web.Client.Following;
using FamilyLibrarian.Web.Client.Gutenberg;
using FamilyLibrarian.Web.Client.Integrations;
using FamilyLibrarian.Web.Client.Notifications;
using FamilyLibrarian.Web.Client.Operations;
using FamilyLibrarian.Web.Client.Policy;
using FamilyLibrarian.Web.Client.Providers;
using FamilyLibrarian.Web.Client.Publishing;
using FamilyLibrarian.Web.Client.Requests;
using FamilyLibrarian.Web.Client.SettingsBackups;
using FamilyLibrarian.Web.Client.Realtime;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using MudBlazor.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");

builder.Services.AddMudServices();
builder.Services.AddAuthorizationCore();
builder.Services.AddScoped<ApiAuthenticationStateProvider>();
builder.Services.AddScoped<AuthenticationStateProvider>(
    provider => provider.GetRequiredService<ApiAuthenticationStateProvider>());
builder.Services.AddScoped(sp => new HttpClient
{
    BaseAddress = new Uri(builder.HostEnvironment.BaseAddress)
});
builder.Services.AddScoped<CatalogAvailabilityApiClient>(sp => new CatalogAvailabilityApiClient(
    new HttpClient
    {
        BaseAddress = new Uri(builder.HostEnvironment.BaseAddress),
        Timeout = Timeout.InfiniteTimeSpan
    },
    sp.GetRequiredService<AntiforgeryTokenProvider>()));
builder.Services.AddScoped<AntiforgeryTokenProvider>();
builder.Services.AddScoped<AccountsApiClient>();
builder.Services.AddScoped<FamilyLibrarian.Web.Client.Acquisition.AcquisitionLimitsApiClient>();
builder.Services.AddScoped<CatalogApiClient>();
builder.Services.AddScoped<CoverPhotoApiClient>();
builder.Services.AddScoped<CatalogBrowseApiClient>();
builder.Services.AddScoped<CatalogDiscoveryApiClient>();
builder.Services.AddScoped(sp => new CatalogSearchState(sp.GetRequiredService<AuthenticationStateProvider>()));
builder.Services.AddScoped<MetadataIntegrationsApiClient>();
builder.Services.AddScoped<GutenbergCatalogApiClient>();
builder.Services.AddScoped<RequestsApiClient>();
builder.Services.AddScoped<AcquisitionPreferenceApiClient>();
builder.Services.AddScoped<AdminRequestsApiClient>();
builder.Services.AddScoped<ProviderInteractionsApiClient>();
builder.Services.AddScoped<InteractionLinkApiClient>();
builder.Services.AddScoped<AdminTasksApiClient>();
builder.Services.AddScoped<SystemReadinessApiClient>();
builder.Services.AddScoped<NotificationsApiClient>();
builder.Services.AddScoped<SmtpSettingsApiClient>();
builder.Services.AddScoped<MatrixSettingsApiClient>();
builder.Services.AddScoped<MatrixLinkApiClient>();
builder.Services.AddScoped<FamilyLibrarian.Web.Client.Conversation.ConversationApiClient>();
builder.Services.AddScoped<FamilyLibrarian.Web.Client.Conversation.ChatSettingsApiClient>();
builder.Services.AddScoped<FamilyLibrarian.Web.Client.ModelTesting.ModelTestApiClient>();
builder.Services.AddScoped<FamilyLibrarian.Web.Client.ModelGateway.ModelGatewayApiClient>();
builder.Services.AddScoped<FamilyLibrarian.Web.Client.Storage.StorageApiClient>();
builder.Services.AddScoped<FamilyLibrarian.Web.Client.Upgrades.UpgradesApiClient>();
builder.Services.AddScoped<FeedbackApiClient>();
builder.Services.AddScoped<FollowApiClient>();
builder.Services.AddScoped<DeliveryTargetApiClient>();
builder.Services.AddScoped<AudiobookNarrationPreferenceApiClient>();
builder.Services.AddScoped<DefaultRequestFormatApiClient>();
builder.Services.AddScoped<QuietHoursApiClient>();
builder.Services.AddScoped<FamilyLibrarian.Web.Client.Setup.SetupApiClient>();
builder.Services.AddScoped<MediaAssetsApiClient>();
builder.Services.AddScoped<SupervisedSearchApiClient>();
builder.Services.AddScoped<ProviderApprovalApiClient>();
builder.Services.AddScoped<CwaSettingsApiClient>();
builder.Services.AddScoped<AudiobookshelfSettingsApiClient>();
builder.Services.AddScoped<LibraryPublishingApiClient>();
builder.Services.AddScoped<PolicyApiClient>();
builder.Services.AddScoped<OidcSettingsApiClient>();
builder.Services.AddScoped<ExternalProviderApiClient>();
builder.Services.AddScoped<SettingsBackupApiClient>();
builder.Services.AddScoped<ILiveUpdatesConnection, LiveUpdatesConnection>();
builder.Services.AddScoped<LiveUpdatesService>();

await builder.Build().RunAsync();
