using System;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wino.Core.Domain.Interfaces;
using CommunityToolkit.Mvvm.Messaging;
using Wino.Services.CalDav;
using Wino.Services.CardDav;
using Wino.Services.Dav;
using Wino.Services.Exchange;
using Wino.Services.Security;
using Wino.AI;
using Wino.Services.LocalAi;
using Wino.Services.Activation;
using Wino.Services.Interfaces;
using Wino.Services.ContentProcessing;

namespace Wino.Services;

public static class ServicesContainerSetup
{
    public static void RegisterSharedServices(this IServiceCollection services)
    {
        // MimeKit's net8+ build does not register legacy code pages itself. Without them it decodes iso-8859-2,
        // windows-1250 and similar charsets as Latin-1, so every head needs the provider before parsing mail.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        services.AddSingleton<Wino.Core.Domain.Models.MailItem.DraftUpdateRegistry>();
        // The apps share the process-wide messenger with their heads; Wino.Hosting replaces it with one per host.
        services.AddSingleton<IMessenger>(WeakReferenceMessenger.Default);
        services.AddSingleton<IUIMessageSender, MessengerUIMessageSender>();
        services.AddSingleton<ITranslationService, TranslationService>();
        services.AddSingleton<IMailContentProjector, MailContentProjector>();
        services.AddSingleton<IDatabaseSchemaService, DatabaseSchemaService>();
        services.AddSingleton<IMigrationClock, SystemMigrationClock>();
        services.AddSingleton<IAuthenticationTokenMigrationService, AuthenticationTokenMigrationService>();
        services.AddSingleton<IMigrationCoordinator, DatabaseMigrationCoordinator>();
        services.AddSingleton<IDatabaseService, DatabaseService>();
        services.AddSingleton<IMainDatabaseMailReader, MainDatabaseMailReader>();

        services.AddSingleton<IApplicationConfiguration, ApplicationConfiguration>();
        services.AddSingleton<IWinoLogger, WinoLogger>();
        services.AddSingleton<INotificationPolicyService, NotificationPolicyService>();
        // Every head registers an IAppLockPlatform; the lock stays off where that platform is not available.
        services.AddSingleton<IAppLockService, AppLockService>();
        services.AddSingleton<IActivationStateService, ActivationStateService>();
        services.AddSingleton<IMailUnsubscribeReader, MailUnsubscribeReader>();
        services.AddSingleton<IMailAttachmentIndexService, MailAttachmentIndexService>();
        services.AddSingleton<IMimeFileService, MimeFileService>();
        services.AddTransient<IPersonHubStore, PersonHubStore>();
        services.AddTransient<IMimeBackfillStore, MimeBackfillStore>();
        services.AddSingleton<MimeBackfillStateStore>();
        services.AddSingleton<WinoAiServices>();
        services.AddSingleton(provider => provider.GetRequiredService<WinoAiServices>().Get<IAiRuntime>());
        services.AddSingleton(provider => provider.GetRequiredService<WinoAiServices>().Get<ITextAnalyzer>());
        services.AddSingleton(provider => provider.GetRequiredService<WinoAiServices>().Get<IMailAnalyzer>());
        services.AddSingleton(provider => provider.GetRequiredService<WinoAiServices>().Get<IContentTypeClassifier>());
        services.AddSingleton<ILocalAiRuntimeState, WinoAiRuntimeState>();
        services.AddSingleton<ILocalAiAvailability, LocalAiAvailability>();
        services.AddSingleton<ILocalAiService, LocalAiService>();
        services.AddSingleton<LocalMailAnalysisService>();
        services.AddSingleton<ILocalMailAnalysisService>(provider => provider.GetRequiredService<LocalMailAnalysisService>());
        services.AddSingleton<IStartupInitializer>(provider => provider.GetRequiredService<LocalMailAnalysisService>());
        // Lazy: the MIME store tells the analysis about saved mail, and the analysis reads the MIME store.
        services.AddSingleton<Func<ILocalMailAnalysisService>>(provider => () => provider.GetService<ILocalMailAnalysisService>());
        services.AddSingleton<IContentTypeDetectionService, ContentTypeDetectionService>();
        services.AddSingleton<IAttachmentFileService, AttachmentFileService>();
        services.AddSingleton<ICalendarIcsFileService, CalendarIcsFileService>();
        services.AddSingleton<IActivationFileImportService, ActivationFileImportService>();
        // A platform head that lists browsers registers its own IInstalledBrowserService, which wins over this one.
        services.TryAddSingleton<IInstalledBrowserService, UnsupportedInstalledBrowserService>();
        services.AddSingleton<ILinkBrowserService, LinkBrowserService>();
        // Needs the platform INotificationBuilder; each head starts it once its shell is running.
        services.AddSingleton<ICalendarReminderServer, CalendarReminderServer>();
        services.AddSingleton<ITaskReminderServer, TaskReminderServer>();

        services.AddTransient<ICalendarService, CalendarService>();
        services.AddTransient<IMailService, MailService>();
        services.AddSingleton<IMailSnoozeService, MailSnoozeService>();
        services.AddSingleton<IMailFollowUpService, MailFollowUpService>();
        services.AddSingleton<IScheduledSendService, ScheduledSendService>();
        services.AddSingleton<IIgnoredThreadService, IgnoredThreadService>();
        services.AddTransient<IPop3PersistenceService, Pop3PersistenceService>();
        services.AddTransient<IMailCategoryService, MailCategoryService>();
        services.AddTransient<IMailFilterService, MailFilterService>();
        services.AddTransient<IVirtualFolderService, VirtualFolderService>();
        services.AddTransient<IAccountProviderFeatureService, AccountProviderFeatureService>();
        services.AddTransient<ISentMailReceiptService, SentMailReceiptService>();
        services.AddTransient<IReadReceiptResponseService, ReadReceiptResponseService>();
        services.AddTransient<IFolderService, FolderService>();
        services.AddTransient<IUnreadBadgeService, UnreadBadgeService>();
        services.AddTransient<IAccountService, AccountService>();
        services.AddTransient<IServerCertificateTrustService, ServerCertificateTrustService>();
        services.AddTransient<IAccountOAuthProfileService, AccountOAuthProfileService>();
        // Lazy and optional: AccountService must not build the OAuth token graph, and heads without it still resolve.
        services.AddSingleton<Func<IOAuthTokenService>>(provider => () => provider.GetService<IOAuthTokenService>());
        services.AddTransient<IContactService, ContactService>();
        services.AddTransient<IContactQueryService>(provider => provider.GetRequiredService<IContactService>());
        services.AddTransient<IRecipientHistoryService, RecipientHistoryService>();
        services.AddTransient<IRemoteContentRuleStore, RemoteContentRuleStore>();
        services.AddSingleton<IRemoteContentSessionService, RemoteContentSessionService>();
        services.AddTransient<IRemoteContentPolicyService, RemoteContentPolicyService>();
        services.AddSingleton<ILinkSanitizer, LinkSanitizer>();
        services.AddTransient<IRecipientSuggestionService, RecipientSuggestionService>();
        services.AddSingleton<IItemLinkService, ItemLinkService>();
        services.AddTransient<ITaskService, TaskService>();
        services.AddTransient<ITaskQueryService>(provider => provider.GetRequiredService<ITaskService>());
        services.AddTransient<ISignatureService, SignatureService>();
        services.AddTransient<IEmailTemplateService, EmailTemplateService>();
        services.AddTransient<IContextMenuItemService, ContextMenuItemService>();
        services.AddSingleton<IKnownImapProviderCatalogLoader, KnownImapProviderCatalogLoader>();
        services.AddSingleton<IKnownImapProviderCatalog, EmbeddedKnownImapProviderCatalog>();
        services.AddTransient<ISpecialImapProviderConfigResolver, SpecialImapProviderConfigResolver>();
        services.AddSingleton<IKeyboardShortcutService, KeyboardShortcutService>();
        services.AddSingleton<ICommandPaletteUsageService, CommandPaletteUsageService>();
        RegisterAssistantServices(services);
        services.AddSingleton<ISettingsCatalog, SettingsCatalogService>();
        services.AddSingleton<Intelligence.AiProviderKeyStore>();
        services.AddSingleton<Intelligence.IAiProviderConnector, Intelligence.OpenAiCompatibleConnector>();
        services.AddSingleton<Intelligence.IAiProviderConnector, Intelligence.ClaudeConnector>();
        services.AddSingleton<Intelligence.ChatGpt.ChatGptAccountService>();
        services.AddSingleton<IChatGptAccountService>(provider => provider.GetRequiredService<Intelligence.ChatGpt.ChatGptAccountService>());
        services.AddSingleton<Intelligence.IAiProviderConnector, Intelligence.ChatGpt.ChatGptConnector>();
        services.AddSingleton<Intelligence.AiProviderService>();
        services.AddSingleton<IAiProviderService>(provider => provider.GetRequiredService<Intelligence.AiProviderService>());
        // On-device translation and key sentences: each implementation lives in its own file under LocalAi/.
        services.AddSingleton<ILocalTranslationService, LocalAi.Translation.LocalTranslationService>();
        services.AddSingleton<IKeySentenceService, LocalAi.KeySentences.KeySentenceService>();
        services.AddSingleton<IIntelligenceAccessService, Intelligence.IntelligenceAccessService>();
        services.AddSingleton<IMailTextGenerator, Intelligence.MailTextGenerator>();
        // Sorting goes through the provider chosen and agreed to for it; the assistant has no provider yet: its seams throw.
        services.AddSingleton<Intelligence.MailSortingService>();
        services.AddSingleton<IMailSortingService>(provider => provider.GetRequiredService<Intelligence.MailSortingService>());
        services.AddSingleton<Intelligence.AssistantProviderService>();
        services.AddSingleton<IAssistantProviderService>(provider => provider.GetRequiredService<Intelligence.AssistantProviderService>());
        services.AddSingleton<IMailClassifier, Intelligence.ProviderMailClassifier>();
        services.AddSingleton<ISemanticIndexJobRegistry, SemanticIndexJobRegistry>();
        services.AddSingleton<IIntelligenceMessageContextResolver, IntelligenceMessageContextResolver>();
        services.AddSingleton<IMailIntelligenceCoordinator, MailIntelligenceCoordinator>();
        services.AddSingleton<IWinoIntelligenceCoordinator, WinoIntelligenceCoordinator>();
        services.AddSingleton<IIntelligenceCoverageHandoff, IntelligenceCoverageHandoff>();
        services.AddSingleton<IMailIntelligenceStore, MailIntelligenceStore>();
        services.AddSingleton<ILocalIntelligenceService, LocalIntelligenceService>();
        services.AddTransient<IBackupService, BackupService>();
        services.AddSingleton<IPictureStorageService, PictureStorageService>();
        services.AddSingleton<IThumbnailService, ThumbnailService>();
        services.AddSingleton<IBrandIndicatorService, BrandIndicators.BrandIndicatorService>();
        services.AddSingleton<AccountProfilePictureMaintenance>();
        services.AddSingleton<AccountSenderPictureDirectory>();

        services.AddSingleton<IDavTransport>(provider => new DavTransport(provider.GetRequiredService<IServerCertificateTrustService>()));
        services.AddSingleton<IDavMultistatusReader, DavMultistatusReader>();
        services.AddSingleton<IDavResponseHandler, DavResponseHandler>();
        services.AddSingleton<IDavCredentialStore, DavCredentialStore>();
        services.AddSingleton<IExchangeTokenStore>(provider => new SecureItemExchangeTokenStore(
            provider.GetService<ISecureItemStore>() ?? new ProtectedFileSecureItemStore(
                System.IO.Path.Combine(provider.GetRequiredService<IApplicationConfiguration>().ApplicationDataFolderPath, "credentials", "exchange"),
                provider.GetRequiredService<ISecretProtector>())));
        services.AddTransient<IDavOAuthAuthenticationProvider, DavOAuthAuthenticationProvider>();
        services.AddSingleton<IVCardCodec, VCardCodec>();
        services.AddTransient<ICardDavSynchronizationStore, CardDavSynchronizationStore>();
        services.AddTransient<ICardDavClient, CardDavClient>();
        services.AddTransient<ICalDavClient>(provider => new CalDavClient(
            provider.GetRequiredService<IDavTransport>(),
            provider.GetRequiredService<IDavResponseHandler>()));
        services.AddSingleton<ICalDavStateStore, CalDavStateStore>();
        services.AddTransient<ICalendarCapabilityService, CalendarCapabilityService>();
        services.AddSingleton<IWhatsNewService, WhatsNewService>();

        // One owner for the automatic synchronization schedule: intervals, per-account live coverage and the quota window.
        services.AddSingleton(provider => new Synchronization.TaskQuotaGate(
            provider.GetRequiredService<IMailProviderRegistry>(),
            provider.GetRequiredService<ITaskService>()));
        services.AddSingleton<ISyncCoordinator>(provider => new Synchronization.SyncCoordinator(
            provider.GetRequiredService<IPreferencesService>(),
            provider.GetRequiredService<IPlatformCapabilities>(),
            provider.GetRequiredService<IAccountService>(),
            provider.GetRequiredService<ISynchronizationManager>(),
            provider.GetRequiredService<IMessenger>(),
            provider.GetRequiredService<Synchronization.TaskQuotaGate>(),
            provider.GetRequiredService<IMailProviderRegistry>()));
    }

    /// <summary>
    /// Wino Assistant: the assistant's provider choice and agreement, the reader that sends each request to that provider
    /// once, the Wino Agent Runtime's ports (plan section 4.3) and the runtime host that owns the brain. The runtime never executes; <c>Wino.Core</c> registers the plan executor.
    /// </summary>
    private static void RegisterAssistantServices(IServiceCollection services)
    {
        services.AddSingleton<Wino.Agent.Runtime.Ports.IReadingClient, Intelligence.ProviderReadingClient>();
        services.AddSingleton<Wino.Agent.Runtime.Ports.IAgentPlanWording, Assistant.AgentPlanWording>();
        services.AddSingleton<Wino.Agent.Runtime.Ports.IAgentDomainQueries, Assistant.AgentDomainQueries>();
        services.AddSingleton<Wino.Agent.Runtime.Ports.IAgentBrainStorage>(provider => new Assistant.AgentBrainStorage(
            provider.GetRequiredService<IApplicationConfiguration>(), provider.GetService<ISecureItemStore>(), provider.GetService<ISecretProtector>()));
        services.AddSingleton<Wino.Agent.Runtime.Ports.IAgentClock, Assistant.AgentClock>();
        services.AddSingleton<Assistant.AgentPrompterRelay>();
        services.AddSingleton<Assistant.IAgentRuntimeHost, Assistant.AgentRuntimeHost>();
        services.AddSingleton<Wino.Agent.Runtime.IAgentRuntime>(provider => provider.GetRequiredService<Assistant.IAgentRuntimeHost>().Runtime);
    }
}
